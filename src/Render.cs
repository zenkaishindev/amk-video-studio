using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using System.Threading;

namespace Amk
{
    internal sealed class Check
    {
        public string Codec;
        public int Frames, Black, OriginalBlack, AddedBlack, FreezeFrames, AddedFreezeFrames, MeasuredCuts;
        public double Duration, Audio, Video, MeanError, MaxError, MeanBeatMs, MaxBeatMs, MinSpeed, MaxSpeed, SourceStart, SourceEnd;
        public List<string> Events = new List<string>();
    }

    internal static class Render
    {
        static readonly object gate = new object ();
        static string[] encoders;
        internal static string[] Detect(CancellationToken ct)
        {
            if (App.TemporaryProfile) return new[] { "libx264" };
            lock (gate)
            {
                if (encoders != null)
                    return encoders;
                var ok = new List<string>();
                foreach (string codec in new[]
                {
                    "h264_nvenc",
                    "h264_qsv",
                    "h264_amf"
                }

                )
                {
                    try
                    {
                        Media.FF(new[] { "-f", "lavfi", "-i", "color=s=640x360:r=24", "-frames:v", "2", "-c:v", codec, "-f", "null", "-" }, ct, capabilityProbe: true);
                        Diagnostics.Event("hardware", "inspect", new Dictionary<string,object> { {"encoder", codec}, {"success", true} });
                        ok.Add(codec);
                    }
                    catch (InvalidDataException)
                    {
                        Diagnostics.Event("hardware", "inspect", new Dictionary<string,object> { {"encoder", codec}, {"success", false} });
                    }
                }

                ok.Add("libx264");
                return encoders = ok.ToArray();
            }
        }

        static string Filter(Plan p, Vision v, double rate)
        {
            string expr = "0";
            for (int i = p.Marks.Count - 1; i > 0; i--)
            {
                var a = p.Marks[i - 1];
                var b = p.Marks[i];
                string seg = Media.F(a.Target) + "+(T-" + Media.F(a.Source) + ")*" + Media.F((b.Target - a.Target) / (b.Source - a.Source));
                expr = i == p.Marks.Count - 1 ? seg : "if(lt(T," + Media.F(b.Source - .000001) + ")," + seg + "," + expr + ")";
            }

            return v.SourceFilter() + ",settb=1/90000,setpts='(" + expr + ")/TB',fps=" + Media.F(rate) + ":round=near,tpad=stop_mode=clone:stop_duration=0.15,trim=end_frame=" + (int)Math.Round(10 * rate) + ",format=yuv420p";
        }

        public static Check Process(Vision v, Music m, Plan p, double volume, string dest, CancellationToken ct, Action<double, string> progress,
            bool cpuOnly = false, int look = 0, int fadeInMs = 0, int fadeOutMs = 0, EditPreset grading = null, OutputFraming framing = null, CameraFocus focus = null, IList<CaptionCue> captions = null)
        {
            return WithAudio(v, m.File, p, volume, dest, ct, progress, cpuOnly, look, fadeInMs, fadeOutMs, "Sincronizando", null, grading, framing, focus, captions);
        }

