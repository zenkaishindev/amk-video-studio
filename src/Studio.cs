using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Input;
using System.Windows.Threading;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using Microsoft.Win32;
using Path = System.IO.Path;

namespace Amk
{
    internal class Job
    {
        public string File, Preview, Poster, ResultPoster, State = "Na fila", Exported;
        public double Progress;
        public Probe OriginalInfo;
        public double TrimStart, TrimEnd, UsedVideoStart, UsedVideoEnd;
        public double? KeyTime, Cursor;
        public Vision Source;
        public Plan Plan, Suggested;
        public Check Check;
        public bool Manual;
        public bool? LastPreparedMusical;
        public OutputFraming Framing = new OutputFraming();
        public CameraFocus Focus = new CameraFocus();
        public List<CaptionCue> Captions = new List<CaptionCue>();
        public readonly LayerSequence Layers = new LayerSequence();
        public int FocusRevision;
        public override string ToString()
        {
            return Path.GetFileName(File);
        }
    }

    internal sealed partial class Studio
    {
        internal Window Window;
        internal Library Settings;
        internal Track Track;
        internal Music Music;
        internal readonly List<Job> Jobs = new List<Job>();
        internal Job Active;
        internal string Cache;
        readonly CancellationTokenSource lifetime = new CancellationTokenSource();
        CancellationTokenSource operation;
        bool busy, closing, closed, playingA, playingB, listening;
        int auditionVersion, selectionVersion;
        readonly MediaPlayer audio = new MediaPlayer();
        readonly DispatcherTimer timer = new DispatcherTimer();
        internal double RangeStart;
        internal T C<T>(string name)
            where T : FrameworkElement
        {
            return (T)Window.FindName(name);
        }

        Button B(string n)
        {
            return C<Button>(n);
        }

        TextBlock L(string n)
        {
            return C<TextBlock>(n);
        }

        internal void Status(string s)
        {
            var status = L("Status");
            if (status.Text == s) return;
            status.Text = s;
            status.ToolTip = s;
        }

        internal static async Task<Studio> CreateForStartupAsync(CancellationToken token)
        {
            var window = await App.WindowFromResourceAsync(token);
            try
            {
                token.ThrowIfCancellationRequested();
                var studio = new Studio(null, true, window);
                token.ThrowIfCancellationRequested();
                return studio;
            }
            catch
            {
                window.Close();
                throw;
            }
        }

        internal Studio(string researchRoot = null, bool deferStartupTutorial = false)
            : this(researchRoot, deferStartupTutorial, null)
        {
        }

