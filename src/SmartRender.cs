using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;

namespace Amk
{
    internal static class SmartRender
    {
        const int SampleRate = 48000;

        // Encode a cut directly from one source, or a transition directly from two.
        // Only the finished audio is compressed to AAC, after joining the pieces.
        sealed class Piece
        {
            internal SmartSpan Left, Right;
            internal long LeftOffset, Start, Count;
        }

        static List<Piece> Split(IList<SmartSpan> spans)
        {
            var pieces = new List<Piece>();
            long cursor = 0;
            for (int i = 0; i < spans.Count; i++)
            {
                SmartSpan span = spans[i];
                long head = span.OverlapFrames;
                long tail = i + 1 == spans.Count ? 0 : spans[i + 1].OverlapFrames;
                if (head < 0 || tail < 0 || head + tail > span.Frames || span.Frames <= 0)
                    throw new InvalidDataException("A duração das transições excede o trecho do clipe.");
                if (head != 0)
                {
                    if (i == 0 || cursor != span.StartFrame)
                        throw new InvalidDataException("Posição de transição inválida.");
                    pieces.Add(new Piece { Left = spans[i - 1], Right = span, LeftOffset = spans[i - 1].Frames - head, Count = head, Start = cursor });
                    cursor += head;
                }
                long body = span.Frames - head - tail;
                if (cursor != span.StartFrame + head)
                    throw new InvalidDataException("Há uma lacuna na sequência.");
                if (body > 0)
                {
                    pieces.Add(new Piece { Left = span, LeftOffset = head, Count = body, Start = cursor });
                    cursor += body;
                }
            }
            if (pieces.Count == 0) throw new InvalidDataException("Adicione um trecho à montagem.");
            return pieces;
        }

        static long Units(long frame, int rate, int fps)
        {
            return checked((frame * rate + fps / 2) / fps);
        }

        static string N(long value) { return value.ToString(CultureInfo.InvariantCulture); }

        static void Source(List<string> args, List<string> filters, SmartProject p, SmartSpan span,
            Probe probe, int index, long offset, long count, long samples)
        {
            double fps = p.Fps;
            double clipIn = span.Media.VideoStart + span.Clip.InTicks / (double)TimeSpan.TicksPerSecond;
            double start = clipIn + offset / fps;
            double clipEnd = span.Media.VideoStart + span.Clip.OutTicks / (double)TimeSpan.TicksPerSecond;
            if (start > 1)
                args.AddRange(new[] { "-noaccurate_seek", "-seek_timestamp", "1", "-ss", Media.F(start - 1) });
            args.AddRange(new[] { "-threads", "2", "-i", span.Media.Path });
            string idx = N(index);
            // Keep timestamps in the original video clock when the audio track starts late.
            string scale = "scale=" + p.Width + ":" + p.Height + ":force_original_aspect_ratio=" + (p.Fill ? "increase" : "decrease") +
                ":force_divisible_by=2:reset_sar=1:flags=lanczos";
            string canvas = p.Fill ? "crop=" + p.Width + ":" + p.Height :
                "pad=" + p.Width + ":" + p.Height + ":(ow-iw)/2:(oh-ih)/2";
            // Untagged SDR media uses an SD/HD fallback; tagged primaries, transfer and matrix win.
            string fallback = probe.W >= 1280 || probe.H > 576 ? "bt709" : "smpte170m";
            string color = "colorspace=all=bt709:range=tv:format=yuv420p";
            if (Unknown(probe.Space)) color += ":ispace=" + fallback;
            if (Unknown(probe.Trc)) color += ":itrc=" + fallback;
            if (Unknown(probe.Prim)) color += ":iprimaries=" + fallback;
            if (Unknown(probe.Range)) color += ":irange=tv";
            filters.Add("[" + idx + ":V:0]trim=start=" + Media.F(clipIn) + ":end=" + Media.F(Math.Min(clipEnd, start + count / fps + 1)) +
                ",setpts=PTS-(" + Media.F(start) + ")/TB,fps=" + p.Fps + ":start_time=0:round=near,tpad=stop_mode=clone:stop_duration=1," +
                "trim=end_frame=" + N(count) + ",settb=1/" + p.Fps + ",setpts=N," + scale + "," + color + "," + canvas + ",setsar=1[v" + idx + "]");
            string audioLabel = "[a" + idx + "]";
            if (!span.Media.HasAudio || span.Clip.Volume == 0 || p.AudioMode == "music" || p.AudioMode == "mute" ||
                start + count / fps <= probe.AStart || (probe.Audio > 0 && start >= probe.AStart + probe.Audio))
            {
                filters.Add("anullsrc=r=48000:cl=stereo,atrim=end_sample=" + N(samples) + audioLabel);
                return;
            }
            filters.Add("[" + idx + ":a:0]atrim=start=" + Media.F(start) + ":end=" + Media.F(Math.Min(clipEnd, start + count / fps)) +
                ",aresample=48000:async=1:first_pts=" + N((long)Math.Round(start * SampleRate)) +
                ",asetpts=N/SR/TB,aformat=sample_fmts=fltp:channel_layouts=stereo,volume=" + Media.F(span.Clip.Volume / 100.0) +
                ",apad=whole_len=" + N(samples) + ",atrim=end_sample=" + N(samples) + audioLabel);
        }

