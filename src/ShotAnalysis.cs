using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Threading;

namespace Amk
{
    internal sealed class ShotCandidate
    {
        public long InTicks, OutTicks, PosterTicks;
        public double Sharpness, Exposure, Motion, Stability, AudioRms;
        public bool Repeated, HasAudio;
        internal byte[] PreviewRgb;
    }

    // Technical observations in source time. No image category is inferred here.
    internal static class ShotAnalysis
    {
        const long Second = TimeSpan.TicksPerSecond;
        internal const int Width = 64, Height = 48;
        const int AudioRate = 16000;
        const int MaxFrames = 6000;

        sealed class Sample
        {
            internal readonly byte[] Pixels = new byte[Width * Height * 3];
            internal readonly int[] Histogram = new int[48];
            internal readonly byte[] Layout = new byte[8 * 6 * 3];
            internal long Time;
            internal double Light, Detail;

            internal void Measure()
            {
                int light = 0, edge = 0;
                var sums = new int[Layout.Length];
                var previousRow = new int[Width];
                for (int y = 0; y < Height; y++)
                {
                    int left = 0;
                    for (int x = 0; x < Width; x++)
                    {
                        int pixel = (y * Width + x) * 3;
                        int tile = ((y / 8) * 8 + x / 8) * 3;
                        for (int c = 0; c < 3; c++)
                        {
                            int value = Pixels[pixel + c];
                            sums[tile + c] += value;
                            Histogram[c * 16 + value / 16]++;
                        }
                        int lum = (54 * Pixels[pixel] + 183 * Pixels[pixel + 1] + 19 * Pixels[pixel + 2]) >> 8;
                        light += lum;
                        if (x > 0) edge += Math.Abs(lum - left);
                        if (y > 0) edge += Math.Abs(lum - previousRow[x]);
                        left = previousRow[x] = lum;
                    }
                }
                Light = light / (255.0 * Width * Height);
                Detail = Math.Min(1, edge / (64.0 * ((Width - 1) * Height + Width * (Height - 1))));
                for (int i = 0; i < sums.Length; i++) Layout[i] = (byte)(sums[i] / 64);
            }
        }

        static double Change(Sample a, Sample b)
        {
            int sum = 0;
            for (int i = 0; i < a.Histogram.Length; i++)
                sum += Math.Abs(a.Histogram[i] - b.Histogram[i]);
            double histogram = sum / (6.0 * Width * Height);
            return .65 * Vision.Distance(a.Pixels, b.Pixels) + .35 * histogram;
        }

        sealed class Accumulator
        {
            internal ShotCandidate Shot;
            internal int Count;
            double light, detail, movement, variation, lastDifference, posterScore = -1;
            readonly int[] layoutSum = new int[8 * 6 * 3];

            internal Accumulator(long start, bool hasAudio)
            {
                Shot = new ShotCandidate { InTicks = start, HasAudio = hasAudio };
            }

            internal void Add(Sample frame, double difference)
            {
                if (Count > 0) movement += difference;
                if (Count > 1) variation += Math.Abs(lastDifference - difference);
                lastDifference = difference;
                Count++;
                light += frame.Light;
                detail += frame.Detail;
                for (int i = 0; i < layoutSum.Length; i++) layoutSum[i] += frame.Layout[i];
                // Favor a legible, detailed frame away from rapid image changes.
                double score = frame.Detail + .35 * (1 - Math.Abs(2 * frame.Light - 1)) - .25 * difference;
                if (score > posterScore)
                {
                    Shot.PosterTicks = frame.Time;
                    Shot.PreviewRgb = frame.Pixels;
                    posterScore = score;
                }
            }

            internal void Finish(long end, List<ShotCandidate> result, Queue<byte[]> prior)
            {
                Shot.OutTicks = end;
                Shot.Exposure = light / Count;
                Shot.Sharpness = detail / Count;
                Shot.Motion = movement / Math.Max(1, Count - 1);
                Shot.Stability = 1 - Math.Min(1, 4 * variation / Math.Max(1, Count - 2));
                var signature = new byte[layoutSum.Length];
                for (int i = 0; i < signature.Length; i++) signature[i] = (byte)(layoutSum[i] / Count);
                foreach (var previous in prior)
                    if (Vision.Distance(previous, signature) < .035) { Shot.Repeated = true; break; }
                prior.Enqueue(signature);
                if (prior.Count > 256) prior.Dequeue();
                result.Add(Shot);
            }
        }

        static List<string> Input(SmartMedia media, long start)
        {
            var args = new List<string> { "-threads", "2", "-copyts" };
            if (start > 0)
                args.AddRange(new[] { "-noaccurate_seek", "-seek_timestamp", "1", "-ss", Media.F(media.VideoStart + start / (double)Second) });
            args.AddRange(new[] { "-i", media.Path });
            return args;
        }

        public static List<ShotCandidate> Analyze(SmartMedia media, long start, long end, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            if (media == null || start < 0 || end <= start || end > media.DurationTicks)
                throw new InvalidDataException("Escolha um intervalo válido de uma mídia importada.");
            // Keep the verified file identity through both decodes, even if a path is replaced.
            using (File.OpenRead(media.Path))
            {
                SmartProject.Verify(media.Path, media.Sha256, ct);
                var result = MeasurePicture(media, start, end, ct);
                if (media.HasAudio) MeasureAudio(media, start, end, result, ct);
                ct.ThrowIfCancellationRequested();
                return result;
            }
        }