        // Keep the original two-argument/reflection entry point synchronous.
        // Startup alone supplies a tree whose asynchronous parse has completed.
        internal Studio(string researchRoot, bool deferStartupTutorial, Window preparedWindow)
        {
            this.deferStartupTutorial = deferStartupTutorial;
            Settings = Library.Load();
            Cache = Path.Combine(Library.Data, "Previa", Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(Cache);
            Window = preparedWindow ?? App.WindowFromResource();
            if (App.SilentTestPlayback)
            {
                C<MediaElement>("Original").IsMuted = true;
                C<MediaElement>("Result").IsMuted = true;
                audio.IsMuted = true;
            }
            App.DarkTitle(Window);
            Window.Height = Math.Min(Window.Height, SystemParameters.WorkArea.Height);
            ApplyTheme();
            WireWorkspaceMenus();
            InitAssistantView();
            InitScreenMode();
            InitWorkspace(null);
            Window.AllowDrop = true;
            Window.PreviewDragOver += (s, e) =>
            {
                if (currentPage == StudioPage.Smart) return;
                e.Effects = currentPage == StudioPage.Editor && !busy && e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Copy : DragDropEffects.None;
                e.Handled = true;
            };
            Window.Drop += async (s, e) =>
            {
                if (currentPage == StudioPage.Editor && !busy && e.Data.GetDataPresent(DataFormats.FileDrop))
                {
                    var files = (string[])e.Data.GetData(DataFormats.FileDrop);
                    var songs = files.Where(IsMusicFile).ToList();
                    if (files.Length != songs.Count)
                        await AddVideos(files.Where(f => !IsMusicFile(f)));
                    if (songs.Count == 1 && !closed)
                        await UseTrack(null, songs[0]);
                    else if (songs.Count > 1)
                        Status("Escolha uma música por edição. Você pode guardar várias na pasta Músicas novas.");
                }
            };
            B("Add").Click += async (s, e) =>
            {
                var d = new OpenFileDialog
                {
                    Title = "Adicionar vídeos",
                    InitialDirectory = Library.VideoInbox,
                    Filter = "Vídeos|*.mp4;*.mov;*.m4v;*.mkv;*.avi;*.webm",
                    Multiselect = true
                };
                if (d.ShowDialog(Window) == true)
                    await AddVideos(d.FileNames);
            };
            B("Choose").Click += async (s, e) => await PickSong();
            B("CaptionAddVideo").Click += delegate { if (B("Add").IsEnabled) B("Add").RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); };
            B("LibraryButton").Click += async (s, e) => await LibraryDialog();
            B("Queue").Click += (s, e) => QueueDialog();
            B("Prefs").Click += (s, e) => Preferences();
            B("Sync").Click += async (s, e) => await Sync();
            B("BuildMontage").Click += async (s, e) => await PrepareBatch(false);
            B("Export").Click += async (s, e) => await Export();
            B("PlayA").Click += (s, e) => Play(false);
            B("PlayB").Click += (s, e) => Play(true);
            B("Listen").Click += async (s, e) => await Audition();
            B("Auto").Click += async (s, e) => await AutoSelect();
            B("OpenFolder").Click += (s, e) =>
            {
                if (Directory.Exists(Settings.Folder))
                    Process.Start(new ProcessStartInfo { FileName = Settings.Folder, UseShellExecute = true });
            };
            InitTimelines();
            InitPresetView();
            InitMonitor();
            InitTracks();
            InitEditorHelp();
            InitFraming();
            InitCameraFocus();
            InitLayerEditor();
            InitMixer();
            InitFocusVoice();
            InitGuide();
            WireDiagnostics();
            WireWorkspace();
            WireMotion();
            WireNavigationHistory();
            WireEditingShortcuts();
            WireCommandSearch();
            foreach (bool right in new[]
            {
                false,
                true
            }

            )
            {
                bool r = right;
                var player = C<MediaElement>(r ? "Result" : "Original");
                player.MediaEnded += (s, e) =>
                {
                    player.Stop();
                    if (r) inspectedResult = pendingResultSeek = null;
                    player.Visibility = Visibility.Hidden;
                    SetPlaying(r, false);
                    UpdateMonitorTransport();
                    if (!r) RequestMonitor(true);
                };
                player.MediaFailed += (s, e) =>
                {
                    if (player.Source != null)
                    {
                        Diagnostics.Failure("playback", "play", e.ErrorException, new Dictionary<string,object> { { "view", r ? "result" : "origin" } });
                        SetPlaying(r, false);
                        player.Visibility = Visibility.Hidden;
                        Status("A prévia não pôde ser reproduzida pelo Windows. " + e.ErrorException.Message);
                    }
                };
                player.Volume = App.SilentTestPlayback ? 0 : 1;
                SetPlaying(r, false);
            }

            audio.MediaEnded += (s, e) => StopAudio();
            audio.MediaFailed += (s, e) =>
            {
                Diagnostics.Failure("playback", "audio", e.ErrorException);
                StopAudio();
                Status("O Windows não conseguiu reproduzir o trecho.");
            };
            timer.Interval = TimeSpan.FromMilliseconds(150);
            timer.Tick += (s, e) =>
            {
                foreach (bool r in new[]
                {
                    false,
                    true
                }

                )
                    if (r ? playingB : playingA)
                    {
                        var p = C<MediaElement>(r ? "Result" : "Original");
                        if (!r && Active != null && Active.OriginalInfo != null)
                        {
                            if (!pendingOriginalSeek.HasValue && p.Position.TotalSeconds >= Active.TrimStart)
                            {
                                RememberPlaybackCursor(p);
                                if (p.Position.TotalSeconds >= Active.TrimEnd) { p.Pause(); SetPlaying(false, false); RequestMonitor(true); }
                            }
                        }
                    }
                if (playingA || playingB) UpdateMonitorTransport();
            };
            timer.Start();
            Window.Closing += async (s, e) =>
            {
                if (closingSmart) { e.Cancel = true; return; }
                if (downloading != null)
                {
                    e.Cancel = true;
                    closingSmart = true;
                    Task idle = downloadIdle.Task;
                    downloading.Cancel();
                    try { await idle; }
                    finally { closingSmart = false; }
                    // Re-enter Closing only after this attempt has unwound and the worker has stopped.
                    if (!closed) await Window.Dispatcher.InvokeAsync(new Action(Window.Close), DispatcherPriority.Background);
                    return;
                }
                var pendingCaptions = captionWrites.Values.Where(t => !t.IsCompleted).ToArray();
                if (pendingCaptions.Length != 0)
                {
                    e.Cancel = true;
                    closingSmart = true;
                    try { await Task.WhenAll(pendingCaptions); }
                    finally { closingSmart = false; }
                    if (!closed) await Window.Dispatcher.InvokeAsync(new Action(Window.Close), DispatcherPriority.Background);
                    return;
                }
                if (smartEdit != null && smartEdit.IsBusy)
                {
                    e.Cancel = true;
                    closingSmart = true;
                    smartEdit.CancelOperation();
                    try { await smartEdit.WhenIdle; }
                    finally { closingSmart = false; }
                    if (!closed) await Window.Dispatcher.InvokeAsync(new Action(Window.Close), DispatcherPriority.Background);
                    return;
                }
                if (smartEdit != null && !smartCloseApproved && smartEdit.HasUnsavedChanges)
                {
                    e.Cancel = true;
                    closingSmart = true;
                    try { smartCloseApproved = await smartEdit.ConfirmDiscardAsync(); }
                    finally { closingSmart = false; }
                    if (smartCloseApproved && !closed) await Window.Dispatcher.InvokeAsync(new Action(Window.Close), DispatcherPriority.Background);
                    return;
                }
                if (busy)
                {
                    e.Cancel = true;
                    closing = true;
                    operation.Cancel();
                    Status("Encerrando o processamento…");
                }
            };
            Window.Closed += (s, e) =>
            {
                closed = true;
                if (smartEdit != null) smartEdit.Dispose();
                StopTracks();
                CancelSuggestion();
                lifetime.Cancel();
                timer.Stop();
                StopMedia();
                try
                {
                    Settings.Save();
                    foreach (string f in Directory.GetFiles(Cache))
                        File.Delete(f);
                    Directory.Delete(Cache);
                }
                catch (IOException)
                {
                }
                catch (UnauthorizedAccessException)
                {
                }
            };
            var editTabs = C<TabControl>("EditTabs");
            editTabs.SelectionChanged += async (s, e) =>
            {
                if (e.OriginalSource != editTabs) return;
                RecordToolSelection(editTabs.SelectedItem as TabItem);
                RefreshFocusEditor();
                DismissEditorHelp();
                RequestMonitor(false);
                if (!C<TabItem>("BeatTab").IsSelected) { if (listening) StopAudio(); return; }
                if (busy || Music != null) return;
                var defaultTrack = Settings.Tracks.FirstOrDefault(t => t.Id == Settings.Default && File.Exists(Library.PathFor(t)));
                if (defaultTrack != null)
                    await UseTrack(defaultTrack, null, false);
            };
            Refresh();
        }

        bool CanSeek()
        {
            return !busy && Music != null;
        }