        static bool Unknown(string tag)
        {
            return String.IsNullOrEmpty(tag) || tag == "unknown" || tag == "unspecified" || tag == "reserved";
        }

        static void EncodePiece(SmartProject p, Piece piece, IDictionary<string,Probe> probes, string codec, string path, CancellationToken ct, Action<double> onTime)
        {
            long samples = Units(piece.Start + piece.Count, SampleRate, p.Fps) - Units(piece.Start, SampleRate, p.Fps);
            var args = new List<string> { "-y", "-xerror", "-copyts", "-progress", "pipe:2", "-nostats", "-filter_complex_threads", "2" };
            var filters = new List<string>();
            Source(args, filters, p, piece.Left, probes[piece.Left.Media.Path], 0, piece.LeftOffset, piece.Count, samples);
            string video = "[v0]", audio = "[a0]";
            if (piece.Right != null)
            {
                Source(args, filters, p, piece.Right, probes[piece.Right.Media.Path], 1, 0, piece.Count, samples);
                string transition = SmartTransitions.RenderFilter(SmartTransitions.Read(piece.Right.Clip.Transition));
                filters.Add("[v0][v1]xfade=transition=" + transition + ":offset=0:duration=" + Media.F(piece.Count / (double)p.Fps) +
                    ",trim=end_frame=" + N(piece.Count) + ",format=yuv420p[v]");
                filters.Add("[a0][a1]acrossfade=ns=" + N(samples) + ":c1=tri:c2=tri[a]");
                video = "[v]";
                audio = "[a]";
            }
            else if (piece.Left.FadeInFrames != 0 || piece.Left.FadeOutFrames != 0)
            {
                var videoFade = new List<string>();
                var audioFade = new List<string>();
                long fadeIn = piece.Left.FadeInFrames, fadeOut = piece.Left.FadeOutFrames;
                if (fadeIn != 0)
                {
                    videoFade.Add("fade=t=in:s=0:n=" + N(Math.Max(1, fadeIn - 1)));
                    long fadeSamples = Units(piece.Start + fadeIn, SampleRate, p.Fps) - Units(piece.Start, SampleRate, p.Fps);
                    audioFade.Add("afade=t=in:ss=0:ns=" + N(fadeSamples));
                }
                if (fadeOut != 0)
                {
                    videoFade.Add("fade=t=out:s=" + N(piece.Count - Math.Max(2, fadeOut)) + ":n=" + N(Math.Max(1, fadeOut - 1)));
                    long first = Units(piece.Start + piece.Count - fadeOut, SampleRate, p.Fps) - Units(piece.Start, SampleRate, p.Fps);
                    audioFade.Add("afade=t=out:ss=" + N(first) + ":ns=" + N(samples - first));
                }
                filters.Add(video + String.Join(",", videoFade) + "[v]");
                filters.Add(audio + String.Join(",", audioFade) + "[a]");
                video = "[v]";
                audio = "[a]";
            }
            args.AddRange(new[] { "-filter_complex", String.Join(";", filters), "-map", video, "-map", audio,
                "-map_metadata", "-1", "-map_chapters", "-1", "-c:v", codec, "-threads", "4", "-pix_fmt", "yuv420p", "-bf", "0" });
            if (codec == "libx264") args.AddRange(new[] { "-preset", "fast", "-crf", "17" });
            if (codec == "h264_nvenc") args.AddRange(new[] { "-preset", "p4", "-cq", "18" });
            if (codec == "h264_qsv") args.AddRange(new[] { "-global_quality", "18" });
            if (codec == "h264_amf") args.AddRange(new[] { "-quality", "quality", "-rc", "cqp", "-qp_i", "18", "-qp_p", "18" });
            args.AddRange(new[] { "-color_range", "tv", "-colorspace", "bt709", "-color_primaries", "bt709", "-color_trc", "bt709",
                "-video_track_timescale", N(p.Fps * 1000), "-movie_timescale", "48000", "-c:a", "pcm_f32le", "-f", "mov", path });
            // FFmpeg sends progress on its asynchronous stderr reader. Surface any callback failure
            // on this render thread rather than letting it escape a process event.
            Exception callbackError = null;
            Media.FF(args, ct, null, line => {
                const string prefix = "out_time_us=";
                long us;
                if (callbackError != null || !line.StartsWith(prefix, StringComparison.Ordinal) ||
                    !long.TryParse(line.Substring(prefix.Length), NumberStyles.Integer, CultureInfo.InvariantCulture, out us) || us < 0) return;
                try { onTime(us / 1000000.0); } catch (Exception ex) { callbackError = ex; }
            });
            if (callbackError != null) throw new InvalidOperationException("Falha ao atualizar o progresso da montagem.", callbackError);
            Probe result = Media.Inspect(path, ct);
            if (result.Frames != piece.Count || result.Aud != "pcm_f32le" || Math.Abs(result.Audio - samples / (double)SampleRate) > .001)
                throw new InvalidDataException("A mídia não entregou todos os quadros ou amostras do trecho.");
        }

