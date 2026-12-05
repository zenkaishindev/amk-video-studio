using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Web.Script.Serialization;
using System.Windows.Media.Imaging;

namespace Amk
{
    internal sealed class DiagnosticIssue
    {
        public string Id, Module, Operation, Code, FirstUtc, LastUtc, Version, FirstVersion, Status, Package, PackagePath, Evidence;
        public int Count;
        public DiagnosticEntry LastEvent;
        public List<DiagnosticEntry> Previous;
        public Dictionary<string,object> Settings, Validation;
        public string SettingsUtc, ValidationUtc;
        public string ExecutableHash, Commit, FirstExecutableHash, FirstCommit;
        internal string StorageState;
    }

    internal sealed class DiagnosticEntry
    {
        public string Id, Utc, Session, Version, Module, Operation, Level, Code, ExceptionType, ToolMessage;
        public double? ElapsedMs;
        public Dictionary<string, object> Fields;
        public string[] Stack;
    }

    internal static class Diagnostics
    {
        const int LogLimit = 512 * 1024, LogCopies = 4, MaxActions = 24, MaxHistory = 128, MaxGroupBytes = 192 * 1024, MaxGroups = 512;
        static readonly object gate = new object();
        static readonly object diskGate = new object(), pendingGate = new object();
        static readonly Queue<DiagnosticEntry> pending = new Queue<DiagnosticEntry>();
        static bool writerScheduled;
        static readonly UTF8Encoding utf8 = new UTF8Encoding(false);
        static readonly string[] states = { "Pendentes", "Em investigação", "Corrigidos" };
        static readonly string[] folders = states.Concat(new[] { "Desempenho", "Renderização", "Beat Sync", "Interface", "Travamentos", "Testes de regressão", "Logs" }).ToArray();
        static readonly HashSet<string> modules = Words("app interface playback effects beat-sync montage render export downloads library settings projects dependencies hardware diagnostics assistant captions");
        static readonly HashSet<string> operations = Words("start stop open close load save change inspect analyze sync render validate export import download search refresh queue select add remove play pause seek preview cancel complete fail switch generate report configure update list move tool ffmpeg ffprobe python yt-dlp startup shutdown unhandled dispatcher task process encode decode remux publish restore fallback setup scan settings project audio video hardware dependency folder preset format timeline batch test regression smart-edit smart-thumbnail");
        static readonly HashSet<string> numeric = Words("width height fps duration durationSec audioSec videoSec frames count items selected queued position start end volume mode look brightness contrast saturation temperature blacks whites sharpness zoom panX panY resolution fadeInMs fadeOutMs exitCode hresult elapsedMs meanError maxError meanBeatMs maxBeatMs addedBlack addedFreezeFrames measuredCuts minSpeed maxSpeed blackFrames freezeFrames originalBlack events sourceStart sourceEnd bytes threads tracks freeBytes processed total progress");
        static readonly HashSet<string> flags = Words("gpu cpuOnly success validated valid cancelled hasAudio hasVideo fill enabled automatic playing batch fallback safeMode hasMusic hasKey portable contrastUI cached");
        static readonly HashSet<string> codecs = Words("h264 avc1 hevc h265 av1 vp8 vp9 mpeg4 libx264 h264_qsv h264_nvenc h264_amf aac mp3 flac opus vorbis pcm_s16le pcm_f32le");
        static readonly HashSet<string> containers = Words("mp4 mov mkv matroska webm");
        static readonly HashSet<string> profiles = Words("suave inteligente intenso auto manual");
        static readonly HashSet<string> results = Words("ok failed success cancelled pending valid invalid completed");
        static readonly HashSet<string> pages = Words("origin result home editor library downloads presets adjustments montage beat-sync assistant effects captions smart");
        static readonly Dictionary<string,HashSet<string>> symbols = new Dictionary<string,HashSet<string>> {
            {"tool",Words("ffmpeg ffprobe python yt-dlp")}, {"codec",codecs}, {"videoCodec",codecs}, {"audioCodec",codecs}, {"encoder",codecs},
            {"format",containers}, {"container",containers}, {"aspect",Words("original 16:9 9:16 4:5 1:1 21:9")},
            {"profile",profiles}, {"mode",profiles}, {"quality",Words("original auto manual")}, {"phase",Words("montage beat-sync render export playback")},
            {"status",results}, {"result",results}, {"backend",Words("cpu gpu qsv nvenc amf auto software hardware")}, {"view",pages}, {"page",pages}
        };
        static readonly string[][] toolMarkers = {
            new[] { "moov_missing", "moov atom not found" }, new[] { "invalid_media", "invalid data found when processing input" },
            new[] { "decoder", "error while decoding" }, new[] { "unknown_encoder", "unknown encoder" }, new[] { "unknown_decoder", "unknown decoder" },
            new[] { "hardware", "no capable devices found", "cannot load nvcuda", "error creating a mfx session", "device setup failed" },
            new[] { "disk_full", "no space left on device" }, new[] { "access_denied", "permission denied", "access is denied" },
            new[] { "not_found", "no such file or directory" }, new[] { "invalid_argument", "invalid argument" },
            new[] { "unsupported", "not supported" }, new[] { "truncated", "unexpected end of file", "end of file" }
        };
        static readonly HashSet<string> codes = new HashSet<string>(toolMarkers.Select(t => t[0]).Concat(new[] { "event", "exception", "dependency_missing", "io", "memory", "cancelled", "tool_failed", "user_report", "group_limit", "ui_stalled", "ui_recovered", "unexpected_exit", "render_interrupted", "ffmpeg_stalled", "memory_pressure" }));
        static readonly Queue<DiagnosticEntry> recent = new Queue<DiagnosticEntry>();
        static readonly Queue<DiagnosticEntry> breadcrumbs = new Queue<DiagnosticEntry>();
        static Dictionary<string,object> settings = new Dictionary<string,object>(), validation = new Dictionary<string,object>();
        static string root, preferred, version, commit, executableHash;
        static string settingsUtc, validationUtc;
        static bool enabled;
        public static readonly string SessionId = Guid.NewGuid().ToString("N");
        internal static string BuildVersion { get { return version; } }
        internal static string BuildExecutableHash { get { return executableHash; } }
        internal static string BuildCommit { get { return commit; } }
        public static string Root { get { return Volatile.Read(ref root) ?? ""; } }
        public static string StorageNotice { get; private set; }