        internal async Task AddVideos(IEnumerable<string> paths)
        {
            var watch = Stopwatch.StartNew();
            var added = new List<Job>();
            foreach (string path in paths)
            {
                string ext = Path.GetExtension(path).ToLowerInvariant();
                if (!new[]
                {
                    ".mp4",
                    ".mov",
                    ".m4v",
                    ".mkv",
                    ".avi",
                    ".webm"
                }.Contains(ext) || !File.Exists(path))
                    continue;
                if (Jobs.Any(queued => string.Equals(queued.File, path, StringComparison.OrdinalIgnoreCase)))
                    continue;
                var j = new Job
                {
                    File = Path.GetFullPath(path)
                };
                ApplyInitialMixerSettings(j);
                Jobs.Add(j);
                added.Add(j);
            }

            if (added.Count == 0)
            {
                Diagnostics.Event("interface", "import", new Dictionary<string,object> { { "count", 0 }, { "queued", Jobs.Count } }, watch.Elapsed.TotalMilliseconds);
                Status("Escolha um vídeo novo para a fila.");
                return;
            }

            await Select(added[0]);
            if (!closed && Active == added[0] && Active.OriginalInfo != null && Active.Poster != null)
                GuideActionDone(GuideStage.Add);
            Diagnostics.Event("interface", "import", new Dictionary<string,object> { { "count", added.Count }, { "queued", Jobs.Count } }, watch.Elapsed.TotalMilliseconds);
            if (!closed)
                Status(Jobs.Count == 1 ? "Vídeo na fila." : "Fila com " + Jobs.Count + " vídeos.");
            Refresh();
        }

        async Task<string> Poster(string file)
        {
            string poster = Path.Combine(Cache, Guid.NewGuid() + ".jpg");
            await Task.Run(() => Media.FF(new[] { "-i", file, "-map", "0:V:0", "-vf", "scale=384:384:force_original_aspect_ratio=decrease", "-frames:v", "1", "-q:v", "3", "-update", "1", poster }, lifetime.Token));
            return poster;
        }

        void ImageFile(string n, string path)
        {
            var image = C<Image>(n);
            image.Source = null;
            if (!File.Exists(path))
                return;
            var bmp = new BitmapImage();
            bmp.BeginInit();
            bmp.CacheOption = BitmapCacheOption.OnLoad;
            bmp.UriSource = new Uri(path);
            bmp.EndInit();
            bmp.Freeze();
            image.Source = bmp;
        }

        internal async Task Select(Job job)
        {
            if (Active != job) CancelFocusVoice();
            CancelMonitor(true);
            int version = ++selectionVersion;
            CancelSuggestion();
            pendingOriginalSeek = null;
            StopMedia();
            Active = job;
            pendingResultSeek = null;
            DisplayMonitor(job != null && job.Preview != null);
            foreach (string n in new[]
            {
                "Original",
                "Result"
            }

            )
            {
                var p = C<MediaElement>(n);
                p.Close();
                p.Source = null;
                p.Visibility = Visibility.Hidden;
            }

            C<StackPanel>("EmptyA").Visibility = job == null ? Visibility.Visible : Visibility.Collapsed;
            C<StackPanel>("EmptyB").Visibility = job == null || job.Preview == null ? Visibility.Visible : Visibility.Collapsed;
            L("CaptionA").Text = job == null ? "Aguardando vídeo" : Path.GetFileName(job.File);
            L("CaptionB").Text = job == null || job.Preview == null ? "Aguardando edição" :
                job.Manual ? "Montagem com o som do vídeo" : "Montagem com Beat Sync";
            ImageFile("PosterA", null);
            ImageFile("PosterB", null);
            if (Music != null)
                RangeStart = job != null && (job.Plan ?? job.Suggested) != null ? (job.Plan ?? job.Suggested).Start : CurrentMusicStart();
            UpdateVideoStrip();
            DrawWave();
            Refresh();
            if (job == null)
                return;
            var watch = Stopwatch.StartNew();
            try
            {
                await EnsureVideoInfo(job, lifetime.Token);
                if (version != selectionVersion || closed) return;
                RememberHomeVideo(job.File);
                UpdateVideoStrip();
                if (job.Poster == null)
                    job.Poster = await Poster(job.File);
                if (version != selectionVersion || closed)
                    return;
                ImageFile("PosterA", job.Poster);
                if (job.Cursor.HasValue || job.TrimStart > 0)
                    InspectOriginal(job.Cursor ?? job.TrimStart);
                if (job.Preview != null)
                {
                    if (job.ResultPoster == null)
                        job.ResultPoster = await Poster(job.Preview);
                    if (version == selectionVersion && !closed)
                        ImageFile("PosterB", job.ResultPoster);
                }
                Diagnostics.Event("interface", "select", new Dictionary<string,object> { { "queued", Jobs.Count }, { "width", job.OriginalInfo.W },
                    { "height", job.OriginalInfo.H }, { "fps", job.OriginalInfo.Fps }, { "durationSec", job.OriginalInfo.Duration }, { "hasAudio", job.OriginalInfo.Aud != null } }, watch.Elapsed.TotalMilliseconds);
            }
            catch (OperationCanceledException)
            {
            }
            catch (Exception ex)
            {
                Diagnostics.Failure("interface", "select", ex, elapsedMs: watch.Elapsed.TotalMilliseconds);
                if (!closed && version == selectionVersion)
                    Status(ex.Message);
            }
            if (version == selectionVersion && !closed)
            {
                DisplayMonitor(job.Preview != null);
                RequestMonitor(false);
                UpdateTracks();
            }
        }

        readonly Stopwatch[] playbackTime = { new Stopwatch(), new Stopwatch() };

        void SetPlaying(bool right, bool value)
        {
            if (right && value) inspectedResult = null;
            var elapsed = playbackTime[right ? 1 : 0];
            if (value != elapsed.IsRunning)
            {
                if (value) elapsed.Restart(); else elapsed.Stop();
                Diagnostics.Event("playback", value ? "play" : "pause", new Dictionary<string,object> { { "view", right ? "result" : "origin" } },
                    value ? (double?)null : elapsed.Elapsed.TotalMilliseconds);
            }
            if (right)
                playingB = value;
            else
                playingA = value;
            var button = B(right ? "PlayB" : "PlayA");
            button.Content = value ? "Ⅱ" : "▶";
            System.Windows.Automation.AutomationProperties.SetName(button, (value ? "Pausar " : "Reproduzir ") + (right ? "a prévia" : "o original"));
        }

        void StopMedia()
        {
            inspectedResult = pendingResultSeek = null;
            if (playingA && Active != null && Active.OriginalInfo != null)
                RememberPlaybackCursor(C<MediaElement>("Original"));
            CancelMonitor(false);
            StopAudio();
            foreach (bool r in new[]
            {
                false,
                true
            }

            )
            {
                var p = C<MediaElement>(r ? "Result" : "Original");
                p.Stop();
                p.Visibility = Visibility.Hidden;
                SetPlaying(r, false);
            }
        }

