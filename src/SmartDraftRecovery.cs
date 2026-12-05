using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Controls;
using System.Windows.Threading;

namespace Amk
{
    internal sealed partial class SmartEditView
    {
        readonly object montageDraftGate = new object();
        readonly DispatcherTimer montageDraftTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(30) };
        readonly string montageDraftId = Guid.NewGuid().ToString("N");
        FileStream montageDraftLease;
        string recoveredMontageDraft;
        int montageDraftGeneration;
        bool writingMontageDraft;

        static string MontageDraftDirectory { get { return Path.Combine(Library.Data, "Montagens recuperáveis"); } }
        string MontageDraftFile { get { return Path.Combine(MontageDraftDirectory, montageDraftId + ".amksmart"); } }
        static string MontageDraftLock(string file) { return Path.ChangeExtension(file, ".lock"); }

        void WireMontageDraftRecovery(ContextMenu menu)
        {
            var recover = AddMenu(menu, "Recuperar última montagem", RecoverMontageDraftAsync);
            menu.Opened += delegate { recover.IsEnabled = FindRecoverableMontage() != null; };
            montageDraftTimer.Tick += async delegate { await WriteMontageDraftAsync(); };
        }

        void QueueMontageDraft()
        {
            if (!disposed && !App.TemporaryProfile && dirty && !montageDraftTimer.IsEnabled) montageDraftTimer.Start();
        }

        internal async Task WriteMontageDraftAsync()
        {
            if (writingMontageDraft || IsBusy) return;
            montageDraftTimer.Stop();
            if (!dirty || disposed) return;
            string file = MontageDraftFile;
            string stage = Path.Combine(MontageDraftDirectory, "." + Guid.NewGuid().ToString("N") + ".amksmart");
            int generation = montageDraftGeneration;
            var snapshot = Project.Clone();
            writingMontageDraft = true;
            try
            {
                await Task.Run(delegate {
                    Directory.CreateDirectory(Path.GetDirectoryName(file));
                    lock (montageDraftGate)
                    {
                        if (generation != montageDraftGeneration) return;
                        if (montageDraftLease == null)
                            montageDraftLease = new FileStream(MontageDraftLock(file), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
                    }
                    try
                    {
                        snapshot.Save(stage);
                        lock (montageDraftGate)
                        {
                            if (generation != montageDraftGeneration) return;
                            if (File.Exists(file)) File.Replace(stage, file, null);
                            else File.Move(stage, file);
                        }
                    }
                    finally { DeleteFile(stage); }
                });
            }
            catch (Exception error)
            {
                if (!(error is IOException || error is UnauthorizedAccessException || error is InvalidOperationException || error is InvalidDataException)) throw;
                if (!disposed) Diagnostics.Failure("montagem", "draft-write", error);
            }
            finally { writingMontageDraft = false; }
        }

        void ClearMontageDraft(bool release = false)
        {
            montageDraftTimer.Stop();
            lock (montageDraftGate)
            {
                montageDraftGeneration++;
                DeleteFile(MontageDraftFile);
                if (release && montageDraftLease != null)
                {
                    montageDraftLease.Dispose();
                    montageDraftLease = null;
                    DeleteFile(MontageDraftLock(MontageDraftFile));
                }
            }
        }

        string FindRecoverableMontage()
        {
            if (App.TemporaryProfile || !Directory.Exists(MontageDraftDirectory)) return null;
            try
            {
                foreach (var file in new DirectoryInfo(MontageDraftDirectory).EnumerateFiles("*.amksmart")
                    .Where(item => !item.Name.StartsWith(".") && !string.Equals(item.FullName, MontageDraftFile, StringComparison.OrdinalIgnoreCase))
                    .OrderByDescending(item => item.LastWriteTimeUtc))
                {
                    try
                    {
                        using (new FileStream(MontageDraftLock(file.FullName), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None))
                            if (file.Exists) return file.FullName;
                    }
                    catch (IOException) { }
                }
            }
            catch (Exception error)
            {
                if (!(error is IOException || error is UnauthorizedAccessException)) throw;
            }
            return null;
        }

        internal async Task RecoverMontageDraftAsync()
        {
            string file = FindRecoverableMontage();
            if (file == null || IsBusy || !await CanReplaceAsync()) return;
            await RunAsync("Recuperando montagem…", async token => {
                var snapshot = await Task.Run(() => SmartProject.Load(file), token);
                token.ThrowIfCancellationRequested();
                ResetProject(snapshot, null);
                recoveredMontageDraft = file;
                dirty = true;
                QueueMontageDraft();
                Status("Montagem recuperada. Use Salvar para escolher o nome e a pasta.");
            });
        }

        void FinishRecoveredMontage()
        {
            if (recoveredMontageDraft == null) return;
            string file = recoveredMontageDraft;
            recoveredMontageDraft = null;
            if (!File.Exists(file)) return;
            try
            {
                using (new FileStream(MontageDraftLock(file), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None))
                    DeleteFile(file);
                if (!File.Exists(file)) DeleteFile(MontageDraftLock(file));
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }
}