        static List<ShotCandidate> MeasurePicture(SmartMedia media, long start, long end, CancellationToken ct)
        {
            double seconds = (end - start) / (double)Second;
            double rate = Math.Min(6, MaxFrames / seconds);
            int count = Math.Min(MaxFrames, (int)Math.Ceiling(seconds * rate));
            double absolute = media.VideoStart + start / (double)Second;
            var args = Input(media, start);
            string filter = "setpts=PTS-(" + Media.F(absolute) + ")/TB,fps=" + Media.F(rate) +
                ":start_time=0:round=up:eof_action=pass,scale=64:48:flags=area,format=rgb24";
            args.AddRange(new[] { "-map", "0:V:0", "-an", "-sn", "-dn", "-vf", filter, "-frames:v",
                count.ToString(CultureInfo.InvariantCulture), "-threads", "1", "-fps_mode", "passthrough", "-f", "rawvideo", "pipe:1" });
            var result = new List<ShotCandidate>();
            var prior = new Queue<byte[]>();
            var shot = new Accumulator(start, media.HasAudio);
            Sample before = null, current = null;
            double baseline = 0;
            bool afterFlash = false;
            Media.FF(args, ct, stream =>
            {
                for (int i = 0; i <= count; i++)
                {
                    ct.ThrowIfCancellationRequested();
                    Sample next = null;
                    if (i < count)
                    {
                        var sample = new Sample();
                        int read = Media.ReadBlock(stream, sample.Pixels, 0, sample.Pixels.Length);
                        if (read != 0 && read != sample.Pixels.Length) throw new InvalidDataException("Quadro de análise incompleto.");
                        if (read > 0)
                        {
                            sample.Time = Math.Min(end - 1, start + (long)Math.Round(i * (Second / rate)));
                            sample.Measure();
                            next = sample;
                        }
                    }
                    if (current != null)
                    {
                        double motion = before == null ? 0 : Vision.Distance(before.Pixels, current.Pixels);
                        double change = before == null ? 0 : Change(before, current);
                        // A tiny exposure shift on a flat surface can cross a histogram bin
                        // for every pixel at once. Require an actual change of appearance.
                        bool jump = motion > .035 && change > Math.Max(.12, .045 + 2.3 * baseline);
                        bool flash = jump && next != null && Change(before, next) < .045;
                        if (jump && !flash && !afterFlash && shot.Count >= 2)
                        {
                            shot.Finish(current.Time, result, prior);
                            shot = new Accumulator(current.Time, media.HasAudio);
                            motion = change = baseline = 0;
                        }
                        shot.Add(current, motion);
                        baseline = .70 * baseline + .30 * change;
                        afterFlash = flash;
                    }
                    if (next == null) break;
                    before = current;
                    current = next;
                }
            });
            if (shot.Count == 0) throw new InvalidDataException("O trecho não contém um quadro legível.");
            shot.Finish(end, result, prior);
            return result;
        }

        static void MeasureAudio(SmartMedia media, long start, long end, List<ShotCandidate> shots, CancellationToken ct)
        {
            double from = media.VideoStart + start / (double)Second;
            double until = media.VideoStart + end / (double)Second;
            var args = Input(media, start);
            string filter = "atrim=start=" + Media.F(from) + ":end=" + Media.F(until) +
                ",asetpts=PTS-(" + Media.F(from) + ")/TB,aresample=16000:async=1:first_pts=0";
            args.AddRange(new[] { "-map", "0:a:0", "-vn", "-sn", "-dn", "-af", filter, "-ac", "1", "-ar", "16000",
                "-c:a", "pcm_s16le", "-f", "s16le", "pipe:1" });
            Media.FF(args, ct, stream =>
            {
                var block = new byte[8192];
                bool eof = false;
                long position = 0;
                foreach (var shot in shots)
                {
                    ct.ThrowIfCancellationRequested();
                    long endSample = (long)Math.Round((shot.OutTicks - start) * (AudioRate / (double)Second));
                    long samples = endSample - position;
                    double energy = 0;
                    while (!eof && position < endSample)
                    {
                        ct.ThrowIfCancellationRequested();
                        int bytes = (int)Math.Min(block.Length, (endSample - position) * 2);
                        int read = Media.ReadBlock(stream, block, 0, bytes);
                        if ((read & 1) != 0) throw new InvalidDataException("Amostra de áudio incompleta.");
                        for (int b = 0; b < read; b += 2)
                        {
                            double level = (short)(block[b] | block[b + 1] << 8) / 32768.0;
                            energy += level * level;
                        }
                        position += read / 2;
                        eof = read < bytes;
                    }
                    // Missing audio at either end of the video interval contributes silence.
                    shot.AudioRms = samples > 0 ? Math.Sqrt(energy / samples) : 0;
                    position = endSample;
                }
                stream.CopyTo(Stream.Null);
            });
        }
    }
}
