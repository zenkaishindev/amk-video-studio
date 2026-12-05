using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Threading;
using System.Web.Script.Serialization;

namespace Amk
{
    internal sealed class SmartMedia
    {
        public string Id, Path, RelativePath, Sha256;
        public long DurationTicks;
        public int Width, Height;
        public double Fps, VideoStart, AudioStart;
        public bool HasAudio;
    }

    internal sealed class SmartClip
    {
        public string Id, MediaId;
        public string SceneRole = "", Transition = "fade";
        public long InTicks, OutTicks, DissolveTicks, FadeInTicks, FadeOutTicks;
        public int Volume = 100;
        public SmartClipEdits Edits { get; set; }
        public List<SmartMarker> Markers { get; set; }
    }

    // Optional editorial metadata travels with the clip even when its occurrence moves.
    // Source-relative marker times survive a trim. An active unsupported operation is
    // preserved on save and refused on render, rather than silently producing another edit.
    internal sealed class SmartMarker
    {
        public string Label { get; set; }
        public long SourceTicks { get; set; }
    }

    internal sealed class SmartClipEdits
    {
        public double Speed = 1, Scale = 1;
        public double PanX { get; set; }
        public double PanY { get; set; }
        public bool AutoFocus { get; set; }
        public PhotoAdjustments Color { get; set; }

        internal bool IsNeutral()
        {
            return Speed == 1 && Scale == 1 && PanX == 0 && PanY == 0 && !AutoFocus &&
                (Color == null || Color.SameColor(new PhotoAdjustments()));
        }
    }

    internal sealed class SmartSpan
    {
        public SmartMedia Media;
        public SmartClip Clip;
        public long StartFrame, Frames, OverlapFrames, FadeInFrames, FadeOutFrames;
    }

    internal sealed class SmartProject
    {
        const long Tps = TimeSpan.TicksPerSecond;
        const string Signature = "AMK.SmartEdit";
        const int CurrentVersion = 3;
        public string Format, Id, AudioMode = "original", MusicPath, MusicRelativePath, MusicHash;
        public int SchemaVersion, Width = 1920, Height = 1080, Fps = 30, MusicVolume = 100;
        public long MusicStartTicks, MusicDurationTicks;
        public double? TargetSeconds;
        public bool Fill;
        public List<SmartMedia> Media = new List<SmartMedia>();
        public List<SmartClip> Clips = new List<SmartClip>();

        public static SmartProject New()
        {
            return new SmartProject { Format = Signature, SchemaVersion = CurrentVersion, Id = Guid.NewGuid().ToString("N") };
        }

        static JavaScriptSerializer Json() { return new JavaScriptSerializer { MaxJsonLength = 8 * 1024 * 1024 }; }
        public SmartProject Clone()
        {
            var json = Json();
            return json.Deserialize<SmartProject>(json.Serialize(this));
        }

        static string Local(string path)
        {
            if (string.IsNullOrWhiteSpace(path)) throw new InvalidDataException("Selecione um arquivo local.");
            return Path.GetFullPath(path);
        }

        static string HashFile(Stream file, CancellationToken ct)
        {
            using (var sha = SHA256.Create())
            {
                byte[] buffer = new byte[128 * 1024];
                int count;
                while ((count = file.Read(buffer, 0, buffer.Length)) > 0)
                {
                    ct.ThrowIfCancellationRequested();
                    sha.TransformBlock(buffer, 0, count, buffer, 0);
                }
                ct.ThrowIfCancellationRequested();
                sha.TransformFinalBlock(buffer, 0, 0);
                return BitConverter.ToString(sha.Hash).Replace("-", "").ToLowerInvariant();
            }
        }

        public SmartClip AddFile(string path, CancellationToken ct)
        {
            path = Local(path);
            using (var file = File.OpenRead(path))
            {
                string digest = HashFile(file, ct);
                var media = Media.FirstOrDefault(m => m.Sha256 == digest);
                if (media == null)
                {
                    var probe = Amk.Media.Inspect(path, ct);
                    if (probe.W < 1 || probe.H < 1 || !(probe.Duration > 0))
                        throw new InvalidDataException("O arquivo precisa conter vídeo com duração conhecida.");
                    media = new SmartMedia { Id = Guid.NewGuid().ToString("N"), Path = path, Sha256 = digest,
                        DurationTicks = ToTicks(probe.Duration), Width = probe.W, Height = probe.H, Fps = probe.Fps,
                        VideoStart = probe.VStart, AudioStart = probe.AStart, HasAudio = !string.IsNullOrEmpty(probe.Aud) };
                    Media.Add(media);
                }
                else if (!File.Exists(media.Path)) media.Path = path;
                return AddClip(media.Id);
            }
        }

