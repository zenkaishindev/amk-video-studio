using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;

namespace Amk
{
    internal static class ManualMontage
    {
        const int Rate = 48000;

        public static Check Process(string original, Probe info, double trimStart, double trimEnd, double? key,
            EditPreset edit, string output, CancellationToken ct, Action<double, string> progress, OutputFraming framing = null, CameraFocus focus = null, IList<CaptionCue> captions = null)
        {
            return Process(original, info, trimStart, trimEnd, key, edit, output, ct, progress, false, framing, focus,captions);
        }

        internal static Check Process(string original, Probe info, double trimStart, double trimEnd, double? key,
            EditPreset edit, string output, CancellationToken ct, Action<double, string> progress, bool cpuOnly, OutputFraming framing = null, CameraFocus focus = null, IList<CaptionCue> captions = null)
        {
            ct.ThrowIfCancellationRequested();
            if (info == null || info.Vid == null || !(trimStart >= 0 && trimEnd <= info.Duration + .0001))
                throw new InvalidDataException("O trecho precisa estar dentro do vídeo original.");
            trimEnd = Math.Min(trimEnd, info.Duration);
            if (!(trimEnd - trimStart >= 8.5 - .0001))
                throw new InvalidDataException("Escolha pelo menos 8,5 segundos de vídeo.");
            if (key.HasValue && !(key.Value >= trimStart && key.Value <= trimEnd))
                throw new ArgumentOutOfRangeException("key", "O momento-chave precisa estar dentro das barras do vídeo.");
            if (edit == null || !edit.ValidValues())
                throw new ArgumentException("Confira o visual, o volume e as durações do áudio.");
            output = Path.GetFullPath(output);
            if (File.Exists(output)) throw new IOException("Já existe um arquivo no destino escolhido.");
            if (trimEnd - trimStart > 10)
            {
                if (key.HasValue && key.Value >= trimStart + 10)
                    trimStart = Math.Min(trimEnd - 10, key.Value - 5);
                trimEnd = trimStart + 10;
            }

            progress(.03, "Preparando o trecho do vídeo");
            var video = Vision.Analyze(original, ct, trimStart, trimEnd);
            var plan = new Plan { Marks = new List<Mark> { new Mark { Kind = "início" },
                new Mark { Kind = "fim", Source = video.Info.Duration, Target = 10 } } };
            string pcm = Path.Combine(Path.GetTempPath(), "amk-montagem-" + Guid.NewGuid().ToString("N") + ".wav");
            try
            {
                progress(.16, info.Aud == null ? "Preparando áudio silencioso" : "Preparando o som do vídeo");
                PrepareAudio(original, info, trimStart, video.Info.Duration, edit, pcm, ct);
                var expected = ReadAudio(pcm, ct);
                return Render.WithAudio(video, pcm, plan, 1, output, ct, progress, cpuOnly, edit.Look, 0, 0, "Montando",
                    path => CheckAudio(expected, path, ct), edit, framing, focus,captions);
            }
            finally
            {
                if (File.Exists(pcm)) File.Delete(pcm);
            }
        }

        static void PrepareAudio(string original, Probe info, double start, double duration, EditPreset edit, string pcm, CancellationToken ct)
        {
            var args = new List<string>();
            string filter = "";
            if (info.Aud == null)
                args.AddRange(new[] { "-f", "lavfi", "-i", "anullsrc=r=48000:cl=stereo:d=10" });
            else
            {
                double from = info.VStart + start, until = from + duration;
                long firstSample = (long)Math.Round(from * Rate), count = (long)Math.Round(duration * Rate);
                args.Add("-copyts");
                if (start > 1)
                    args.AddRange(new[] { "-noaccurate_seek", "-seek_timestamp", "1", "-ss", Media.F(from - 1) });
                args.AddRange(new[] { "-i", original });
                // Keep original stream timestamps: a late or short audio track leaves silence at the appropriate end.
                filter = "atrim=start=" + Media.F(from) + ":end=" + Media.F(until) +
                    ",aresample=48000:async=1:first_pts=" + firstSample + ",atrim=end_sample=" + count + ",asetpts=PTS-STARTPTS,";
                if (duration < 10 - .000001)
                {
                    // Flush the time stretcher with silence so the last audible transient can reach the output.
                    filter += "apad=whole_len=" + (count + Rate / 4) + ",atempo=" + Media.F(duration / 10) + ",";
                }
            }
            filter += "apad=whole_len=480000,atrim=end_sample=480000,asetpts=PTS-STARTPTS,volume=" + Media.F(edit.Volume / 100.0) +
                EditEffects.AudioFades(edit.FadeInMs, edit.FadeOutMs);
            args.AddRange(new[] { "-map", "0:a:0", "-vn", "-af", filter, "-ar", "48000", "-ac", "2", "-c:a", "pcm_f32le", pcm });
            Media.FF(args, ct);
        }

        // Compare each channel in one-second blocks, allowing for sub-millisecond differences introduced by AAC.
        // Downsampling limits this QA pass to less than 1 MiB for the two decoded signals.
        internal static short[] ReadAudio(string file, CancellationToken ct, string inputFilter = "")
        {
            var data = new byte[12000 * 10 * 2 * sizeof(short)];
            string filter = (inputFilter.Length == 0 ? "" : inputFilter + ",") + "aresample=12000,atrim=end_sample=120000";
            Media.FF(new[] { "-i", file, "-map", "0:a:0", "-af", filter,
                "-ac", "2", "-f", "s16le", "pipe:1" }, ct, stream =>
            {
                if (Media.ReadBlock(stream, data, 0, data.Length) != data.Length)
                    throw new InvalidDataException("A faixa de áudio da montagem está incompleta.");
            });
            var samples = new short[data.Length / sizeof(short)];
            Buffer.BlockCopy(data, 0, samples, 0, data.Length);
            return samples;
        }

        internal static void CheckAudio(short[] expected, string file, CancellationToken ct)
        {
            var actual = ReadAudio(file, ct);
            const int block = 12000;
            for (int start = 0; start < 10 * block; start += block)
                for (int channel = 0; channel < 2; channel++)
                {
                    double energy = 0, best = double.PositiveInfinity;
                    for (int shift = -3; shift <= 3; shift++)
                    {
                        double error = 0;
                        for (int t = start + 3; t < start + block - 3; t++)
                        {
                            double value = expected[2 * t + channel];
                            if (shift == 0) energy += value * value;
                            double diff = actual[2 * (t + shift) + channel] - value;
                            error += diff * diff;
                        }
                        best = Math.Min(best, error);
                    }
                    // A small absolute floor accommodates codec noise in an otherwise silent channel.
                    if (best > .09 * energy + block * 24.0 * 24.0)
                        throw new InvalidDataException("O áudio exportado divergiu do som preparado para a montagem.");
                }
        }
    }
}
