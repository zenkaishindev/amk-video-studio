using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using Microsoft.Win32.SafeHandles;

namespace Amk
{
    // The sampler owns no process. Its handles grant read access only.
    internal static class StudioMetrics
    {
        internal const int IntervalMs = 2000;
        internal const double QuietSeconds = 45;
        static readonly object gate = new object();
        static readonly Stopwatch clock = Stopwatch.StartNew();
        static readonly int appId = OwnPid();
        static int OwnPid() { using (var process = Process.GetCurrentProcess()) return process.Id; }
        static Sampler active;
        static readonly HashSet<string> modules = new HashSet<string>(new[] {
            "idle", "editor", "render", "beat-sync", "montage", "export", "library", "download", "preview", "validation" });
        static string module = "idle", lastModule = "idle";
        static int queued;
        internal static bool Running { get { lock (gate) return active != null; } }

        public static void Start()
        {
            lock (gate)
                if (active == null) { active = new Sampler(); active.Start(); }
        }

        public static void Stop()
        {
            Sampler previous;
            lock (gate) { previous = active; active = null; }
            if (previous != null) previous.Stop();
        }

        public static void Context(string name, int count)
        {
            lock (gate)
            {
                module = name != null && modules.Contains(name) ? name : "idle";
                if (module != "idle") lastModule = module;
                queued = Math.Max(0, count);
            }
        }

        public static Dictionary<string, object> Snapshot()
        {
            lock (gate)
            {
                var result = active == null ? Empty() : active.Copy(clock.Elapsed.TotalSeconds);
                result["module"] = module;
                result["lastModule"] = lastModule;
                result["queued"] = queued;
                return result;
            }
        }

        static Dictionary<string, object> Empty()
        {
            var result = new Dictionary<string,object>();
            foreach (var key in new[] { "utc", "cpuPct", "ramBytes", "gpuPct", "gpuEncodePct", "gpuDecodePct",
                "vramBytes", "peakCpuPct", "peakRamBytes", "peakGpuPct", "peakVramBytes", "encoder", "renderSeconds",
                "outputSeconds", "renderSpeed", "silenceSeconds", "systemMemoryPct", "systemAvailableBytes",
                "peakSystemMemoryPct", "highMemoryPressure", "ramChangeBytes", "ffmpegCpuMs", "ffmpegIoBytes" }) result[key] = null;
            result["scope"] = "app-and-workers"; result["children"] = 0; result["ffmpeg"] = 0;
            result["encoding"] = false; result["progressState"] = "idle"; result["suspectedStalls"] = 0;
            return result;
        }

        public static IDisposable ObserveProcess(Process process, SafeFileHandle job = null)
        {
            return Observe(process, job, false, false, null);
        }

        internal static Observation ObserveMedia(Process process, bool ffmpeg, bool reports, IList<string> options)
        {
            int index = ffmpeg ? options.IndexOf("-c:v") : -1;
            string codec = index >= 0 && index + 1 < options.Count ? options[index + 1] : null;
            if (codec != "libx264" && codec != "h264_nvenc" && codec != "h264_qsv" && codec != "h264_amf") codec = null;
            return Observe(process, null, ffmpeg, reports, codec);
        }

        static Observation Observe(Process process, SafeFileHandle job, bool ffmpeg, bool reports, string encoder)
        {
            lock (gate)
            {
                var item = new Observation();
                if (active == null) return item;
                item.Owner = active; item.Id = process.Id; item.Job = job; item.Encoder = encoder;
                item.Started = clock.Elapsed.TotalSeconds;
                if (ffmpeg) item.Watch = new ProgressWatch(item.Started, reports, encoder != null && encoder != "libx264");
                active.Workers.Add(item);
                return item;
            }
        }

        internal sealed class Observation : IDisposable
        {
            internal Sampler Owner;
            internal int Id;
            internal SafeFileHandle Job;
            internal string Encoder, Result = "failed";
            internal double Started, End;
            internal ProgressWatch Watch;
            internal long ReportBytes;

            public void Dispose()
            {
                lock (gate)
                {
                    if (Owner == null) return;
                    End = clock.Elapsed.TotalSeconds;
                    Owner.Workers.Remove(this);
                    if (Encoder != null) Owner.LastRender = this;
                    Owner = null;
                }
            }
        }