        public SmartClip AddClip(string mediaId)
        {
            var media = Media.Single(m => m.Id == mediaId);
            var clip = new SmartClip { Id = Guid.NewGuid().ToString("N"), MediaId = media.Id, OutTicks = media.DurationTicks };
            Clips.Add(clip);
            return clip;
        }

        public void SetMusic(string path, CancellationToken ct)
        {
            if (string.IsNullOrEmpty(path)) { MusicPath = MusicHash = MusicRelativePath = null; MusicStartTicks = MusicDurationTicks = 0; return; }
            path = Local(path);
            using (var file = File.OpenRead(path))
            {
                var probe = Amk.Media.Inspect(path, ct);
                if (string.IsNullOrEmpty(probe.Aud) || !(probe.Audio > 0))
                    throw new InvalidDataException("Escolha um arquivo com uma faixa de áudio.");
                string digest = HashFile(file, ct);
                MusicDurationTicks = ToTicks(probe.Audio);
                MusicPath = path; MusicHash = digest; MusicRelativePath = null; MusicStartTicks = 0;
            }
        }

        public void Relink(string mediaId, string path, CancellationToken ct)
        {
            var media = Media.Single(m => m.Id == mediaId);
            path = Local(path);
            Verify(path, media.Sha256, ct);
            media.Path = path;
        }