        static void Assemble(SmartProject p, string manifest, string output, long totalFrames, CancellationToken ct)
        {
            var args = new List<string> { "-n", "-xerror", "-copyts", "-filter_complex_threads", "2", "-f", "concat", "-safe", "1", "-i", manifest };
            string samples = N(Units(totalFrames, SampleRate, p.Fps));
            const string limiter = ",alimiter=limit=0.97:level=0:latency=1";
            string audio = "[0:a:0]asetpts=N/SR/TB" + (p.Clips.Any(c => c.Volume > 100) ? limiter : "") + ",atrim=end_sample=" + samples + "[a]";
            if (p.AudioMode == "mix" || p.AudioMode == "music")
            {
                double start = Media.Inspect(p.MusicPath, ct).AStart + p.MusicStartTicks / (double)TimeSpan.TicksPerSecond;
                if (start > 1) args.AddRange(new[] { "-noaccurate_seek", "-seek_timestamp", "1", "-ss", Media.F(start - 1) });
                args.AddRange(new[] { "-i", p.MusicPath });
                string music = "[1:a:0]atrim=start=" + Media.F(start) + ",aresample=48000,aformat=sample_fmts=fltp:channel_layouts=stereo,asetpts=N/SR/TB,atrim=end_sample=" + samples +
                    ",volume=" + Media.F(p.MusicVolume / 100.0);
                audio = p.AudioMode == "music" ? music + (p.MusicVolume > 100 ? limiter : "") + "[a]" : music + "[music];[0:a:0]asetpts=N/SR/TB[original];" +
                    "[original][music]amix=inputs=2:duration=first:normalize=0" + limiter + ",atrim=end_sample=" + samples + "[a]";
            }
            args.AddRange(new[] { "-filter_complex", audio, "-map", "0:v:0", "-map", "[a]", "-map_metadata", "-1", "-map_chapters", "-1",
                "-c:v", "copy", "-video_track_timescale", N(p.Fps * 1000), "-movie_timescale", "48000", "-c:a", "aac", "-b:a", "192k",
                "-ar", "48000", "-ac", "2", "-movflags", "+faststart", "-f", "mp4", output });
            Media.FF(args, ct);
            Probe result = Media.Inspect(output, ct);
            double seconds = totalFrames / (double)p.Fps;
            if (result.Vid != "h264" || result.Aud != "aac" || result.Streams != 2 || result.W != p.Width || result.H != p.Height ||
                result.Frames != totalFrames || Math.Abs(result.Fps - p.Fps) > .001 || Math.Abs(result.Sar - 1) > .0001 ||
                Math.Abs(result.Duration - seconds) > .001 || Math.Abs(result.Container - seconds) > .002 || Math.Abs(result.Audio - seconds) > .002 ||
                Math.Abs(result.AStart) > .001 || Math.Abs(result.VStart) > .001)
                throw new InvalidDataException("A conferência de duração, quadros, imagem ou áudio da montagem falhou.");
        }

