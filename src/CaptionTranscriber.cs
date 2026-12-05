using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;

namespace Amk
{
    internal static class CaptionTranscriber
    {
        const string Version = "whisper-1.8.7-small-q5_1-silero-6.2";
        const string WhisperModel = "ggml-small-q5_1.bin";
        const string VadModel = "ggml-silero-v6.2.0.bin";
        const string RuntimeZip = "https://github.com/ggml-org/whisper.cpp/releases/download/v1.8.7/whisper-bin-x64.zip";
        const string WhisperUrl = "https://huggingface.co/ggerganov/whisper.cpp/resolve/5359861c739e955e79d9a303bcbc70fb988958b1/" + WhisperModel;
        const string VadUrl = "https://huggingface.co/ggml-org/whisper-vad/resolve/9ffd54a1e1ee413ddf265af9913beaf518d1639b/" + VadModel;

        sealed class Component
        {
            public readonly string Name, Digest;
            public readonly long Size;
            public Component(string name, long size, string digest) { Name = name; Size = size; Digest = digest; }
        }

        static readonly Component Archive = new Component("runtime.zip", 4386743, "D9627486E1C34A03745880485593473E047294260CE9A3CB0AA8DEAF15B99AF6");
        static readonly Component[] Files = {
            new Component("whisper-cli.exe", 479232, "4E33B37DE3C62160537B5264CDFB0A35C900CA917DAD30747FDF12DCC37C108E"),
            new Component("whisper.dll", 1366016, "1432A2FDD5B8654AE3D65CFF5B574FCD0F1937C0D15118C670E60DDB703FA7C0"),
            new Component("ggml.dll", 68608, "A1E5168F69F60C81E726946E39F518F26778C1FEC8932E699CC5DA567F9DAFC4"),
            new Component("ggml-base.dll", 656384, "DF251FB5E982CB0466F0E83D24DAD31B01A4EBE670FFE7DDBBCE3B28C932B176"),
            new Component("ggml-cpu.dll", 788992, "2085C8ED19CA3C2A8D3A3CBC9BC4F4D3FC6B459B4CB06F85EB209571B3CDE0D4"),
            new Component(WhisperModel, 190085487, "AE85E4A935D7A567BD102FE55AFC16BB595BDB618E11B2FC7591BC08120411BB"),
            new Component(VadModel, 885098, "2AA269B785EEB53A82983A20501DDF7C1D9C48E33AB63A41391AC6C9F7FB6987")
        };
        static readonly object VerificationLock = new object();
        static string invalidDirectory;
        static readonly Dictionary<string, DateTime> verified = new Dictionary<string, DateTime>(StringComparer.OrdinalIgnoreCase);
        static string EngineDirectory { get { return Path.Combine(Media.Motor, "legendas", Version); } }

        internal static bool IsInstalled
        {
            get
            {
                string directory = EngineDirectory;
                lock (VerificationLock) if (directory == invalidDirectory) return false;
                return Files.All(f => {
                    var info = new FileInfo(Path.Combine(directory, f.Name));
                    return info.Exists && info.Length == f.Size;
                });
            }
        }

        static void Verify(string path, Component expected, CancellationToken cancel)
        {
            var info = new FileInfo(path);
            if (!info.Exists || info.Length != expected.Size) throw new InvalidDataException("Componente incompleto: " + expected.Name);
            using (var source = info.OpenRead())
            using (var sha = SHA256.Create())
            {
                var buffer = new byte[131072];
                int n;
                while ((n = source.Read(buffer, 0, buffer.Length)) > 0)
                {
                    cancel.ThrowIfCancellationRequested();
                    sha.TransformBlock(buffer, 0, n, buffer, 0);
                }
                sha.TransformFinalBlock(buffer, 0, 0);
                if (BitConverter.ToString(sha.Hash).Replace("-", "") != expected.Digest)
                    throw new InvalidDataException("O arquivo " + expected.Name + " diverge da versão oficial. Reinstale o reconhecimento de fala.");
            }
        }

