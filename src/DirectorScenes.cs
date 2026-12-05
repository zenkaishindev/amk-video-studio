using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Web.Script.Serialization;

namespace Amk
{
    internal sealed class DirectorScene
    {
        internal readonly long InTicks, OutTicks;
        internal readonly string Role, Evidence;

        internal DirectorScene(string role, long from, long to, string evidence)
        {
            Role = role; InTicks = from; OutTicks = to; Evidence = evidence;
        }
    }

    internal static class DirectorScenes
    {
        // Half-open source ranges, confirmed on both sides of each cut in the
        // 24 fps originals. A renamed file retains its SHA, an unrelated homonym does not.
        static DirectorScene Frames(string role, int first, int after, string observed)
        {
            return new DirectorScene(role, FrameTime(first), FrameTime(after), "Revisão dos quadros · " + observed);
        }

        static long FrameTime(int frame) { return (frame * TimeSpan.TicksPerSecond + 12) / 24; }

        static readonly Dictionary<string, DirectorScene[]> Reviewed = new Dictionary<string, DirectorScene[]>(StringComparer.OrdinalIgnoreCase)
        {
            { "150fcf7c425a4393a0816c60189029e2fd5132d14f4f8bf18f795187c6189311", new[] {
                Frames("exterior", 0, 48, "carro escuro na rua"),
                Frames("interior", 48, 96, "saída de ar instalada no painel"),
                Frames("detalhe", 72, 96, "grade escura instalada"),
                Frames("produto", 96, 240, "variantes da saída de ar sobre a base") } },
            { "195e233492c62383e739390e6ed5600db44f7c5242764fd3074f08c0baf25bae", new[] {
                Frames("exterior", 0, 48, "veículo escuro na garagem"),
                Frames("interior", 48, 120, "console e painel dentro do veículo"),
                Frames("detalhe", 96, 120, "aproximação do console instalado"),
                Frames("produto", 120, 240, "painel isolado sobre a plataforma") } },
            { "63c5f3025e97e24f9f44089fc28a93132e6d80677d641e91aa5e6475695fb946", new[] {
                Frames("exterior", 0, 47, "veículo cinza na garagem"),
                Frames("interior", 47, 127, "multimídia no painel do carro"),
                Frames("detalhe", 164, 201, "traseira metálica da unidade"),
                Frames("produto", 127, 240, "unidade multimídia sobre a plataforma") } }
        };

        sealed class MemoryRange
        {
            public long From { get; set; }
            public long To { get; set; }
            public string Role { get; set; }
        }

        sealed class MemoryRecord
        {
            public int Version { get; set; }
            public string Sha256 { get; set; }
            public List<MemoryRange> Ranges { get; set; }
        }

        internal static bool ValidRole(string role)
        {
            return role == "exterior" || role == "interior" || role == "produto" || role == "detalhe" || role == "outro";
        }

        static bool ValidHash(string hash)
        {
            return hash != null && hash.Length == 64 && hash.All(Uri.IsHexDigit);
        }

        static string MemoryFile(string hash)
        {
            return Path.Combine(Library.Data, "Diretor", "Cenas", hash.ToLowerInvariant() + ".json");
        }

