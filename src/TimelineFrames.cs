using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Amk
{
    // One instance per editor session. Calls run off the UI thread and never acquire the live monitor's decoder.
    internal sealed class TimelineFrames
    {
        readonly SemaphoreSlim worker = new SemaphoreSlim(1, 1);
        readonly Recent<BitmapSource> pictures = new Recent<BitmapSource>(96);
        readonly Recent<double[]> waves = new Recent<double[]>(24);

        sealed class Recent<T> where T : class
        {
            readonly int capacity;
            readonly List<KeyValuePair<string, T>> items = new List<KeyValuePair<string, T>>();

            internal Recent(int capacity) { this.capacity = capacity; }
            internal T Get(string key)
            {
                int index = items.FindIndex(e => e.Key == key);
                if (index < 0) return null;
                var item = items[index];
                items.RemoveAt(index);
                items.Add(item);
                return item.Value;
            }
            internal void Add(string key, T value)
            {
                if (items.Count >= capacity) items.RemoveAt(0);
                items.Add(new KeyValuePair<string, T>(key, value));
            }
        }

        static string Identity(string path)
        {
            var entry = new FileInfo(path);
            return entry.FullName + "|" + entry.Length + "|" + entry.LastWriteTimeUtc.Ticks + "|";
        }
        static string Seconds(double t) { return t.ToString("R", CultureInfo.InvariantCulture); }

        public BitmapSource[] ReadFrames(string file, Probe info, double[] positions, int maxWidth, int maxHeight, CancellationToken ct)
        {
            if (info == null || info.Vid == null || info.W < 1 || info.H < 1 || !(info.Duration > 0))
                throw new InvalidDataException("Não foi possível identificar a imagem do vídeo.");
            if (positions == null || positions.Length > 48 || positions.Any(t => !(t >= 0 && t <= info.Duration)))
                throw new ArgumentOutOfRangeException("positions");
            if (maxWidth < 1 || maxHeight < 1) throw new ArgumentOutOfRangeException("maxWidth");
            double displayWidth = info.W * (info.Sar > 0 ? info.Sar : 1);
            double scale = Math.Min(1, Math.Min(Math.Min(256, maxWidth) / displayWidth, (double)Math.Min(256, maxHeight) / info.H));
            scale = Math.Min(scale, Math.Sqrt(256.0 * 144 / (displayWidth * info.H)));
            int w = Math.Max(1, (int)Math.Round(displayWidth * scale)), h = Math.Max(1, (int)Math.Round(info.H * scale));
            worker.Wait(ct);
            try
            {
                string key = Identity(file) + w + "x" + h + "|";
                var present = new Dictionary<double, BitmapSource>();
                var missing = new List<double>();
                foreach (double time in positions.Distinct().OrderBy(t => t))
                {
                    BitmapSource hit = pictures.Get(key + Seconds(time));
                    if (hit == null) missing.Add(time);
                    else present.Add(time, hit);
                }
                // Nearby samples share one sequential decode. Sparse samples seek by keyframe.
                for (int from = 0; from < missing.Count;)
                {
                    int until = from + 1;
                    while (until < missing.Count && until - from < 16 && missing[until] - missing[from] <= 14) until++;
                    var times = missing.GetRange(from, until - from);
                    var batch = Extract(file, info, times, w, h, ct);
                    for (int i = 0; i < times.Count; i++)
                    {
                        present.Add(times[i], batch[i]);
                        pictures.Add(key + Seconds(times[i]), batch[i]);
                    }
                    from = until;
                }
                ct.ThrowIfCancellationRequested();
                return positions.Select(t => present[t]).ToArray();
            }
            finally { worker.Release(); }
        }

        public BitmapSource ReadMonitorFrame(string file, Probe info, double seconds, CancellationToken ct)
        {
            if (info == null || info.W < 1 || info.H < 1 || !(seconds >= 0 && seconds < info.Duration))
                throw new InvalidDataException("O instante escolhido está fora do vídeo.");
            double displayWidth = info.W * (info.Sar > 0 ? info.Sar : 1);
            double scale = Math.Min(1, Math.Min(1280 / displayWidth, 720.0 / info.H));
            int width = Math.Max(1,(int)Math.Round(displayWidth*scale));
            int height = Math.Max(1,(int)Math.Round(info.H*scale));
            worker.Wait(ct);
            try { return Extract(file,info,new List<double> { seconds },width,height,ct)[0]; }
            finally { worker.Release(); }
        }

        static List<string> Input(string file, double absoluteSeek, bool seek)
        {
            var args = new List<string> { "-filter_threads", "1", "-threads", "1", "-copyts" };
            if (seek) args.AddRange(new[] { "-noaccurate_seek", "-seek_timestamp", "1", "-ss", Media.F(absoluteSeek) });
            args.AddRange(new[] { "-i", file });
            return args;
        }

        static BitmapSource[] Extract(string file, Probe info, List<double> times, int w, int h, CancellationToken ct)
        {
            double pre = Math.Max(0, times[0] - .25);
            var args = Input(file, info.VStart + pre, pre > 0);
            // Every native frame is assigned to its first eligible sample in the original stream timebase.
            // The fps filter keeps the last frame in each such bucket and holds it over empty buckets.
            // This resolves VFR, repeated requested frames and exact frame boundaries without using nominal FPS.
            string origin = "round(" + Seconds(info.VStart) + "/TB)";
            string bucket = string.Join("+", times.Select(t => "gt(PTS," + origin + "+floor(" + Seconds(t) + "/TB+0.00000001))"));
            string filter = "trim=end=" + Media.F(info.VStart + times.Last() + .25) +
                ",setpts='round((" + bucket + ")/TB)',fps=1:start_time=0:round=near:eof_action=pass," +
                "tpad=stop_mode=clone:stop=" + times.Count + ",trim=end_frame=" + times.Count +
                ",scale=" + w + ":" + h + ":flags=area,setsar=1,format=bgr24";
            args.AddRange(new[] { "-map", "0:V:0", "-an", "-sn", "-dn", "-vf", filter, "-frames:v", times.Count.ToString(),
                "-fps_mode", "passthrough", "-threads", "1", "-c:v", "rawvideo", "-f", "rawvideo", "pipe:1" });
            var images = new BitmapSource[times.Count];
            Media.FF(args, ct, stream => {
                int stride = w * 3;
                var pixels = new byte[stride * h];
                for (int i = 0; i < images.Length; i++)
                {
                    int n = Media.ReadBlock(stream, pixels, 0, pixels.Length);
                    ct.ThrowIfCancellationRequested();
                    if (n != pixels.Length) throw new InvalidDataException("Miniatura incompleta para a posição selecionada.");
                    var image = BitmapSource.Create(w, h, 96, 96, PixelFormats.Bgr24, null, pixels, stride);
                    image.Freeze();
                    images[i] = image;
                }
            });
            return images;
        }

        public double[] ReadWave(string file, Probe info, double start, double end, int bins, CancellationToken ct)
        {
            if (info == null || !(start >= 0 && end > start && end <= info.Duration + .0000001 && start < info.Duration))
                throw new ArgumentOutOfRangeException("end");
            end = Math.Min(end, info.Duration);
            if (bins < 1 || bins > 2048) throw new ArgumentOutOfRangeException("bins");
            worker.Wait(ct);
            try
            {
                string key = Identity(file) + Seconds(start) + "|" + Seconds(end) + "|" + bins;
                double[] peaks = waves.Get(key);
                if (peaks == null)
                {
                    peaks = new double[bins];
                    if (!string.IsNullOrEmpty(info.Aud)) Envelope(file, info.VStart + start, info.VStart + end, start, peaks, ct);
                    ct.ThrowIfCancellationRequested();
                    waves.Add(key, peaks);
                }
                return (double[])peaks.Clone();
            }
            finally { worker.Release(); }
        }

        static void Envelope(string file, double from, double until, double videoStart, double[] peaks, CancellationToken ct)
        {
            const int rate = 48000;
            long sampleCount = Math.Max(1, (long)Math.Round((until - from) * rate));
            var args = Input(file, from - .25, videoStart > .25);
            string filter = "atrim=start=" + Media.F(from) + ":end=" + Media.F(until) + ",aresample=48000:async=1:first_pts=" +
                (long)Math.Round(from * rate) + ",atrim=end_sample=" + sampleCount + ",asetpts=PTS-STARTPTS";
            args.AddRange(new[] { "-map", "0:a:0", "-vn", "-sn", "-dn", "-af", filter, "-ar", "48000", "-ac", "2",
                "-threads", "1", "-c:a", "pcm_s16le", "-f", "s16le", "pipe:1" });
            Media.FF(args, ct, stream => {
                var bytes = new byte[16384];
                long sample = 0;
                for (;;)
                {
                    int n = Media.ReadBlock(stream, bytes, 0, bytes.Length);
                    ct.ThrowIfCancellationRequested();
                    if (n == 0) break;
                    if (n % 4 != 0) throw new InvalidDataException("Amostra de áudio incompleta na trilha.");
                    for (int i = 0; i < n && sample < sampleCount; i += 4, sample++)
                    {
                        int left = (short)(bytes[i] | bytes[i + 1] << 8), right = (short)(bytes[i + 2] | bytes[i + 3] << 8);
                        int bin = (int)(sample * peaks.Length / sampleCount);
                        double peak = Math.Max(Math.Abs(left), Math.Abs(right)) / 32768.0;
                        if (peak > peaks[bin]) peaks[bin] = peak;
                    }
                }
            });
        }
    }
}