        // Only FFmpeg's numeric machine protocol is accepted. Stderr and filenames never enter a snapshot.
        internal static bool ProgressLine(Observation item, string line)
        {
            int sep = line.IndexOf('=');
            if (sep < 1 || sep > 32) return false;
            string key = line.Substring(0, sep);
            bool measured = key == "frame" || key == "out_time_us" || key == "total_size" || key == "speed";
            bool protocol = measured || key == "out_time" || key == "out_time_ms" || key == "progress" || key == "bitrate" ||
                key == "fps" || key == "drop_frames" || key == "dup_frames" || (key.StartsWith("stream_", StringComparison.Ordinal) && key.EndsWith("_q", StringComparison.Ordinal));
            if (!protocol || item == null || item.Watch == null) return protocol;
            // FFmpeg keeps writing the same ASCII progress record while blocked. Its own
            // status pipe is real I/O, but cannot serve as evidence of media processing.
            Interlocked.Add(ref item.ReportBytes, line.Length + 2);
            if (!measured) return true;
            string data = line.Substring(sep + 1).Trim();
            if (key == "speed" && data.EndsWith("x",StringComparison.Ordinal)) data = data.Substring(0, data.Length - 1);
            double value;
            if (data.Length > 32 || !double.TryParse(data, NumberStyles.Float, CultureInfo.InvariantCulture, out value) ||
                double.IsNaN(value) || double.IsInfinity(value) || value < 0) return true;
            lock (gate) if (item.Owner != null) item.Watch.Progress(key, value, clock.Elapsed.TotalSeconds);
            return true;
        }

        internal sealed class ProgressWatch
        {
            readonly bool reports, hardware;
            internal double Output, LastProgress;
            internal double? Speed;
            double lastSample, activeAt, frames, bytes;
            double lastMeasuredActivity = double.NegativeInfinity;
            internal long? Cpu { get; private set; }
            internal ulong? Io { get; private set; }
            long previousReportBytes;
            bool evidence, advanced;
            internal bool Counted;
            internal string State = "running";

            internal ProgressWatch(double time, bool reportsProgress, bool hardwareEncoder)
            {
                reports = reportsProgress; hardware = hardwareEncoder;
                LastProgress = lastSample = activeAt = time;
            }

            internal void Progress(string key, double value, double time)
            {
                bool moved = false;
                if (key == "out_time_us" && value > Output * 1000000 + .1) { Output = value / 1000000; moved = true; }
                if (key == "frame" && value > frames) { frames = value; moved = true; }
                if (key == "total_size" && value > bytes) { bytes = value; moved = true; }
                if (key == "speed") Speed = value;
                if (moved) { advanced = true; LastProgress = time; State = "progressing"; Counted = false; }
            }

            internal string Sample(double now, long? cpu, ulong? io, double? gpu, long reportBytes = 0)
            {
                bool continuous = now >= lastSample && now - lastSample <= IntervalMs / 1000.0 * 3;
                bool both = cpu.HasValue && io.HasValue && Cpu.HasValue && Io.HasValue;
                evidence = continuous && both && (!hardware || gpu.HasValue);
                ulong telemetry = (ulong)Math.Max(0, reportBytes - previousReportBytes);
                bool fileActivity = io.HasValue && Io.HasValue && io.Value > Io.Value && io.Value - Io.Value > telemetry;
                bool activity = (cpu.HasValue && Cpu.HasValue && cpu.Value > Cpu.Value) || fileActivity || gpu.GetValueOrDefault() > .05;
                if (!evidence || activity) activeAt = now;
                if (activity) lastMeasuredActivity = now;
                Cpu = cpu; Io = io; previousReportBytes = reportBytes; lastSample = now;
                if (!reports) State = "unavailable";
                else if (now - LastProgress < QuietSeconds) State = advanced ? "progressing" : "running";
                else if (activity) State = "busy-without-progress";
                else if (!evidence) State = "unavailable";
                else if (now - activeAt >= QuietSeconds) State = "suspected-stall";
                else State = now - lastMeasuredActivity < QuietSeconds ? "busy-without-progress" : "unavailable";
                if (State != "suspected-stall") Counted = false;
                return State;
            }
        }

