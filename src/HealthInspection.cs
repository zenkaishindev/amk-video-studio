using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Web.Script.Serialization;

namespace Amk
{
    internal sealed class HealthFinding
    {
        internal string Code, State, Text;
        internal HealthFinding(string code, string state, string text) { Code = code; State = state; Text = text; }
    }

    internal static class HealthInspection
    {
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern bool GetDiskFreeSpaceEx(string path, out ulong available, out ulong total, out ulong free);

        static bool StorageError(Exception ex)
        {
            return ex is IOException || ex is UnauthorizedAccessException || ex is ArgumentException ||
                ex is NotSupportedException || ex is System.Security.SecurityException;
        }

        internal static bool ValidProfile(string path)
        {
            try
            {
                var file = new FileInfo(path);
                if (!file.Exists || file.Length > 8 * 1024 * 1024 || file.Length == 0) return false;
                var json = new JavaScriptSerializer();
                string text = File.ReadAllText(path);
                var fields = json.DeserializeObject(text) as Dictionary<string,object>;
                if (fields == null || !fields.ContainsKey("Tracks") || !(fields["Tracks"] is object[])) return false;
                var state = json.Deserialize<Library>(text);
                return state != null && state.Tracks != null && state.Tracks.All(track => track != null) &&
                    state.Mode >= 0 && state.Mode <= 2 && state.Volume >= 0 && state.Volume <= 100 && state.ValidColor();
            }
            catch (Exception ex)
            {
                if (!StorageError(ex) && !(ex is InvalidOperationException) && !(ex is FormatException) && !(ex is OverflowException)) throw;
                return false;
            }
        }

        internal static bool CanRestore(string data) { return ValidProfile(Path.Combine(data, "biblioteca.json.bak")); }

        internal static string RestoreBackup(string data)
        {
            string dest = Path.Combine(data, "biblioteca.json");
            string temp = Path.Combine(data, "restauracao-" + Guid.NewGuid().ToString("N") + ".tmp");
            try
            {
                File.Copy(dest + ".bak", temp);
                if (!ValidProfile(temp)) throw new InvalidDataException("A cópia anterior das preferências não passou na verificação.");
                if (!File.Exists(dest)) { File.Move(temp, dest); return null; }
                string saved = Path.Combine(data, "perfil-antes-da-recuperacao-" + Guid.NewGuid().ToString("N") + ".json");
                File.Replace(temp, dest, saved);
                return saved;
            }
            finally { if (File.Exists(temp)) File.Delete(temp); }
        }

        static HealthFinding ProbeTool(string code, string name, string executable, string arguments)
        {
            if (!File.Exists(executable)) return new HealthFinding(code, "falha", name + " ausente. Restaure a pasta motor do portátil.");
            var info = new ProcessStartInfo(executable, arguments) { UseShellExecute = false, CreateNoWindow = true,
                RedirectStandardOutput = true, RedirectStandardError = true };
            if (code=="downloader") info.EnvironmentVariables["YTDLP_NO_PLUGINS"]="1";
            try
            {
                using (var process = Process.Start(info))
                {
                    process.BeginOutputReadLine(); process.BeginErrorReadLine();
                    if (!process.WaitForExit(12000))
                    {
                        // Only the short-lived process created by this check is owned here.
                        try { process.Kill(); } catch (InvalidOperationException) { }
                        return new HealthFinding(code, "atenção", name + " excedeu o tempo do teste.");
                    }
                    return process.ExitCode == 0 ? new HealthFinding(code, "ok", name + " respondeu ao teste local.") :
                        new HealthFinding(code, "falha", name + " retornou código " + process.ExitCode + ".");
                }
            }
            catch (Exception ex)
            {
                if (!StorageError(ex) && !(ex is System.ComponentModel.Win32Exception) && !(ex is InvalidOperationException)) throw;
                return new HealthFinding(code, "falha", "O Windows não conseguiu executar o teste de " + name + ".");
            }
        }

        static HealthFinding CheckFolder(string code, string name, string folder)
        {
            if (string.IsNullOrWhiteSpace(folder)) return new HealthFinding(code, "indisponível", name + " ainda não definida.");
            if (!Directory.Exists(folder)) return new HealthFinding(code, "atenção", name + " ausente ou inacessível.");
            try
            {
                string probe = Path.Combine(folder, ".amk-teste-" + Guid.NewGuid().ToString("N") + ".tmp");
                using (var stream = new FileStream(probe, FileMode.CreateNew, FileAccess.Write, FileShare.None, 4096, FileOptions.DeleteOnClose))
                    stream.WriteByte(0);
                return new HealthFinding(code, "ok", name + " permite gravar arquivos.");
            }
            catch (Exception ex) { if (!StorageError(ex)) throw; return new HealthFinding(code, "falha", name + " não permitiu a gravação de teste."); }
        }

        internal static List<HealthFinding> Run(string motor, string data, string exportFolder)
        {
            var results = new List<HealthFinding>();
            string ffmpeg = Path.Combine(motor, "ffmpeg.exe"), python = Path.Combine(motor, "catalogo", "python.exe");
            var media = ProbeTool("ffmpeg", "FFmpeg", ffmpeg, "-version");
            results.Add(media);
            results.Add(ProbeTool("ffprobe", "FFprobe", Path.Combine(motor, "ffprobe.exe"), "-version"));
            results.Add(media.State == "ok" ? ProbeTool("h264", "Codificação H.264 por CPU", ffmpeg,
                "-nostdin -v error -f lavfi -i color=s=64x64:d=0.1 -frames:v 1 -c:v libx264 -threads 1 -f null -") :
                new HealthFinding("h264", "indisponível", "Codificação H.264 depende do FFmpeg."));
            results.Add(ProbeTool("downloader", "Ferramenta de download", Path.Combine(motor,"downloads","yt-dlp.exe"), "--ignore-config --no-plugin-dirs --version"));
            var profile = Path.Combine(data, "biblioteca.json");
            results.Add(!File.Exists(profile) ? new HealthFinding("perfil","indisponível","Ainda não há preferências salvas.") :
                ValidProfile(profile) ? new HealthFinding("perfil","ok","Preferências legíveis e válidas.") :
                new HealthFinding("perfil","falha","Preferências inválidas ou ilegíveis. Abra o modo seguro para recuperar o acesso."));
            bool backup=CanRestore(data);
            results.Add(new HealthFinding("backup",backup ? "ok":"indisponível",
                backup ? "Cópia anterior das preferências disponível." : "Nenhuma cópia anterior válida para restaurar."));
            results.Add(CheckFolder("dados","Pasta de dados",data));
            results.Add(CheckFolder("destino","Pasta de exportação",exportFolder));
            var disk = !string.IsNullOrEmpty(exportFolder) ? exportFolder : data;
            ulong available, total, free;
            if (Directory.Exists(disk) && GetDiskFreeSpaceEx(disk,out available,out total,out free))
            {
                double gib = available / 1073741824d;
                results.Add(new HealthFinding("disco",gib < .5 ? "atenção":"ok",gib.ToString("N2",CultureInfo.GetCultureInfo("pt-BR")) +
                    " GiB disponíveis no volume verificado." + (gib < .5 ? " Espaço baixo para novas montagens." : "")));
            }
            else results.Add(new HealthFinding("disco","indisponível","Não foi possível medir o espaço no destino."));
            return results;
        }
    }
}