        internal static Check WithAudio(Vision v, string audioFile, Plan p, double volume, string dest, CancellationToken ct,
            Action<double, string> progress, bool cpuOnly, int look, int fadeInMs, int fadeOutMs, string operation, Action<string> verifyAudio,
            EditPreset grading = null, OutputFraming framing = null, CameraFocus focus = null, IList<CaptionCue> captions = null)
        {
            string visual = EditEffects.VideoLook(look, grading, v.Info), fades = EditEffects.AudioFades(fadeInMs, fadeOutMs);
            var layout = framing == null ? new OutputFraming() : framing.Clone();
            string geometry = layout.Filter(v.Info);
            double rate = layout.Fps == 0 ? v.Rate : layout.Fps;
            long audioStart = (long)Math.Round(p.Start * 48000);
            string audio = "aresample=48000,atrim=start_sample=" + audioStart + ":end_sample=" + (audioStart + 480000) +
                ",asetpts=PTS-STARTPTS,volume=" + Media.F(volume) + fades;
            if (verifyAudio == null && (geometry.Length != 0 || rate != v.Rate || (focus != null && focus.Visible) || (captions != null && captions.Count > 0)))
            {
                var expected = ManualMontage.ReadAudio(audioFile, ct, audio);
                verifyAudio = path => ManualMontage.CheckAudio(expected, path, ct);
            }
            string stage = Path.Combine(Path.GetDirectoryName(dest), Guid.NewGuid() + ".mp4");
            using (var mask = MakeMask(focus, v, p, rate, ct))
            using (var subtitles = CaptionLayer.Create(captions,v,p,layout,rate,ct))
            try
            {
                foreach (var codec in cpuOnly ? new[]
                {
                    "libx264"
                }

                : Detect(ct))
                {
                    Diagnostics.Event("render", "encode", new Dictionary<string,object> { {"encoder", codec}, {"fps", rate} });
                    progress(.3, operation + (codec == "libx264" ? " por CPU" : " por GPU"));
                    var args = new List<string> { "-y", "-threads", "2" };
                    args.AddRange(v.VideoInput());
                    args.AddRange(new[] { "-i", audioFile });
                    string timeline = Filter(p, v, rate) + visual;
                    string outputMap = VideoGraph(args,2,mask,subtitles,timeline,geometry,"");
                    args.AddRange(new[] {
                        "-map",
                        outputMap,
                        "-map",
                        "1:a:0",
                        "-map_metadata",
                        "-1",
                        "-map_chapters",
                        "-1",
                        "-af",
                        audio,
                        "-c:v",
                        codec,
                        "-threads",
                        Math.Min(6, Math.Max(1, Environment.ProcessorCount - 1)).ToString()
                    });
                    if (codec == "libx264")
                        args.AddRange(new[] { "-preset", "fast", "-crf", "17" });
                    else if (codec == "h264_nvenc")
                        args.AddRange(new[] { "-preset", "p5", "-rc", "vbr", "-cq", "18", "-b:v", "0" });
                    else if (codec == "h264_qsv")
                        args.AddRange(new[] { "-global_quality", "18" });
                    else
                        args.AddRange(new[] { "-quality", "quality", "-rc", "cqp", "-qp_i", "18", "-qp_p", "19" });
                    string[] keys =
                    {
                        "-colorspace",
                        "-color_range",
                        "-color_primaries",
                        "-color_trc"
                    }, vals =
                    {
                        v.Info.Space,
                        v.Info.Range,
                        v.Info.Prim,
                        v.Info.Trc
                    };
                    for (int i = 0; i < keys.Length; i++)
                        if (!string.IsNullOrEmpty(vals[i]) && vals[i] != "unknown" && vals[i] != "reserved")
                            args.AddRange(new[] { keys[i], vals[i] });
                    args.AddRange(new[] { "-c:a", "aac", "-b:a", "256k", "-ar", "48000", "-ac", "2", "-video_track_timescale", "90000", "-movflags", "+faststart", "-progress", "pipe:2", "-nostats", stage });
                    try
                    {
                        Media.FF(args, ct, null, line =>
                        {
                            if (line.StartsWith("out_time_us="))
                                progress(.30 + .5 * Math.Min(1, Media.Number(line.Substring(12)) / 10000000), operation);
                        });
                        progress(.82, "Verificando imagem e áudio");
                        var check = ValidateOutput(v, p, stage, ct, visual, layout, mask, subtitles);
                        check.SourceStart = v.SourceStart;
                        check.SourceEnd = v.SourceStart + v.Info.Duration;
                        if (verifyAudio != null) verifyAudio(stage);
                        check.Codec = codec;
                        ct.ThrowIfCancellationRequested();
                        File.Move(stage, dest);
                        return check;
                    }
                    catch (InvalidDataException)
                    {
                        if (codec == "libx264")
                            throw;
                        Diagnostics.Event("render", "fallback", new Dictionary<string,object> { {"encoder", codec} });
                    }
                }

                throw new InvalidDataException("Nenhum codificador conseguiu validar o vídeo.");
            }
            finally
            {
                if (File.Exists(stage))
                    File.Delete(stage);
            }
        }

        internal static bool Black(byte[] f)
        {
            int dark = 0;
            for (int i = 0; i < f.Length; i += 3)
                if (Math.Max(f[i], Math.Max(f[i + 1], f[i + 2])) < 16)
                    dark++;
            return dark >= f.Length / 3 * .985;
        }

        static List<byte[]> ReferenceFrames(Vision src, string visual, CancellationToken ct)
        {
            if (visual.Length == 0)
                return src.Frames;
            // Apply the look in source color space before reducing the image to QA thumbnails.
            return ReadReference(src, src.SourceFilter() + ",fps=" + Media.F(src.Rate) + ",format=yuv420p" + visual, src.Frames.Count, ct);
        }