        internal static void Verify(string path, string digest, CancellationToken ct)
        {
            using (var file = File.OpenRead(Local(path)))
                if (!string.Equals(HashFile(file, ct), digest, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException("O conteúdo de " + Path.GetFileName(path) + " mudou. Localize a mídia original.");
        }

        public void VerifySources(CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            Validate();
            var used = new HashSet<string>(Clips.Select(c => c.MediaId));
            foreach (var media in Media.Where(m => used.Contains(m.Id))) Verify(media.Path, media.Sha256, ct);
            if (AudioMode == "music" || AudioMode == "mix") Verify(MusicPath, MusicHash, ct);
        }

        public void MoveClip(string id, int newIndex)
        {
            if (newIndex < 0 || newIndex >= Clips.Count) throw new ArgumentOutOfRangeException("newIndex");
            var clip = Clips.Single(c => c.Id == id);
            Clips.Remove(clip); Clips.Insert(newIndex, clip);
        }

        public void TrimClip(string id, long inTicks, long outTicks)
        {
            var clip = Clips.Single(c => c.Id == id);
            if (inTicks < 0 || outTicks <= inTicks || outTicks > Media.Single(m => m.Id == clip.MediaId).DurationTicks)
                throw new InvalidDataException("Confira o início e o fim do recorte.");
            clip.InTicks = inTicks; clip.OutTicks = outTicks;
        }

        public void RemoveClip(string id)
        {
            var clip = Clips.Single(c => c.Id == id);
            Clips.Remove(clip);
        }

        public void MoveClipKeepingTransitions(string id, int newIndex)
        {
            ChangeAdjacency(() => MoveClip(id, newIndex));
        }

        public void RemoveClipKeepingTransitions(string id)
        {
            ChangeAdjacency(() => RemoveClip(id));
        }

        void ChangeAdjacency(Action edit)
        {
            var originalOrder = Clips.ToArray();
            var predecessors = originalOrder.Select((clip, index) => new {
                Clip = clip, Predecessor = index == 0 ? null : originalOrder[index - 1]
            }).ToDictionary(item => item.Clip, item => item.Predecessor);
            var changed = new Dictionary<SmartClip, Tuple<string, long>>();
            try
            {
                edit();
                for (int i = 0; i < Clips.Count; i++)
                {
                    var clip = Clips[i];
                    if (clip.DissolveTicks == 0 || predecessors[clip] == (i == 0 ? null : Clips[i - 1])) continue;
                    changed.Add(clip, Tuple.Create(clip.Transition, clip.DissolveTicks));
                    clip.Transition = SmartTransitions.Key(SmartTransitionKind.Dissolve);
                    clip.DissolveTicks = 0;
                }
                if (Clips.Count != 0) BuildPlan();
            }
            catch
            {
                foreach (var transition in changed)
                {
                    transition.Key.Transition = transition.Value.Item1;
                    transition.Key.DissolveTicks = transition.Value.Item2;
                }
                Clips.Clear();
                Clips.AddRange(originalOrder);
                throw;
            }
        }

        public SmartClip SplitClip(string id, long sourceTicks)
        {
            var left = Clips.Single(c => c.Id == id);
            if (sourceTicks <= left.InTicks || sourceTicks >= left.OutTicks)
                throw new InvalidDataException("Posicione a agulha dentro do clipe para dividir.");
            var json = Json();
            var right = json.Deserialize<SmartClip>(json.Serialize(left));
            right.Id = Guid.NewGuid().ToString("N");
            right.InTicks = sourceTicks;
            right.Transition = SmartTransitions.Key(SmartTransitionKind.Dissolve);
            right.DissolveTicks = right.FadeInTicks = 0;
            var markers = left.Markers;
            if (markers != null)
            {
                left.Markers = markers.Where(m => m.SourceTicks < sourceTicks).ToList();
                right.Markers.RemoveAll(m => m.SourceTicks < sourceTicks);
            }
            long end = left.OutTicks, fadeOut = left.FadeOutTicks;
            left.OutTicks = sourceTicks;
            left.FadeOutTicks = 0;
            int index = Clips.IndexOf(left) + 1;
            Clips.Insert(index, right);
            try { BuildPlan(); }
            catch
            {
                Clips.RemoveAt(index);
                left.OutTicks = end;
                left.FadeOutTicks = fadeOut;
                left.Markers = markers;
                throw;
            }
            return right;
        }

        public void SetTransition(string id, SmartTransitionKind kind, long ticks)
        {
            ValidateTransitionDuration(ticks);
            var clip = Clips.Single(c => c.Id == id);
            if (ticks != 0 && Clips.IndexOf(clip) == 0)
                throw new InvalidDataException("Selecione uma junção entre dois clipes.");
            string key = SmartTransitions.Key(ticks == 0 ? SmartTransitionKind.Dissolve : kind);
            string previousKey = clip.Transition;
            long previous = clip.DissolveTicks;
            clip.Transition = key;
            clip.DissolveTicks = ticks;
            try { BuildPlan(); }
            catch { clip.Transition = previousKey; clip.DissolveTicks = previous; throw; }
        }

        public void SetEdgeFade(string id, bool incoming, long ticks)
        {
            ValidateTransitionDuration(ticks);
            var clip = Clips.Single(c => c.Id == id);
            long previousIn = clip.FadeInTicks, previousOut = clip.FadeOutTicks;
            if (incoming) clip.FadeInTicks = ticks;
            else clip.FadeOutTicks = ticks;
            try { BuildPlan(); }
            catch { clip.FadeInTicks = previousIn; clip.FadeOutTicks = previousOut; throw; }
        }

        void ValidateTransitionDuration(long ticks)
        {
            SmartTransitions.ValidateDuration(ticks);
            if (ticks != 0 && Round((decimal)ticks * Fps / Tps) == 0)
                throw new InvalidDataException("Escolha uma duração de pelo menos um quadro.");
        }

        public void SetTarget(double? seconds)
        {
            if (seconds.HasValue) ToTicks(seconds.Value);
            var previous = TargetSeconds;
            TargetSeconds = seconds;
            try { if (Clips.Count != 0) BuildPlan(); }
            catch { TargetSeconds = previous; throw; }
        }

        static long ToTicks(double seconds)
        {
            if (!(seconds > 0) || double.IsInfinity(seconds) || seconds >= (double)long.MaxValue / Tps)
                throw new InvalidDataException("A duração deve ser positiva e finita.");
            return checked((long)Math.Round(seconds * Tps, MidpointRounding.AwayFromZero));
        }

        static long Round(decimal value) { return checked((long)decimal.Round(value, 0, MidpointRounding.AwayFromZero)); }

        void Validate()
        {
            Guid guid;
            if (Format != Signature || SchemaVersion != CurrentVersion || !Guid.TryParse(Id, out guid))
                throw new InvalidDataException("Formato ou versão de projeto incompatível.");
            if (Width < 2 || Height < 2 || Width > 8192 || Height > 8192 || Width % 2 != 0 || Height % 2 != 0 || Fps < 1 || Fps > 60)
                throw new InvalidDataException("Confira a resolução e a taxa de quadros da montagem.");
            if (!new[] { "original", "mute", "music", "mix" }.Contains(AudioMode) ||
                MusicVolume < 0 || MusicVolume > 200 || MusicStartTicks < 0 || MusicDurationTicks < 0)
                throw new InvalidDataException("Configuração de áudio inválida.");
            if (Media == null || Clips == null) throw new InvalidDataException("Lista de mídias ausente.");
            var sources = new Dictionary<string, SmartMedia>();
            foreach (var m in Media)
            {
                if (m == null || !Guid.TryParse(m.Id, out guid) || sources.ContainsKey(m.Id) || string.IsNullOrEmpty(m.Path) ||
                    !IsHash(m.Sha256) || m.DurationTicks <= 0 || m.Width < 1 || m.Height < 1)
                    throw new InvalidDataException("Referência de vídeo inválida.");
                sources.Add(m.Id, m);
            }
            var ids = new HashSet<string>();
            foreach (var c in Clips)
            {
                SmartMedia source;
                if (c == null || !Guid.TryParse(c.Id, out guid) || !ids.Add(c.Id) || c.MediaId == null || !sources.TryGetValue(c.MediaId, out source) ||
                    c.InTicks < 0 || c.OutTicks <= c.InTicks || c.OutTicks > source.DurationTicks ||
                    c.DissolveTicks < 0 || !SmartTransitions.ValidDuration(c.FadeInTicks) || !SmartTransitions.ValidDuration(c.FadeOutTicks) ||
                    c.Volume < 0 || c.Volume > 200) throw new InvalidDataException("Recorte ou transição inválidos.");
                if (c.Markers != null && c.Markers.Any(m => m == null || m.SourceTicks < 0 || m.SourceTicks > source.DurationTicks))
                    throw new InvalidDataException("Marcador fora da mídia de origem.");
                if (!new[] { "", "exterior", "interior", "produto", "detalhe", "outro" }.Contains(c.SceneRole) ||
                    !SmartTransitions.IsKnown(c.Transition))
                    throw new InvalidDataException("Categoria de cena ou transição desconhecida.");
            }
            if (TargetSeconds.HasValue) ToTicks(TargetSeconds.Value);
            if (!string.IsNullOrEmpty(MusicPath) && (!IsHash(MusicHash) || MusicDurationTicks <= 0 || MusicStartTicks >= MusicDurationTicks))
                throw new InvalidDataException("Referência da música inválida.");
        }

        static bool IsHash(string text)
        {
            return text != null && text.Length == 64 && text.All(Uri.IsHexDigit);
        }

        public List<SmartSpan> BuildPlan()
        {
            Validate();
            if (Clips.Count == 0) throw new InvalidDataException("Adicione pelo menos um vídeo.");
            var sources = Media.ToDictionary(m => m.Id);
            var plan = new List<SmartSpan>();
            decimal cumulative = 0;
            foreach (var clip in Clips)
            {
                if (clip.Edits != null && !clip.Edits.IsNeutral())
                    throw new InvalidDataException("Este projeto contém ajustes de clipe que exigem uma versão posterior da montagem.");
                long previous = Round(cumulative);
                cumulative += (decimal)(clip.OutTicks - clip.InTicks) * Fps / Tps;
                long frames = Round(cumulative) - previous;
                long overlap = plan.Count == 0 ? 0 : Round((decimal)clip.DissolveTicks * Fps / Tps);
                plan.Add(new SmartSpan { Clip = clip, Media = sources[clip.MediaId], Frames = frames, OverlapFrames = overlap,
                    FadeInFrames = Round((decimal)clip.FadeInTicks * Fps / Tps), FadeOutFrames = Round((decimal)clip.FadeOutTicks * Fps / Tps) });
            }
            var minimum = new long[plan.Count];
            for (int i = 0; i < plan.Count; i++)
            {
                var span = plan[i];
                long nextOverlap = i + 1 < plan.Count ? plan[i + 1].OverlapFrames : 0;
                if ((span.OverlapFrames != 0 && span.FadeInFrames != 0) || (nextOverlap != 0 && span.FadeOutFrames != 0))
                    throw new InvalidDataException("Esta borda já usa uma transição. Remova-a antes de aplicar outra.");
                minimum[i] = checked(1 + span.OverlapFrames + nextOverlap + span.FadeInFrames + span.FadeOutFrames);
                if (span.Frames < minimum[i]) throw new InvalidDataException("O clipe é curto demais para este recorte e suas transições.");
            }
            long total = plan.Sum(s => s.Frames), overlaps = plan.Sum(s => s.OverlapFrames);
            long wanted = TargetSeconds.HasValue ? Round((decimal)ToTicks(TargetSeconds.Value) * Fps / Tps) : total - overlaps;
            long floor = minimum.Sum(), capacity = total - floor;
            if (wanted <= 0 || wanted > total - overlaps || wanted < floor - overlaps)
                throw new InvalidDataException("A duração escolhida não cabe nos recortes e transições. Ajuste a duração ou os recortes.");
            long extra = wanted + overlaps - floor, cursor = 0, used = 0;
            decimal allocation = 0;
            for (int i = 0; i < plan.Count; i++)
            {
                var span = plan[i];
                allocation += (decimal)(span.Frames - minimum[i]) * extra;
                long next = capacity == 0 ? 0 : Round(allocation / capacity);
                span.Frames = minimum[i] + next - used;
                span.StartFrame = cursor - span.OverlapFrames;
                used = next; cursor = span.StartFrame + span.Frames;
            }
            return plan;
        }

        static string Relative(string dir, string path)
        {
            if (string.IsNullOrEmpty(path)) return null;
            var baseUri = new Uri(dir.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar);
            var rel = baseUri.MakeRelativeUri(new Uri(Local(path)));
            return rel.IsAbsoluteUri ? null : Uri.UnescapeDataString(rel.ToString()).Replace('/', Path.DirectorySeparatorChar);
        }

        static string Resolve(string dir, string absolute, string relative)
        {
            if (string.IsNullOrEmpty(relative) || Path.IsPathRooted(relative)) return absolute;
            string candidate = Local(Path.Combine(dir, relative));
            return File.Exists(candidate) || !File.Exists(absolute) ? candidate : absolute;
        }

        public void Save(string path)
        {
            Validate();
            path = Local(path);
            if (!string.Equals(Path.GetExtension(path), ".amksmart", StringComparison.OrdinalIgnoreCase) ||
                Media.Any(m => string.Equals(Local(m.Path), path, StringComparison.OrdinalIgnoreCase)) ||
                string.Equals(MusicPath, path, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("Escolha um arquivo de projeto com extensão .amksmart.");
            string dir = Path.GetDirectoryName(path), temp = Path.Combine(dir, Guid.NewGuid() + ".tmp");
            var snapshot = Clone();
            foreach (var media in snapshot.Media) media.RelativePath = Relative(dir, media.Path);
            snapshot.MusicRelativePath = Relative(dir, MusicPath);
            try
            {
                File.WriteAllText(temp, Json().Serialize(snapshot));
                if (File.Exists(path))
                {
                    if (Load(path).Id != Id) throw new IOException("Este nome já pertence a outro projeto.");
                    File.Replace(temp, path, null);
                }
                else File.Move(temp, path);
            }
            finally { if (File.Exists(temp)) File.Delete(temp); }
        }

        public static SmartProject Load(string path)
        {
            path = Local(path);
            if (new FileInfo(path).Length > 8 * 1024 * 1024) throw new InvalidDataException("Arquivo de projeto muito grande.");
            var project = Json().Deserialize<SmartProject>(File.ReadAllText(path));
            if (project == null) throw new InvalidDataException("Arquivo de projeto vazio.");
            if ((project.SchemaVersion == 1 || project.SchemaVersion == 2) && project.Format == Signature)
                project.SchemaVersion = CurrentVersion;
            project.Validate();
            string dir = Path.GetDirectoryName(path);
            foreach (var media in project.Media) media.Path = Resolve(dir, media.Path, media.RelativePath);
            project.MusicPath = Resolve(dir, project.MusicPath, project.MusicRelativePath);
            return project;
        }
    }
}