        static void VerifyInstalled(CancellationToken cancel)
        {
            string directory = EngineDirectory;
            foreach (var file in Files)
            {
                cancel.ThrowIfCancellationRequested();
                string path = Path.Combine(directory, file.Name);
                DateTime stamp = File.GetLastWriteTimeUtc(path);
                lock (VerificationLock)
                {
                    DateTime previous;
                    if (verified.TryGetValue(path, out previous) && stamp == previous) continue;
                }
                try { Verify(path, file, cancel); }
                catch (IOException) { lock (VerificationLock) invalidDirectory = directory; throw; }
                catch (InvalidDataException) { lock (VerificationLock) invalidDirectory = directory; throw; }
                lock (VerificationLock) verified[path] = stamp;
            }
        }

        static void Download(string url, Component file, string folder, CancellationToken cancel, Action<string> status)
        {
            // Old .NET Framework target profiles can still default to TLS 1.0 on current Windows.
            var protocols = ServicePointManager.SecurityProtocol;
            if ((int)protocols != 0 && (protocols & SecurityProtocolType.Tls12) == 0)
                ServicePointManager.SecurityProtocol = protocols | SecurityProtocolType.Tls12;
            var request = (HttpWebRequest)WebRequest.Create(url);
            request.UserAgent = "AMK-Video-Studio";
            request.Credentials = null;
            request.Timeout = 45000;
            request.ReadWriteTimeout = 45000;
            string path = Path.Combine(folder, file.Name);
            cancel.ThrowIfCancellationRequested();
            using (cancel.Register(request.Abort))
            {
                try
                {
                    using (var response = request.GetResponse())
                    using (var input = response.GetResponseStream())
                    using (var output = File.Create(path))
                    {
                        byte[] buffer = new byte[131072];
                        int n;
                        var throttle = Stopwatch.StartNew();
                        while ((n = input.Read(buffer, 0, buffer.Length)) > 0)
                        {
                            cancel.ThrowIfCancellationRequested();
                            if (output.Length + n > file.Size) throw new InvalidDataException("Tamanho do componente inesperado.");
                            output.Write(buffer, 0, n);
                            if (throttle.ElapsedMilliseconds >= 300)
                            {
                                if (status != null) status("Baixando " + file.Name + " · " + (output.Length * 100 / file.Size) + "%");
                                throttle.Restart();
                            }
                        }
                    }
                }
                catch { cancel.ThrowIfCancellationRequested(); throw; }
            }
            Verify(path, file, cancel);
        }