        internal sealed class Sampler
        {
            internal readonly List<Observation> Workers = new List<Observation>();
            internal Observation LastRender;
            readonly Dictionary<string,object> values = Empty();
            Dictionary<int,ProcessReading> prior = new Dictionary<int,ProcessReading>();
            double previousTime;
            Timer timer;
            readonly object workerGate = new object();
            bool sampling, stopped;
            GpuCounters gpu;
            readonly MemoryEpisode pressure = new MemoryEpisode();

            internal void Start() { timer = new Timer(Tick, null, 0, IntervalMs); }
            internal void Stop()
            {
                timer.Dispose();
                lock (workerGate) { stopped = true; if (!sampling && gpu != null) gpu.Dispose(); }
            }

            internal Dictionary<string,object> Copy(double now)
            {
                var result = new Dictionary<string,object>(values);
                var ffs = Workers.Where(w => w.Watch != null);
                var rendering = ffs.LastOrDefault(w => w.Encoder != null);
                var watching = ffs.FirstOrDefault(w => w.Watch.State == "suspected-stall") ?? rendering ?? ffs.FirstOrDefault();
                var encoding = rendering ?? LastRender;
                result["ffmpeg"] = ffs.Count();
                result["encoding"] = rendering != null;
                if (encoding != null)
                {
                    result["encoder"] = encoding.Encoder;
                    result["renderSeconds"] = Math.Max(0, (rendering != null ? now : encoding.End) - encoding.Started);
                    result["outputSeconds"] = encoding.Watch.Output;
                    result["renderSpeed"] = encoding.Watch.Speed;
                }
                result["progressState"] = watching != null ? watching.Watch.State : (encoding == null ? "idle" : encoding.Result);
                if (watching != null)
                {
                    result["silenceSeconds"] = Math.Max(0, now - watching.Watch.LastProgress);
                    result["ffmpegCpuMs"] = watching.Watch.Cpu / (double)TimeSpan.TicksPerMillisecond;
                    result["ffmpegIoBytes"] = watching.Watch.Io;
                }
                return result;
            }

            void Tick(object state)
            {
                lock (workerGate) { if (sampling || stopped) return; sampling = true; }
                try { Collect(); }
                catch (System.ComponentModel.Win32Exception) { }
                catch (InvalidOperationException) { }
                catch (DllNotFoundException) { }
                catch (EntryPointNotFoundException) { }
                finally { lock (workerGate) { sampling = false; if (stopped && gpu != null) gpu.Dispose(); } }
            }

