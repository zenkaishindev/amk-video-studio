using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using System.Threading;

namespace Amk
{
    internal sealed class Cue
    {
        public double Time, Weight, Change;
        public string Kind;
    }

    internal sealed class Vision
    {
        public const int W = 48, H = 64;
        public string File;
        public Probe Info;
        public double Rate, SourceStart;
        bool trimmed;
        public List<byte[]> Frames = new List<byte[]>();
        public List<Cue> Cues = new List<Cue>();
        public List<double> Delta = new List<double>();
        public static double Distance(byte[] a, byte[] b)
        {
            long s = 0;
            for (int j = 0; j < a.Length; j++)
                s += Math.Abs(a[j] - b[j]);
            return (double)s / (255 * a.Length);
        }

        static double Change(byte[] a, byte[] b)
        {
            int[] bins = new int[48];
            double center = 0, total = 0;
            int nc = 0;
            for (int p = 0; p < W * H; p++)
            {
                int x = p % W, y = p / W;
                bool middle = x >= W / 4 && x < W * 3 / 4 && y >= H / 5 && y < H * 4 / 5;
                for (int k = 0; k < 3; k++)
                {
                    int pre = a[p * 3 + k], cur = b[p * 3 + k], d = Math.Abs(cur - pre);
                    total += d;
                    bins[k * 16 + (cur >> 4)]++;
                    bins[k * 16 + (pre >> 4)]--;
                    if (middle)
                    {
                        center += d;
                        nc++;
                    }
                }
            }

            return .40 * total / (255 * a.Length) + .36 * center / (255 * nc) + .24 * bins.Sum(n => Math.Abs(n)) / (2.0 * a.Length);
        }

        public static Vision Analyze(string file, CancellationToken ct)
        {
            var p = Media.Inspect(file, ct);
            return Analyze(file, ct, p, 0, p.Duration);
        }

        public static Vision Analyze(string file, CancellationToken ct, double start, double end)
        {
            return Analyze(file, ct, Media.Inspect(file, ct), start, end);
        }

        // Both the low-resolution analysis and the encoder trim the same original PTS.
        // Seeking to a keyframe bounds the decode without shifting the trim boundaries.
        internal IEnumerable<string> VideoInput()
        {
            if (trimmed)
            {
                yield return "-copyts";
                if (SourceStart > 0)
                {
                    yield return "-noaccurate_seek";
                    yield return "-seek_timestamp";
                    yield return "1";
                    yield return "-ss";
                    yield return Media.F(Info.VStart + SourceStart);
                }
            }
            yield return "-i";
            yield return File;
        }

        internal string SourceFilter()
        {
            if (!trimmed)
                return "setpts=PTS-STARTPTS";
            double from = Info.VStart + SourceStart;
            return "trim=start=" + Media.F(from) + ":end=" + Media.F(from + Info.Duration) + ",setpts=PTS-STARTPTS";
        }

