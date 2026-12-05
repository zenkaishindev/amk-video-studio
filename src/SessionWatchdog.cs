using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Windows.Threading;

namespace Amk
{
    internal sealed class WatchNotice
    {
        public string Id, Kind, Session, Version, ExecutableHash, Commit;
        public DateTime Utc;
        public double DurationMs;
        public bool Rendering;
    }

    internal static class SessionWatchdog
    {
        const string Switch = "--amk-watchdog";
        const int StallMs = 10000, PollMs = 500;
        static readonly CultureInfo Invariant = CultureInfo.InvariantCulture;
        static readonly string Exe = Path.GetFullPath(Assembly.GetEntryAssembly().Location);
        static readonly object Gate = new object();
        static string folder, session, origin;
        static int ownerPid;
        static long ownerTicks;
        static Signals signals;
        static DispatcherTimer pulse;
        static Process helper;
        static bool rendering;
        static long nextRetention;

        [DllImport("user32.dll")] static extern bool IsWindowEnabled(IntPtr hwnd);
        [DllImport("user32.dll")] static extern bool IsHungAppWindow(IntPtr hwnd);
        [DllImport("user32.dll")] static extern IntPtr GetLastActivePopup(IntPtr hwnd);
        [DllImport("user32.dll")] static extern IntPtr GetWindow(IntPtr hwnd,uint relation);
        [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr hwnd,out uint process);

        sealed class Signals : IDisposable
        {
            public EventWaitHandle Pulse, Ready, Render, Stop, Hello;
            readonly List<EventWaitHandle> handles = new List<EventWaitHandle>();
            public Signals(string id, bool create)
            {
                try
                {
                    Pulse = Get(id, "p", create, false);
                    Ready = Get(id, "r", create, true);
                    Render = Get(id, "v", create, true);
                    Stop = Get(id, "s", create, true);
                    Hello = Get(id, "h", create, true);
                }
                catch { Dispose(); throw; }
            }
            EventWaitHandle Get(string id, string key, bool create, bool manual)
            {
                string name = @"Local\AMKStudioWatch-" + id + "-" + key;
                bool fresh=true;
                var handle = create ? new EventWaitHandle(false, manual ? EventResetMode.ManualReset : EventResetMode.AutoReset, name, out fresh) :
                    EventWaitHandle.OpenExisting(name);
                handles.Add(handle);
                if (create && !fresh) throw new IOException("Identidade da sessão em uso.");
                return handle;
            }
            public void Dispose() { foreach (var handle in handles) handle.Dispose(); handles.Clear(); }
        }

        static bool Expected(Exception e)
        {
            return e is IOException || e is UnauthorizedAccessException || e is SecurityException || e is ArgumentException ||
                e is InvalidOperationException || e is Win32Exception || e is WaitHandleCannotBeOpenedException || e is NotSupportedException;
        }

        static bool GuidN(string value)
        {
            Guid id;
            return value != null && value.Length == 32 && Guid.TryParseExact(value, "N", out id) && id.ToString("N") == value;
        }

        static string Store(bool fallback)
        {
            // The recovery UI may switch Library.Data to a temporary profile. The watchdog's
            // storage derives from the executable in both processes, including in safe mode.
            if (!fallback) return Path.Combine(Path.GetDirectoryName(Exe),"Dados","Monitor de sessão");
            string profile = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            if (string.IsNullOrWhiteSpace(profile)) throw new IOException("Perfil local indisponível.");
            using (var sha = SHA256.Create())
            {
                string key = BitConverter.ToString(sha.ComputeHash(Encoding.UTF8.GetBytes(Exe.ToUpperInvariant())), 0, 12).Replace("-", "");
                return Path.Combine(profile, "AMK Video Studio", "Monitor de sessão", key);
            }
        }

        static bool Local(string path)
        {
            if (!Path.IsPathRooted(path) || path.StartsWith(@"\\", StringComparison.Ordinal)) return false;
            var drive = new DriveInfo(Path.GetPathRoot(path));
            if (drive.DriveType == DriveType.Network) return false;
            for (var info = new DirectoryInfo(path); info != null; info = info.Parent)
            {
                try { if ((File.GetAttributes(info.FullName) & FileAttributes.ReparsePoint) != 0) return false; }
                catch (FileNotFoundException) { }
                catch (DirectoryNotFoundException) { }
            }
            return true;
        }