        static string VideoGraph(List<string> args, int nextInput, FocusMask mask, CaptionLayer captions, string filter, string geometry, string sample)
        {
            if (mask == null && captions == null)
            {
                args.AddRange(new[] { "-vf",filter+geometry+sample });
                return "0:V:0";
            }
            string graph, map;
            if (mask != null)
            {
                mask.AddInput(args);
                graph = mask.Graph("[0:V:0]",nextInput++,filter,geometry+(captions == null ? sample : ""));
                map = "[focused]";
            }
            else
            {
                graph = "[0:V:0]"+filter+geometry+"[canvas]";
                map = "[canvas]";
            }
            if (captions != null)
            {
                captions.AddInput(args);
                graph += ";"+map+"["+nextInput+":v]overlay=eof_action=repeat"+sample+"[captioned]";
                map = "[captioned]";
            }
            args.AddRange(new[] { "-filter_complex_threads","2","-filter_complex",graph });
            return map;
        }

        static List<byte[]> ReadReference(Vision src, string filter, int count, CancellationToken ct, FocusMask mask = null, string geometry = "", CaptionLayer captions = null)
        {
            var frames = new List<byte[]>(count);
            var args = new List<string> { "-threads", "2" };
            args.AddRange(src.VideoInput());
            string map = VideoGraph(args,1,mask,captions,filter,geometry,",scale=48:64:flags=area,format=rgb24");
            args.AddRange(new[] { "-map",map });
            args.AddRange(new[] { "-an","-pix_fmt", "rgb24", "-f", "rawvideo", "pipe:1" });
            Media.FF(args, ct, stream =>
            {
                while (true)
                {
                    var frame = new byte[Vision.W * Vision.H * 3];
                    int read = Media.ReadBlock(stream, frame, 0, frame.Length);
                    if (read == 0)
                        break;
                    if (read != frame.Length)
                        throw new InvalidDataException("A referência visual está incompleta.");
                    frames.Add(frame);
                }
            });
            if (frames.Count != count)
                throw new InvalidDataException("A referência visual não corresponde ao trecho selecionado.");
            return frames;
        }

        internal static Check Validate(Vision src, Plan plan, string path, CancellationToken ct, int look = 0, EditPreset grading = null,
            OutputFraming framing = null, CameraFocus focus = null, IList<CaptionCue> captions = null)
        {
            var layout = framing ?? new OutputFraming();
            double rate = layout.Fps == 0 ? src.Rate : layout.Fps;
            using (var mask = MakeMask(focus,src,plan,rate,ct))
            using (var subtitles = CaptionLayer.Create(captions,src,plan,layout,rate,ct))
                return ValidateOutput(src, plan, path, ct, EditEffects.VideoLook(look, grading, src.Info), layout, mask, subtitles);
        }

        static FocusMask MakeMask(CameraFocus focus, Vision src, Plan plan, double rate, CancellationToken ct)
        {
            return FocusMask.Create(focus,src.Info,rate,(int)Math.Round(10*rate),i => src.SourceStart + plan.SourceAt(i/rate),ct);
        }

