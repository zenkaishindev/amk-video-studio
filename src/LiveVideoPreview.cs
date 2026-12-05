using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Amk
{
    internal static class LiveVideoPreview
    {
        static readonly SemaphoreSlim decoder = new SemaphoreSlim(1, 1);

        // Call off the UI thread. The caller owns the transport, cancels superseded requests and
        // replaces any pending UI frame. Callbacks are synchronous and carry frozen WPF images.
        public static void Read(string file, Probe info, double position, PhotoAdjustments grade, int maxWidth, int maxHeight,
            CancellationToken ct, Action<BitmapSource, double> onFrame, bool playing = false, Func<double> playbackClock = null, CameraFocus focus = null)
        {
            if (onFrame == null) throw new ArgumentNullException("onFrame");
            if (info == null || info.Vid == null || info.W < 1 || info.H < 1 || !(info.Duration > 0) || !(info.Fps > 0))
                throw new InvalidDataException("O vídeo não contém uma imagem válida para a prévia.");
            if (double.IsNaN(position) || double.IsInfinity(position))
                throw new ArgumentOutOfRangeException("position");
            if (maxWidth < 1 || maxHeight < 1)
                throw new ArgumentOutOfRangeException("maxWidth", "O monitor precisa ter uma área visível.");
            double displayWidth = info.W * (info.Sar > 0 ? info.Sar : 1);
            double scale = Math.Min(1, Math.Min(Math.Min(1280, maxWidth) / displayWidth, (double)Math.Min(1280, maxHeight) / info.H));
            scale = Math.Min(scale, Math.Sqrt(1280.0 * 720 / (displayWidth * info.H)));
            int width = Math.Max(1, (int)Math.Round(displayWidth * scale));
            int height = Math.Max(1, (int)Math.Round(info.H * scale));
            string visual = EditEffects.VideoLook(0, grade, info);
            // Expand a fully desaturated frame from one channel so RGB rounding cannot tint neutral grays.
            string outputFormat = grade != null && grade.Saturation == -100 ? ",format=gray,format=bgr24" : ",format=bgr24";
            // While paused, a millisecond sampling grid selects the image held at the cursor even in VFR.
            // The fps filter duplicates references only; grading and scaling run after the interval filter.
            double rate = playing ? Math.Min(24, info.Fps) : 1000;
            long last = Math.Max(0, (long)Math.Ceiling(info.Duration * rate - 1e-7) - 1);
            double start = Math.Max(0, Math.Min(position, info.Duration));
            var wall = Stopwatch.StartNew();
            Func<double> now = () =>
            {
                double value = playbackClock == null ? double.NaN : playbackClock();
                return double.IsNaN(value) || double.IsInfinity(value) ? start + wall.Elapsed.TotalSeconds : value;
            };
            decoder.Wait(ct);
            try
            {
                long first = Index(playing ? Math.Max(start, now()) : start, rate, last);
                bool shown = false;
                for (;;)
                {
                    ct.ThrowIfCancellationRequested();
                    var args = new List<string> { "-threads", "2", "-copyts" };
                    bool focused = focus != null && focus.Visible;
                    long end = !playing ? first + 1 : focused ? Math.Min(last + 1, first + (int)Math.Ceiling(rate * 3)) : last + 1;
                    // Seek to a preceding keyframe, retaining original PTS. Do not discard the
                    // preceding picture: it may still be on screen at the requested VFR position.
                    if (first > 0)
                        args.AddRange(new[] { "-noaccurate_seek", "-seek_timestamp", "1", "-ss", Media.F(info.VStart + first / rate) });
                    args.AddRange(new[] { "-i", file });
                    string filter = "setpts=PTS-(" + Media.F(info.VStart) + ")/TB,fps=" + Media.F(rate) + ":round=up,trim=start_pts=" + first +
                        ":end_pts=" + end + ",setpts=PTS-STARTPTS,format=yuv420p" + visual;
                    string display = ",scale=" + width + ":" + height + ":flags=area,setsar=1" + outputFormat;
                    var preview = new Probe { W = Math.Max(2,(width+1)/2*2), H = Math.Max(2,(height+1)/2*2), Sar = 1 };
                    long restart = -1;
                    double opened = wall.Elapsed.TotalSeconds;
                    using (var mask = focused ? FocusMask.Create(focus,preview,rate,(int)(end-first),i => (first+i)/rate,ct) : null)
                    using (var run = CancellationTokenSource.CreateLinkedTokenSource(ct))
                    {
                        if (mask == null) args.AddRange(new[] { "-map","0:V:0","-vf",filter + display });
                        else
                        {
                            mask.AddInput(args);
                            string before = filter + ",scale=" + preview.W + ":" + preview.H + ":flags=area,setsar=1";
                            args.AddRange(new[] { "-filter_complex_threads","2","-filter_complex",mask.Graph("[0:V:0]",1,before,display),"-map","[focused]" });
                        }
                        args.AddRange(new[] { "-an","-sn","-dn" });
                        if (!playing) args.AddRange(new[] { "-frames:v", "1" });
                        args.AddRange(new[] { "-fps_mode", "passthrough", "-threads", "1", "-pix_fmt", "bgr24", "-f", "rawvideo", "pipe:1" });
                        try
                        {
                            Media.FF(args, run.Token, stream =>
                            {
                                int stride = width * 3;
                                var pixels = new byte[stride * height];
                                for (long i = first; ; i++)
                                {
                                    int read = Media.ReadBlock(stream, pixels, 0, pixels.Length);
                                    if (run.IsCancellationRequested || read == 0) return;
                                    if (read != pixels.Length) throw new InvalidDataException("O quadro da prévia está incompleto.");
                                    double time = i / rate;
                                    if (playing)
                                    {
                                        double clockTime = now();
                                        if (shown && clockTime - time > .75 && wall.Elapsed.TotalSeconds - opened > .75)
                                        {
                                            restart = Index(clockTime, rate, last);
                                            if (restart > i)
                                            {
                                                run.Cancel();
                                                return;
                                            }
                                            restart = -1;
                                        }
                                        if (shown && clockTime - time >= 1 / rate && i < last) continue;
                                        while (time - clockTime > .002)
                                        {
                                            int wait = (int)Math.Min(15, Math.Max(1, (time - clockTime) * 1000));
                                            if (run.Token.WaitHandle.WaitOne(wait)) return;
                                            clockTime = now();
                                        }
                                    }
                                    var bitmap = BitmapSource.Create(width, height, 96, 96, PixelFormats.Bgr24, null, pixels, stride);
                                    bitmap.Freeze();
                                    if (run.IsCancellationRequested) return;
                                    onFrame(bitmap, time);
                                    shown = true;
                                }
                            });
                        }
                        catch (OperationCanceledException)
                        {
                            ct.ThrowIfCancellationRequested();
                            if (restart < 0) throw;
                        }
                    }
                    if (restart < 0 && playing && end <= last) restart = Math.Max(end,Index(now(),rate,last));
                    if (restart < 0) break;
                    first = restart;
                }
                ct.ThrowIfCancellationRequested();
                if (!shown) throw new InvalidDataException("Não foi possível ler o quadro selecionado para a prévia.");
            }
            finally { decoder.Release(); }
        }

        static long Index(double time, double rate, long last)
        {
            return (long)Math.Max(0, Math.Min(last, Math.Floor(time * rate + 1e-7)));
        }
    }
}