        static string[] Stores()
        {
            var roots = new List<string>();
            foreach (bool fallback in new[] { false, true })
            {
                try { string path=Store(fallback); if (Local(path)) roots.Add(path); }
                catch (Exception e) { if (!Expected(e)) throw; }
            }
            return roots.ToArray();
        }

        static string Small(string path)
        {
            if (!Local(path) || !File.Exists(path)) return null;
            using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete))
            {
                if (stream.Length<=0 || stream.Length>512) return null;
                byte[] bytes=new byte[513];
                int used=0,count;
                while (used<bytes.Length && (count=stream.Read(bytes,used,bytes.Length-used))>0) used+=count;
                return used>512 ? null : Encoding.ASCII.GetString(bytes,0,used);
            }
        }

        static void Atomic(string path, string contents, bool replace)
        {
            if (!Local(path)) throw new IOException("Destino do monitor indisponível.");
            string tmp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                using (var stream = new FileStream(tmp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    byte[] bytes = Encoding.ASCII.GetBytes(contents);
                    stream.Write(bytes, 0, bytes.Length);
                    stream.Flush(true);
                }
                if (replace && File.Exists(path)) File.Replace(tmp,path,null);
                else File.Move(tmp,path);
            }
            finally { if (File.Exists(tmp) && Local(tmp)) File.Delete(tmp); }
        }

        static void Marker(string root, string id, int pid, long ticks, string stage, bool replace)
        {
            Atomic(Path.Combine(root,id+".run"), pid.ToString(Invariant)+"|"+ticks.ToString(Invariant)+"|"+stage+"|"+origin,replace);
        }

        static string Hex(string value,int length)
        {
            return value!=null && value.Length==length && value.All(c=>(c>='0'&&c<='9')||(c>='a'&&c<='f')||(c>='A'&&c<='F')) ?
                value.ToLowerInvariant() : "";
        }
        static string Identity(string diagnosticSession,string build,string hash,string commit)
        {
            Version v;
            string safeVersion=build!=null && build.Length<=32 && Version.TryParse(build,out v) ? v.ToString() : "";
            return (GuidN(diagnosticSession)?diagnosticSession:"")+"|"+safeVersion+"|"+Hex(hash,64)+"|"+
                Hex(commit,commit!=null && commit.Length==64 ? 64 : 40);
        }

        static bool ReadMarker(string root, string id, out int pid, out long ticks, out string stage)
        {
            pid=0; ticks=0; stage=null;
            string value=Small(Path.Combine(root,id+".run"));
            string[] p=value==null ? new string[0] : value.Split('|');
            if ((p.Length!=3 && p.Length!=7) || !int.TryParse(p[0],NumberStyles.None,Invariant,out pid) || pid<=0 ||
                !long.TryParse(p[1],NumberStyles.None,Invariant,out ticks) || ticks<=0 || ticks>DateTime.MaxValue.Ticks ||
                !(p[2]=="starting" || p[2]=="idle" || p[2]=="render" || p[2]=="closed")) return false;
            stage=p[2]; return true;
        }

        public static bool Available
        {
            get { lock (Gate) { return signals!=null && helper!=null && !helper.HasExited && signals.Hello.WaitOne(0); } }
        }

        public static void Start(Dispatcher dispatcher)
        {
            lock (Gate)
            {
                if (signals!=null) return;
                var id=Guid.NewGuid().ToString("N");
                origin=Identity(Diagnostics.SessionId,Diagnostics.BuildVersion,Diagnostics.BuildExecutableHash,Diagnostics.BuildCommit);
                using (var self=Process.GetCurrentProcess()) { ownerPid=self.Id; ownerTicks=self.StartTime.ToUniversalTime().Ticks; }
                foreach (bool fallback in new[] {false,true})
                {
                    string path=null;
                    try
                    {
                        path=Store(fallback);
                        if (!Local(path)) continue;
                        Directory.CreateDirectory(path);
                        Marker(path,id,ownerPid,ownerTicks,"starting",false);
                        signals=new Signals(id,true);
                        var info=new ProcessStartInfo(Exe, Switch+" "+id+" "+ownerPid.ToString(Invariant)+" "+
                            ownerTicks.ToString(Invariant)+" "+(fallback?"f":"p")) {
                            UseShellExecute=false,CreateNoWindow=true,WindowStyle=ProcessWindowStyle.Hidden };
                        helper=Process.Start(info);
                        if (helper==null) throw new IOException("Não foi possível iniciar o observador.");
                        folder=path; session=id; rendering=false;
                        pulse=new DispatcherTimer(DispatcherPriority.Normal,dispatcher) { Interval=TimeSpan.FromSeconds(1) };
                        pulse.Tick+=OnPulse;
                        return;
                    }
                    catch (Exception e)
                    {
                        if (!Expected(e)) throw;
                        if (signals!=null) { signals.Stop.Set(); signals.Dispose(); signals=null; }
                        if (helper!=null) { helper.Dispose(); helper=null; }
                        if (path!=null) RemoveMarker(path,id);
                    }
                }
            }
        }

        static void OnPulse(object sender, EventArgs e)
        {
            lock (Gate) { if (signals!=null) signals.Pulse.Set(); }
        }

        public static void Ready()
        {
            lock (Gate)
            {
                if (signals==null || pulse.IsEnabled) return;
                SaveStage(rendering?"render":"idle");
                signals.Pulse.Set(); signals.Ready.Set(); pulse.Start();
            }
        }

        static bool SaveStage(string stage)
        {
            try { Marker(folder,session,ownerPid,ownerTicks,stage,true); return true; }
            catch (Exception e) { if (!Expected(e)) throw; return false; }
        }

        public static void Rendering(bool value)
        {
            lock (Gate)
            {
                if (signals==null || rendering==value) return;
                rendering=value;
                if (value) signals.Render.Set(); else signals.Render.Reset();
                SaveStage(value?"render":"idle");
            }
        }

        public static void Finish(bool clean)
        {
            lock (Gate)
            {
                if (signals==null) return;
                pulse.Stop(); pulse.Tick-=OnPulse; pulse=null;
                if (clean)
                {
                    if (!SaveStage("closed"))
                    {
                        // If a USB drive is unplugged, retain the clean closure locally so an
                        // old "render" marker on that drive cannot be misclassified on reconnect.
                        try
                        {
                            string fallback=Store(true);
                            if (Local(fallback))
                            {
                                Directory.CreateDirectory(fallback);
                                Atomic(Path.Combine(fallback,session+".closed"),"closed",true);
                            }
                        }
                        catch (Exception e) { if (!Expected(e)) throw; }
                    }
                    RemoveMarker(folder,session);
                }
                else CloseLostSession(folder,session,rendering);
                signals.Stop.Set(); signals.Dispose(); signals=null;
                if (helper!=null) { helper.Dispose(); helper=null; }
                folder=session=null; rendering=false;
            }
        }

        static void RemoveMarker(string root, string id)
        {
            string path=Path.Combine(root,id+".run");
            try { if (Local(path)) File.Delete(path); }
            catch (Exception e) { if (!Expected(e)) throw; }
        }

        static bool NoticeId(string id)
        {
            if (string.IsNullOrEmpty(id) || id.Length>65) return false;
            var p=id.Split('-');
            return p.Length==3 && GuidN(p[0]) && (p[1]=="ui_stalled" || p[1]=="ui_recovered" ||
                p[1]=="unexpected_exit" || p[1]=="render_interrupted") && p[2].Length>=1 && p[2].Length<=10 && p[2].All(c=>c>='0' && c<='9');
        }

        static string ReadOrigin(string root,string id)
        {
            try
            {
                string marker=Small(Path.Combine(root,id+".run"));
                string[] fields=marker==null?new string[0]:marker.Split('|');
                if (fields.Length==7) return Identity(fields[3],fields[4],fields[5],fields[6]);
            }
            catch (Exception e) { if (!Expected(e)) throw; }
            return id==session && origin!=null ? origin : "|||";
        }

        static bool Notice(string root, string id, string kind, int index, double delay, bool render)
        {
            string name=id+"-"+kind+"-"+index.ToString(Invariant);
            var stores=new List<string> { root };
            try
            {
                string fallback=Store(true);
                if (!string.Equals(root,fallback,StringComparison.OrdinalIgnoreCase) && Local(fallback)) stores.Add(fallback);
            }
            catch (Exception e) { if (!Expected(e)) throw; }
            foreach (string dest in stores)
            {
                if (File.Exists(Path.Combine(dest,name+".notice")) || File.Exists(Path.Combine(dest,name+".seen"))) return true;
            }
            string row=DateTime.UtcNow.Ticks.ToString(Invariant)+"|"+Math.Max(0,(long)delay).ToString(Invariant)+"|"+
                (render?"1":"0")+"|"+ReadOrigin(root,id);
            foreach (string dest in stores)
            {
                string path=Path.Combine(dest,name+".notice");
                try
                {
                    if (!Local(dest)) continue;
                    // A removed portable directory must not be recreated by its helper.
                    if (dest!=root) Directory.CreateDirectory(dest);
                    Atomic(path,row,false); return true;
                }
                catch (Exception e)
                {
                    if (!Expected(e)) throw;
                    if (File.Exists(path) || File.Exists(Path.Combine(dest,name+".seen"))) return true;
                }
            }
            return false;
        }

        static void CloseLostSession(string root, string id, bool render)
        {
            bool saved=Notice(root,id,"unexpected_exit",0,0,render);
            if (render) saved=Notice(root,id,"render_interrupted",0,0,true) && saved;
            if (saved) RemoveMarker(root,id);
        }

        // A PID can be recycled after a crash. Never act on another process or read its command line.
        static bool Gone(int pid,long ticks)
        {
            try { using (var owner=Process.GetProcessById(pid)) return owner.HasExited || owner.StartTime.ToUniversalTime().Ticks!=ticks; }
            catch (ArgumentException) { return true; }
            catch (InvalidOperationException) { return true; }
            catch (Win32Exception) { return false; }
        }

        static void Recover(string root)
        {
            foreach (string file in Directory.EnumerateFiles(root,"*.run"))
            {
                string id=Path.GetFileNameWithoutExtension(file);
                if (!GuidN(id) || id==session) continue;
                try
                {
                    int pid; long ticks; string stage;
                    if (!ReadMarker(root,id,out pid,out ticks,out stage)) continue;
                    if (stage=="closed" || ClosedElsewhere(id)) RemoveMarker(root,id);
                    else if (Gone(pid,ticks)) CloseLostSession(root,id,stage=="render");
                }
                catch (Exception e) { if (!Expected(e)) throw; }
            }
        }

        static bool ClosedElsewhere(string id)
        {
            try { return Small(Path.Combine(Store(true),id+".closed"))=="closed"; }
            catch (Exception e) { if (!Expected(e)) throw; return false; }
        }

        public static WatchNotice[] Pending()
        {
            var records=new Dictionary<string,WatchNotice>(StringComparer.Ordinal);
            long previous=Interlocked.Read(ref nextRetention);
            var now=DateTime.UtcNow;
            bool cleanup=now.Ticks>=previous && Interlocked.CompareExchange(ref nextRetention,now.AddDays(1).Ticks,previous)==previous;
            foreach (string root in Stores())
            {
                try
                {
                    if (!Directory.Exists(root)) continue;
                    Recover(root);
                    if (cleanup) foreach (string old in Directory.EnumerateFiles(root,"*.seen"))
                    {
                        string oldId=Path.GetFileNameWithoutExtension(old);
                        if (NoticeId(oldId) && Local(old) && File.GetLastWriteTimeUtc(old)<DateTime.UtcNow.AddDays(-30) &&
                            !File.Exists(Path.Combine(root,oldId.Substring(0,32)+".run"))) File.Delete(old);
                    }
                    foreach (var file in Directory.EnumerateFiles(root,"*.notice"))
                    {
                        string id=Path.GetFileNameWithoutExtension(file);
                        if (!NoticeId(id)) continue;
                        string value=Small(file);
                        string[] fields=value==null?new string[0]:value.Split('|');
                        long ticks,ms;
                        if ((fields.Length!=3 && fields.Length!=7) || !long.TryParse(fields[0],NumberStyles.None,Invariant,out ticks) || ticks<=0 ||
                            ticks>DateTime.MaxValue.Ticks || !long.TryParse(fields[1],NumberStyles.None,Invariant,out ms) ||
                            !(fields[2]=="0" || fields[2]=="1")) continue;
                        string[] bits=id.Split('-');
                        string identity=fields.Length==7 ? Identity(fields[3],fields[4],fields[5],fields[6]) : "|||";
                        string[] build=identity.Split('|').Select(s=>s.Length==0?null:s).ToArray();
                        records[id]=new WatchNotice { Id=id,Kind=bits[1],Session=build[0],Version=build[1],ExecutableHash=build[2],
                            Commit=build[3],Utc=new DateTime(ticks,DateTimeKind.Utc),DurationMs=ms,Rendering=fields[2]=="1" };
                        if (records.Count>=256) break;
                    }
                }
                catch (Exception e) { if (!Expected(e)) throw; }
            }
            return records.Values.OrderBy(r=>r.Utc).ToArray();
        }

        public static void Acknowledge(string id)
        {
            if (!NoticeId(id)) return;
            foreach (string root in Stores())
            {
                try
                {
                    string source=Path.Combine(root,id+".notice"),seen=Path.Combine(root,id+".seen");
                    if (Local(source) && File.Exists(source) && Local(seen) && !File.Exists(seen)) File.Move(source,seen);
                }
                catch (Exception e) { if (!Expected(e)) throw; }
            }
        }

        public static bool TryRunHelper(string[] args, out int exit)
        {
            exit=2;
            if (args==null || args.Length==0 || args[0]!=Switch) return false;
            int pid; long ticks;
            if (args.Length!=5 || !GuidN(args[1]) || !int.TryParse(args[2],NumberStyles.None,Invariant,out pid) ||
                pid<=0 || !long.TryParse(args[3],NumberStyles.None,Invariant,out ticks) || ticks<=0 || (args[4]!="f" && args[4]!="p")) return true;
            try
            {
                string id=args[1],root=Store(args[4]=="f");
                if (!Local(root)) return true;
                int storedPid; long storedTicks; string stage;
                if (!ReadMarker(root,id,out storedPid,out storedTicks,out stage) || storedPid!=pid || storedTicks!=ticks || stage=="closed") return true;
                bool unique;
                using (var mutex=new Mutex(true,@"Local\AMKStudioWatch-"+id,out unique))
                using (var owner=Process.GetProcessById(pid))
                using (var self=Process.GetCurrentProcess())
                {
                    if (!unique || owner.StartTime.ToUniversalTime().Ticks!=ticks || owner.SessionId!=self.SessionId ||
                        !string.Equals(owner.MainModule.FileName,Exe,StringComparison.OrdinalIgnoreCase)) return true;
                    using (var ipc=new Signals(id,false))
                    {
                        origin=ReadOrigin(root,id); session=id;
                        IntPtr stableHandle=owner.Handle;
                        ipc.Hello.Set();
                        Observe(owner,ipc,root,id);
                        exit=0;
                    }
                }
            }
            catch (Exception e) { if (!Expected(e)) throw; }
            return true;
        }

        static void Observe(Process owner, Signals ipc, string root, string id)
        {
            var clock=Stopwatch.StartNew();
            long last=0, previous=0;
            long previousUtc=DateTime.UtcNow.Ticks;
            int index=0; bool stalled=false;
            var events=new WaitHandle[]{ipc.Stop,ipc.Pulse};
            while (true)
            {
                int signaled=WaitHandle.WaitAny(events,PollMs);
                if (signaled==0) return;
                if (owner.HasExited)
                {
                    // Finish can race with WaitAny. A clean marker can have been removed already.
                    if (ipc.Stop.WaitOne(0)) return;
                    CloseLostSession(root,id,ipc.Render.WaitOne(0));
                    return;
                }
                long now=clock.ElapsedMilliseconds,utc=DateTime.UtcNow.Ticks;
                bool gap=SamplingGap(now-previous,utc-previousUtc);
                if (gap) last=stalled ? Math.Min(now,last+(now-previous)) : now;
                previous=now; previousUtc=utc;
                bool render=ipc.Render.WaitOne(0);
                if (signaled==1)
                {
                    if (stalled) Notice(root,id,"ui_recovered",index,now-last,render);
                    stalled=false; last=now; continue;
                }
                if (!ipc.Ready.WaitOne(0) || gap) continue;
                if (now-last<StallMs || stalled) continue;
                try
                {
                    owner.Refresh();
                    if (ResponsiveModal(owner.MainWindowHandle,owner.Id)) { last=now; continue; }
                }
                catch (InvalidOperationException) { if (owner.HasExited) continue; }
                catch (Win32Exception) { if (owner.HasExited) continue; }
                if (Notice(root,id,"ui_stalled",index+1,now-last,render)) { index++; stalled=true; }
            }
        }

        internal static bool SamplingGap(long monotonicMs,long wallTicks)
        {
            return monotonicMs>PollMs*6 || Math.Abs(wallTicks/(double)TimeSpan.TicksPerMillisecond)>PollMs*6;
        }

        static bool ResponsiveModal(IntPtr main,int pid)
        {
            if (main==IntPtr.Zero) return false;
            IntPtr modal=GetLastActivePopup(main);
            if (modal==main || modal==IntPtr.Zero)
            {
                IntPtr owner=GetWindow(main,4); // GW_OWNER
                if (owner==IntPtr.Zero || IsWindowEnabled(owner)) return false;
                modal=main;
            }
            uint process;
            GetWindowThreadProcessId(modal,out process);
            return process==pid && IsWindowEnabled(modal) && !IsHungAppWindow(modal);
        }
    }
}