        void Play(bool right)
        {
            if (Active == null)
                return;
            var p = C<MediaElement>(right ? "Result" : "Original");
            string file = right ? Active.Preview : Active.File;
            if (file == null)
                return;
            if (showResult != right) ChooseMonitor(right);
            if (right ? playingB : playingA)
            {
                p.Pause();
                if (right) inspectedResult = p.Position.TotalSeconds;
                if (!right) RememberPlaybackCursor(p);
                SetPlaying(right, false);
                UpdateMonitorTransport();
                if (!right) RequestMonitor(true);
                return;
            }

            StopAudio();
            var other = C<MediaElement>(right ? "Original" : "Result");
            other.Pause();
            SetPlaying(!right, false);
            var uri = new Uri(file);
            bool opening = p.Source != uri;
            if (!right && Active.OriginalInfo != null)
            {
                double at = opening ? Active.Cursor ?? Active.TrimStart : pendingOriginalSeek ?? p.Position.TotalSeconds;
                if (at < Active.TrimStart || at >= Active.TrimEnd - .5 / Math.Max(1, Active.OriginalInfo.Fps))
                    at = Active.TrimStart;
                if (opening || pendingOriginalSeek.HasValue) pendingOriginalSeek = at;
                if (opening) p.Source = uri;
                p.Position = TimeSpan.FromSeconds(at);
            }
            else if (opening) p.Source = uri;
            p.Visibility = Visibility.Visible;
            p.SpeedRatio = previewSpeed;
            p.Play();
            SetPlaying(right, true);
            UpdateMonitorTransport();
            if (!right) RequestMonitor(true);
        }

        static readonly string[] AudioExtensions = { ".mp3", ".wav", ".m4a", ".flac", ".aac", ".ogg", ".opus", ".aif", ".aiff", ".wma" };

        static bool IsMusicFile(string file)
        {
            return AudioExtensions.Contains(Path.GetExtension(file), StringComparer.OrdinalIgnoreCase);
        }

        async Task PickSong()
        {
            var d = new OpenFileDialog
            {
                Title = "Escolher música",
                InitialDirectory = Library.Inbox,
                Filter = "Músicas|" + string.Join(";", AudioExtensions.Select(ext => "*" + ext))
            };
            if (d.ShowDialog(Window) == true)
                await UseTrack(null, d.FileName);
        }

        string metricsOperation;

        void ReportActivity()
        {
            StudioMetrics.Context(metricsOperation ?? (downloading != null ? "download" :
                currentPage == StudioPage.Editor ? "editor" : currentPage == StudioPage.Smart ? "montage" : "idle"),Jobs.Count);
        }

        void Begin(string message,string stage="beat-sync")
        {
            CancelSuggestion();
            CancelMonitor(false);
            StopTracks();
            StopMedia();
            operation = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
            busy = true;
            metricsOperation=stage;
            Status(message);
            Refresh();
        }

        void End()
        {
            busy = false;
            metricsOperation=null;
            operation.Dispose();
            operation = null;
            C<ProgressBar>("Progress").Value = 0;
            Refresh();
            if (closing)
                Window.Close();
            else { RequestMonitor(false); UpdateTracks(); }
        }

        internal async Task<bool> UseTrack(Track existing, string path, bool remember = true)
        {
            if (busy)
                return false;
            Begin("Analisando a música…");
            var ct = operation.Token;
            bool ready = false;
            var watch = Stopwatch.StartNew();
            try
            {
                string file = existing != null ? Library.PathFor(existing) : path;
                var prepared = await Task.Run(() => Settings.Prepare(file, existing, ct, f => Window.Dispatcher.BeginInvoke(new Action(() =>
                {
                    if (busy)
                        C<ProgressBar>("Progress").Value = f * 100;
                }))), ct);
                var item = prepared.Track;
                Invalidate(musicOnly: true);
                Track = item;
                Music = prepared.Music;
                if (remember)
                    Settings.Last = item.Id;
                RangeStart = Math.Min(Music.Duration - 10, item.Selection == "manual" ? item.Start : item.LastPreview);
                if (item.Selection == "range")
                    RangeStart = Math.Max(item.Start, Math.Min(item.EndStart, RangeStart));
                Settings.Save();
                L("SongName").Text = item.Name;
                L("SongName").ToolTip = item.Name;
                DrawWave();
                Status(prepared.Reused ? "Análise carregada. Música pronta para sincronizar." : "Música analisada e salva em Músicas processadas.");
                ready = true;
                Diagnostics.Event("beat-sync", "analyze", new Dictionary<string,object> { { "durationSec", Music.Duration }, { "cached", prepared.Reused } }, watch.Elapsed.TotalMilliseconds);
            }
            catch (OperationCanceledException)
            {
                Diagnostics.Event("beat-sync", "cancel", elapsedMs: watch.Elapsed.TotalMilliseconds);
                Status("Análise cancelada.");
            }
            catch (Exception ex)
            {
                Diagnostics.Failure("beat-sync", "analyze", ex, elapsedMs: watch.Elapsed.TotalMilliseconds);
                Status(ex.Message);
            }
            finally
            {
                End();
                if (ready && !closed && Active != null && Active.KeyTime.HasValue) SuggestSelection();
            }
            return ready;
        }