            void Collect()
            {
                Observation[] workers;
                lock (gate) workers = Workers.ToArray();
                var pids = new HashSet<int> { appId };
                foreach (var worker in workers)
                {
                    pids.Add(worker.Id);
                    if (worker.Job != null) ProcessReading.AddJobIds(worker.Job, pids);
                }
                var readings = new Dictionary<int, ProcessReading>();
                foreach (int id in pids)
                {
                    var reading = ProcessReading.Read(id);
                    if (reading != null) readings.Add(id, reading);
                }
                if (gpu == null) gpu = new GpuCounters();
                var graphics = gpu.Read(new HashSet<int>(readings.Keys));
                double now = clock.Elapsed.TotalSeconds;
                long ticks = 0;
                foreach (var pair in readings)
                {
                    ProcessReading before;
                    if (prior.TryGetValue(pair.Key, out before) && before.Creation == pair.Value.Creation)
                        ticks += Math.Max(0, pair.Value.Cpu - before.Cpu);
                }
                double? cpu = prior.ContainsKey(appId) && readings.ContainsKey(appId) && now > previousTime ?
                    Math.Min(100, ticks / (now - previousTime) / (TimeSpan.TicksPerSecond * (double)Environment.ProcessorCount) * 100) : (double?)null;
                long? ram = readings.ContainsKey(appId) && readings.Values.All(r => r.Ram.HasValue) ?
                    readings.Values.Sum(r => r.Ram.Value) : (long?)null;
                var physical = new ProcessReading.PhysicalMemory { Length = (uint)Marshal.SizeOf(typeof(ProcessReading.PhysicalMemory)) };
                bool memoryKnown = ProcessReading.GlobalMemoryStatusEx(ref physical);
                bool memoryWarning = pressure.Sample(memoryKnown ? (int?)physical.Percent : null);
                int stalledWarnings = 0;
                lock (gate)
                {
                    if (active != this) return;
                    values["utc"] = DateTime.UtcNow.ToString("o", CultureInfo.InvariantCulture);
                    values["children"] = readings.Keys.Count(id => id != appId);
                    var previousRam = values["ramBytes"] as long?;
                    values["ramChangeBytes"] = ram - previousRam;
                    values["cpuPct"] = cpu; values["ramBytes"] = ram;
                    values["systemMemoryPct"] = memoryKnown ? (int?)physical.Percent : null;
                    values["systemAvailableBytes"] = memoryKnown ? (long?)physical.Available : null;
                    values["highMemoryPressure"] = memoryKnown ? (bool?)(physical.Percent >= 90) : null;
                    Peak("peakSystemMemoryPct", values["systemMemoryPct"]);
                    values["gpuPct"] = graphics.Busiest; values["gpuEncodePct"] = graphics.Encode; values["gpuDecodePct"] = graphics.Decode;
                    values["vramBytes"] = graphics.Memory;
                    Peak("peakCpuPct", cpu); Peak("peakRamBytes", ram); Peak("peakGpuPct", graphics.Busiest); Peak("peakVramBytes", graphics.Memory);
                    foreach (var worker in workers)
                    {
                        if (worker.Owner != this || worker.Watch == null) continue;
                        ProcessReading r; double processGpu;
                        readings.TryGetValue(worker.Id, out r);
                        var activity = worker.Encoder != null && worker.Encoder != "libx264" ? graphics.PerEncoder : graphics.PerProcess;
                        string observation = worker.Watch.Sample(now, r == null ? (long?)null : r.Cpu,
                            r == null ? null : r.Io, activity.TryGetValue(worker.Id, out processGpu) ? processGpu : (double?)null,
                            Interlocked.Read(ref worker.ReportBytes));
                        if (observation == "suspected-stall" && !worker.Watch.Counted)
                        { values["suspectedStalls"] = (int)values["suspectedStalls"] + 1; worker.Watch.Counted = true; stalledWarnings++; }
                    }
                }
                prior = readings; previousTime = now;
                if (memoryWarning) Diagnostics.ResourceWarning("memory_pressure");
                for (int i = 0; i < stalledWarnings; i++) Diagnostics.ResourceWarning("ffmpeg_stalled");
            }

            void Peak(string key, object value)
            {
                if (value != null && (values[key] == null || Convert.ToDouble(value) > Convert.ToDouble(values[key]))) values[key] = value;
            }
        }

        internal sealed class MemoryEpisode
        {
            int highReadings;
            bool reported;

            internal bool Sample(int? percent)
            {
                if (!percent.HasValue || percent < 90) highReadings = 0;
                else highReadings = Math.Min(2, highReadings + 1);
                if (percent.HasValue && percent < 85) reported = false;
                if (highReadings < 2 || reported) return false;
                reported = true;
                return true;
            }
        }

        internal sealed class ProcessReading
        {
            internal long Creation, Cpu;
            internal long? Ram;
            internal ulong? Io;

            [StructLayout(LayoutKind.Sequential)]
            struct Memory { public uint Size, Faults; public UIntPtr Peak, Working, PeakPaged, Paged, PeakNonPaged, NonPaged, Pagefile, PeakPagefile; }
            [StructLayout(LayoutKind.Sequential)]
            struct IoCounters { public ulong ReadOps, WriteOps, OtherOps, ReadBytes, WriteBytes, OtherBytes; }
            [StructLayout(LayoutKind.Sequential)]
            internal struct PhysicalMemory
            {
                public uint Length, Percent;
                public ulong Physical, Available, Pagefile, AvailPagefile, Virtual, AvailVirtual, Extended;
            }
            [DllImport("kernel32.dll")] static extern SafeFileHandle OpenProcess(uint rights, bool inherit, int pid);
            [DllImport("kernel32.dll")] static extern bool GetProcessTimes(SafeFileHandle process, out long created, out long exited, out long kernel, out long user);
            [DllImport("kernel32.dll")] static extern bool GetExitCodeProcess(SafeFileHandle process, out uint exitCode);
            [DllImport("psapi.dll")] static extern bool GetProcessMemoryInfo(SafeFileHandle process, ref Memory memory, uint size);
            [DllImport("kernel32.dll")] static extern bool GetProcessIoCounters(SafeFileHandle process, out IoCounters io);
            [DllImport("kernel32.dll")] static extern bool QueryInformationJobObject(SafeFileHandle job, int type, IntPtr data, uint bytes, IntPtr returned);
            [DllImport("kernel32.dll")] internal static extern bool GlobalMemoryStatusEx(ref PhysicalMemory memory);

