using System;
using System.IO;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;

namespace Amk
{
    public class Clip
    {
        public string Name { get; set; }
        public double Start { get; set; }

        public override string ToString()
        {
            return Name + "   ·   " + TimeLabel(Start);
        }

        public static string TimeLabel(double s)
        {
            return string.Format("{0}:{1:00},{2:00}", (int)s / 60, (int)s % 60, (int)Math.Floor((s - Math.Floor(s)) * 100 + .001));
        }
    }

    public class Track
    {
        public string Id { get; set; }
        public string Name { get; set; }
        public string Filename { get; set; }
        public string ProcessedFile { get; set; }
        public double Start { get; set; }
        public double WindowMin { get; set; }
        public double WindowMax { get; set; }
        public double LastPreview { get; set; }
        public double EndStart { get; set; }
        public string Selection { get; set; }
        public List<Clip> Clips { get; set; }

        public Track()
        {
            Selection = "auto";
            Clips = new List<Clip>();
        }

        public override string ToString()
        {
            return Name;
        }
    }

    public class Library : PhotoAdjustments
    {
        public List<Track> Tracks { get; set; }
        public string Last { get; set; }
        public string Default { get; set; }
        public int Mode { get; set; }
        public int Volume { get; set; }
        public int Look { get; set; }
        public int FadeInMs { get; set; }
        public int FadeOutMs { get; set; }
        public List<EditPreset> Presets { get; set; }
        public string Folder { get; set; }
        public bool Contrast { get; set; }
        public bool HideTutorial { get; set; }
        public bool HideDevelopmentNotice { get; set; }
        public string OutputContainer { get; set; }
        public double? WorkspaceRailFraction { get; set; }
        public double? WorkspaceInspectorFraction { get; set; }
        public double? WorkspaceLayerFraction { get; set; }
        public bool WorkspaceInspectorVisible { get; set; }

        static double? WorkspaceFraction(double? value)
        {
            return value > 0 && value < 1 ? value : null;
        }

        public Library()
        {
            Tracks = new List<Track>();
            Presets = new List<EditPreset>();
            Mode = 1;
            Volume = 100;
            OutputContainer = "mp4";
            WorkspaceInspectorVisible = true;
        }

        internal static string Data = Path.Combine(Media.Home, "Dados");
        internal EditPreset CurrentEdit()
        {
            var edit = new EditPreset { Mode = Mode, Volume = Volume, Look = Look, FadeInMs = FadeInMs, FadeOutMs = FadeOutMs };
            CopyColorTo(edit);
            return edit;
        }

        internal void SetEdit(EditPreset value)
        {
            Mode = value.Mode;
            Volume = value.Volume;
            Look = value.Look;
            FadeInMs = value.FadeInMs;
            FadeOutMs = value.FadeOutMs;
            value.CopyColorTo(this);
        }

        void ReadPresets()
        {
            if (Look < 0 || Look > 2) Look = 0;
            if (!ValidColor()) new PhotoAdjustments().CopyColorTo(this);
            FadeInMs = Math.Max(0, Math.Min(2000, FadeInMs));
            FadeOutMs = Math.Max(0, Math.Min(2000, FadeOutMs));
            var valid = new List<EditPreset>();
            var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var entry in Presets ?? new List<EditPreset>())
            {
                if (entry == null) continue;
                try
                {
                    var item = entry.NamedCopy();
                    if (names.Add(item.Name)) valid.Add(item);
                }
                catch (ArgumentException) { }
            }
            Presets = valid;
        }
        internal static string AudioDir
        {
            get
            {
                return Path.Combine(Data, "Musicas");
            }
        }

        internal static string PathFor(Track t)
        {
            if (!string.IsNullOrEmpty(t.ProcessedFile))
            {
                string ready = Path.Combine(ReadyDir, Path.GetFileName(t.ProcessedFile));
                if (File.Exists(ready))
                    return ready;
            }
            return Path.Combine(AudioDir, Path.GetFileName(t.Filename));
        }

        internal static string Inbox { get { return Path.Combine(Data, "Músicas novas"); } }
        internal static string ReadyDir { get { return Path.Combine(Data, "Músicas processadas"); } }
        internal static string VideoInbox { get { return Path.Combine(Data, "Vídeos originais"); } }
        internal static string EditedReferences { get { return Path.Combine(Data, "Vídeos editados de referência"); } }

