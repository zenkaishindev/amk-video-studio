using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;

namespace Amk
{
    // Protocolo operacional compilado no próprio aplicativo. Não importa o catálogo de pesquisa.
    internal static class DownloadProtocol
    {
        static readonly HashSet<string> Audio = new HashSet<string>(new[] { "m4a", "mp3", "opus", "aac", "wav", "flac", "ogg", "weba" });
        static readonly HashSet<string> Video = new HashSet<string>(new[] { "mp4", "webm", "mkv", "mov", "m4v" });
        static readonly Regex Identifier = new Regex(@"\A[a-zA-Z0-9_.-]+\z");
        static readonly Regex Language = new Regex(@"\A[a-zA-Z0-9_-]{1,35}\z");
        static readonly Regex Progress = new Regex(@"AMK\s+([a-zA-Z0-9_.-]+)\s+([\d.]+)%");
        static JavaScriptSerializer Serializer() { return new JavaScriptSerializer { MaxJsonLength = 16 * 1024 * 1024 }; }
        static Dictionary<string, object> Map(object value) { return value as Dictionary<string, object> ?? new Dictionary<string, object>(); }
        static object Value(Dictionary<string, object> map, string key) { object value; return map.TryGetValue(key, out value) ? value : null; }
        static string Text(Dictionary<string, object> map, string key) { return Convert.ToString(Value(map, key), CultureInfo.InvariantCulture) ?? ""; }
        static double Number(Dictionary<string, object> map, string key) { return Media.Number(Value(map, key)); }
        static bool Flag(Dictionary<string, object> map, string key) { return Value(map, key) is bool && (bool)map[key]; }
        // Ausência/null e false são os únicos indicadores inequívocos de mídia sem DRM.
        // Valores ambíguos fornecidos pela fonte (por exemplo "maybe") não são oferecidos.
        static bool HasProtection(Dictionary<string, object> map)
        {
            object value = Value(map, "has_drm");
            return value != null && !false.Equals(value);
        }
        static IEnumerable<Dictionary<string, object>> Maps(object value)
        {
            var list = value as IEnumerable;
            if (list == null || value is string) yield break;
            foreach (object item in list) if (item is Dictionary<string, object>) yield return (Dictionary<string, object>)item;
        }

        internal static string ValidateUrl(string text)
        {
            string url = (text ?? "").Trim(); Uri uri;
            if (url.Length > 8192 || url.Contains('\\') || url.Any(c => char.IsWhiteSpace(c) || char.IsControl(c)) ||
                !Uri.TryCreate(url, UriKind.Absolute, out uri) || (uri.Scheme != "http" && uri.Scheme != "https") ||
                string.IsNullOrEmpty(uri.Host) || !string.IsNullOrEmpty(uri.UserInfo))
                throw new IOException("Use um endereço HTTP ou HTTPS sem credenciais.");
            return url;
        }

        static List<string> Base(string motor)
        {
            return new List<string> { "--ignore-config", "--no-plugin-dirs", "--no-js-runtimes", "--no-remote-components", "--xff", "never",
                "--no-cache-dir", "--no-playlist", "--playlist-end", "1", "--abort-on-unavailable-fragments", "--socket-timeout", "20",
                "--retries", "2", "--fragment-retries", "2", "--extractor-retries", "1", "--encoding", "utf-8", "--ffmpeg-location", motor };
        }

        internal static string FriendlyError(string message)
        {
            string text = (message ?? "").ToLowerInvariant();
            if (new[] { "sign in", "not a bot", "private video", "members-only", "login", "age-restricted" }.Any(text.Contains))
                return "A fonte exige acesso restrito ou confirmação. Escolha outra mídia autorizada.";
            if (new[] { "403", "forbidden", "drm", "geo restricted" }.Any(text.Contains))
                return "A fonte bloqueou o acesso a esta mídia.";
            if (text.Contains("format is not available")) return "Este formato deixou de estar disponível. Consulte o link novamente.";
            string[] lines = (message ?? "").Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
            string detail = lines.Where(l => l.Contains("ERROR:")).LastOrDefault() ?? lines.LastOrDefault() ?? "";
            detail = Regex.Replace(detail, @"https?://\S+", "(endereço da fonte)").Replace("ERROR:", "").Trim();
            return "A fonte não concluiu o pedido. " + detail.Substring(0, Math.Min(360, detail.Length));
        }