        static HashSet<string> Words(string value) { return new HashSet<string>(value.Split(' '), StringComparer.Ordinal); }
        static string Allowed(HashSet<string> set, string value, string fallback) { return value != null && set.Contains(value) ? value : fallback; }
        static string Now() { return DateTimeOffset.UtcNow.ToString("o", CultureInfo.InvariantCulture); }
        static string Date(string s)
        {
            DateTimeOffset d;
            return s != null && DateTimeOffset.TryParseExact(s,"o", CultureInfo.InvariantCulture, DateTimeStyles.None,out d) ?
                d.ToUniversalTime().ToString("o", CultureInfo.InvariantCulture) : null;
        }
        static string Matched(string s, string pattern) { return s != null && s.Length <= 250 && Regex.IsMatch(s, pattern) ? s : null; }
        static string Hex(byte[] bytes) { return BitConverter.ToString(bytes).Replace("-","").ToLowerInvariant(); }
        static string Hash(string input) { using (var h = SHA256.Create()) return Hex(h.ComputeHash(utf8.GetBytes(input))); }
        static string Json(object o) { return new JavaScriptSerializer().Serialize(o); }
        static T Parse<T>(string s) { return new JavaScriptSerializer { MaxJsonLength = MaxGroupBytes, RecursionLimit = 16 }.Deserialize<T>(s); }
        static bool StorageError(Exception ex) { return ex is IOException || ex is UnauthorizedAccessException || ex is System.Security.SecurityException || ex is NotSupportedException || ex is ArgumentException; }

        static void BuildIdentity()
        {
            var assembly = typeof(Diagnostics).Assembly;
            version = assembly.GetName().Version.ToString();
            try
            {
                var fileVersion = FileVersionInfo.GetVersionInfo(assembly.Location).FileVersion;
                version = Matched(fileVersion, @"^\d+(\.\d+){1,3}$") ?? version;
                using (var s = File.OpenRead(assembly.Location)) using (var h = SHA256.Create()) executableHash = Hex(h.ComputeHash(s));
                var attributes = assembly.GetCustomAttributesData();
                foreach (var a in attributes)
                {
                    if (a.AttributeType.Name == "AssemblyMetadataAttribute" && a.ConstructorArguments.Count == 2 &&
                        (string)a.ConstructorArguments[0].Value == "GitCommit")
                        commit = Matched(a.ConstructorArguments[1].Value as string, "^[0-9a-fA-F]{40}([0-9a-fA-F]{24})?$");
                }
                var info = (AssemblyInformationalVersionAttribute)Attribute.GetCustomAttribute(assembly, typeof(AssemblyInformationalVersionAttribute));
                if (commit == null && info != null)
                {
                    var tag = Regex.Match(info.InformationalVersion, @"\+g?([a-f0-9]{40}(?:[a-f0-9]{24})?)(?:$|\.)", RegexOptions.IgnoreCase);
                    if (tag.Success) commit = tag.Groups[1].Value;
                }
            }
            catch (Exception ex) { if (!StorageError(ex)) throw; }
        }

        static string Portable()
        {
            string app = AppDomain.CurrentDomain.BaseDirectory;
            if (app.StartsWith(@"\\",StringComparison.Ordinal) || new DriveInfo(Path.GetPathRoot(app)).DriveType==DriveType.Network)
                return app;
            return app;
        }
        static IEnumerable<string> Candidates()
        {
            if (!string.IsNullOrWhiteSpace(preferred)) yield return preferred;
            yield return Portable();
            yield return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"AMK Beat Sync");
            yield return Path.Combine(Path.GetTempPath(),"AMK Beat Sync");
        }
        static void Local(string path)
        {
            string full = Path.GetFullPath(path);
            if (full.StartsWith(@"\\", StringComparison.Ordinal) || new DriveInfo(Path.GetPathRoot(full)).DriveType == DriveType.Network)
                throw new IOException("Escolha um diretório local para os diagnósticos.");
            for (var p = new DirectoryInfo(full); p != null; p = p.Parent)
            {
                try
                {
                    if ((File.GetAttributes(p.FullName) & FileAttributes.ReparsePoint) != 0)
                        throw new IOException("O diretório de diagnósticos precisa ser uma pasta local direta.");
                }
                catch (FileNotFoundException) { }
                catch (DirectoryNotFoundException) { }
            }
        }
        static string Prepare(string project)
        {
            string dest = Path.Combine(Path.GetFullPath(project),"DIAGNOSTICOS_CODEX");
            Local(dest);
            foreach (string folder in folders)
            {
                string path = Path.Combine(dest,folder);
                Local(path);
                Directory.CreateDirectory(path);
            }
            string probe = Path.Combine(dest, Guid.NewGuid().ToString("N")+".tmp");
            using (var s = new FileStream(probe, FileMode.CreateNew, FileAccess.Write, FileShare.None, 1, FileOptions.DeleteOnClose))
                s.WriteByte(1);
            return dest;
        }
        public static void Initialize(string projectDirectory = null)
        {
            lock (gate)
            lock (diskGate)
            {
                Flush();
                if (!enabled) IdentifySession();
                enabled = true;
                preferred = projectDirectory;
                root = null;
                ChooseRoot(null);
            }
        }
        static void IdentifySession()
        {
            BuildIdentity();
            AppDomain.CurrentDomain.ProcessExit += (s,e) => Flush();
        }
        static void ChooseRoot(HashSet<string> failed)
        {
            root = null;
            foreach (string candidate in Candidates().Distinct(StringComparer.OrdinalIgnoreCase))
            {
                try
                {
                    string path = Path.Combine(Path.GetFullPath(candidate), "DIAGNOSTICOS_CODEX");
                    if (failed != null && failed.Contains(path)) continue;
                    Local(candidate);
                    if (candidate==preferred && !Directory.Exists(candidate)) continue;
                    root = Prepare(candidate);
                    StorageNotice = failed != null || (preferred != null && !string.Equals(candidate, preferred, StringComparison.OrdinalIgnoreCase)) ?
                        "Os diagnósticos estão em uma pasta local alternativa." : null;
                    return;
                }
                catch (Exception ex) { if (!StorageError(ex)) throw; }
            }
            StorageNotice = "Sem pasta gravável. Os acontecimentos recentes estão em memória nesta sessão.";
        }
        public static void UseProject(string projectDirectory)
        {
            if (string.IsNullOrWhiteSpace(projectDirectory)) throw new IOException("Escolha uma pasta de projeto local existente.");
            Local(projectDirectory);
            if (!Directory.Exists(projectDirectory))
                throw new IOException("Escolha uma pasta de projeto local existente.");
            lock (gate)
            lock (diskGate)
            {
                Flush();
                if (!enabled) IdentifySession();
                string ready = Prepare(projectDirectory);
                preferred = Path.GetFullPath(projectDirectory);
                root = ready; enabled = true; StorageNotice = null;
            }
        }
        static T Store<T>(Func<string,T> action)
        {
            lock (diskGate) return WriteStore(action);
        }
        static T WriteStore<T>(Func<string,T> action)
        {
            if (root == null) ChooseRoot(null);
            var failed = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            while (root != null && failed.Add(root))
            {
                string target = root;
                try
                {
                    using (var mutex = new Mutex(false, @"Local\AMK-Diagnosticos-" + Hash(target.ToUpperInvariant()).Substring(0,24)))
                    {
                        bool acquired;
                        try { acquired = mutex.WaitOne(TimeSpan.FromSeconds(3)); }
                        catch (AbandonedMutexException) { acquired = true; }
                        if (!acquired) throw new IOException("A pasta de diagnósticos está ocupada.");
                        try { return action(target); }
                        finally { mutex.ReleaseMutex(); }
                    }
                }
                catch (Exception ex)
                {
                    if (!StorageError(ex)) throw;
                    ChooseRoot(failed);
                }
            }
            throw new IOException("Não foi possível gravar na pasta de diagnósticos. Escolha outra pasta local.");
        }

