using System;
using System.IO;
using System.Linq;
using System.Globalization;
using System.Diagnostics;
using System.Threading;
using System.Text;
using System.Collections.Generic;
using System.Web.Script.Serialization;

namespace Amk
{
    internal static class Media
    {
        public static readonly string Home = AppDomain.CurrentDomain.BaseDirectory;
        public static string Motor = Path.Combine(Home, "motor");
        public static string F(double n)
        {
            return n.ToString("0.#########", CultureInfo.InvariantCulture);
        }

        public static double Number(object n)
        {
            double d;
            return double.TryParse(Convert.ToString(n, CultureInfo.InvariantCulture), NumberStyles.Float, CultureInfo.InvariantCulture, out d) ? d : 0;
        }

        public static double Ratio(string s)
        {
            var bits = s.Split('/', ':');
            return bits.Length == 2 && Number(bits[1]) > 0 ? Number(bits[0]) / Number(bits[1]) : Number(s);
        }

        public static string Get(Dictionary<string, object> d, string k)
        {
            object o;
            return d.TryGetValue(k, out o) ? Convert.ToString(o, CultureInfo.InvariantCulture) : "";
        }

        public static string Quote(string s)
        {
            // Windows CommandLineToArgvW: double backslashes before a quote or at the end.
            return "\"" + System.Text.RegularExpressions.Regex.Replace(s, "(\\\\*)(\"|$)", m => m.Groups[1].Value + m.Groups[1].Value + (m.Groups[2].Value.Length == 1 ? "\\\"" : "")) + "\"";
        }

        public static void Run(string tool, IEnumerable<string> args, Action<Stream> read, CancellationToken token, Action<string> progress = null, bool capabilityProbe = false)
        {
            token.ThrowIfCancellationRequested();
            var options = args as IList<string> ?? args.ToList();
            var info = new ProcessStartInfo(Path.Combine(Motor, tool + ".exe"), string.Join(" ", options.Select(Quote)));
            info.UseShellExecute = false;
            info.CreateNoWindow = true;
            info.RedirectStandardOutput = true;
            info.RedirectStandardError = true;
            info.StandardErrorEncoding = Encoding.UTF8;
            using (var p = new Process
            {
                StartInfo = info
            }

            )
            {
                var err = new StringBuilder();
                StudioMetrics.Observation observed = null;
                bool progressPipe = tool == "ffmpeg" && options.Contains("-progress") && options.Contains("pipe:2");
                p.ErrorDataReceived += (s, e) =>
                {
                    if (e.Data != null)
                    {
                        bool metric = progressPipe && StudioMetrics.ProgressLine(observed, e.Data);
                        if (!metric)
                        {
                            if (err.Length > 12000)
                                err.Remove(0, 6000);
                            err.AppendLine(e.Data);
                        }
                        if (progress != null)
                            progress(e.Data);
                    }
                };
                var timer = Stopwatch.StartNew();
                try { p.Start(); }
                catch (System.ComponentModel.Win32Exception ex)
                {
                    Diagnostics.Failure("dependencies", tool, ex, null, timer.Elapsed.TotalMilliseconds);
                    throw;
                }
                using (observed = StudioMetrics.ObserveMedia(p, tool == "ffmpeg" && !capabilityProbe, progressPipe, options))
                using (token.Register(() => StopChild(p)))
                {
                    try
                    {
                        p.BeginErrorReadLine();
                        if (read != null)
                            read(p.StandardOutput.BaseStream);
                        else
                            p.StandardOutput.BaseStream.CopyTo(Stream.Null);
                        p.WaitForExit();
                        token.ThrowIfCancellationRequested();
                        if (!capabilityProbe) Diagnostics.Tool(tool, p.ExitCode, timer.Elapsed.TotalMilliseconds, p.ExitCode != 0 ? err.ToString() : null);
                        if (p.ExitCode != 0)
                            throw new InvalidDataException("Falha ao processar a mídia. " + err.ToString().Trim());
                        observed.Result = "completed";
                    }
                    catch (Exception)
                    {
                        token.ThrowIfCancellationRequested();
                        throw;
                    }
                    finally
                    {
                        if (token.IsCancellationRequested) observed.Result = "cancelled";
                        StopChild(p);
                    }
                }
            }
        }