        // O processo pai vincula este worker a um Job antes de entregar stdin. Filhos herdam esse Job.
        static string Run(string executable, IList<string> arguments, string directory, int timeoutMs, Action<string> line = null)
        {
            var start = new ProcessStartInfo(executable, string.Join(" ", arguments.Select(Media.Quote))) {
                WorkingDirectory = directory, UseShellExecute = false, CreateNoWindow = true,
                RedirectStandardOutput = true, RedirectStandardError = true,
                StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8 };
            start.EnvironmentVariables["YTDLP_NO_PLUGINS"] = "1";
            using (var process = Process.Start(start))
            {
                var output = new StringBuilder(); var error = new StringBuilder();
                Action<StringBuilder, string, int> append = (buffer, value, limit) => {
                    lock (buffer) {
                        buffer.AppendLine(value);
                        if (buffer.Length > limit) {
                            if (line == null && buffer == output) throw new IOException("A fonte retornou informações demais. Escolha outra mídia.");
                            buffer.Remove(0, buffer.Length - limit);
                        }
                    }
                };
                var stdout = Task.Run(() => { string s; while ((s = process.StandardOutput.ReadLine()) != null) {
                    if (line != null) line(s); else append(output, s, 16 * 1024 * 1024);
                }});
                var stderr = Task.Run(() => { string s; while ((s = process.StandardError.ReadLine()) != null) {
                    if (line != null) line(s); append(error, s, 12000);
                }});
                try
                {
                    if (!process.WaitForExit(timeoutMs)) throw new IOException("A fonte demorou demais. Tente novamente.");
                    Task.WaitAll(stdout, stderr);
                    if (process.ExitCode != 0) throw new IOException(FriendlyError(error.ToString()));
                    return output.ToString();
                }
                finally { if (!process.HasExited) process.Kill(); }
            }
        }