        internal static Library Load()
        {
            var watch = Stopwatch.StartNew();
            Directory.CreateDirectory(AudioDir);
            Directory.CreateDirectory(Inbox);
            Directory.CreateDirectory(ReadyDir);
            Directory.CreateDirectory(VideoInbox);
            Directory.CreateDirectory(EditedReferences);
            string path = Path.Combine(Data, "biblioteca.json");
            foreach (string source in new[]
            {
                path,
                path + ".bak"
            }

            )
                if (File.Exists(source))
                {
                    try
                    {
                        var state = new JavaScriptSerializer().Deserialize<Library>(File.ReadAllText(source));
                        if (state != null && state.Tracks != null)
                        {
                            state.Mode = Math.Max(0, Math.Min(2, state.Mode));
                            state.Volume = Math.Max(0, Math.Min(100, state.Volume));
                            state.WorkspaceRailFraction = WorkspaceFraction(state.WorkspaceRailFraction);
                            state.WorkspaceInspectorFraction = WorkspaceFraction(state.WorkspaceInspectorFraction);
                            state.WorkspaceLayerFraction = WorkspaceFraction(state.WorkspaceLayerFraction);
                            state.ReadPresets();
                            if (!Media.SupportedContainer(state.OutputContainer)) state.OutputContainer = "mp4";
                            Diagnostics.Event("library", "load", new Dictionary<string,object> { { "tracks", state.Tracks.Count }, { "fallback", source != path } }, watch.Elapsed.TotalMilliseconds);
                            return state;
                        }
                    }
                    catch (ArgumentException ex)
                    {
                        Diagnostics.Failure("library", "load", ex, new Dictionary<string,object> { { "fallback", source != path } }, watch.Elapsed.TotalMilliseconds);
                    }
                    catch (InvalidOperationException ex)
                    {
                        Diagnostics.Failure("library", "load", ex, new Dictionary<string,object> { { "fallback", source != path } }, watch.Elapsed.TotalMilliseconds);
                    }
                }

            Diagnostics.Event("library", "load", new Dictionary<string,object> { { "tracks", 0 }, { "fallback", File.Exists(path) } }, watch.Elapsed.TotalMilliseconds);
            return new Library();
        }

        internal void Save()
        {
            var watch = Stopwatch.StartNew();
            string dest = Path.Combine(Data, "biblioteca.json"), tmp = Path.Combine(Data, Guid.NewGuid() + ".tmp");
            try
            {
                File.WriteAllText(tmp, new JavaScriptSerializer().Serialize(this), new UTF8Encoding(false));
                if (File.Exists(dest))
                    File.Replace(tmp, dest, dest + ".bak");
                else
                    File.Move(tmp, dest);
                Diagnostics.Event("library", "save", new Dictionary<string,object> { { "tracks", Tracks.Count } }, watch.Elapsed.TotalMilliseconds);
            }
            catch (Exception ex) { Diagnostics.Failure("library", "save", ex, elapsedMs: watch.Elapsed.TotalMilliseconds); throw; }
            finally
            {
                if (File.Exists(tmp))
                    File.Delete(tmp);
            }
        }

        static string AudioId(Stream stream)
        {
            using (var sha = SHA256.Create())
                return BitConverter.ToString(sha.ComputeHash(stream)).Replace("-", "").ToLowerInvariant();
        }

        internal static FileStream OpenVerified(string path, Track track)
        {
            var stream = File.OpenRead(path);
            try
            {
                if (AudioId(stream) != track.Id)
                    throw new InvalidDataException("A música foi alterada. Escolha o arquivo novamente para sincronizar com a nova versão.");
                return stream;
            }
            catch
            {
                stream.Dispose();
                throw;
            }
        }

        static string ReadyPath(Track track, string source, string id)
        {
            string name = Path.GetFileName(track.Name);
            foreach (char invalid in Path.GetInvalidFileNameChars())
                name = name.Replace(invalid, '_');
            if (string.IsNullOrWhiteSpace(name))
                name = "Faixa";
            string ext = Path.GetExtension(source);
            for (int i = 0; ; i++)
            {
                string leaf = i == 0 && !string.IsNullOrEmpty(track.ProcessedFile)
                    ? Path.GetFileName(track.ProcessedFile)
                    : name + (i == 0 ? "" : " (" + (i + 1) + ")") + ext;
                string path = Path.Combine(ReadyDir, leaf);
                if (!File.Exists(path))
                    return path;
                if (string.Equals(Path.GetFullPath(source), path, StringComparison.OrdinalIgnoreCase))
                    return path;
                using (var existing = File.OpenRead(path))
                    if (AudioId(existing) == id)
                        return path;
            }
        }

        internal PreparedMusic Prepare(string source, Track expected, CancellationToken ct, Action<double> progress = null)
        {
            // Hold the source stable from identification through FFmpeg decoding and publication.
            using (var input = new FileStream(source, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                ct.ThrowIfCancellationRequested();
                string id = AudioId(input);
                if (expected != null && id != expected.Id)
                    throw new InvalidDataException("O conteúdo desta música mudou. Escolha o arquivo novamente para analisar a nova versão.");
                var known = Tracks.FirstOrDefault(t => t.Id == id);
                var track = known ?? new Track { Id = id, Name = Path.GetFileNameWithoutExtension(source),
                    Filename = id + Path.GetExtension(source).ToLowerInvariant() };
                bool reused;
                var music = MusicAnalysisCache.Open(source, id, ct, progress, out reused);
                ct.ThrowIfCancellationRequested();
                string ready = ReadyPath(track, source, id);
                if (!File.Exists(ready))
                    Media.Publish(source, ready);
                music.File = ready;
                string leaf = Path.GetFileName(ready);
                if (known == null || track.ProcessedFile != leaf)
                {
                    string previous = track.ProcessedFile;
                    track.ProcessedFile = leaf;
                    if (known == null)
                        Tracks.Add(track);
                    try { Save(); }
                    catch
                    {
                        track.ProcessedFile = previous;
                        if (known == null)
                            Tracks.Remove(track);
                        throw;
                    }
                }
                return new PreparedMusic { Track = track, Music = music, Reused = reused };
            }
        }
    }

    internal sealed class PreparedMusic
    {
        internal Track Track;
        internal Music Music;
        internal bool Reused;
    }
}