        async Task AutoSelect()
        {
            if (busy || Music == null)
                return;
            Invalidate(musicOnly: true);
            Begin("Escolhendo o melhor trecho musical…");
            var ct = operation.Token;
            var watch = Stopwatch.StartNew();
            try
            {
                var v = Active == null ? new Vision
                {
                    Info = new Probe
                    {
                        Duration = 10
                    },
                    Rate = 30
                }

                : await AnalyzeSelection(Active, ct);
                double lo = 0, hi = Music.Duration - 10;
                double? key = Active == null ? null : RelativeKey(Active, v);
                var plan = await Task.Run(() => Planner.Choose(v, Music, Settings.Mode, lo, hi, ct, key), ct);
                Track.Selection = "auto";
                Track.Start = lo;
                Track.EndStart = hi;
                RangeStart = Track.LastPreview = plan.Start;
                if (Active != null) Active.Suggested = plan;
                Settings.Save();
                DrawWave();
                Diagnostics.Event("beat-sync", "select", new Dictionary<string,object> { { "start", plan.Start }, { "automatic", true }, { "hasKey", key.HasValue } }, watch.Elapsed.TotalMilliseconds);
                Status("Trecho escolhido. Ouça a seleção antes de sincronizar.");
            }
            catch (OperationCanceledException)
            {
                Diagnostics.Event("beat-sync", "cancel", elapsedMs: watch.Elapsed.TotalMilliseconds);
                Status("Seleção cancelada.");
            }
            catch (Exception ex)
            {
                Diagnostics.Failure("beat-sync", "select", ex, elapsedMs: watch.Elapsed.TotalMilliseconds);
                Status(ex.Message);
            }
            finally
            {
                End();
            }
        }

        void Invalidate(Job only = null, bool keepTiming = false, bool musicOnly = false)
        {
            if (!keepTiming) CancelSuggestion();
            bool clearPlayer = Active == null || ((!musicOnly || !Active.Manual) && (only == null || only == Active));
            if (clearPlayer && only == null && !keepTiming) StopMedia();
            else if (listening) StopAudio();
            if (clearPlayer)
            {
                inspectedResult = pendingResultSeek = null;
                DisplayMonitor(false);
                SetPlaying(true, false);
                var player = C<MediaElement>("Result");
                player.Close();
                player.Source = null;
            }
            foreach (var j in Jobs)
            {
                if (only != null && j != only) continue;
                if (musicOnly && j.Manual) { j.Suggested = null; continue; }
                j.Source = null;
                if (j.Preview != null)
                {
                    try
                    {
                        File.Delete(j.Preview);
                    }
                    catch (IOException)
                    {
                    }
                }

                j.Preview = null;
                j.ResultPoster = null;
                j.Suggested = keepTiming ? j.Plan ?? j.Suggested : null;
                j.Plan = null;
                j.Check = null;
                j.Exported = null;
                j.Manual = false;
                j.State = "Na fila";
                j.Progress = 0;
            }

            if (clearPlayer)
            {
                ImageFile("PosterB", null);
                C<StackPanel>("EmptyB").Visibility = Visibility.Visible;
                L("CaptionB").Text = "Aguardando edição";
            }
            Refresh();
        }

        void SetManual(double pos)
        {
            if (!CanSeek())
                return;
            double t = Math.Max(0, Math.Min(Music.Duration - 10, Math.Round(pos, 2)));
            if (Track.Selection != "manual" || Math.Abs(t - RangeStart) > .00001)
            {
                Invalidate(musicOnly: true);
                RangeStart = t;
                Track.Start = t;
                Track.LastPreview = t;
                Track.Selection = "manual";
                DrawWave();
            }
        }

        static SolidColorBrush Brush(string hex)
        {
            return (SolidColorBrush)new BrushConverter().ConvertFromString(hex);
        }

        void StopAudio()
        {
            auditionVersion++;
            if (auditionClock.IsRunning)
            {
                auditionClock.Stop();
                Diagnostics.Event("playback", "audio", new Dictionary<string,object> { { "playing", false } }, auditionClock.Elapsed.TotalMilliseconds);
            }
            audio.Stop();
            audio.Close();
            listening = false;
            B("Listen").Content = "▶ Ouvir trecho";
        }

        readonly Stopwatch auditionClock = new Stopwatch();

        internal async Task Audition()
        {
            if (Music == null || busy)
                return;
            if (listening)
            {
                StopAudio();
                return;
            }

            StopMedia();
            int version = auditionVersion;
            listening = true;
            B("Listen").Content = "■ Parar";
            string file = Path.Combine(Cache, Guid.NewGuid() + ".wav"), input = Music.File;
            var watch = Stopwatch.StartNew();
            try
            {
                if (pendingSuggestion == null && Active != null && Active.Plan == null && Active.Suggested == null && Active.KeyTime.HasValue)
                    SuggestSelection();
                var suggestion = pendingSuggestion;
                if (suggestion != null) await suggestion;
                if (version != auditionVersion || closed) return;
                double start = RangeStart;
                var args = new List<string> { "-ss", Media.F(start), "-i", input, "-map", "0:a:0", "-t", "10" };
                string fades = EditEffects.AudioFades(Settings.FadeInMs, Settings.FadeOutMs);
                if (fades.Length > 0) args.AddRange(new[] { "-af", "asetpts=PTS-STARTPTS" + fades });
                args.AddRange(new[] { "-c:a", "pcm_s16le", "-ac", "2", "-ar", "44100", file });
                await Task.Run(() => Media.FF(args.ToArray(), lifetime.Token));
                if (version != auditionVersion || closed)
                {
                    if (File.Exists(file))
                        File.Delete(file);
                    return;
                }

                if (auditionFile != null && File.Exists(auditionFile))
                    File.Delete(auditionFile);
                auditionFile = file;
                audio.Open(new Uri(file));
                if (App.SilentTestPlayback) audio.IsMuted = true;
                audio.Volume = App.SilentTestPlayback ? 0 : Settings.Volume / 100.0;
                audio.Play();
                auditionClock.Restart();
                Diagnostics.Event("playback", "audio", new Dictionary<string,object> { { "playing", true }, { "start", start } }, watch.Elapsed.TotalMilliseconds);
            }
            catch (Exception ex)
            {
                if (version == auditionVersion && !closed)
                {
                    if (!(ex is OperationCanceledException))
                        Diagnostics.Failure("playback", "audio", ex, elapsedMs: watch.Elapsed.TotalMilliseconds);
                    StopAudio();
                    Status(ex.Message);
                }
            }
        }

        internal TimeSpan AuditionPosition
        {
            get
            {
                return audio.Position;
            }
        }

        string auditionFile;
        internal Task Sync() { return PrepareBatch(true); }