        internal static DownloadFormat[] Formats(Dictionary<string, object> info)
        {
            var candidates = Maps(Value(info, "formats")).ToList();
            if (candidates.Count == 0) candidates.Add(info);
            candidates = candidates.Where(f => !HasProtection(f) && (Audio.Contains(Text(f, "ext")) || Video.Contains(Text(f, "ext"))) &&
                Identifier.IsMatch(Text(f, "format_id")) && (Text(f, "url").StartsWith("http://", StringComparison.Ordinal) || Text(f, "url").StartsWith("https://", StringComparison.Ordinal))).ToList();
            Func<Dictionary<string, object>, bool> isAudio = f => Text(f, "vcodec") == "none" || Audio.Contains(Text(f, "ext"));
            var audios = candidates.Where(isAudio).ToList(); var options = new List<DownloadFormat>();
            foreach (var f in candidates)
            {
                bool audio = isAudio(f); string ext = Text(f, "ext"), id = Text(f, "format_id");
                if (!audio && Text(f, "acodec") == "none" && audios.Count > 0)
                {
                    var compatible = audios.Where(a => ext == "mp4" && new[] { "m4a", "aac" }.Contains(Text(a, "ext")) ||
                        ext == "webm" && new[] { "webm", "weba", "opus", "ogg" }.Contains(Text(a, "ext"))).ToList();
                    var best = (compatible.Count > 0 ? compatible : audios).OrderByDescending(a => Number(a, "language_preference"))
                        .ThenByDescending(a => Number(a, "abr") != 0 ? Number(a, "abr") : Number(a, "tbr")).First();
                    id += "+" + Text(best, "format_id"); if (compatible.Count == 0) ext = "mkv";
                }
                double rate = audio && Number(f, "abr") != 0 ? Number(f, "abr") : Number(f, "tbr");
                var labels = new List<string> { audio ? "Áudio" : "Vídeo", ext.ToUpperInvariant() };
                if (Number(f, "height") > 0) labels.Add(Media.F(Number(f, "height")) + "p");
                if (Number(f, "fps") > 0) labels.Add(Media.F(Number(f, "fps")) + " fps");
                if (rate > 0) labels.Add(rate.ToString("0", CultureInfo.InvariantCulture) + " kb/s");
                string codec = Text(f, audio ? "acodec" : "vcodec"); if (codec != "" && codec != "none") labels.Add(codec.Split('.')[0]);
                if (Text(f, "language") != "") labels.Add(Text(f, "language"));
                if (Text(f, "format_note") != "") labels.Add(Text(f, "format_note"));
                if (!audio && Text(f, "acodec") == "none" && audios.Count == 0) labels.Add("sem áudio");
                options.Add(new DownloadFormat { id = id, ext = ext, audio = audio, altura = (int)Number(f, "height"), taxa = rate, nome = string.Join(" · ", labels) });
            }
            var original = options.OrderBy(f => f.audio).ThenByDescending(f => f.altura).ThenByDescending(f => f.taxa).ThenBy(f => f.id, StringComparer.Ordinal).ToList();
            var withAudio = candidates.Where(f => Text(f, "acodec") != "none").OrderByDescending(f => Number(f, "language_preference"))
                .ThenByDescending(isAudio).ThenByDescending(f => Number(f, "abr") != 0 ? Number(f, "abr") : isAudio(f) ? Number(f, "tbr") : 0)
                .ThenByDescending(f => Number(f, "asr")).FirstOrDefault();
            if (withAudio != null) original.InsertRange(0, new[] {
                new DownloadFormat { id = "audio:mp3", origem = Text(withAudio, "format_id"), ext = "mp3", audio = true, taxa = 192, nome = "Áudio MP3 · 192 kb/s" },
                new DownloadFormat { id = "audio:wav", origem = Text(withAudio, "format_id"), ext = "wav", audio = true, nome = "Áudio WAV · PCM 16 bits" } });
            return original.ToArray();
        }

        internal static DownloadSource Inspect(string motor, string url)
        {
            url = ValidateUrl(url); var args = Base(motor); args.AddRange(new[] { "--dump-single-json", "--skip-download", "--", url });
            var info = Serializer().Deserialize<Dictionary<string, object>>(Run(Path.Combine(motor, "downloads", "yt-dlp.exe"), args, motor, 120000));
            if (Text(info, "_type") == "playlist" || Text(info, "_type") == "multi_video" || Flag(info, "is_live") || Text(info, "live_status") == "is_upcoming")
                throw new IOException("Escolha um vídeo ou uma faixa individual já publicada.");
            var formats = Formats(info); if (formats.Length == 0) throw new IOException("A fonte não ofereceu mídia compatível para download.");
            string author = Text(info, "uploader"); if (author == "") author = Text(info, "artist");
            return new DownloadSource { url = url, titulo = Text(info, "title") == "" ? "Mídia" : Text(info, "title"), autor = author,
                canal = Text(info, "channel"), descricao = Text(info, "description"), duracao = Value(info, "duration") == null ? (double?)null : Number(info, "duration"),
                formatos = formats, legendas = Map(Value(info, "subtitles")).Keys.Where(s => Language.IsMatch(s) && s != "live_chat").OrderBy(s => s, StringComparer.Ordinal).ToArray() };
        }

        internal static string SafeName(string title)
        {
            string name = Regex.Replace(title ?? "", "[<>:\"/\\\\|?*\\x00-\\x1f]", "_");
            // O limite do nome usa unidades UTF-16, mas nunca pode separar um par.
            // Substitutos isolados também não podem divergir ao atravessar o pipe UTF-8.
            var valid = new StringBuilder(Math.Min(72, name.Length));
            for (int i = 0; i < name.Length && valid.Length < 72; i++)
            {
                char c = name[i];
                if (char.IsHighSurrogate(c) && i + 1 < name.Length && char.IsLowSurrogate(name[i + 1]))
                {
                    if (valid.Length + 2 > 72) break;
                    valid.Append(c).Append(name[++i]);
                }
                else valid.Append(char.IsSurrogate(c) ? '_' : c);
            }
            name = valid.ToString().Trim(' ', '.');
            if (name.Length == 0 || Regex.IsMatch(name, @"\A(CON|PRN|AUX|NUL|COM[1-9]|LPT[1-9])(?:\.|$)", RegexOptions.IgnoreCase)) name = "Mídia " + name;
            return name.Trim();
        }