        static bool Number(object v)
        {
            return v is int || v is long || v is double || v is decimal || v is float || v is short || v is uint || v is byte;
        }
        static bool ValidNumber(string key,double value)
        {
            if (double.IsNaN(value) || double.IsInfinity(value)) return false;
            switch (key)
            {
                case "width": case "height": return value>=1 && value<=65535;
                case "exitCode": case "hresult": return value>=int.MinValue && value<=int.MaxValue;
                case "mode": case "look": return value>=0 && value<=2;
                case "fps": return value>=0 && value<=240;
                case "zoom": return value>=1 && value<=3;
                case "panX": case "panY": return value>=-1 && value<=1;
                case "volume": case "sharpness": return value>=0 && value<=100;
                case "contrast": case "brightness": case "temperature": case "saturation": case "blacks": case "whites":
                    return Math.Abs(value)<=100;
                case "fadeInMs": case "fadeOutMs": return value>=0 && value<=2000;
                case "resolution": return value==0 || value==720 || value==1080;
                default: return value>=0 && value<=1e15;
            }
        }
        static Dictionary<string,object> Fields(IDictionary<string,object> input)
        {
            var safe = new Dictionary<string,object>();
            if (input == null) return safe;
            foreach (var pair in input)
            {
                HashSet<string> known;
                if (numeric.Contains(pair.Key) && Number(pair.Value))
                {
                    double n = Convert.ToDouble(pair.Value,CultureInfo.InvariantCulture);
                    if (ValidNumber(pair.Key,n)) safe[pair.Key] = pair.Value;
                }
                else if (flags.Contains(pair.Key) && pair.Value is bool) safe[pair.Key] = pair.Value;
                else if (pair.Value is string && symbols.TryGetValue(pair.Key,out known) && known.Contains((string)pair.Value)) safe[pair.Key] = pair.Value;
            }
            return safe;
        }
        static bool KnownAssembly(Assembly assembly)
        {
            return assembly==typeof(Diagnostics).Assembly || assembly==typeof(object).Assembly || (assembly.GlobalAssemblyCache &&
                new[] {"b77a5c561934e089","b03f5f7f11d50a3a","31bf3856ad364e35"}.Contains(Hex(assembly.GetName().GetPublicKeyToken()??new byte[0])));
        }
        static Type KnownType(string name)
        {
            if (Matched(name,@"^(Amk|System)\.[\w.+<>`]{1,170}$")==null) return null;
            foreach (var a in AppDomain.CurrentDomain.GetAssemblies())
            {
                if (!KnownAssembly(a)) continue;
                var t=a.GetType(name,false);
                if (t!=null) return t;
            }
            return null;
        }
        static string KnownFrame(string frame)
        {
            if (Matched(frame,@"^(Amk|System)\.[\w.+<>`]{1,170}$")==null) return null;
            int split=frame.LastIndexOf('.');
            string method=frame.Substring(split+1);
            if (method=="ctor" || method=="cctor") split--;
            Type type=KnownType(frame.Substring(0,split));
            if(type==null) return null;
            const BindingFlags all=BindingFlags.DeclaredOnly|BindingFlags.Instance|BindingFlags.Static|BindingFlags.Public|BindingFlags.NonPublic;
            return type.GetMember(frame.Substring(split+1),all).Length>0 ? frame : null;
        }
        static string[] Stack(Exception error)
        {
            return (new StackTrace(error,false).GetFrames() ?? new StackFrame[0]).Select(f => f.GetMethod())
                .Where(m => m != null && m.DeclaringType != null &&
                    KnownAssembly(m.DeclaringType.Assembly))
                .Select(m => m.DeclaringType.FullName + "." + m.Name)
                .Select(s => Matched(s, @"^(Amk|System)\.[\w.+<>`]{1,170}$")).Where(s => s != null).Take(14).ToArray();
        }
        static string KnownToolMessage(string text,out string message)
        {
            message=null;
            if (!string.IsNullOrEmpty(text))
                foreach (var marker in toolMarkers)
                {
                    message=marker.Skip(1).FirstOrDefault(s => text.IndexOf(s,StringComparison.OrdinalIgnoreCase) >= 0);
                    if (message!=null) return marker[0];
                }
            return null;
        }
        static DiagnosticEntry Entry(string module,string operation,IDictionary<string,object> data,double? elapsed)
        {
            return new DiagnosticEntry { Id=Guid.NewGuid().ToString("N"), Utc=Now(), Session=SessionId, Version=version, Module=Allowed(modules,module,"app"),
                Operation=Allowed(operations,operation,"process"), Level="info", Code="event", Fields=Fields(data),
                ElapsedMs=elapsed.HasValue && elapsed.Value >= 0 && elapsed.Value <= 1e12 ? elapsed : null, Stack=new string[0] };
        }
        static void Add(Queue<DiagnosticEntry> queue, DiagnosticEntry item, int max)
        {
            if (queue.Count >= max) queue.Dequeue();
            queue.Enqueue(item);
        }