        async Task PrepareBatch(bool musical, Job only = null, OutputFraming exportFraming = null)
        {
            if (busy || Jobs.Count == 0 || (musical && Music == null))
                return;
            Begin(musical ? "Analisando os vídeos…" : "Preparando a montagem…", musical ? "beat-sync" : "montage");
            var ct = operation.Token;
            int errors = 0;
            int prepared = 0;
            string module = musical ? "beat-sync" : "montage";
            var batchTime = Stopwatch.StartNew();
            Diagnostics.Event(module, "batch", new Dictionary<string,object> { { "queued", Jobs.Count } });
            FileStream audioSource = null;
            Job processing = null;
            try
            {
                SessionWatchdog.Rendering(true);
                if (musical) audioSource = await Task.Run(() => Library.OpenVerified(Music.File, Track), ct);
                var pending = Jobs.Where(j => (only == null || only == j) && (j.Preview == null || j.Manual == musical ||
                    (exportFraming != null && !exportFraming.SameAs(j.Framing)))).ToList();
                var edit = Settings.CurrentEdit();
                foreach (var j in pending)
                {
                    ct.ThrowIfCancellationRequested();
                    processing = j;
                    var itemTime = Stopwatch.StartNew();
                    SnapshotSettings(j);
                    RecordValidation(musical, "pending", null);
                    j.State = musical ? "Analisando cenas" : "Preparando o trecho";
                    j.Progress = .04;
                    UpdateProgress(j);
                    var m = Music;
                    var track = Track;
                    string output = Path.Combine(Cache, Guid.NewGuid() + ".mp4");
                    Action<double, string> progress = (f, message) => Window.Dispatcher.BeginInvoke(new Action(() =>
                    {
                        if (processing == j && busy)
                        {
                            j.Progress = f;
                            j.State = message;
                            UpdateProgress(j);
                        }
                    }));
                    try
                    {
                        var focus = j.Focus.Enabled ? j.Focus.Clone() : null;
                        var captions = Captions.Clone(j.Captions);
                        var framing = exportFraming ?? j.Framing;
                        Plan plan = null;
                        Check q;
                        if (musical)
                        {
                            double lo, hi;
                            MusicBounds(out lo, out hi);
                            var v = await AnalyzeSelection(j, ct);
                            j.State = "Escolhendo o trecho";
                            plan = await Task.Run(() => Planner.Choose(v, m, edit.Mode, lo, hi, ct, RelativeKey(j, v)), ct);
                            q = await Task.Run(() => Render.Process(v, m, plan, edit.Volume / 100.0, output, ct, progress,
                                false, edit.Look, edit.FadeInMs, edit.FadeOutMs, edit, framing: framing, focus: focus, captions: captions), ct);
                            track.LastPreview = plan.Start;
                        }
                        else
                        {
                            await EnsureVideoInfo(j, ct);
                            q = await Task.Run(() => ManualMontage.Process(j.File, j.OriginalInfo, j.TrimStart, j.TrimEnd,
                                j.KeyTime, edit, output, ct, progress, framing: framing, focus: focus, captions: captions), ct);
                        }
                        if (j.Layers.Changed)
                        {
                            var layers = j.Layers.Copy();
                            var baseCheck = q;
                            string mixed = Path.Combine(Cache, Guid.NewGuid() + ".mp4");
                            try {
                                q = await Task.Run(() => LayerRenderer.Compose(layers, output, mixed, j.File, baseCheck, plan, ct,
                                    message => progress(.92, message)), ct);
                            } finally { if (File.Exists(output)) File.Delete(output); }
                            output = mixed;
                        }
                        var previous = j.Preview;
                        j.UsedVideoStart = q.SourceStart;
                        j.UsedVideoEnd = q.SourceEnd;
                        j.Check = q;
                        j.Plan = plan;
                        j.Manual = !musical;
                        j.LastPreparedMusical = musical;
                        j.Framing = framing;
                        j.Preview = output;
                        j.Exported = null;
                        j.ResultPoster = null;
                        j.Progress = 1;
                        j.State = !musical ? "Montagem pronta" : plan.KeyMark == null ? "Pronto" : plan.KeyBeat != null ? "Pronto • Momento-chave sincronizado" : "Pronto • Sem batida compatível no momento-chave";
                        if (j.Layers.Changed) j.State = "Edição de camadas pronta";
                        j.Source = null;
                        prepared++;
                        RecordValidation(musical, "valid", q);
                        Diagnostics.Event(module, "complete", new Dictionary<string,object> { { "validated", true }, { "frames", q.Frames },
                            { "measuredCuts", q.MeasuredCuts } }, itemTime.Elapsed.TotalMilliseconds);
                        if (previous != null) { try { File.Delete(previous); } catch (IOException) { } }
                    }
                    catch (OperationCanceledException)
                    {
                        RecordValidation(j.Check != null ? !j.Manual : musical, j.Check != null ? "valid" : "cancelled", j.Check);
                        j.State = j.Preview == null ? "Na fila" : j.Exported != null ? "Exportado" : j.Manual ? "Montagem pronta" : "Sincronização pronta";
                        j.Progress = j.Preview == null ? 0 : 1;
                        j.Source = null;
                        throw;
                    }
                    catch (InvalidDataException ex)
                    {
                        RecordValidation(musical, "failed", null);
                        Diagnostics.Failure(module, "render", ex, elapsedMs: itemTime.Elapsed.TotalMilliseconds);
                        j.State = ex.Message + (j.Preview == null ? "" : " A prévia anterior continua disponível.");
                        j.Source = null;
                        j.Progress = 0;
                        errors++;
                    }
                    catch (IOException ex)
                    {
                        RecordValidation(musical, "failed", null);
                        Diagnostics.Failure(module, "render", ex, elapsedMs: itemTime.Elapsed.TotalMilliseconds);
                        j.State = ex.Message + (j.Preview == null ? "" : " A prévia anterior continua disponível.");
                        j.Source = null;
                        j.Progress = 0;
                        errors++;
                    }
                    finally { processing = null; }
                }

                Settings.Save();
                await Select(Active ?? Jobs[0]);
                int ok = Jobs.Count(j => j.Preview != null && j.Manual != musical);
                if (ok > 0 && errors == 0) GuideActionDone(GuideStage.Prepare);
                Diagnostics.Event(module, "batch", new Dictionary<string,object> { { "processed", prepared }, { "total", pending.Count },
                    { "success", errors == 0 } }, batchTime.Elapsed.TotalMilliseconds);
                Status(errors > 0 ? (Jobs.Count == 1 ? Jobs[0].State : ok + " pronto(s). Veja os detalhes na fila.") :
                    !musical ? (ok == 1 ? "Montagem pronta para conferir e exportar." : ok + " montagens prontas para conferir e exportar.") :
                    Jobs.Count == 1 && Jobs[0].KeyTime.HasValue ? Jobs[0].State :
                    ok == 1 ? "Vídeo sincronizado. Confira a prévia." : ok + " vídeos sincronizados. Escolha um na fila para conferir.");
            }
            catch (OperationCanceledException)
            {
                foreach (var j in Jobs.Where(j => j.Preview == null))
                {
                    j.State = "Na fila";
                    j.Progress = 0;
                    j.Source = null;
                }

                Status("Processamento cancelado.");
                Diagnostics.Event(module, "cancel", new Dictionary<string,object> { { "processed", prepared } }, batchTime.Elapsed.TotalMilliseconds);
            }
            catch (Exception ex)
            {
                Diagnostics.Failure(module, "batch", ex, elapsedMs: batchTime.Elapsed.TotalMilliseconds);
                Status(ex.Message);
            }
            finally
            {
                SessionWatchdog.Rendering(false);
                if (audioSource != null)
                    audioSource.Dispose();
                End();
            }
        }