        internal static string Save(string motor, Dictionary<string, object> request, string folder, Action<double> report)
        {
            var source = Serializer().ConvertToType<DownloadSource>(Value(request, "fonte"));
            string url = ValidateUrl(source.url), chosen = Text(request, "formato");
            var format = (source.formatos ?? new DownloadFormat[0]).FirstOrDefault(f => f.id == chosen);
            if (format == null || !(Audio.Contains(format.ext) || Video.Contains(format.ext))) throw new IOException("Selecione um formato da consulta atual.");
            bool convert = !string.IsNullOrEmpty(format.origem);
            if (convert ? !format.audio || (format.ext != "mp3" && format.ext != "wav") || format.id != "audio:" + format.ext || !Identifier.IsMatch(format.origem) :
                !format.id.Split('+').All(s => Identifier.IsMatch(s))) throw new IOException("Selecione um formato da consulta atual.");
            string selector = convert ? format.origem : format.id;
            string language = Text(request, "legenda");
            if (language != "" && (!(source.legendas ?? new string[0]).Contains(language) || !Language.IsMatch(language))) throw new IOException("A legenda escolhida não está disponível.");
            var rates = selector.Split('+').Distinct().ToDictionary(s => s, s => 0.0); object gate = new object();
            var args = Base(motor); args.AddRange(new[] { "--no-simulate", "--no-overwrites", "--no-mtime", "--quiet", "--newline", "--progress",
                "--progress-template", "download:AMK %(info.format_id)s %(progress._percent_str)s", "-f", selector, "-o", "midia.%(ext)s" });
            if (selector.Contains('+')) args.AddRange(new[] { "--merge-output-format", format.ext });
            if (language != "") args.AddRange(new[] { "--write-subs", "--sub-langs", language, "--sub-format", "vtt/srt/best" });
            args.AddRange(new[] { "--", url });
            Run(Path.Combine(motor, "downloads", "yt-dlp.exe"), args, folder, 60 * 60 * 1000, line => {
                var match = Progress.Match(line); double amount;
                if (match.Success && double.TryParse(match.Groups[2].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out amount)) lock (gate) {
                    if (rates.ContainsKey(match.Groups[1].Value)) { rates[match.Groups[1].Value] = Math.Max(rates[match.Groups[1].Value], Math.Min(100, amount)); report(rates.Values.Average() * (convert ? 0.90 : 0.95)); }
                }
            });
            string media = Path.Combine(folder, "midia." + format.ext);
            if (convert)
            {
                report(90); string input = Directory.GetFiles(folder).FirstOrDefault(p => Path.GetFileNameWithoutExtension(p) == "midia" && (Audio.Contains(Path.GetExtension(p).TrimStart('.')) || Video.Contains(Path.GetExtension(p).TrimStart('.'))));
                if (input == null) throw new IOException("A fonte não entregou uma faixa para conversão.");
                media = Path.Combine(folder, "audio-convertido." + format.ext);
                var convertArgs = new List<string> { "-nostdin", "-hide_banner", "-v", "error", "-protocol_whitelist", "file,pipe", "-i", input, "-map", "0:a:0", "-vn", "-sn", "-dn" };
                convertArgs.AddRange(format.ext == "mp3" ? new[] { "-c:a", "libmp3lame", "-b:a", "192k" } : new[] { "-c:a", "pcm_s16le" }); convertArgs.Add(media);
                Run(Path.Combine(motor, "ffmpeg.exe"), convertArgs, folder, 600000); File.Delete(input);
            }
            if (!File.Exists(media)) throw new IOException("A fonte não entregou o arquivo no formato escolhido.");
            var probe = Serializer().Deserialize<Dictionary<string, object>>(Run(Path.Combine(motor, "ffprobe.exe"), new[] { "-v", "error", "-protocol_whitelist", "file,pipe", "-show_streams", "-show_format", "-of", "json", media }, folder, 45000));
            var streams = Maps(Value(probe, "streams")).ToList();
            var types = streams.Where(s => Number(Map(Value(s, "disposition")), "attached_pic") == 0).Select(s => Text(s, "codec_type")).ToArray();
            if (!types.Contains(format.audio ? "audio" : "video") || format.audio && types.Contains("video") || selector.Contains('+') && !types.Contains("audio"))
                throw new IOException("O arquivo recebido não contém a faixa escolhida.");
            if (convert && !streams.Any(s => Text(s, "codec_name") == (format.ext == "mp3" ? "mp3" : "pcm_s16le"))) throw new IOException("O áudio convertido não corresponde ao formato escolhido.");
            string final = Path.Combine(folder, SafeName(source.titulo) + Path.GetExtension(media));
            if (!string.Equals(final, media, StringComparison.OrdinalIgnoreCase)) File.Move(media, final);
            string[] subtitles = Directory.GetFiles(folder).Where(p => p != final && Path.GetFileName(p).StartsWith("midia.", StringComparison.Ordinal)).Select(Path.GetFileName).ToArray();
            if (language != "" && subtitles.Length == 0) throw new IOException("A fonte não entregou a legenda selecionada. Consulte novamente ou escolha Sem legenda.");
            string[] keys = { "codec_type", "codec_name", "width", "height", "r_frame_rate", "bit_rate", "sample_rate", "channels" };
            var metadata = new { source.url, source.titulo, source.autor, source.canal, source.descricao, source.duracao,
                formato = format, data_utc = DateTime.UtcNow.ToString("o", CultureInfo.InvariantCulture), midia = Path.GetFileName(final), legendas = subtitles,
                streams = streams.Select(s => s.Where(kv => keys.Contains(kv.Key)).ToDictionary(kv => kv.Key, kv => kv.Value)).ToArray() };
            File.WriteAllText(Path.Combine(folder, "fonte.json"), Serializer().Serialize(metadata), new UTF8Encoding(false));
            report(100); return Path.GetFileName(final);
        }