            internal static ProcessReading Read(int id)
            {
                using (var handle = OpenProcess(0x1000, false, id)) // PROCESS_QUERY_LIMITED_INFORMATION
                {
                    if (handle.IsInvalid) return null;
                    long created, exited, kernel, user;
                    uint exitCode;
                    if (!GetExitCodeProcess(handle, out exitCode) || exitCode != 259 ||
                        !GetProcessTimes(handle, out created, out exited, out kernel, out user)) return null;
                    var point = new ProcessReading { Creation = created, Cpu = kernel + user };
                    var memory = new Memory { Size = (uint)Marshal.SizeOf(typeof(Memory)) };
                    if (GetProcessMemoryInfo(handle, ref memory, memory.Size)) point.Ram = (long)memory.Working.ToUInt64();
                    IoCounters io;
                    if (GetProcessIoCounters(handle, out io)) point.Io = io.ReadBytes + io.WriteBytes + io.OtherBytes;
                    return point;
                }
            }

            internal static void AddJobIds(SafeFileHandle job, HashSet<int> ids)
            {
                if (job.IsClosed || job.IsInvalid) return;
                const int max = 256;
                int size = 8 + max * IntPtr.Size;
                IntPtr buffer = Marshal.AllocHGlobal(size);
                try
                {
                    if (!QueryInformationJobObject(job, 3, buffer, (uint)size, IntPtr.Zero)) return;
                    int count = Math.Min(max, Math.Max(0, Marshal.ReadInt32(buffer, 4)));
                    for (int i = 0; i < count; i++)
                    {
                        long pid = Marshal.ReadIntPtr(buffer, 8 + i * IntPtr.Size).ToInt64();
                        if (pid > 0 && pid <= int.MaxValue) ids.Add((int)pid);
                    }
                }
                catch (ObjectDisposedException) { } // A download can finish between snapshot and sample.
                finally { Marshal.FreeHGlobal(buffer); }
            }
        }

        internal sealed class GpuSample
        {
            readonly HashSet<int> pids;
            readonly Dictionary<string,double> engines = new Dictionary<string,double>(StringComparer.OrdinalIgnoreCase);
            internal readonly Dictionary<int,double> PerProcess = new Dictionary<int,double>();
            internal readonly Dictionary<int,double> PerEncoder = new Dictionary<int,double>();
            internal double? Busiest, Encode, Decode;
            internal long? Memory;
            internal GpuSample(HashSet<int> pids) { this.pids = pids; }

            internal void Add(string instance, double value, bool memory)
            {
                if (string.IsNullOrEmpty(instance) || !instance.StartsWith("pid_", StringComparison.OrdinalIgnoreCase) ||
                    value < 0 || double.IsNaN(value) || double.IsInfinity(value)) return;
                int split = instance.IndexOf('_', 4), id;
                if (split < 5 || !int.TryParse(instance.Substring(4, split - 4), NumberStyles.None, CultureInfo.InvariantCulture, out id) || !pids.Contains(id)) return;
                if (memory) { if (value < long.MaxValue / 4096) Memory = Memory.GetValueOrDefault() + (long)value; return; }
                // The rest of the instance identifies the physical adapter/engine, common to contributing PIDs.
                string engine = instance.Substring(split + 1);
                int marker = engine.IndexOf("_engtype_", StringComparison.OrdinalIgnoreCase);
                if (marker < 0) return;
                double prior; engines.TryGetValue(engine, out prior);
                engines[engine] = Math.Min(100, prior + value);
                PerProcess.TryGetValue(id, out prior);
                PerProcess[id] = Math.Max(prior, Math.Min(100, value));
                if (engine.EndsWith("_engtype_VideoEncode", StringComparison.OrdinalIgnoreCase))
                {
                    PerEncoder.TryGetValue(id, out prior);
                    PerEncoder[id] = Math.Max(prior, Math.Min(100, value));
                }
            }