        static void StopChild(Process child)
        {
            try { if (!child.HasExited) child.Kill(); }
            catch (InvalidOperationException) { }
            catch (System.ComponentModel.Win32Exception)
            {
                // Windows may report ACCESS_DENIED between process exit and the signaled handle.
                // Breaking the private output pipe also releases an outstanding preview read.
                try { child.StandardOutput.Close(); }
                catch (InvalidOperationException) { }
                catch (IOException) { }
            }
        }

        public static void FF(IEnumerable<string> args, CancellationToken t, Action<Stream> read = null, Action<string> log = null, bool capabilityProbe = false)
        {
            var localArgs = new List<string>
            {
                "-hide_banner",
                "-nostdin",
                "-loglevel",
                "error",
                "-filter_threads",
                "2"
            };
            foreach (string arg in args)
            {
                if (arg == "-i")
                    localArgs.AddRange(new[] { "-protocol_whitelist", "file,pipe" });
                localArgs.Add(arg);
            }
            if (StudioMetrics.Running && !capabilityProbe && !localArgs.Contains("-progress"))
                localArgs.InsertRange(0, new[] { "-progress", "pipe:2", "-nostats" });

            Run("ffmpeg", localArgs, read, t, log, capabilityProbe);
        }

        public static int ReadBlock(Stream s, byte[] b, int offset, int size)
        {
            int end = offset + size, start = offset;
            while (offset < end)
            {
                int n = s.Read(b, offset, end - offset);
                if (n == 0)
                    break;
                offset += n;
            }

            return offset - start;
        }

        public static Probe Inspect(string file, CancellationToken t)
        {
            string json = "";
            Run("ffprobe", new[] { "-v", "error", "-protocol_whitelist", "file,pipe", "-show_streams", "-show_format", "-of", "json", file }, s =>
            {
                using (var r = new StreamReader(s, Encoding.UTF8))
                    json = r.ReadToEnd();
            }, t);
            var root = new JavaScriptSerializer().Deserialize<Dictionary<string, object>>(json);
            var list = ((System.Collections.IEnumerable)root["streams"]).Cast<Dictionary<string, object>>().ToList();
            var format = (Dictionary<string, object>)root["format"];
            var p = new Probe
            {
                Container = Number(Get(format, "duration")),
                Streams = list.Count
            };
            var v = list.FirstOrDefault(d => Get(d, "codec_type") == "video" && Get((Dictionary<string, object>)d["disposition"], "attached_pic") != "1");
            var a = list.FirstOrDefault(d => Get(d, "codec_type") == "audio");
            if (v != null)
            {
                p.Vid = Get(v, "codec_name");
                p.W = (int)Number(Get(v, "width"));
                p.H = (int)Number(Get(v, "height"));
                p.Duration = Number(Get(v, "duration"));
                if (p.Duration <= 0)
                    p.Duration = p.Container;
                p.Fps = Ratio(Get(v, "avg_frame_rate"));
                if (p.Fps < 1)
                    p.Fps = Ratio(Get(v, "r_frame_rate"));
                p.Sar = Ratio(Get(v, "sample_aspect_ratio"));
                if (p.Sar <= 0)
                    p.Sar = 1;
                p.Frames = (int)Number(Get(v, "nb_frames"));
                p.VStart = Number(Get(v, "start_time"));
                p.Space = Get(v, "color_space");
                p.Range = Get(v, "color_range");
                p.Prim = Get(v, "color_primaries");
                p.Trc = Get(v, "color_transfer");
                object data;
                if (v.TryGetValue("side_data_list", out data))
                    foreach (Dictionary<string, object> sd in (System.Collections.IEnumerable)data)
                    {
                        if (Math.Abs(Number(Get(sd, "rotation"))) % 180 == 90)
                        {
                            int w = p.W;
                            p.W = p.H;
                            p.H = w;
                            p.Sar = 1 / p.Sar;
                        }
                    }
            }

            if (a != null)
            {
                p.Aud = Get(a, "codec_name");
                p.Audio = Number(Get(a, "duration"));
                if (p.Audio <= 0)
                    p.Audio = p.Container;
                p.AStart = Number(Get(a, "start_time"));
            }

            return p;
        }