        internal static int WorkerMain()
        {
            // /target:winexe não possui console: mudar Console.InputEncoding tenta SetConsoleCP
            // e falha com ERROR_INVALID_HANDLE. Leia/escreva os pipes herdados diretamente.
            var input = new StreamReader(Console.OpenStandardInput(), new UTF8Encoding(false), false);
            var output = new StreamWriter(Console.OpenStandardOutput(), new UTF8Encoding(false)) { AutoFlush = true };
            var error = new StreamWriter(Console.OpenStandardError(), new UTF8Encoding(false)) { AutoFlush = true };
            try
            {
                string payload = input.ReadToEnd();
                // O StreamWriter interno do Process no Framework pode emitir preâmbulo
                // UTF-8 ao iniciar o pipe. Aceite somente esse BOM inicial, sem mudar
                // a página de código do Windows nem autodetectar outros encodings.
                if (payload.Length > 0 && payload[0] == '\uFEFF') payload = payload.Substring(1);
                var envelope = Serializer().Deserialize<Dictionary<string, object>>(payload);
                string motor = Path.GetFullPath(Text(envelope, "motor")); var request = Map(Value(envelope, "pedido"));
                Action<object> emit = data => output.WriteLine(Serializer().Serialize(data));
                if (Text(request, "acao") == "consultar") emit(Inspect(motor, Text(request, "url")));
                else if (Text(request, "acao") == "baixar") emit(new { arquivo = Save(motor, request, Directory.GetCurrentDirectory(), p => emit(new { progresso = p })) });
                else throw new IOException("Operação de mídia desconhecida.");
                return 0;
            }
            catch (Exception ex) { error.WriteLine(ex.GetBaseException().Message); return 1; }
        }
    }
}