        public static void Event(string module,string operation, IDictionary<string,object> fields=null,double? elapsedMs=null)
        {
            lock (gate) { if (enabled) Record(Entry(module,operation,fields,elapsedMs)); }
        }
        public static void Failure(string module,string operation, Exception error, IDictionary<string,object> fields=null,double? elapsedMs=null)
        {
            lock (gate)
            {
                if (!enabled || error == null) return;
                var e = Entry(module,operation,fields,elapsedMs);
                e.Level="error";
                string matched;
                e.Code=KnownToolMessage(error.Message,out matched) ?? (error is FileNotFoundException ? (e.Module=="dependencies" ? "dependency_missing" : "not_found") : error is UnauthorizedAccessException ? "access_denied" :
                    error is IOException ? "io" : error is OutOfMemoryException ? "memory" : error is OperationCanceledException ? "cancelled" : "exception");
                e.ExceptionType=KnownAssembly(error.GetType().Assembly) && KnownType(error.GetType().FullName)!=null ?
                    error.GetType().FullName : "System.Exception";
                e.Fields["hresult"]=error.HResult;
                e.Stack=Stack(error);
                Record(e);
            }
        }
        public static void Tool(string tool,int exitCode,double elapsedMs,string stderr=null)
        {
            lock (gate)
            {
                if (!enabled) return;
                var e=Entry("dependencies",tool,new Dictionary<string,object> {{"tool",tool},{"exitCode",exitCode}},elapsedMs);
                string phrase;
                string code=KnownToolMessage(stderr,out phrase);
                e.ToolMessage=phrase;
                if (exitCode != 0) { e.Level="error"; e.Code=code ?? "tool_failed"; }
                Record(e);
            }
        }
        public static void SetSettings(IDictionary<string,object> fields) { lock(gate) { settings=Fields(fields); settingsUtc=Now(); } }
        public static void SetValidation(IDictionary<string,object> fields) { lock(gate) { validation=Fields(fields); validationUtc=Now(); } }

        internal static void ResourceWarning(string code)
        {
            if (code!="ffmpeg_stalled" && code!="memory_pressure") return;
            lock(gate)
            {
                if (!enabled) return;
                var e=Entry(code=="memory_pressure" ? "hardware":"render","inspect",null,null);
                e.Level="error"; e.Code=code;
                Record(e);
            }
        }

        internal static bool RecordWatch(WatchNotice notice)
        {
            lock(gate)
            {
                if (!enabled || !codes.Contains(notice.Kind)) return false;
                var e=Entry(notice.Kind=="render_interrupted" ? "render" : "interface",
                    notice.Kind=="unexpected_exit" ? "shutdown" : "process",null,notice.DurationMs);
                e.Id=Hash(notice.Id).Substring(0,32);
                e.Utc=notice.Utc.ToUniversalTime().ToString("o",CultureInfo.InvariantCulture);
                e.Code=notice.Kind;
                if (Matched(notice.Session,"^[0-9a-f]{32}$")!=null) e.Session=notice.Session;
                e.Version=Matched(notice.Version,@"^\d+(\.\d+){1,3}$");
                if (notice.Kind=="ui_recovered")
                {
                    Add(recent,e,MaxHistory);
                    try { return Store(dest=>{ Log(dest,Json(e)+"\n"); return true; }); }
                    catch(Exception ex) { if (!StorageError(ex)) throw; return false; }
                }
                e.Level="error";
                return Record(e,notice);
            }
        }

        internal static void ImportWatchNotices()
        {
            foreach (var notice in SessionWatchdog.Pending())
                if (RecordWatch(notice)) SessionWatchdog.Acknowledge(notice.Id);
        }