        void UpdateProgress(Job j)
        {
            C<ProgressBar>("Progress").Value = j.Progress * 100;
            Status(j.State + "  ·  " + Path.GetFileName(j.File));
        }

        void SnapshotSettings(Job job)
        {
            var fields = new Dictionary<string,object> {
                { "mode", Settings.Mode }, { "volume", Settings.Volume }, { "look", Settings.Look },
                { "brightness", Settings.Brightness }, { "contrast", Settings.ContrastAmount }, { "blacks", Settings.Blacks }, { "whites", Settings.Whites },
                { "temperature", Settings.Temperature }, { "sharpness", Settings.Sharpness }, { "saturation", Settings.Saturation },
                { "fadeInMs", Settings.FadeInMs }, { "fadeOutMs", Settings.FadeOutMs }, { "contrastUI", Settings.Contrast },
                { "container", OutputContainer }, { "queued", Jobs.Count }, { "tracks", Settings.Tracks.Count }, { "hasMusic", Music != null }
            };
            if (job != null)
            {
                var f = job.Framing;
                fields["aspect"] = f.Aspect; fields["fill"] = f.Fill; fields["zoom"] = f.Zoom;
                fields["panX"] = f.PanX; fields["panY"] = f.PanY; fields["resolution"] = f.Resolution; fields["fps"] = f.Fps;
                fields["hasKey"] = job.KeyTime.HasValue;
            }
            Diagnostics.SetSettings(fields);
        }

        static void RecordValidation(bool musical, string status, Check check)
        {
            var fields = new Dictionary<string,object> { { "phase", musical ? "beat-sync" : "montage" }, { "status", status }, { "validated", check != null } };
            if (check != null)
            {
                fields["fps"] = check.Video > 0 ? check.Frames / check.Video : 0;
                fields["durationSec"] = check.Duration; fields["videoSec"] = check.Video; fields["audioSec"] = check.Audio;
                fields["frames"] = check.Frames; fields["encoder"] = check.Codec;
                fields["sourceStart"] = check.SourceStart; fields["sourceEnd"] = check.SourceEnd;
                fields["blackFrames"] = check.Black; fields["originalBlack"] = check.OriginalBlack; fields["addedBlack"] = check.AddedBlack;
                fields["freezeFrames"] = check.FreezeFrames; fields["addedFreezeFrames"] = check.AddedFreezeFrames;
                fields["measuredCuts"] = check.MeasuredCuts; fields["events"] = check.Events.Count;
                fields["meanError"] = check.MeanError; fields["maxError"] = check.MaxError;
                fields["minSpeed"] = check.MinSpeed; fields["maxSpeed"] = check.MaxSpeed;
                if (check.MeasuredCuts > 0) { fields["meanBeatMs"] = check.MeanBeatMs; fields["maxBeatMs"] = check.MaxBeatMs; }
            }
            Diagnostics.SetValidation(fields);
        }

        bool CanExportVideos()
        {
            return (Active != null && Active.OriginalInfo != null) || Jobs.Any(j => j.Preview != null);
        }

        List<Job> ExportJobs()
        {
            var prepared = Jobs.Where(j => j.Preview != null && j.Exported == null).ToList();
            if (prepared.Count != 0) return prepared;
            if (Active != null && Active.OriginalInfo != null && Active.Preview == null) return new List<Job> { Active };
            return Jobs.Where(j => j.Preview != null).ToList();
        }

        bool ExportUsesMusic(Job job)
        {
            if (job.Preview != null) return !job.Manual;
            return Music != null && (job.LastPreparedMusical ?? (layerMusical || C<TabItem>("BeatTab").IsSelected));
        }

