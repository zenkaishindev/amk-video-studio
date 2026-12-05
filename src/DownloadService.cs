using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using Microsoft.Win32.SafeHandles;

namespace Amk
{
    internal sealed class DownloadFormat
    {
        public string id { get; set; }
        public string nome { get; set; }
        public string ext { get; set; }
        public string origem { get; set; }
        public bool audio { get; set; }
        public int altura { get; set; }
        public double taxa { get; set; }
        public override string ToString() { return nome; }
    }

    internal sealed class DownloadSource
    {
        public string url { get; set; }
        public string titulo { get; set; }
        public string autor { get; set; }
        public string canal { get; set; }
        public string descricao { get; set; }
        public double? duracao { get; set; }
        public DownloadFormat[] formatos { get; set; }
        public string[] legendas { get; set; }
    }

    internal static class DownloadService
    {
        [StructLayout(LayoutKind.Sequential)]
        struct JobLimits
        {
            public long ProcessTime, JobTime;
            public uint Flags;
            public UIntPtr Minimum, Maximum;
            public uint ActiveLimit;
            public UIntPtr Affinity;
            public uint Priority, Scheduling;
        }
        [StructLayout(LayoutKind.Sequential)]
        struct JobCounters { public ulong Read, Write, Other, ReadBytes, WriteBytes, OtherBytes; }
        [StructLayout(LayoutKind.Sequential)]
        struct ExtendedJobLimits
        {
            public JobLimits Basic;
            public JobCounters Io;
            public UIntPtr ProcessMemory, JobMemory, PeakProcess, PeakJob;
        }
        [DllImport("kernel32.dll", SetLastError=true)]
        static extern SafeFileHandle CreateJobObject(IntPtr security, string name);
        [DllImport("kernel32.dll", SetLastError=true)]
        static extern bool SetInformationJobObject(SafeFileHandle job, int kind, ref ExtendedJobLimits limits, uint size);
        [DllImport("kernel32.dll", SetLastError=true)]
        static extern bool AssignProcessToJobObject(SafeFileHandle job, IntPtr process);
        [DllImport("kernel32.dll", SetLastError=true)]
        static extern bool TerminateJobObject(SafeFileHandle job, uint code);

        static SafeFileHandle CreateDownloadJob()
        {
            var job = CreateJobObject(IntPtr.Zero, null);
            var limits = new ExtendedJobLimits();
            limits.Basic.Flags = 0x2000; // JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE
            // Configure antes de criar o worker. O handle não é herdável: se o pai
            // cair, o Windows fecha seu último handle e termina a árvore do download.
            if (job.IsInvalid || !SetInformationJobObject(job, 9, ref limits, (uint)Marshal.SizeOf(typeof(ExtendedJobLimits))))
            {
                int error = Marshal.GetLastWin32Error();
                job.Dispose();
                throw new IOException("O Windows não permitiu proteger os processos de download.", new System.ComponentModel.Win32Exception(error));
            }
            return job;
        }

        static string Worker(string dir, object request, Action<double> progress, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            var elapsed = Stopwatch.StartNew();
            var json = new JavaScriptSerializer { MaxJsonLength = int.MaxValue };
            var info = new ProcessStartInfo(System.Reflection.Assembly.GetExecutingAssembly().Location, "--download-worker")
            {
                WorkingDirectory = dir, UseShellExecute = false, CreateNoWindow = true,
                RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true,
                StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8
            };
            info.EnvironmentVariables["YTDLP_NO_PLUGINS"] = "1";
            using (var job = CreateDownloadJob())
            using (var process = Process.Start(info))
            using (StudioMetrics.ObserveProcess(process, job))
            {
                // O filho aguarda a requisição. Vincule-o antes de iniciar yt-dlp e FFmpeg.
                if (job.IsInvalid || !AssignProcessToJobObject(job, process.Handle))
                {
                    process.Kill();
                    throw new IOException("O Windows não permitiu iniciar o processo cancelável de download.");
                }
                try
                {
                    using (ct.Register(() => TerminateJobObject(job, 1)))
                    {
                        var err = process.StandardError.ReadToEndAsync();
                        byte[] data = Encoding.UTF8.GetBytes(json.Serialize(new { motor = Path.GetFullPath(Media.Motor), pedido = request }));
                        process.StandardInput.BaseStream.Write(data, 0, data.Length);
                        process.StandardInput.Close();
                        string last = null, line;
                        while ((line = process.StandardOutput.ReadLine()) != null)
                        {
                            if (line.StartsWith("{\"progresso\"", StringComparison.Ordinal))
                            {
                                var item = json.Deserialize<Dictionary<string,double>>(line);
                                if (progress != null) progress(item["progresso"]);
                            }
                            else last = line;
                        }
                        process.WaitForExit();
                        ct.ThrowIfCancellationRequested();
                        string message = err.GetAwaiter().GetResult().Trim();
                        Diagnostics.Tool("download-worker", process.ExitCode, elapsed.Elapsed.TotalMilliseconds, message);
                        if (process.ExitCode != 0 || last == null) throw new IOException(message.Length > 0 ? message : "A operação de mídia não terminou.");
                        return last;
                    }
                }
                catch (IOException) { ct.ThrowIfCancellationRequested(); throw; }
                finally { TerminateJobObject(job, 1); }
            }
        }

        internal static DownloadSource Inspect(string url, CancellationToken ct)
        {
            var result = Worker(Media.Motor, new { acao = "consultar", url = url }, null, ct);
            return new JavaScriptSerializer { MaxJsonLength = int.MaxValue }.Deserialize<DownloadSource>(result);
        }

        internal static string Save(DownloadSource source, DownloadFormat format, string language, string folder, Action<double> progress, CancellationToken ct)
        {
            string temp = Path.Combine(folder, ".amk-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(temp);
            try
            {
                string result = Worker(temp, new { acao = "baixar", fonte = source, formato = format.id, legenda = language }, progress, ct);
                var item = new JavaScriptSerializer().Deserialize<Dictionary<string,string>>(result);
                string name = item["arquivo"];
                if (name != Path.GetFileName(name) || !File.Exists(Path.Combine(temp, name))) throw new IOException("Mídia indisponível após o download.");
                string stem = Path.GetFileNameWithoutExtension(name);
                for (int number = 1; ; number++)
                {
                    ct.ThrowIfCancellationRequested();
                    string dest = Path.Combine(folder, number == 1 ? stem : stem + " (" + number + ")");
                    try { Directory.Move(temp, dest); return Path.Combine(dest, name); }
                    catch (IOException) { if (!Directory.Exists(dest) && !File.Exists(dest)) throw; }
                }
            }
            finally
            {
                // Só esta invocação é proprietária de temp. Não varrer .amk-*:
                // após uma queda, parciais antigos ou de origem incerta são preservados.
                if (Directory.Exists(temp)) Directory.Delete(temp, true);
            }
        }
    }
}