        static bool Record(DiagnosticEntry e,WatchNotice notice=null)
        {
            Add(recent,e,MaxHistory);
            var previous = e.Level=="error" ? breadcrumbs.Where(action=>action.Session==e.Session).ToList() : null;
            // Subprocess successes remain in JSONL. Repeated thumbnail/monitor reads should
            // not displace the operator's last selections from the short breadcrumb history.
            if(e.Module!="dependencies" || e.Level=="error") Add(breadcrumbs,e,MaxActions);
            if (e.Level!="error")
            {
                bool full;
                lock (pendingGate)
                {
                    pending.Enqueue(e);
                    full=pending.Count>=128;
                    if (!writerScheduled)
                    {
                        writerScheduled=true;
                        ThreadPool.QueueUserWorkItem(_=>{
                            Thread.Sleep(35);
                            for (;;)
                            {
                                Flush();
                                lock(pendingGate)
                                {
                                    if(pending.Count!=0) continue;
                                    writerScheduled=false;
                                    return;
                                }
                            }
                        });
                    }
                }
                if(full || (e.Module=="app" && e.Operation=="shutdown")) Flush();
                return true;
            }
            Flush();
            try
            {
                return Store(dest => {
                    if (e.Level == "error")
                    {
                        object exit, hresult;
                        e.Fields.TryGetValue("exitCode",out exit);
                        e.Fields.TryGetValue("hresult",out hresult);
                        string site=e.Stack.FirstOrDefault(s=>s.StartsWith("Amk.",StringComparison.Ordinal))??e.Stack.FirstOrDefault();
                        string id = "D-" + Hash(string.Join("|",e.Module,e.Operation,e.Code,e.ExceptionType,site,exit,hresult)).Substring(0,24);
                        var errorEntry=e;
                        var issue = Find(dest,id);
                        if (issue!=null && issue.LastEvent!=null && issue.LastEvent.Id==e.Id) return true;
                        if (issue==null && FullQueue(dest))
                        {
                            id="D-"+Hash("grupos-excedidos").Substring(0,24);
                            errorEntry=Entry("diagnostics","queue",null,null);
                            errorEntry.Utc=e.Utc; errorEntry.Level="error"; errorEntry.Code="group_limit";
                            issue=Find(dest,id);
                        }
                        string originHash=notice==null ? executableHash : Matched(notice.ExecutableHash,"^[0-9a-f]{64}$");
                        string originCommit=notice==null ? commit : Matched(notice.Commit,"^[0-9a-f]{40}$");
                        if (issue==null)
                        {
                            issue=NewIssue(id,errorEntry);
                            issue.FirstExecutableHash=originHash; issue.FirstCommit=originCommit;
                        }
                        string prior = issue.StorageState ?? issue.Status;
                        issue.Count = Math.Min(int.MaxValue - 1,issue.Count) + 1;
                        if (string.CompareOrdinal(e.Utc,issue.FirstUtc)<0)
                        {
                            issue.FirstUtc=e.Utc; issue.FirstVersion=e.Version;
                            issue.FirstExecutableHash=originHash; issue.FirstCommit=originCommit;
                        }
                        // Processes timestamp events before they acquire the shared write lock.
                        if (string.CompareOrdinal(e.Utc,issue.LastUtc)>=0)
                        {
                            issue.LastUtc=e.Utc; issue.Version=e.Version; issue.LastEvent=errorEntry;
                            issue.Previous=errorEntry==e ? previous : previous.Skip(Math.Max(0,previous.Count-MaxActions+1)).Concat(new[] {e}).ToList();
                            Snapshot(issue);
                            issue.ExecutableHash=originHash; issue.Commit=originCommit;
                            if (e.Session!=SessionId)
                            {
                                issue.Settings=new Dictionary<string,object>(); issue.Validation=new Dictionary<string,object>();
                                issue.SettingsUtc=null; issue.ValidationUtc=null;
                            }
                        }
                        if (issue.Status=="Corrigidos") { issue.Status="Pendentes"; issue.Evidence=null; }
                        Save(dest,issue,prior);
                    }
                    Log(dest,Json(e)+"\n");
                    return true;
                });
            }
            catch (Exception ex) { if (!StorageError(ex)) throw; return false; }
        }
        // The common event path only adds a breadcrumb and a bounded in-memory entry. Failures,
        // directory switches, snapshots and a normal process exit synchronously drain the queue.
        public static void Flush()
        {
            lock(diskGate)
            {
                DiagnosticEntry[] batch;
                lock(pendingGate)
                {
                    if(pending.Count==0) return;
                    batch=pending.ToArray();
                    pending.Clear();
                }
                try
                {
                    WriteStore(dest=>{
                        var lines=new StringBuilder();
                        foreach (var entry in batch)
                        {
                            lines.Append(Json(entry)).Append('\n');
                            if(lines.Length>=32768) { Log(dest,lines.ToString()); lines.Clear(); }
                        }
                        if(lines.Length!=0) Log(dest,lines.ToString());
                        return true;
                    });
                }
                catch(Exception ex) { if(!StorageError(ex)) throw; }
            }
        }
        static void Log(string dest,string line)
        {
            var dir=Path.Combine(dest,"Logs");
            Local(dir);
            string active=Path.Combine(dir,"eventos.jsonl");
            Local(active);
            if (File.Exists(active) && new FileInfo(active).Length + utf8.GetByteCount(line) > LogLimit)
            {
                for (int i=LogCopies-1;i>=1;i--)
                {
                    string from=i==1 ? active : Path.Combine(dir,"eventos."+ (i-1) +".jsonl");
                    string to=Path.Combine(dir,"eventos."+i+".jsonl");
                    Local(from); Local(to);
                    if (File.Exists(to)) File.Delete(to);
                    if (File.Exists(from)) File.Move(from,to);
                }
            }
            using (var stream=new FileStream(active,FileMode.OpenOrCreate,FileAccess.ReadWrite,FileShare.Read))
            {
                long end=stream.Length;
                if (end>0)
                {
                    stream.Position=end-1;
                    if (stream.ReadByte()!='\n')
                    {
                        // Remove only the incomplete tail of an interrupted append.
                        var block=new byte[1024];
                        long complete=0;
                        while(end>0 && complete==0)
                        {
                            int n=(int)Math.Min(end,block.Length);
                            end-=n;
                            stream.Position=end;
                            int read=stream.Read(block,0,n);
                            int i=Array.LastIndexOf(block,(byte)'\n',read-1,read);
                            if(i>=0) complete=end+i+1;
                        }
                        stream.SetLength(complete);
                    }
                }
                stream.Position=stream.Length;
                byte[] bytes=utf8.GetBytes(line);
                stream.Write(bytes,0,bytes.Length);
            }
        }
        static DiagnosticIssue NewIssue(string id,DiagnosticEntry e)
        {
            return new DiagnosticIssue { Id=id,Module=e.Module,Operation=e.Operation,Code=e.Code,FirstUtc=e.Utc,LastUtc=e.Utc,
                Version=e.Version,FirstVersion=e.Version,FirstExecutableHash=executableHash,FirstCommit=commit,
                Status="Pendentes",Count=0,LastEvent=e,Previous=new List<DiagnosticEntry>() };
        }
        static void Snapshot(DiagnosticIssue issue)
        {
            issue.Settings=Fields(settings); issue.Validation=Fields(validation);
            issue.SettingsUtc=settingsUtc; issue.ValidationUtc=validationUtc;
            issue.ExecutableHash=executableHash; issue.Commit=commit;
        }
        static string IssueFile(string dest,DiagnosticIssue item) { return Path.Combine(dest,item.Status,item.Id+".json"); }
        [DllImport("kernel32.dll", CharSet=CharSet.Unicode, SetLastError=true)]
        static extern bool MoveFileEx(string from,string to,uint flags);
        static void WriteJson(string path,object data)
        {
            Local(path);
            string temp=Path.Combine(Path.GetDirectoryName(path), Guid.NewGuid().ToString("N")+".tmp");
            try
            {
                File.WriteAllText(temp,Json(data),utf8);
                if (!MoveFileEx(temp,path,1|8)) throw new IOException("Não foi possível publicar o registro da fila.",
                    new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error()));
            }
            finally { if (File.Exists(temp)) File.Delete(temp); }
        }
        static string Category(DiagnosticIssue item)
        {
            if(item.Module=="interface" && item.Operation=="dispatcher") return "Travamentos";
            switch (item.Module)
            {
                case "render": case "montage": case "export": return "Renderização";
                case "beat-sync": return "Beat Sync";
                case "interface": case "playback": case "effects": return "Interface";
                case "hardware": return "Desempenho";
                case "app": return item.Operation=="unhandled" || item.Operation=="dispatcher" ? "Travamentos" : null;
                case "diagnostics": return item.Operation=="test" || item.Operation=="regression" ? "Testes de regressão" : null;
                default: return null;
            }
        }
        static void Save(string dest,DiagnosticIssue item,string prior=null)
        {
            // The state directory is authoritative. Replace the previous record with its new content,
            // then move it in one filesystem operation so a crash cannot duplicate a group's count.
            item.PackagePath=null;
            string final=IssueFile(dest,item);
            string from=prior==null ? final : Path.Combine(dest,prior,item.Id+".json");
            WriteJson(from,item);
            if (from!=final)
            {
                Local(final);
                if (!MoveFileEx(from,final,8)) throw new IOException("Não foi possível mover o registro da investigação.",
                    new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error()));
                foreach (string previous in Directory.EnumerateFiles(Path.GetDirectoryName(from),"AMK-"+item.Id+"-*.zip"))
                {
                    string name=Path.GetFileName(previous);
                    if(Matched(name,"^AMK-D-[0-9a-f]{24}-[0-9a-f]{32}\\.zip$")==null) continue;
                    Local(previous);
                    string moved=Path.Combine(dest,item.Status,name);
                    Local(moved);
                    if(!File.Exists(moved)) File.Move(previous,moved);
                }
            }
            string category=Category(item);
            if(category!=null)
            {
                // Category files point to the canonical local record. They do not duplicate archives.
                WriteJson(Path.Combine(dest,category,item.Id+".json"),new { id=item.Id,estado=item.Status,grupo=item.Status+"/"+item.Id+".json" });
            }
        }
        public static void UpdateStatus(string id,string status,string evidence)
        {
            if (!states.Contains(status)) throw new ArgumentException("Escolha um estado válido para a investigação.");
            string safe=UserText(evidence);
            if(status=="Corrigidos" && string.IsNullOrWhiteSpace(safe.Replace("[linha com dado privado omitida]","")))
                throw new ArgumentException("Registre a evidência local da correção antes de concluir a investigação.");
            lock(gate)
            {
                Store(dest=>{
                    var item=Find(dest,id);
                    if(item==null) throw new InvalidOperationException("O grupo não está na fila.");
                    string prior=item.StorageState ?? item.Status;
                    item.Status=status; item.Evidence=safe;
                    Save(dest,item,prior);
                    return true;
                });
            }
        }
        static DiagnosticEntry SafeEntry(DiagnosticEntry r)
        {
            if (r==null || Date(r.Utc)==null || Matched(r.Session,"^[0-9a-f]{32}$")==null) return null;
            var e=Entry(r.Module,r.Operation,r.Fields,r.ElapsedMs);
            e.Id=Matched(r.Id,"^[0-9a-f]{32}$") ?? Hash(string.Join("|",r.Session,r.Utc,e.Module,e.Operation)).Substring(0,32);
            e.Utc=Date(r.Utc); e.Session=r.Session; e.Version=Matched(r.Version,@"^\d+(\.\d+){1,3}$");
            e.Level=r.Level=="error" ? "error" : "info"; e.Code=Allowed(codes,r.Code,"event");
            e.ToolMessage=toolMarkers.Any(m=>m.Skip(1).Contains(r.ToolMessage)) ? r.ToolMessage : null;
            var type=KnownType(r.ExceptionType);
            e.ExceptionType=type!=null && typeof(Exception).IsAssignableFrom(type) ? type.FullName : null;
            e.Stack=(r.Stack??new string[0]).Take(14).Select(KnownFrame).Where(s=>s!=null).ToArray();
            return e;
        }
        static DiagnosticIssue Read(string dest,string status,string id)
        {
            if (Matched(id,"^D-[0-9a-f]{24}$")==null || !states.Contains(status)) return null;
            string path=Path.Combine(dest,status,id+".json");
            Local(path);
            if (!File.Exists(path) || new FileInfo(path).Length>MaxGroupBytes) return null;
            DiagnosticIssue raw;
            try { raw=Parse<DiagnosticIssue>(File.ReadAllText(path,utf8)); }
            catch (ArgumentException) { return null; }
            catch (InvalidOperationException) { return null; }
            if (raw==null || raw.Id!=id || Date(raw.FirstUtc)==null || Date(raw.LastUtc)==null || raw.Count < 1) return null;
            var ev=SafeEntry(raw.LastEvent);
            if (ev==null) return null;
            var item=NewIssue(id,ev);
            item.Status=status; item.Count=raw.Count; item.FirstUtc=Date(raw.FirstUtc); item.LastUtc=Date(raw.LastUtc);
            item.Evidence=UserText(raw.Evidence);
            item.StorageState=status;
            if(status=="Corrigidos" && string.IsNullOrWhiteSpace(item.Evidence.Replace("[linha com dado privado omitida]","")))
                item.Status="Em investigação";
            item.FirstVersion=Matched(raw.FirstVersion,@"^\d+(\.\d+){1,3}$");
            item.Previous=(raw.Previous??new List<DiagnosticEntry>()).Select(SafeEntry).Where(e=>e!=null).Take(MaxActions).ToList();
            item.Settings=Fields(raw.Settings); item.Validation=Fields(raw.Validation); item.SettingsUtc=Date(raw.SettingsUtc); item.ValidationUtc=Date(raw.ValidationUtc);
            item.ExecutableHash=Matched(raw.ExecutableHash,"^[0-9a-f]{64}$");
            item.Commit=Matched(raw.Commit,"^[0-9a-fA-F]{40}([0-9a-fA-F]{24})?$");
            item.FirstExecutableHash=Matched(raw.FirstExecutableHash,"^[0-9a-f]{64}$");
            item.FirstCommit=Matched(raw.FirstCommit,"^[0-9a-fA-F]{40}([0-9a-fA-F]{24})?$");
            item.Package=Matched(raw.Package,"^AMK-D-[0-9a-f]{24}-[0-9a-f]{32}\\.zip$");
            if (item.Package!=null && item.Package.StartsWith("AMK-"+id+"-",StringComparison.Ordinal))
            {
                foreach (string folder in states)
                {
                    string candidate=Path.Combine(dest,folder,item.Package);
                    Local(candidate);
                    if (File.Exists(candidate)) { item.PackagePath=candidate; break; }
                }
            }
            else item.Package=null;
            return item;
        }
        static DiagnosticIssue Find(string dest,string id)
        {
            foreach (string status in states) { var item=Read(dest,status,id); if (item!=null) return item; }
            return null;
        }
        static bool FullQueue(string dest)
        {
            int count=0;
            foreach (string state in states)
            {
                string dir=Path.Combine(dest,state);
                Local(dir);
                foreach (string path in Directory.EnumerateFiles(dir,"D-*.json"))
                    if (Matched(Path.GetFileNameWithoutExtension(path),"^D-[0-9a-f]{24}$")!=null && ++count>=MaxGroups) return true;
            }
            return false;
        }
        public static List<DiagnosticIssue> Issues()
        {
            lock (gate)
            {
                if (!enabled) return new List<DiagnosticIssue>();
                Flush();
                return Store(dest => {
                    var list=new List<DiagnosticIssue>();
                    foreach (string status in states)
                    {
                        string dir=Path.Combine(dest,status);
                        Local(dir);
                        foreach (string path in Directory.EnumerateFiles(dir,"D-*.json"))
                        { var item=Read(dest,status,Path.GetFileNameWithoutExtension(path)); if (item!=null) list.Add(item); }
                    }
                    return list.OrderByDescending(i=>i.LastUtc,StringComparer.Ordinal).ToList();
                });
            }
        }

        static string UserText(string input)
        {
            if (string.IsNullOrWhiteSpace(input)) return "";
            var value=new StringBuilder();
            bool hideNext=false;
            foreach (string original in input.Substring(0,Math.Min(input.Length,2400)).Split('\n'))
            {
                string line=new string(original.Where(c=>!char.IsControl(c)).ToArray()).Trim();
                if (line.Length==0) continue;
                // Private free text is supplied explicitly. Drop an entire line when it resembles a
                // credential, account, path, URL or opaque identifier, including multiword values.
                bool credential=Regex.IsMatch(line,@"(?i)(senha|password|passwd|secret|segredo|bearer|authorization|cookie|credencial|token|private[\s_-]*key|api[\s_-]*key|chave[\s_-]*(?:de[\s_-]*)?(?:api|acesso)|\bbasic\s+[a-z0-9+/=]+|\b(?:sid|sessionid|pwd)\s*[:=])");
                bool redact=hideNext || credential || Regex.IsMatch(line,@"(?i)(https?:|file:|[/\\]|\S+@\S+|(?:sk-|gh[pousr]_|github_pat_|AIza|AKIA)[\w-]+|[\w+=-]{24,}|\b(?:\d[ -]?){13,19}\b|\b(?:\d{1,3}\.){3}\d{1,3}\b|\b(?:cpf|cnpj|telefone|celular)\D*\d|\w\.(?:mp4|mov|mkv|avi|mp3|wav|flac|jpg|png|docx|xlsx|pdf)\b)");
                hideNext=credential && Regex.IsMatch(line,@"(?i)(?:[:=]|\bé|\bis|\bsenha|password|token|secret)\s*$");
                if (redact) line="[linha com dado privado omitida]";
                if (value.Length>0) value.AppendLine();
                value.Append(line);
            }
            return value.ToString();
        }
        static byte[] Picture(string path)
        {
            if (string.IsNullOrEmpty(path)) return null;
            if (!string.Equals(Path.GetExtension(path),".png",StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("Escolha uma captura PNG.");
            Local(path);
            using (var stream=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read))
            {
                if (stream.Length<33 || stream.Length>16*1024*1024) throw new InvalidDataException("A captura PNG precisa ter até 16 MiB.");
                byte[] header=new byte[24];
                if (stream.Read(header,0,header.Length)!=header.Length ||
                    !header.Take(8).SequenceEqual(new byte[] {137,80,78,71,13,10,26,10}) ||
                    Encoding.ASCII.GetString(header,12,4)!="IHDR") throw new InvalidDataException("A captura selecionada não é um PNG válido.");
                long width=0,height=0;
                for(int i=0;i<4;i++) { width=width*256+header[16+i]; height=height*256+header[20+i]; }
                if(width<1 || height<1 || width>16384 || height>16384 || width*height>16000000)
                    throw new InvalidDataException("A captura excede o limite de 16 milhões de pixels.");
                stream.Position=0;
                var decoded=new PngBitmapDecoder(stream,BitmapCreateOptions.IgnoreColorProfile,BitmapCacheOption.OnLoad).Frames[0];
                var pixels=new FormatConvertedBitmap(decoded,System.Windows.Media.PixelFormats.Bgra32,null,0);
                int stride=pixels.PixelWidth*4;
                byte[] raw=new byte[stride*pixels.PixelHeight];
                pixels.CopyPixels(raw,stride,0);
                var clean=BitmapSource.Create(pixels.PixelWidth,pixels.PixelHeight,96,96,System.Windows.Media.PixelFormats.Bgra32,null,raw,stride);
                var png=new PngBitmapEncoder();
                png.Frames.Add(BitmapFrame.Create(clean));
                using (var bytes=new MemoryStream())
                {
                    png.Save(bytes);
                    if(bytes.Length>16*1024*1024) throw new InvalidDataException("A captura regravada excede 16 MiB.");
                    return bytes.ToArray();
                }
            }
        }
        static void TextPart(ZipArchive zip,string name,string content)
        {
            using (var writer=new StreamWriter(zip.CreateEntry(name).Open(),utf8)) writer.Write(content);
        }
        static object Summary(DiagnosticIssue i)
        {
            return new { id=i.Id,modulo=i.Module,operacao=i.Operation,codigo=i.Code,status=i.Status,ocorrencias=i.Count,
                primeira_utc=i.FirstUtc,ultima_utc=i.LastUtc,primeira_versao=i.FirstVersion,ultima_versao=i.Version,
                primeiro_executavel_sha256=i.FirstExecutableHash,primeiro_commit=i.FirstCommit,
                executavel_sha256_da_ocorrencia=i.ExecutableHash,commit_da_ocorrencia=i.Commit,ultimo_evento=i.LastEvent,evidencia=i.Evidence };
        }
        static string BuildRow(string label,string number,string hash,string revision)
        {
            return "| "+label+" | "+(number??"indisponível")+" | "+(hash??"indisponível")+" | "+(revision??"indisponível")+" |\n";
        }
        public static string Generate(string description,string notes,DateTimeOffset? occurred,string screenshotPath=null,string issueId=null)
        {
            // Read only the explicitly selected image. Files referenced by text, media settings or log fields are never opened.
            byte[] picture=Picture(screenshotPath);
            string summary=UserText(description), observations=UserText(notes), time=Now();
            DiagnosticIssue item;
            List<DiagnosticEntry> events, actions;
            Dictionary<string,object> config, result;
            lock(gate)
            {
                if (!enabled) Initialize();
                Flush();
                item=issueId==null ? null : Store(dest=>Find(dest,issueId));
                if(issueId!=null && item==null) throw new InvalidOperationException("O problema selecionado não está na fila atual.");
                if(item==null)
                {
                    var report=Entry("diagnostics","report",null,null);
                    report.Code="user_report";
                    item=NewIssue("D-"+Hash(Guid.NewGuid().ToString()).Substring(0,24),report);
                    item.Count=1; item.Previous=breadcrumbs.ToList();
                    Snapshot(item);
                }
                actions=new List<DiagnosticEntry>(item.Previous);
                var relevant = issueId==null ? recent.AsEnumerable() : recent.Where(e=>e.Session==item.LastEvent.Session && string.CompareOrdinal(e.Utc,item.LastUtc)<=0);
                events=actions.Concat(new[] {item.LastEvent}).Concat(relevant).GroupBy(e=>e.Id).Select(g=>g.First())
                    .OrderBy(e=>e.Utc,StringComparer.Ordinal).ToList();
                config=Fields(item.Settings); result=Fields(item.Validation);
            }
            string package="AMK-"+item.Id+"-"+Guid.NewGuid().ToString("N")+".zip";
            using (var buffer=new MemoryStream())
            {
                using (var zip=new ZipArchive(buffer,ZipArchiveMode.Create,true))
                {
                    var build=new { origem="executavel_gerador_do_pacote",sessao=SessionId,versao=version, commit=commit, executavel_sha256=executableHash };
                    TextPart(zip,"DIAGNOSTICO.json",Json(new { esquema=1,gerado_utc=time,sessao=SessionId,build,problema=Summary(item),
                        descricao=summary,observacoes=observations,instante_informado_utc=occurred.HasValue ? occurred.Value.ToUniversalTime().ToString("o") : null,
                        captura_autorizada=picture!=null }));
                    TextPart(zip,"RELATORIO.md","# Diagnóstico local do AMK\n\nProblema "+item.Id+"\n\n"+
                        "Módulo "+item.Module+" · Operação "+item.Operation+" · Código "+item.Code+"\n\n"+
                        "O grupo reúne "+item.Count+" ocorrência(s), de "+item.FirstUtc+" até "+item.LastUtc+".\n\n"+
                        "| Registro | Versão | SHA-256 do executável | Commit Git registrado |\n| --- | --- | --- | --- |\n"+
                        BuildRow("Primeira ocorrência",item.FirstVersion,item.FirstExecutableHash,item.FirstCommit)+
                        BuildRow("Última ocorrência",item.Version,item.ExecutableHash,item.Commit)+
                        BuildRow("Geração deste pacote",version,executableHash,commit)+"\n"+
                        "A compilação informa o commit quando tem uma revisão de origem comprovada. "+
                        "Os dados de sistema em HARDWARE.json são do computador gerador. Cada sondagem de codificador identifica sua própria sessão.\n\n"+
                        "Descrição, observações e instante fornecidos pelo usuário estão em DIAGNOSTICO.json. "+
                        "Os dados técnicos registram o que o aplicativo observou. A causa exige investigação.\n");
                    TextPart(zip,"LOGS.jsonl",string.Join("\n",events.Select(Json))+"\n");
                    var probes=events.Where(e=>e.Module=="hardware" && e.Operation=="inspect" && e.Fields.ContainsKey("encoder") && e.Fields.ContainsKey("success"))
                        .GroupBy(e=>e.Fields["encoder"]).Select(g=>g.Last()).Select(e=>new {sessao=e.Session,utc=e.Utc,encoder=e.Fields["encoder"],sucesso=e.Fields["success"]});
                    TextPart(zip,"HARDWARE.json",Json(new { origem="computador_gerador_do_pacote",sessao=SessionId,coletado_utc=time,
                        processadores_logicos=Environment.ProcessorCount,processo_64_bits=Environment.Is64BitProcess,
                        sistema_64_bits=Environment.Is64BitOperatingSystem,versao_windows_informada_pelo_runtime=Environment.OSVersion.Version.ToString(),
                        sondagens_de_codificador_nos_eventos=probes.ToArray(), desempenho_na_geracao=StudioMetrics.Snapshot() }));
                    TextPart(zip,"CONFIGURACOES.json",Json(new { sessao=item.LastEvent.Session,registrado_utc=item.SettingsUtc,valores=config }));
                    TextPart(zip,"ULTIMAS_ACOES.json",Json(actions));
                    TextPart(zip,"RESULTADO_VALIDACAO.json",Json(new { sessao=item.LastEvent.Session,registrado_utc=item.ValidationUtc,disponivel=result.Count!=0,valores=result }));
                    var diagnostics=events.Where(e=>e.Module=="dependencies" && (e.Operation=="ffmpeg" || e.Operation=="ffprobe"))
                        .Select(e=>e.Utc+" "+e.Operation+" "+e.Code+(e.Fields.ContainsKey("exitCode") ? " exitCode="+e.Fields["exitCode"] : "")+
                            (e.ToolMessage==null ? "" : " | "+e.ToolMessage));
                    TextPart(zip,"FFMPEG_LOG.txt",string.Join("\n",diagnostics)+"\n");
                    if (picture!=null) using (var s=zip.CreateEntry("CAPTURA.png",CompressionLevel.NoCompression).Open()) s.Write(picture,0,picture.Length);
                }
                lock(gate)
                {
                    return Store(dest=>{
                        var current=Find(dest,item.Id);
                        if(current==null && FullQueue(dest)) throw new InvalidOperationException("A fila tem 512 grupos. Arquive os grupos concluídos ou associe o pacote a uma ocorrência existente.");
                        if(current==null) current=item;
                        string folder=Path.Combine(dest,current.Status);
                        Local(folder);
                        long stored=0;
                        foreach (string state in states)
                        {
                            string dir=Path.Combine(dest,state);
                            Local(dir);
                            foreach(var f in new DirectoryInfo(dir).EnumerateFiles("AMK-D-*.zip")) stored+=f.Length;
                        }
                        if (stored+buffer.Length>256L*1024*1024) throw new InvalidOperationException("A fila atingiu 256 MiB. Arquive os pacotes antes de gerar outro.");
                        string path=Path.Combine(folder,package), tmp=Path.Combine(folder,Guid.NewGuid().ToString("N")+".tmp");
                        try
                        {
                            using (var output=new FileStream(tmp,FileMode.CreateNew,FileAccess.Write,FileShare.None)) { buffer.Position=0; buffer.CopyTo(output); }
                            File.Move(tmp,path);
                            try { current.Package=package; Save(dest,current,current.StorageState); }
                            catch { File.Delete(path); throw; }
                            return path;
                        }
                        finally { if (File.Exists(tmp)) File.Delete(tmp); }
                    });
                }
            }
        }
    }
}