        public static void Publish(string from, string to)
        {
            // Same-directory staging plus atomic rename avoids partial exports and overwrites.
            string tmp = Path.Combine(Path.GetDirectoryName(to), Guid.NewGuid() + ".tmp");
            try
            {
                File.Copy(from, tmp);
                File.Move(tmp, to);
            }
            finally
            {
                if (File.Exists(tmp))
                    File.Delete(tmp);
            }
        }

        internal static bool SupportedContainer(string container)
        {
            return container == "mp4" || container == "mov" || container == "mkv";
        }

        public static string Export(string file, string original, string folder, bool manual = false,
            string container = "mp4", CancellationToken ct = default(CancellationToken), string chosenStem = null)
        {
            if (!SupportedContainer(container)) throw new ArgumentException("Escolha MP4, MOV ou MKV.");
            ct.ThrowIfCancellationRequested();
            Directory.CreateDirectory(folder);
            string stem = chosenStem == null ? Path.GetFileNameWithoutExtension(original) + (manual ? "_MONTAGEM" : "_BEAT_SYNC") : ExportDestination.Stem(chosenStem);
            string stage = Path.Combine(folder, Guid.NewGuid().ToString("N") + ".partial");
            try
            {
                if (container == "mp4")
                {
                    using (var source = File.OpenRead(file))
                    using (var target = new FileStream(stage, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                    {
                        byte[] buffer = new byte[131072];
                        int read;
                        while ((read = source.Read(buffer, 0, buffer.Length)) > 0)
                        {
                            ct.ThrowIfCancellationRequested();
                            target.Write(buffer, 0, read);
                        }
                    }
                }
                else
                {
                    var args = new List<string> { "-i", file, "-map", "0:v:0", "-map", "0:a:0", "-c:v", "copy" };
                    if (container == "mov")
                        args.AddRange(new[] { "-c:a", "copy", "-movflags", "+faststart", "-f", "mov" });
                    else
                        // Matroska cannot carry the MP4 edit list that trims the AAC encoder's padding.
                        args.AddRange(new[] { "-af", "atrim=end_sample=480000,asetpts=PTS-STARTPTS", "-c:a", "pcm_f32le", "-f", "matroska" });
                    args.Add(stage);
                    FF(args, ct);
                    var source = Inspect(file, ct);
                    var output = Inspect(stage, ct);
                    if (output.Streams != 2 || output.Vid != "h264" || output.Aud != (container == "mov" ? "aac" : "pcm_f32le") ||
                        output.W != source.W || output.H != source.H || Math.Abs(output.Fps - source.Fps) > .05 ||
                        Math.Abs(output.Container - 10) > .001 || Math.Abs(output.VStart) > .001 || Math.Abs(output.AStart) > .001)
                        throw new InvalidDataException("O arquivo convertido divergiu da prévia. Confira o formato de saída.");
                }
                if (chosenStem != null)
                {
                    ct.ThrowIfCancellationRequested();
                    string destination = Path.Combine(folder, stem + "." + container);
                    File.Move(stage, destination);
                    return destination;
                }
                for (int i = 1;; i++)
                {
                    ct.ThrowIfCancellationRequested();
                    string dest = Path.Combine(folder, stem + (i == 1 ? "" : " (" + i + ")") + "." + container);
                    if (File.Exists(dest)) continue;
                    try { File.Move(stage, dest); return dest; }
                    catch (IOException) { if (!File.Exists(dest)) throw; }
                }
            }
            finally { if (File.Exists(stage)) File.Delete(stage); }
        }
    }

    internal sealed class Probe
    {
        public string Vid, Aud, Space, Range, Prim, Trc;
        public int W, H, Frames, Streams;
        public double Fps, Duration, Audio, Container, Sar, VStart, AStart;
    }
}