        internal async Task Export()
        {
            if (busy) return;
            var ready = ExportJobs();
            if (ready.Count == 0) return;
            var modes = ready.Select(ExportUsesMusic).ToArray();
            var names = ready.Select((j,i) => Path.GetFileNameWithoutExtension(j.File) + (modes[i] ? "_BEAT_SYNC" : "_MONTAGEM")).ToArray();
            var sources = ready.Select(j => new ExportVideoSource(j.OriginalInfo,j.Framing)).ToArray();
            var dialog = new ExportDestinationWindow(Window,Settings.Folder,names,OutputContainer,videoSources:sources,
                openFeedback: owner => OpenAssistantReport(owner, false));
            if (GuideOnExport) dialog.OpenTutorial();
            if (dialog.ShowDialog() != true) return;
            var destination = dialog.Selection;
            string container = dialog.Container;

            for (int i = 0; i < ready.Count; i++)
            {
                var job = ready[i];
                if (closed || busy || !Jobs.Contains(job)) return;
                var framing = job.Framing.Clone();
                framing.Resolution = dialog.Resolution ?? framing.Resolution;
                framing.Fps = dialog.FrameRate ?? framing.Fps;
                if (job.Preview != null && framing.SameAs(job.Framing)) continue;
                await PrepareBatch(modes[i],job,framing);
                if (closed || job.Preview == null || !job.Framing.SameAs(framing)) return;
            }

            exportCompleted = 0;
            exportTotal = ready.Count;
            Begin("Exportando os vídeos…","export");
            var ct = operation.Token;
            var watch = Stopwatch.StartNew();
            int published = 0;
            Diagnostics.Event("export", "batch", new Dictionary<string,object> { { "count", ready.Count }, { "container", container } });
            try
            {
                foreach (var j in ready)
                {
                    ct.ThrowIfCancellationRequested();
                    string stem = destination.Stems[published];
                    j.Exported = await Task.Run(() => Media.Export(j.Preview, j.File, destination.Folder, j.Manual, container, ct, stem), ct);
                    j.State = "Exportado";
                    RememberHomeExport(j.Exported, null);
                    published++;
                    exportCompleted = published;
                    RefreshQuickFacts();
                }

                Status(ready.Count == 1 ? "Vídeo exportado." : "Exportados " + ready.Count + " vídeos.");
                Settings.Folder = destination.Folder;
                Settings.OutputContainer = container;
                try { Settings.Save(); }
                catch (Exception ex) { Status("Exportação concluída. A pasta não pôde ser memorizada. " + ex.Message); }
                GuideActionDone(GuideStage.Export);
                Diagnostics.Event("export", "complete", new Dictionary<string,object> { { "processed", published }, { "container", container } }, watch.Elapsed.TotalMilliseconds);
            }
            catch (OperationCanceledException)
            {
                Status("Exportação interrompida.");
                Diagnostics.Event("export", "cancel", new Dictionary<string,object> { { "processed", published } }, watch.Elapsed.TotalMilliseconds);
            }
            catch (Exception ex)
            {
                Diagnostics.Failure("export", "batch", ex, new Dictionary<string,object> { { "processed", published }, { "container", container } }, watch.Elapsed.TotalMilliseconds);
                Status(ex.Message);
            }
            finally
            {
                End();
            }
        }

        bool PickFolder()
        {
            using (var d = new System.Windows.Forms.FolderBrowserDialog
            {
                Description = "Selecione a pasta dos vídeos exportados",
                SelectedPath = Directory.Exists(Settings.Folder) ? Settings.Folder : Environment.GetFolderPath(Environment.SpecialFolder.MyVideos)
            }

            )
            {
                if (d.ShowDialog() != System.Windows.Forms.DialogResult.OK)
                    return false;
                Settings.Folder = d.SelectedPath;
                Settings.Save();
                Refresh();
                return true;
            }
        }

        void Refresh()
        {
            ReportActivity();
            foreach (string name in new[]
            {
                "Add",
                "Choose",
                "LibraryButton",
                "Prefs"
            }

            )
                B(name).IsEnabled = !busy;
            RefreshRenderActions(presetViewReady ? CurrentMonitorGrade() : Settings);
            B("Sync").Content = Jobs.Count > 1 ? "Sincronizar vídeos" : "Sincronizar vídeo";
            B("Export").Content = "Exportar";
            B("Auto").IsEnabled = B("Listen").IsEnabled = !busy && Music != null;
            C<StackPanel>("BeatAudioOptions").Visibility = VisibleWhen(Music != null);
            L("BeatAudioActionLabel").Text = Music == null ? "Adicionar áudio" : "Trocar áudio";
            B("PlayA").IsEnabled = !busy && Active != null && Active.OriginalInfo != null;
            B("PlayB").IsEnabled = !busy && Active != null && Active.Preview != null;
            B("Queue").Content = "Fila (" + Jobs.Count + ")";
            B("OpenFolder").IsEnabled = Directory.Exists(Settings.Folder);
            C<ProgressBar>("Progress").Visibility = busy ? Visibility.Visible : Visibility.Collapsed;
            EnableTimelines();
            RefreshPresetView();
            UpdateMonitorTransport();
            RefreshFraming();
            RefreshMixer();
            RefreshQuickFacts();
            SnapshotSettings(Active);
        }

        int exportTotal, exportCompleted;

        void RefreshQuickFacts()
        {
            var label = L("QuickFacts");
            string text = "";
            if (busy && metricsOperation == "export" && exportTotal > 0)
                text = "Exportação · " + exportCompleted + "/" + exportTotal;
            else if (Active != null && Active.OriginalInfo != null)
            {
                var check = Active.Check;
                double fps = check != null && check.Video > 0 ? check.Frames / check.Video :
                    Active.Framing.Fps > 0 ? Active.Framing.Fps : Active.OriginalInfo.Fps;
                text = (check == null ? "Saída" : "Resultado") + " · 10 s";
                if (fps > 0 && !double.IsInfinity(fps)) text += " · " + fps.ToString("0.##", CultureInfo.GetCultureInfo("pt-BR")) + " fps";
            }
            if (label.Text != text) label.Text = text;
            label.Visibility = VisibleWhen(text.Length > 0);
        }

        internal string OutputContainer { get { return Settings.OutputContainer; } }

        internal void ApplyOutputFraming(OutputFraming updated)
        {
            var job = Active;
            if (busy || job == null || job.OriginalInfo == null || updated == null || updated.SameAs(job.Framing)) return;
            UseSourceForEditing();
            job.Framing = updated.Clone();
            Diagnostics.Event("montage", "configure", new Dictionary<string,object> { { "aspect", updated.Aspect }, { "fill", updated.Fill },
                { "zoom", updated.Zoom }, { "panX", updated.PanX }, { "panY", updated.PanY }, { "resolution", updated.Resolution }, { "fps", updated.Fps } });
            if (job.Preview != null) Invalidate(job, keepTiming: true);
            else Refresh();
            RequestMonitor(false);
        }

        void FocusChanged(Job job)
        {
            if (job == null || job != Active || busy) return;
            UseSourceForEditing();
            job.FocusRevision++;
            if (job.Preview != null) Invalidate(job, keepTiming: true);
            else UpdateMonitorTransport();
            RequestMonitor(false);
        }
    }
}