        static Check ValidateOutput(Vision src, Plan plan, string path, CancellationToken ct, string visual, OutputFraming framing, FocusMask mask, CaptionLayer captions)
        {
            var v = Vision.Analyze(path, ct);
            var p = v.Info;
            var q = new Check
            {
                Duration = p.Container,
                Video = p.Duration,
                Audio = p.Audio,
                Frames = v.Frames.Count,
                MinSpeed = double.MaxValue
            };
            int width, height;
            framing.Size(src.Info, out width, out height);
            double rate = framing.Fps == 0 ? src.Rate : framing.Fps;
            int count = (int)Math.Round(rate * 10);
            if (p.Streams != 2 || p.Vid != "h264" || p.Aud != "aac" || p.W != width || p.H != height || Math.Abs(framing.PixelAspect(src.Info) - p.Sar) > .001 || Math.Abs(p.VStart) > .00002 || Math.Abs(p.AStart) > .00002 || Math.Abs(p.Container - 10) > .00002 || Math.Abs(p.Duration - 10) > .00002 || Math.Abs(p.Audio - 10) > .00002 || Math.Abs(p.Fps - rate) > .0001 || p.Frames != count || q.Frames != count)
                throw new InvalidDataException("A verificação de duração, resolução ou faixas do MP4 falhou.");
            // Verify that AAC decodes as well as H.264 and catch corrupt packets.
            Media.FF(new[] { "-xerror", "-i", path, "-map", "0:a:0", "-f", "null", "-" }, ct);
            string geometry = framing.Filter(src.Info);
            bool outputTimeline = geometry.Length != 0 || rate != src.Rate || mask != null || captions != null;
            // Changing canvas or cadence can intentionally introduce bars or repeated pictures.
            // Decode the expected output directly from the original, through its timeline and framing.
            var reference = outputTimeline ? ReadReference(src, Filter(plan, src, rate) + visual, count, ct, mask, geometry, captions) :
                ReferenceFrames(src, visual, ct);
            q.OriginalBlack = reference.Count(Black);
            int freeze = 0;
            double refMotion = 0;
            for (int i = 0; i < v.Frames.Count; i++)
            {
                int k = outputTimeline ? i : Math.Min(reference.Count - 1, Math.Max(0, (int)Math.Round(plan.SourceAt(i / v.Rate) * src.Rate)));
                int a = outputTimeline ? k : Math.Max(0, k - 1), b = outputTimeline ? k : Math.Min(reference.Count - 1, k + 1);
                double best = 1;
                bool refBlack = false;
                for (int j = a; j <= b; j++)
                {
                    best = Math.Min(best, Vision.Distance(v.Frames[i], reference[j]));
                    refBlack |= Black(reference[j]);
                }

                q.MeanError += best;
                q.MaxError = Math.Max(q.MaxError, best);
                if (Black(v.Frames[i]))
                {
                    q.Black++;
                    if (!refBlack)
                        q.AddedBlack++;
                }

                if (i > 0 && Vision.Distance(v.Frames[i], v.Frames[i - 1]) < .00085)
                {
                    freeze++;
                    refMotion += !outputTimeline && visual.Length == 0 ? src.Delta[k] : Vision.Distance(reference[k], reference[Math.Max(0, k - 1)]);
                }
                else
                {
                    CountFreeze(q, freeze, refMotion, v.Rate);
                    freeze = 0;
                    refMotion = 0;
                }
            }

            CountFreeze(q, freeze, refMotion, v.Rate);
            q.MeanError /= v.Frames.Count;
            for (int i = 1; i < plan.Marks.Count; i++)
            {
                var prev = plan.Marks[i - 1];
                var mark = plan.Marks[i];
                double speed = (mark.Source - prev.Source) / (mark.Target - prev.Target);
                q.MinSpeed = Math.Min(q.MinSpeed, speed);
                q.MaxSpeed = Math.Max(q.MaxSpeed, speed);
                if (mark.Beat == null)
                    continue;
                int k = Math.Min(v.Delta.Count - 1, (int)Math.Round(mark.Target * v.Rate));
                int span = (int)Math.Ceiling((mark.Kind == "corte" ? 2 : 1) * Math.Max(1, v.Rate / src.Rate));
                int peak = Enumerable.Range(Math.Max(1, k - span), Math.Min(v.Delta.Count - 1, k + span) - Math.Max(1, k - span) + 1).OrderByDescending(j => v.Delta[j]).First();
                double beat = mark.Beat.Time - plan.Start, observed = peak / v.Rate, err = Math.Abs(observed - beat) * 1000;
                q.MeasuredCuts++;
                q.MeanBeatMs += err;
                q.MaxBeatMs = Math.Max(q.MaxBeatMs, err);
                q.Events.Add(string.Format(System.Globalization.CultureInfo.InvariantCulture, "{0} {1:F3}s -> {2:F3}s | batida {3:F3}s | diferença {4:F1} ms", mark.Kind, mark.Source, observed, beat, err));
            }

            if (q.MeasuredCuts > 0)
                q.MeanBeatMs /= q.MeasuredCuts;
            if (q.AddedBlack > 0)
                throw new InvalidDataException("A revisão encontrou quadros pretos novos no vídeo exportado.");
            if (q.AddedFreezeFrames > 0)
                throw new InvalidDataException("A revisão encontrou um congelamento novo no vídeo exportado.");
            if (q.MeanError > .042 || q.MaxError > .28)
                throw new InvalidDataException("A imagem exportada divergiu da referência visual do trecho.");
            if (q.MeasuredCuts > 0 && q.MaxBeatMs > 2000 / Math.Min(v.Rate, src.Rate) + 12)
                throw new InvalidDataException("Uma mudança de cena ficou distante da batida planejada.");
            return q;
        }

        internal static void CountFreeze(Check q, int n, double motion, double rate)
        {
            if (n >= Math.Max(3, rate * .45))
            {
                q.FreezeFrames += n;
                if (motion / n > .009)
                    q.AddedFreezeFrames += n;
            }
        }
    }
}
