using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Security;
using System.Security.Cryptography;
using System.Web.Script.Serialization;

namespace Amk
{
    internal sealed class StartupEvidence
    {
        internal const string DefenderReceiptName = "AMK-verificacao-defender.json";
        const int DefenderReceiptMaxBytes = 4096;

        internal string Version { get; private set; }
        internal string Sha256 { get; private set; }
        internal int ProcessId { get; private set; }
        internal string ExecutablePath { get; private set; }
        internal string DefenderResult { get; private set; }

        StartupEvidence() {}

        internal static StartupEvidence Read()
        {
            var assembly = typeof(StartupEvidence).Assembly;
            var evidence = new StartupEvidence { Version = assembly.GetName().Version.ToString() };
            using (var process = Process.GetCurrentProcess())
            {
                evidence.ProcessId = process.Id;
                try { evidence.ExecutablePath = process.MainModule.FileName; }
                catch (Win32Exception)
                {
                    var entry = Assembly.GetEntryAssembly();
                    if (entry != null) evidence.ExecutablePath = entry.Location;
                }
            }

            if (string.IsNullOrEmpty(evidence.ExecutablePath)) return evidence;
            if (string.Equals(evidence.ExecutablePath, assembly.Location, StringComparison.OrdinalIgnoreCase))
            {
                evidence.Version = Diagnostics.BuildVersion ?? evidence.Version;
                var hash = Diagnostics.BuildExecutableHash;
                if (!string.IsNullOrEmpty(hash)) evidence.Sha256 = hash.ToUpperInvariant();
            }

            if (string.IsNullOrEmpty(evidence.Sha256)) evidence.ReadExecutable();
            if (!string.IsNullOrEmpty(evidence.Sha256)) evidence.DefenderResult = evidence.ReadDefenderResult();
            return evidence;
        }

        void ReadExecutable()
        {
            try
            {
                var version = FileVersionInfo.GetVersionInfo(ExecutablePath).FileVersion;
                if (!string.IsNullOrWhiteSpace(version)) Version = version;
                using (var file = File.OpenRead(ExecutablePath))
                using (var sha = SHA256.Create())
                    Sha256 = BitConverter.ToString(sha.ComputeHash(file)).Replace("-", "");
            }
            catch (Exception e)
            {
                if (!(e is IOException || e is UnauthorizedAccessException || e is SecurityException ||
                    e is Win32Exception || e is CryptographicException)) throw;
                // A leitura do arquivo pode estar bloqueada. A versão carregada e o PID continuam disponíveis.
            }
        }

        string ReadDefenderResult()
        {
            try
            {
                string path = Path.Combine(Path.GetDirectoryName(ExecutablePath), DefenderReceiptName);
                using (var stream = File.OpenRead(path))
                using (var reader = new StreamReader(stream))
                {
                    if (stream.Length > DefenderReceiptMaxBytes) return null;
                    var serializer = new JavaScriptSerializer { MaxJsonLength = DefenderReceiptMaxBytes, RecursionLimit = 4 };
                    var record = serializer.DeserializeObject(reader.ReadToEnd()) as Dictionary<string, object>;
                    if (record == null) return null;

                    object hash, verdict, scannedAt, signatures;
                    if (!record.TryGetValue("sha256", out hash) || !string.Equals(hash as string, Sha256, StringComparison.OrdinalIgnoreCase) ||
                        !record.TryGetValue("verdict", out verdict) || !string.Equals(verdict as string, "no-threats-detected", StringComparison.Ordinal) ||
                        !record.TryGetValue("scannedAtUtc", out scannedAt) || !record.TryGetValue("signatureVersion", out signatures)) return null;

                    DateTimeOffset time;
                    var isoFormats = new[] { "yyyy-MM-dd'T'HH:mm:ss.FFFFFFF'Z'", "yyyy-MM-dd'T'HH:mm:ss.FFFFFFFzzz" };
                    Version signatureVersion;
                    if (!DateTimeOffset.TryParseExact(scannedAt as string, isoFormats, CultureInfo.InvariantCulture,
                            DateTimeStyles.AssumeUniversal, out time) || time.Offset != TimeSpan.Zero ||
                        !System.Version.TryParse(signatures as string, out signatureVersion) || signatureVersion.Revision < 0) return null;

                    return "Microsoft Defender · " + time.ToString("dd/MM/yyyy HH:mm 'UTC'", CultureInfo.InvariantCulture) +
                        " · assinaturas " + signatureVersion + " · nenhuma ameaça detectada neste executável.";
                }
            }
            catch (Exception e)
            {
                if (!(e is IOException || e is UnauthorizedAccessException || e is SecurityException ||
                    e is ArgumentException || e is InvalidOperationException)) throw;
                return null;
            }
        }

        internal string IntegrityReport()
        {
            var lines = new List<string> {
                "AMK Video Studio " + Version,
                "PID " + ProcessId.ToString(CultureInfo.InvariantCulture),
                "Executável " + (ExecutablePath ?? "indisponível"),
                "SHA-256 " + (Sha256 ?? "indisponível")
            };
            if (DefenderResult != null) lines.Add(DefenderResult);
            return string.Join(Environment.NewLine, lines);
        }
    }
}