        static Vision Analyze(string file, CancellationToken ct, Probe p, double start, double end)
        {
            if (p.Vid == null)
                throw new InvalidDataException("O arquivo não contém um vídeo.");
            if (!(start >= 0 && end > start && end <= p.Duration + .0001))
                throw new InvalidDataException("O início e o fim devem estar dentro do vídeo original.");
            end = Math.Min(end, p.Duration);
            double duration = end - start;
            if (duration < 8.5 - .0001 || duration > 11.5 + .0001)
                throw new InvalidDataException("Selecione de 8,5 a 11,5 segundos de vídeo para exportar em 10 segundos.");
            if ((p.W % 2 + p.H % 2) != 0)
                throw new InvalidDataException("Use um vídeo com largura e altura pares para exportar em H.264 compatível.");
            if (p.Trc == "smpte2084" || p.Trc == "arib-std-b67")
                throw new InvalidDataException("Use uma versão SDR do vídeo para preservar as cores na exportação.");
            if (p.Fps < 1 || p.Fps > 240)
                throw new InvalidDataException("A taxa de quadros deste arquivo não pôde ser usada.");
            var v = new Vision
            {
                File = file,
                Info = p,
                SourceStart = start,
                trimmed = start > 0 || end < p.Duration,
                Rate = Math.Round(p.Fps * 10) / 10
            };
            p.Duration = duration;
            string filter = v.SourceFilter() + ",fps=" + Media.F(v.Rate) + ",scale=48:64:flags=area,format=rgb24";
            var args = new List<string> { "-threads", "2" };
            args.AddRange(v.VideoInput());
            args.AddRange(new[] { "-map", "0:V:0", "-an", "-vf", filter, "-pix_fmt", "rgb24", "-f", "rawvideo", "pipe:1" });
            Media.FF(args, ct, s =>
            {
                while (true)
                {
                    var frame = new byte[W * H * 3];
                    if (Media.ReadBlock(s, frame, 0, frame.Length) != frame.Length)
                        break;
                    v.Delta.Add(v.Frames.Count == 0 ? 0 : Change(v.Frames.Last(), frame));
                    v.Frames.Add(frame);
                }
            });
            if (v.Frames.Count < 2)
                throw new InvalidDataException("Não foi possível ler os quadros do vídeo.");
            var candidates = new List<Cue>();
            int radius = Math.Max(3, (int)Math.Round(v.Rate * .38));
            for (int i = 2; i < v.Frames.Count - 2; i++)
            {
                double time = i / v.Rate;
                if (time < .22 || time > p.Duration - .22)
                    continue;
                double d = v.Delta[i];
                if (d < v.Delta[i - 1] || d <= v.Delta[i + 1])
                    continue;
                int a = Math.Max(1, i - radius), b = Math.Min(v.Frames.Count - 1, i + radius);
                var around = v.Delta.GetRange(a, b - a + 1).OrderBy(z => z).ToArray();
                double med = around[around.Length / 2];
                bool cut = d >= Math.Max(.040, med * 2.7 + .012);
                int span = Math.Max(2, (int)Math.Round(.12 * v.Rate));
                double context = Change(v.Frames[Math.Max(0, i - span)], v.Frames[Math.Min(v.Frames.Count - 1, i + span)]);
                bool reveal = !cut && context > .14 && d > Math.Max(.027, med * 1.60 + .006);
                if (!cut && !reveal)
                    continue;
                candidates.Add(new Cue { Time = time, Change = d, Kind = cut ? "corte" : "transição", Weight = Math.Min(1, (cut ? .48 : .23) + 1.35 * d + .38 * context) });
            }

            // In a single take, a camera settling into a new composition may be
            // more informative than any individual frame difference.
            if (candidates.Count == 0)
            {
                int span = Math.Max(3, (int)Math.Round(v.Rate * .38));
                for (int i = span * 2; i < v.Frames.Count - span; i++)
                {
                    double moving = 0, settled = 0;
                    for (int j = 0; j < span; j++)
                    {
                        moving += v.Delta[i - span + j];
                        settled += v.Delta[i + j];
                    }

                    moving /= span;
                    settled /= span;
                    if (moving < .020 || settled > moving * .42)
                        continue;
                    double change = Change(v.Frames[i - span * 2], v.Frames[i]);
                    if (change > .105)
                        candidates.Add(new Cue { Time = i / v.Rate, Change = moving - settled, Kind = "enquadramento", Weight = Math.Min(.67, .44 + .7 * change) });
                }
            }

            foreach (var c in candidates.OrderByDescending(x => x.Weight).ThenByDescending(x => x.Change))
                if (v.Cues.All(q => Math.Abs(q.Time - c.Time) > .45) && v.Cues.Count < 10)
                    v.Cues.Add(c);
            v.Cues.Sort((a, b) => a.Time.CompareTo(b.Time));
            return v;
        }
    }
}