            internal void Finish()
            {
                foreach (var pair in engines)
                {
                    Busiest = Math.Max(Busiest.GetValueOrDefault(), pair.Value);
                    if (pair.Key.EndsWith("_engtype_VideoEncode", StringComparison.OrdinalIgnoreCase))
                        Encode = Math.Max(Encode.GetValueOrDefault(), pair.Value);
                    if (pair.Key.EndsWith("_engtype_VideoDecode", StringComparison.OrdinalIgnoreCase))
                        Decode = Math.Max(Decode.GetValueOrDefault(), pair.Value);
                }
            }
        }

        sealed class GpuCounters : IDisposable
        {
            IntPtr query, engines, memory;
            bool unavailable;
            [DllImport("pdh.dll", CharSet=CharSet.Unicode)] static extern uint PdhOpenQueryW(string source, UIntPtr user, out IntPtr handle);
            [DllImport("pdh.dll", CharSet=CharSet.Unicode)] static extern uint PdhAddEnglishCounterW(IntPtr query, string path, UIntPtr user, out IntPtr counter);
            [DllImport("pdh.dll")] static extern uint PdhCollectQueryData(IntPtr query);
            [DllImport("pdh.dll")] static extern uint PdhCloseQuery(IntPtr query);
            [DllImport("pdh.dll", CharSet=CharSet.Unicode)] static extern uint PdhGetFormattedCounterArrayW(IntPtr counter, uint format, ref uint size, out uint count, IntPtr result);
            [StructLayout(LayoutKind.Sequential)]
            struct Item { public IntPtr Name; public uint Status; public double Value; }

            internal GpuSample Read(HashSet<int> pids)
            {
                var result = new GpuSample(pids);
                if (unavailable) return result;
                try
                {
                    if (query == IntPtr.Zero)
                    {
                        if (PdhOpenQueryW(null, UIntPtr.Zero, out query) != 0) { unavailable = true; return result; }
                        if (PdhAddEnglishCounterW(query, @"\GPU Engine(*)\Utilization Percentage", UIntPtr.Zero, out engines) != 0) engines = IntPtr.Zero;
                        if (PdhAddEnglishCounterW(query, @"\GPU Process Memory(*)\Dedicated Usage", UIntPtr.Zero, out memory) != 0) memory = IntPtr.Zero;
                        if (engines == IntPtr.Zero && memory == IntPtr.Zero) { unavailable = true; Dispose(); return result; }
                    }
                    if (PdhCollectQueryData(query) == 0)
                    {
                        ReadCounter(engines, result, false);
                        ReadCounter(memory, result, true);
                        result.Finish();
                    }
                }
                catch (DllNotFoundException) { unavailable = true; }
                catch (EntryPointNotFoundException) { unavailable = true; }
                return result;
            }

            static void ReadCounter(IntPtr counter, GpuSample sample, bool memory)
            {
                if (counter == IntPtr.Zero) return;
                uint size = 0, count; const uint format = 0x200 | 0x8000; // DOUBLE, NOCAP100 (memory is bytes).
                if (PdhGetFormattedCounterArrayW(counter, format, ref size, out count, IntPtr.Zero) != 0x800007D2 ||
                    size == 0 || size > 4 * 1024 * 1024) return;
                uint allocated = size;
                IntPtr buffer = Marshal.AllocHGlobal((int)allocated);
                try
                {
                    if (PdhGetFormattedCounterArrayW(counter, format, ref size, out count, buffer) != 0) return;
                    int stride = Marshal.SizeOf(typeof(Item));
                    if (count > allocated / stride) return;
                    for (int i = 0; i < count; i++)
                    {
                        var entry = (Item)Marshal.PtrToStructure(IntPtr.Add(buffer, i * stride), typeof(Item));
                        if (entry.Status <= 1 && entry.Name != IntPtr.Zero) sample.Add(Marshal.PtrToStringUni(entry.Name), entry.Value, memory);
                    }
                }
                finally { Marshal.FreeHGlobal(buffer); }
            }

            public void Dispose()
            {
                if (query != IntPtr.Zero) PdhCloseQuery(query);
                query = engines = memory = IntPtr.Zero;
            }
        }
    }
}