        internal static void Render(SmartProject project, string dest, CancellationToken ct, Action<double,string> progress)
        {
            ct.ThrowIfCancellationRequested();
            string target = Path.GetFullPath(dest);
            if (!String.Equals(Path.GetExtension(target), ".mp4", StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("Escolha um arquivo MP4 para a montagem.");
            if (File.Exists(target)) throw new IOException("Já existe um arquivo com esse nome. Escolha outro nome.");
            var spans = project.BuildPlan();
            var pieces = Split(spans);
            long total = pieces.Last().Start + pieces.Last().Count;
            bool music = project.AudioMode == "music" || project.AudioMode == "mix";
            if (music && (String.IsNullOrEmpty(project.MusicPath) ||
                project.MusicDurationTicks - project.MusicStartTicks < Units(total, (int)TimeSpan.TicksPerSecond, project.Fps)))
                throw new InvalidDataException("O trecho de música é mais curto que a montagem. Escolha outra faixa ou antecipe o início da música.");
            var paths = spans.Select(x => x.Media.Path).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            var probes = new Dictionary<string,Probe>(StringComparer.OrdinalIgnoreCase);
            var inputs = new List<FileStream>();
            string stage = null;
            Action<double,string> report = progress ?? delegate { };
            try
            {
                report(0, "Conferindo os arquivos originais…");
                foreach (string path in paths.Concat(music ? new[] { project.MusicPath } : new string[0]).Distinct(StringComparer.OrdinalIgnoreCase))
                    inputs.Add(new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read));
                project.VerifySources(ct);
                foreach (string path in paths)
                {
                    Probe source = Media.Inspect(path, ct);
                    if (source.Trc == "smpte2084" || source.Trc == "arib-std-b67")
                        throw new InvalidDataException("Esta montagem SDR exige uma versão SDR do clipe " + Path.GetFileName(path) + ".");
                    probes.Add(path, source);
                }
                string parent = Path.GetDirectoryName(target);
                Directory.CreateDirectory(parent);
                stage = Path.Combine(parent, ".amk-smart-" + Guid.NewGuid().ToString("N"));
                Directory.CreateDirectory(stage);
                var manifest = new StringBuilder("ffconcat version 1.0\n");
                var codecs = Amk.Render.Detect(ct);
                string encoder = null;
                for (int attempt = 0; attempt < codecs.Length; attempt++)
                {
                    try
                    {
                        manifest.Length = 0;
                        manifest.Append("ffconcat version 1.0\n");
                        foreach (Piece piece in pieces)
                        {
                            ct.ThrowIfCancellationRequested();
                            bool transition = piece.Right != null || piece.Left.FadeInFrames != 0 || piece.Left.FadeOutFrames != 0;
                            string label = transition ? "Renderizando transição…" : "Renderizando clipe…";
                            report(.03 + .87 * piece.Start / total, label);
                            string name = "trecho-" + N(piece.Start) + ".mov";
                            EncodePiece(project, piece, probes, codecs[attempt], Path.Combine(stage, name), ct,
                                seconds => report(.03 + .87 * (piece.Start + Math.Min(piece.Count, seconds * project.Fps)) / total, label));
                            long us = Units(piece.Start + piece.Count, 1000000, project.Fps) - Units(piece.Start, 1000000, project.Fps);
                            manifest.Append("file '").Append(name).Append("'\nduration ").Append(Media.F(us / 1000000.0)).Append('\n');
                        }
                        encoder = codecs[attempt];
                        break;
                    }
                    catch (InvalidDataException)
                    {
                        if (attempt == codecs.Length - 1) throw;
                        report(.03, "Usando outro codificador disponível…");
                    }
                }
                string list = Path.Combine(stage, "sequencia.ffconcat"), result = Path.Combine(stage, "resultado.mp4");
                File.WriteAllText(list, manifest.ToString(), new UTF8Encoding(false));
                string device = encoder == "libx264" ? "CPU" : "GPU";
                report(.91, "Finalizando vídeo e áudio · " + device + " (" + encoder + ")");
                Assemble(project, list, result, total, ct);
                report(.98, "Verificando a reprodução…");
                Media.FF(new[] { "-xerror", "-threads", "2", "-i", result, "-map", "0:v:0", "-map", "0:a:0", "-f", "null", "-" }, ct);
                ct.ThrowIfCancellationRequested();
                File.Move(result, target);
                Diagnostics.Event("smart_edit","render", new Dictionary<string,object> {
                    { "encoder", encoder }, { "clips", spans.Count }, { "frames", total }, { "fps", project.Fps },
                    { "width", project.Width }, { "height", project.Height } });
                report(1, "Montagem exportada.");
            }
            finally
            {
                foreach (FileStream input in inputs) input.Dispose();
                if (stage != null && Directory.Exists(stage))
                {
                    try { Directory.Delete(stage, true); }
                    catch (IOException ex) { Diagnostics.Failure("smart_edit","cleanup",ex); }
                    catch (UnauthorizedAccessException ex) { Diagnostics.Failure("smart_edit","cleanup",ex); }
                }
            }
        }
    }
}