        static List<MemoryRange> ReadMemory(string path, SmartMedia media)
        {
            var file = new FileInfo(path);
            if (!file.Exists) return new List<MemoryRange>();
            MemoryRecord record;
            try
            {
                using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete))
                using (var reader = new StreamReader(stream))
                {
                    if (stream.Length > 2 * 1024 * 1024)
                        throw new InvalidDataException("O registro de cenas é grande demais para esta versão.");
                    record = new JavaScriptSerializer().Deserialize<MemoryRecord>(reader.ReadToEnd());
                }
            }
            catch (FileNotFoundException) { return new List<MemoryRange>(); }
            catch (DirectoryNotFoundException) { return new List<MemoryRange>(); }
            catch (ArgumentException) { throw new InvalidDataException("O registro de cenas desta mídia contém dados inválidos."); }
            catch (InvalidOperationException) { throw new InvalidDataException("O registro de cenas desta mídia contém dados inválidos."); }
            if (record == null || record.Version != 1 || !string.Equals(record.Sha256, media.Sha256, StringComparison.OrdinalIgnoreCase) || record.Ranges == null)
                throw new InvalidDataException("A memória de cenas desta mídia tem um formato incompatível.");
            long previous = 0;
            foreach (var range in record.Ranges)
            {
                if (range == null || !ValidRole(range.Role) || range.From < previous || range.From >= range.To || range.To > media.DurationTicks)
                    throw new InvalidDataException("Confira os intervalos armazenados na memória de cenas desta mídia.");
                previous = range.To;
            }
            return record.Ranges;
        }

        static void Consider(ref DirectorScene best, string role, long from, long to, string evidence)
        {
            if (to > from && (best == null || to - from > best.OutTicks - best.InTicks))
                best = new DirectorScene(role, from, to, evidence);
        }

        internal static DirectorScene Find(SmartMedia media, string role, long inTicks, long outTicks)
        {
            if (media == null || !ValidHash(media.Sha256) || !ValidRole(role)) return null;
            long from = Math.Max(0, inTicks), to = Math.Min(outTicks, media.DurationTicks);
            long frameTicks = media.Fps >= 1 && media.Fps <= 1000 ? (long)Math.Round(TimeSpan.TicksPerSecond / media.Fps) : 1;
            if (from >= to || to - from < frameTicks) return null;
            var labels = ReadMemory(MemoryFile(media.Sha256), media);
            DirectorScene best = null;
            foreach (var saved in labels)
                if (saved.Role == role)
                    Consider(ref best, role, Math.Max(from, saved.From), Math.Min(to, saved.To), "Memória local · trecho classificado pelo usuário");
            if (best != null && best.OutTicks - best.InTicks >= frameTicks) return best;
            best = null;

            DirectorScene[] reviewed;
            if (!Reviewed.TryGetValue(media.Sha256, out reviewed)) return null;
            foreach (var scene in reviewed.Where(s => s.Role == role))
            {
                long begin = Math.Max(from, scene.InTicks), end = Math.Min(to, scene.OutTicks);
                // Corrections by the operator take precedence, including an explicitly
                // assigned "outro". Never cross a corrected interval to lengthen a take.
                foreach (var saved in labels)
                {
                    if (saved.To <= begin) continue;
                    if (saved.From >= end) break;
                    Consider(ref best, role, begin, saved.From, scene.Evidence);
                    begin = Math.Max(begin, saved.To);
                }
                Consider(ref best, role, begin, end, scene.Evidence);
            }
            return best != null && best.OutTicks - best.InTicks >= frameTicks ? best : null;
        }

        internal static void Remember(SmartMedia media, string role, long inTicks, long outTicks,
            CancellationToken ct = default(CancellationToken))
        {
            if (!ValidRole(role)) throw new InvalidDataException("Escolha a categoria deste trecho.");
            Update(media, role, inTicks, outTicks, ct);
        }

        internal static void Forget(SmartMedia media, long inTicks, long outTicks,
            CancellationToken ct = default(CancellationToken))
        {
            Update(media, null, inTicks, outTicks, ct);
        }

        static void Update(SmartMedia media, string role, long from, long to, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            if (media == null || !ValidHash(media.Sha256) || from < 0 || from >= to || to > media.DurationTicks)
                throw new InvalidDataException("Escolha um intervalo válido na mídia de origem.");
            if (role != null) SmartProject.Verify(media.Path, media.Sha256, ct);
            string hash = media.Sha256.ToLowerInvariant(), path = MemoryFile(hash);
            // Serialize two editor sessions annotating the same media. A named mutex is
            // released by Windows on abnormal exit, unlike a persistent lock marker.
            using (var gate = new Mutex(false, @"Local\AMK.SmartEdit.Scene." + hash))
            {
                try { if (!gate.WaitOne(TimeSpan.FromSeconds(5))) throw new IOException("Outra edição está salvando as cenas desta mídia. Tente de novo."); }
                catch (AbandonedMutexException) { /* The interrupted writer used an atomic replacement. */ }
                try
                {
                    ct.ThrowIfCancellationRequested();
                    var before = ReadMemory(path, media);
                    var ranges = new List<MemoryRange>();
                    foreach (var old in before)
                    {
                        if (old.To <= from || old.From >= to) { ranges.Add(old); continue; }
                        if (old.From < from) ranges.Add(new MemoryRange { Role = old.Role, From = old.From, To = from });
                        if (old.To > to) ranges.Add(new MemoryRange { Role = old.Role, From = to, To = old.To });
                    }
                    if (role != null) ranges.Add(new MemoryRange { Role = role, From = from, To = to });
                    var merged = new List<MemoryRange>();
                    foreach (var range in ranges.OrderBy(r => r.From))
                    {
                        var last = merged.LastOrDefault();
                        if (last != null && last.Role == range.Role && last.To == range.From) last.To = range.To;
                        else merged.Add(range);
                    }
                    if (merged.Count == 0)
                    {
                        if (before.Count > 0) File.Delete(path);
                        return;
                    }
                    var record = new MemoryRecord { Sha256 = hash, Version = 1, Ranges = merged };
                    string json = new JavaScriptSerializer().Serialize(record);
                    Directory.CreateDirectory(Path.GetDirectoryName(path));
                    string stage = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
                    try
                    {
                        File.WriteAllText(stage, json);
                        if (File.Exists(path)) File.Replace(stage, path, null);
                        else File.Move(stage, path);
                    }
                    finally { if (File.Exists(stage)) File.Delete(stage); }
                }
                finally { gate.ReleaseMutex(); }
            }
        }
    }
}