        // A fresh install is published in one rename. A repair swaps only complete, verified files.
        internal static void Install(CancellationToken cancel, Action<string> status)
        {
            cancel.ThrowIfCancellationRequested();
            if (IsInstalled)
            {
                try { VerifyInstalled(cancel); return; }
                catch (InvalidDataException) { /* An explicitly requested repair can replace a damaged component. */ }
            }
            string directory = EngineDirectory, parent = Path.GetDirectoryName(directory);
            Directory.CreateDirectory(parent);
            string stage = Path.Combine(parent, ".download-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(stage);
            try
            {
                if (status != null) status("Baixando o motor de reconhecimento de fala…");
                Download(RuntimeZip, Archive, stage, cancel, status);
                string zip = Path.Combine(stage, Archive.Name);
                using (var contents = ZipFile.OpenRead(zip))
                {
                    foreach (var part in Files.Where(f => f.Name.EndsWith(".exe") || f.Name.EndsWith(".dll")))
                    {
                        var member = contents.GetEntry("Release/" + part.Name);
                        if (member == null || member.Length != part.Size) throw new InvalidDataException("Distribuição de voz incompleta.");
                        string destination = Path.Combine(stage, part.Name);
                        member.ExtractToFile(destination);
                        Verify(destination, part, cancel);
                    }
                }
                File.Delete(zip);
                Download(VadUrl, Files.Single(f => f.Name == VadModel), stage, cancel, status);
                Download(WhisperUrl, Files.Single(f => f.Name == WhisperModel), stage, cancel, status);
                cancel.ThrowIfCancellationRequested();
                if (!Directory.Exists(directory))
                {
                    try { Directory.Move(stage, directory); }
                    catch (IOException) { if (!Directory.Exists(directory)) throw; }
                }
                if (Directory.Exists(stage))
                {
                    foreach (var part in Files)
                    {
                        string from = Path.Combine(stage, part.Name), to = Path.Combine(directory, part.Name);
                        if (File.Exists(to))
                        {
                            try { Verify(to, part, cancel); continue; }
                            catch (InvalidDataException) { File.Replace(from, to, null); }
                        }
                        else
                        {
                            try { File.Move(from, to); }
                            catch (IOException) { if (!File.Exists(to)) throw; Verify(to, part, cancel); }
                        }
                    }
                }
                lock (VerificationLock) { invalidDirectory = null; verified.Clear(); }
            }
            finally { if (Directory.Exists(stage)) Directory.Delete(stage, true); }
        }

        internal static List<CaptionCue> Transcribe(string video, double start, double end, CancellationToken cancel, Action<string> status)
        {
            return Transcribe(video, start, end, "pt", cancel, status);
        }

        internal static List<CaptionCue> Transcribe(string video, double start, double end, string language, CancellationToken cancel, Action<string> status)
        {
            cancel.ThrowIfCancellationRequested();
            if (language != "pt" && language != "auto" && language != "en" && language != "es")
                throw new ArgumentException("Selecione um idioma disponível para as legendas.", "language");
            if (!File.Exists(video)) throw new FileNotFoundException("O vídeo não está disponível.", video);
            if (double.IsNaN(start) || double.IsInfinity(start) || double.IsNaN(end) || double.IsInfinity(end) || start < 0 || end <= start)
                throw new ArgumentOutOfRangeException("start", "Escolha um trecho de vídeo válido.");
            var result = new List<CaptionCue>();
            Probe probe = Media.Inspect(video, cancel);
            if (string.IsNullOrEmpty(probe.Aud)) return result;
            end = Math.Min(end, probe.Duration > 0 ? probe.Duration : probe.Container);
            if (end <= start) return result;
            if (!IsInstalled) throw new InvalidOperationException("Instale o reconhecimento de fala na ferramenta Legendas.");
            if (status != null) status("Preparando a detecção de voz…");
            VerifyInstalled(cancel);
            string workspace = Path.Combine(Path.GetTempPath(), "amk-fala-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(workspace);
            try
            {
                // Bound the recognizer's PCM buffer on long videos; give each boundary context on both sides.
                const double window = 180, context = 2;
                string wav = Path.Combine(workspace, "fala.wav");
                for (double part = start; part < end; part += window)
                {
                    double partEnd = Math.Min(end, part + window);
                    double first = Math.Max(start, part - context), last = Math.Min(end, partEnd + context);
                    double pts = probe.VStart + first;
                    if (status != null) status("Detectando e transcrevendo a fala · " + TimeSpan.FromSeconds(part).ToString(@"hh\:mm\:ss") + "…");
                    // Preserve delayed audio and video stream start offsets on their shared source clock.
                    var ff = new List<string> { "-y", "-copyts" };
                    if (pts > 0) ff.AddRange(new[] { "-seek_timestamp", "1", "-ss", Media.F(pts) });
                    ff.AddRange(new[] { "-i", video, "-map", "0:a:0", "-vn", "-af",
                        "asetpts=PTS-(" + Media.F(pts) + ")/TB,aresample=16000:async=1:first_pts=0",
                        "-t", Media.F(last-first), "-ar", "16000", "-ac", "1", "-c:a", "pcm_s16le", wav });
                    Media.FF(ff, cancel);
                    if (new FileInfo(wav).Length < 1600) continue;
                    foreach (var cue in Recognize(wav, first, last, language, cancel))
                    {
                        double middle = (cue.Start + cue.End) / 2;
                        if (middle < part || middle >= partEnd) continue;
                        var previous = result.Count == 0 ? null : result[result.Count-1];
                        if (previous != null && cue.Start < previous.End)
                        {
                            if (cue.Text == previous.Text) { previous.End = Math.Max(previous.End, cue.End); continue; }
                            cue.Start = previous.End;
                        }
                        if (cue.End > cue.Start) result.Add(cue);
                    }
                }
                return result;
            }
            finally { Directory.Delete(workspace, true); }
        }

        // The upstream Windows CLI opens model paths through the ANSI C runtime. Set its Unicode
        // working directory via CreateProcessW, then pass only ASCII filenames and send PCM on stdin.
        static List<CaptionCue> Recognize(string wav, double first, double last, string language, CancellationToken cancel)
        {
            var cues = new List<CaptionCue>();
            string directory = EngineDirectory;
            foreach (string dll in new[] { "vcruntime140.dll", "vcruntime140_1.dll", "msvcp140.dll", "vcomp140.dll" })
            {
                if (!File.Exists(Path.Combine(directory,dll)) && !File.Exists(Path.Combine(Environment.SystemDirectory,dll)))
                    throw new InvalidOperationException(RepairMessage());
            }

            string[] args = { "-m", WhisperModel, "--vad", "-vm", VadModel, "-l", language,
                "-t", Math.Max(1, Math.Min(4, Environment.ProcessorCount-1)).ToString(CultureInfo.InvariantCulture),
                "-ml", "42", "-sow", "-sns", "-bs", "5", "-of", "amk", "-" };
            var info = new ProcessStartInfo(Path.Combine(directory,"whisper-cli.exe"), string.Join(" ",args.Select(Media.Quote))) {
                WorkingDirectory = directory, UseShellExecute = false, CreateNoWindow = true,
                RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true,
                StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8
            };
            var log = new StringBuilder();
            bool vadCompleted = false;
            cancel.ThrowIfCancellationRequested();
            using (var process = new Process { StartInfo = info })
            {
                process.OutputDataReceived += delegate(object sender, DataReceivedEventArgs e) {
                    var match = e.Data == null ? null : TimeRow.Match(e.Data);
                    if (match == null || !match.Success) return;
                    double a = Math.Max(first, first + TimeSpan.Parse(match.Groups[1].Value,CultureInfo.InvariantCulture).TotalSeconds);
                    double b = Math.Min(last, first + TimeSpan.Parse(match.Groups[2].Value,CultureInfo.InvariantCulture).TotalSeconds);
                    string words = match.Groups[3].Value.Trim();
                    if (b > a && words.Any(char.IsLetterOrDigit) && !(words.StartsWith("[") && words.EndsWith("]")))
                        cues.Add(new CaptionCue { Start = a, End = b, Text = words, Automatic = true });
                };
                process.ErrorDataReceived += delegate(object sender, DataReceivedEventArgs e) {
                    if (e.Data == null) return;
                    if (e.Data.Contains("Final speech segments after filtering:")) vadCompleted = true;
                    if (e.Data.IndexOf("error:",StringComparison.OrdinalIgnoreCase)>=0 && log.Length<512) log.AppendLine(e.Data);
                };
                process.Start();
                using (StudioMetrics.ObserveProcess(process))
                using (cancel.Register(delegate { Stop(process); }))
                {
                    try
                    {
                        process.BeginOutputReadLine();
                        process.BeginErrorReadLine();
                        try
                        {
                            using (var input = File.OpenRead(wav))
                            using (var pipe = process.StandardInput.BaseStream) input.CopyTo(pipe);
                        }
                        catch (IOException) { if (!process.HasExited) throw; }
                        process.WaitForExit();
                        cancel.ThrowIfCancellationRequested();
                        if (process.ExitCode == unchecked((int)0xC0000135) || process.ExitCode == unchecked((int)0xC0000139))
                            throw new InvalidOperationException(RepairMessage());
                        if (process.ExitCode != 0 || !vadCompleted || log.Length != 0)
                            throw new InvalidDataException("O reconhecimento de fala falhou. Código " + process.ExitCode + ". " + log.ToString().Trim());
                    }
                    catch { cancel.ThrowIfCancellationRequested(); throw; }
                    finally { Stop(process); process.WaitForExit(); }
                }
            }
            return cues;
        }

        static void Stop(Process process)
        {
            try { if (!process.HasExited) process.Kill(); }
            catch (InvalidOperationException) { }
            catch (System.ComponentModel.Win32Exception) { }
        }

        static readonly Regex TimeRow = new Regex(@"^\[(\d\d:\d\d:\d\d\.\d{3}) --> (\d\d:\d\d:\d\d\.\d{3})\]\s*(.*)$");
        static string RepairMessage()
        {
            string repair = Path.Combine(Media.Motor, "legendas", "reparo-offline", "VC_redist.x64.exe");
            return File.Exists(repair)
                ? "Este Windows precisa do Microsoft Visual C++ x64. Abra " + repair + " e tente novamente."
                : "Este Windows precisa do Microsoft Visual C++ x64 para gerar legendas. Baixe o instalador em https://aka.ms/vs/17/release/vc_redist.x64.exe e tente novamente.";
        }
    }
}
