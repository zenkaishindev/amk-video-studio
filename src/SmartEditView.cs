using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Microsoft.Win32;

namespace Amk
{
    internal sealed partial class SmartEditView : UserControl, IDisposable
    {
        internal sealed class Entry
        {
            public string Id { get; set; }
            public string Title { get; set; }
            public string Detail { get; set; }
            public string At { get; set; }
            public double Width { get; set; }
            public double StartSeconds { get; set; }
            public double DurationSeconds { get; set; }
            public BitmapSource Picture { get; set; }
            public Geometry AudioWave { get; set; }
            public Brush AudioBackground { get; set; }
            public double AudioOpacity { get; set; }
            public bool HasClipAudio { get; set; }
            public bool ShowOriginalAudio { get; set; }
            public double AudioHeight { get { return ShowOriginalAudio ? 32 : 0; } }
            public double TrackHeight { get { return 58 + AudioHeight; } }
            public bool ShowPicture { get { return Width >= 105; } }
            public override string ToString() { return Title + ", " + Detail; }
        }

        const string VideoFilter = "Vídeos|*.mp4;*.mov;*.m4v;*.mkv;*.avi;*.webm;*.mts;*.m2ts;*.mpg;*.mpeg;*.wmv|Todos os arquivos|*.*";
        const string ProjectFilter = "Montagem AMK (*.amksmart)|*.amksmart";
        static readonly string[] Modes = { "original", "mute", "music", "mix" };
        static readonly int[,] Ratios = {{16,9},{9,16},{1,1},{4,5},{21,9}};
        static readonly string[] AspectChoices = {"Paisagem · 16:9", "Vertical · 9:16", "Quadrada · 1:1", "Retrato · 4:5", "Ultrawide · 21:9"};
        static readonly CultureInfo Pt = CultureInfo.GetCultureInfo("pt-BR");
        readonly Grid layout;
        readonly DispatcherTimer clock = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(90) };
        readonly TimelineFrames thumbnailReader = new TimelineFrames();
        readonly Dictionary<string, BitmapSource> pictures = new Dictionary<string, BitmapSource>();
        readonly string tempDirectory = Path.Combine(Library.Data, "Previa", "smart-" + Guid.NewGuid().ToString("N"));
        CancellationTokenSource current, thumbnails;
        Task idle = Task.FromResult(0);
        Task pictureIdle = Task.FromResult(0);
        string selectedClip, selectedMedia, projectPath, playerPath, exportedFile;
        double playerStart, playerEnd, pendingSeek, zoom = 1;
        DateTime previewStamp;
        long previewSize;
        bool updating, fieldsDirty, dirty, disposed, opened, playing, seekUpdate, hasResult, previewStale, autoCanvas = true;
        bool sorting;
        int previewScale = 1;
        readonly GridLength[] panelWidths = new GridLength[2];
        readonly double[] panelMinimums = new double[2];
        internal SmartProject Project { get; private set; }
        internal Action<string> ProjectVisited { get; set; }
        internal string PreviewPath { get; private set; }
        internal bool IsBusy { get { return current != null; } }
        internal Task WhenIdle { get { return idle; } }
        internal Task WhenPicturesReady { get { return pictureIdle; } }
        internal bool HasUnsavedChanges { get { return dirty || fieldsDirty; } }
        internal Task<bool> ConfirmDiscardAsync() { return CanReplaceAsync(); }
        internal T Find<T>(string id) where T : FrameworkElement { return (T)layout.FindName(id); }
        Button Button(string id) { return Find<Button>(id); }
        ComboBox Choice(string id) { return Find<ComboBox>(id); }
        ListBox List(string id) { return Find<ListBox>(id); }
        TextBox Field(string id) { return Find<TextBox>(id); }
        TextBlock Label(string id) { return Find<TextBlock>(id); }
        MediaElement Player { get { return Find<MediaElement>("SmartPlayer"); } }
        Window Owner { get { return Window.GetWindow(this); } }
        SmartClip Selected { get { return Project.Clips.FirstOrDefault(c => c.Id == selectedClip); } }
        SmartMedia MediaFor(SmartClip clip) { return Project.Media.First(m => m.Id == clip.MediaId); }
        static Visibility Show(bool value) { return value ? Visibility.Visible : Visibility.Collapsed; }
        static double Seconds(long ticks) { return ticks / (double)TimeSpan.TicksPerSecond; }
        static string Display(long ticks) { return Seconds(ticks).ToString("0.#######", Pt); }
        static string TimeLabel(double seconds)
        {
            TimeSpan t = TimeSpan.FromSeconds(Math.Max(0, seconds));
            return ((long)t.TotalMinutes).ToString("00") + ":" + t.Seconds.ToString("00") + "," + (t.Milliseconds / 10).ToString("00");
        }

        internal SmartEditView()
        {
            using (var resource = Assembly.GetExecutingAssembly().GetManifestResourceStream("SmartEdit.xaml"))
            {
                if (resource == null) throw new InvalidOperationException("O recurso da Montagem Inteligente está ausente.");
                layout = (Grid)XamlReader.Load(resource);
            }
            Content = layout;
            if (App.SilentTestPlayback) { Player.IsMuted = true; Player.Volume = 0; }
            Project = SmartProject.New();
            foreach (string id in new[] {"MonitorMode","TargetMode","Aspect","FillMode","AudioMode","Resolution","FrameRate","SceneRole","GuideCategory","ShotRole","PreviewQuality"})
                Choice(id).SetResourceReference(StyleProperty,"MonitorSpeedChoice");
            Choice("MonitorMode").ItemsSource = new[] { "Clipe de origem", "Prévia da montagem" };
            Choice("TargetMode").ItemsSource = new[] { "Usar recortes completos", "Definir duração" };
            Choice("Aspect").ItemsSource = AspectChoices;
            Choice("FillMode").ItemsSource = new[] { "Ajustar ao quadro", "Preencher e recortar" };
            Choice("AudioMode").ItemsSource = new[] { "Áudio dos clipes", "Sem som", "Somente música", "Misturar música e clipes" };
            Choice("PreviewQuality").ItemsSource = new[] { "Completa", "Metade · ½", "Um quarto · ¼" };
            Choice("PreviewQuality").SelectedIndex = 0;
            Choice("PreviewQuality").SelectionChanged += delegate {
                previewScale = 1 << Math.Max(0, Choice("PreviewQuality").SelectedIndex);
                InvalidatePreview();
                UpdateProjectHeader();
            };
            BuildMenu();
            Button("AddMedia").Click += async delegate { await ImportFromDialogAsync(); };
            Button("EmptyImport").Click += async delegate { await ImportFromDialogAsync(); };
            Button("EmptyOpen").Click += async delegate { await OpenProjectFromDialogAsync(); };
            Button("AddAgain").Click += delegate
            {
                if (selectedMedia == null || !Commit()) return;
                try { var p = Project.Clone(); selectedClip = p.AddClip(selectedMedia).Id; Publish(p); Status("Mídia adicionada à sequência."); }
                catch (Exception ex) { Error(ex); }
            };
            Button("Relink").Click += async delegate { var d = new OpenFileDialog { Filter = VideoFilter, Title = "Localizar arquivo original" }; if (d.ShowDialog(Owner) == true) await RelinkAsync(selectedMedia, d.FileName); };
            Button("ChooseMusic").Click += async delegate { var d = new OpenFileDialog { Filter = "Áudio|*.mp3;*.wav;*.flac;*.m4a;*.aac;*.ogg;*.opus;*.wma|Todos os arquivos|*.*", Title = "Escolher trilha contínua" }; if (d.ShowDialog(Owner) == true) await SetMusicAsync(d.FileName); };
            Button("SmartPreview").Click += async delegate { await RenderPreviewAsync(); };
            Button("SmartExport").Click += async delegate { if (Commit()) await ShowSmartExportDialogAsync(); };
            Button("OpenExportedVideo").Click += delegate { OpenExported(false); };
            Button("OpenExportFolder").Click += delegate { OpenExported(true); };
            Button("Cancel").Click += delegate { CancelOperation(); };
            Button("MoveLeft").Click += delegate { MoveBy(-1); };
            Button("MoveRight").Click += delegate { MoveBy(1); };
            Button("RemoveClip").Click += delegate { RemoveSelected(); };
            Button("UpdateSequence").Click += delegate { if (Commit()) { Refresh(); Status("Sequência atualizada."); } };
            Button("ZoomIn").Click += delegate { Zoom(1); };
            Button("ZoomOut").Click += delegate { Zoom(-1); };
            Button("Help").Click += delegate { var help = Label("HelpText"); help.Visibility = Show(help.Visibility != Visibility.Visible); };
            List("MediaBin").SelectionChanged += delegate
            {
                if (updating) return;
                var entry = List("MediaBin").SelectedItem as Entry;
                selectedMedia = entry == null ? null : entry.Id;
                EnableControls();
                if (selectedMedia != null) ShowSource(Project.Media.First(m => m.Id == selectedMedia), null);
            };
            List("Sequence").SelectionChanged += delegate
            {
                if (updating) return;
                var entry = List("Sequence").SelectedItem as Entry;
                if (entry == null) return;
                bool changed = fieldsDirty;
                if (!Commit()) { RevertSelection(); return; }
                selectedClip = entry.Id;
                selectedMedia = Selected.MediaId;
                Refresh(changed);
                if (hasResult) SeekToClip(); else ShowSource(MediaFor(Selected), Selected);
            };
            List("Sequence").SizeChanged += (s,e) => { if (e.WidthChanged && Project.Clips.Count > 0 && !sorting) RefreshRows(); };
            foreach (string id in new[] {"ClipIn","ClipOut","ClipGain","Target","MusicStart","MusicGain"})
                Field(id).TextChanged += delegate { MarkFields(); };
            foreach (string id in new[] {"TargetMode","Aspect","Resolution","FrameRate","FillMode","AudioMode"})
                Choice(id).SelectionChanged += (sender,e) =>
                {
                    if (updating) return;
                    if (sender == Choice("Aspect") || sender == Choice("Resolution")) autoCanvas = false;
                    MarkFields(); ShowOptions();
                };
            WirePlayer();
            WireSequenceRuler();
            WireSequenceEdits();
            WireTransitionPanel();
            WireSequenceAudio();
            WireMontagePanels();
            WireMontageWorkspacePreferences();
            WireDragAndKeys();
            WireMontageContextMenus();
            WireSceneGuide();
            WireMontageTutorial();
            HaloTheme.Changed += MontageThemeChanged;
            Refresh();
        }

        void MontageThemeChanged(object sender, EventArgs e)
        {
            if (disposed) return;
            if (!Dispatcher.CheckAccess())
            {
                if (!Dispatcher.HasShutdownStarted)
                    Dispatcher.BeginInvoke(new Action(delegate { MontageThemeChanged(sender, e); }));
                return;
            }
            // Rows hold only decoded pictures/waves. Rebuilding their presentation
            // refreshes semantic brushes without committing fields or decoding media.
            RefreshRows();
        }

        void BuildMenu()
        {
            var button = Button("SmartProjectMenu");
            var menu = MontageMenu(button);
            menu.Placement = PlacementMode.Bottom;
            AddMenu(menu, "Nova montagem", NewProjectFromHomeAsync);
            AddMenu(menu, "Abrir montagem…", OpenProjectFromDialogAsync);
            AddMenu(menu, "Salvar", async delegate { await SaveWithDialogAsync(false); }, "Ctrl+S");
            AddMenu(menu, "Salvar como…", async delegate { await SaveWithDialogAsync(true); });
            menu.Items.Add(new Separator { Style = (Style)layout.Resources["ProjectMenuSeparator"] });
            var previewAction = AddMenu(menu, "Gerar prévia", async delegate { await RenderPreviewAsync(); });
            menu.Opened += delegate {
                previewAction.Header = Button("SmartPreview").Content;
                previewAction.IsEnabled = Button("SmartPreview").IsEnabled;
            };
            AddMenu(menu, "Restaurar área de trabalho", delegate { RestoreMontageWorkspaceLayout(); return Task.FromResult(0); });
            WireMontageDraftRecovery(menu);
            ApplyMontageMenuStyle(menu);
            button.ContextMenu = menu;
            button.Click += delegate { menu.IsOpen = true; };
        }
        async Task ImportFromDialogAsync()
        {
            if (IsBusy) return;
            var dialog = new OpenFileDialog { Filter = VideoFilter, Multiselect = true, Title = "Importar vídeos" };
            if (dialog.ShowDialog(Owner) == true)
            {
                SelectSceneGuide(false);
                await ImportAsync(dialog.FileNames);
            }
        }
        internal async Task<bool> NewProjectFromHomeAsync()
        {
            if (IsBusy || !await CanReplaceAsync()) return false;
            ResetProject(SmartProject.New(), null);
            Status("Importe vídeos para começar a montagem.");
            return true;
        }
        internal async Task<bool> OpenProjectFromDialogAsync()
        {
            if (IsBusy) return false;
            var dialog = new OpenFileDialog { Filter = ProjectFilter, Title = "Abrir montagem" };
            return dialog.ShowDialog(Owner) == true && await OpenProjectFromHomeAsync(dialog.FileName);
        }
        internal async Task<bool> OpenProjectFromHomeAsync(string file)
        {
            return !IsBusy && await CanReplaceAsync() && await OpenProjectAsync(file);
        }
        ContextMenu MontageMenu(FrameworkElement target)
        {
            var menu = new ContextMenu
            {
                PlacementTarget = target, StaysOpen = false, Style = (Style)layout.Resources["ProjectContextMenu"]
            };
            Window menuWindow = null;
            MouseButtonEventHandler dismissOnWindowClick = (sender, e) =>
            {
                var origin = e.OriginalSource as Visual;
                if (origin == null || (origin != menu && !menu.IsAncestorOf(origin))) menu.IsOpen = false;
            };
            menu.Opened += delegate
            {
                menuWindow = Window.GetWindow(target);
                if (menuWindow != null) menuWindow.AddHandler(PreviewMouseDownEvent, dismissOnWindowClick, true);
                menu.Dispatcher.BeginInvoke(DispatcherPriority.Input, new Action(delegate
                {
                    if (!menu.IsOpen || menu.IsKeyboardFocusWithin) return;
                    var first = menu.Items.OfType<MenuItem>().FirstOrDefault(item => item.IsEnabled && item.IsVisible);
                    if (first != null) first.Focus();
                }));
            };
            menu.Closed += delegate
            {
                if (menuWindow != null) menuWindow.RemoveHandler(PreviewMouseDownEvent, dismissOnWindowClick);
                menuWindow = null;
            };
            menu.PreviewKeyDown += (sender, e) =>
            {
                if (e.Key != Key.Escape) return;
                menu.IsOpen = false;
                e.Handled = true;
            };
            return menu;
        }
        void ApplyMontageMenuStyle(ContextMenu menu)
        {
            foreach (var item in menu.Items.OfType<MenuItem>()) item.Style = (Style)layout.Resources["ProjectMenuItem"];
        }
        static MenuItem AddMenu(ContextMenu menu, string title, Func<Task> action, string shortcut = null)
        {
            var item = new MenuItem { Header = title, InputGestureText = shortcut ?? "" };
            item.Click += async delegate { await action(); };
            menu.Items.Add(item);
            return item;
        }

        async Task<bool> CanReplaceAsync()
        {
            if (!dirty && !fieldsDirty) return true;
            var answer = MessageBox.Show(Owner, "Quer salvar as alterações desta montagem?", "Montagem Inteligente", MessageBoxButton.YesNoCancel, MessageBoxImage.Question);
            if (answer == MessageBoxResult.Yes) return await SaveWithDialogAsync(false);
            return answer == MessageBoxResult.No;
        }
        async Task<bool> SaveWithDialogAsync(bool choose)
        {
            string path = projectPath;
            if (choose || path == null)
            {
                var d = new SaveFileDialog { Filter = ProjectFilter, DefaultExt = ".amksmart", FileName = path == null ? "Minha montagem.amksmart" : Path.GetFileName(path) };
                if (d.ShowDialog(Owner) != true) return false;
                path = d.FileName;
            }
            return await SaveProjectAsync(path);
        }

        void WireDragAndKeys()
        {
            var sequence = List("Sequence");
            layout.PreviewDragOver += (s, e) =>
            {
                e.Effects = !IsBusy && e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Copy : DragDropEffects.None;
                e.Handled = true;
            };
            layout.Drop += async (s, e) =>
            {
                e.Handled = true;
                if (IsBusy) return;
                if (e.Data.GetDataPresent(DataFormats.FileDrop)) { await ImportAsync((string[])e.Data.GetData(DataFormats.FileDrop)); return; }
            };
            sequence.PreviewMouseWheel += (s, e) =>
            {
                if ((Keyboard.Modifiers & ModifierKeys.Control) != 0) { Zoom(Math.Sign(e.Delta)); e.Handled = true; }
                else
                {
                    var scroll = FindChild<ScrollViewer>(sequence);
                    if (scroll != null && scroll.ScrollableWidth > 0) { scroll.ScrollToHorizontalOffset(scroll.HorizontalOffset - e.Delta / 2.0); e.Handled = true; }
                }
            };
            sequence.PreviewKeyDown += (s, e) =>
            {
                if (IsBusy) return;
                if (sorting && e.Key == Key.Escape) { CancelSequenceGesture(); e.Handled=true; return; }
                if (Keyboard.Modifiers == ModifierKeys.Control)
                {
                    if (e.Key == Key.Left || e.Key == Key.Right) { MoveBy(e.Key == Key.Left ? -1 : 1); e.Handled = true; }
                    if (e.Key == Key.Add || e.Key == Key.OemPlus || e.Key == Key.Subtract || e.Key == Key.OemMinus) { Zoom(e.Key == Key.Add || e.Key == Key.OemPlus ? 1 : -1); e.Handled = true; }
                }
                else if (e.Key == Key.Delete) { RemoveSelected(); e.Handled = true; }
            };
            layout.PreviewKeyDown += async (s, e) =>
            {
                if (IsBusy) return;
                if (e.Key == Key.S && Keyboard.Modifiers == ModifierKeys.Control) { e.Handled = true; await SaveWithDialogAsync(false); }
                if (e.Key == Key.Enter && e.OriginalSource is TextBox) { e.Handled = true; if (Commit()) Refresh(); }
            };
        }
        static T FindChild<T>(DependencyObject parent) where T : DependencyObject
        {
            for (int i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
            {
                var child = VisualTreeHelper.GetChild(parent, i);
                if (child is T) return (T)child;
                T found = FindChild<T>(child);
                if (found != null) return found;
            }
            return null;
        }
        void Zoom(int direction)
        {
            zoom = Math.Min(4, Math.Max(.4, zoom * Math.Pow(1.2, direction)));
            RefreshRows();
        }
        void MoveBy(int delta)
        {
            int i = Project.Clips.FindIndex(c => c.Id == selectedClip);
            MoveTo(selectedClip, i + delta);
        }
        void MoveTo(string id, int index)
        {
            if (id == null || index < 0 || index >= Project.Clips.Count || Project.Clips[index].Id == id || !Commit()) return;
            try
            {
                var changed = Project.Clone();
                changed.MoveClipKeepingTransitions(id, index);
                selectedClip = id;
                Publish(changed);
                Status("Ordem da sequência atualizada.");
            }
            catch (Exception ex) { Error(ex); }
        }
        void RemoveSelected()
        {
            if (Selected == null || !Commit()) return;
            try
            {
                int at = Project.Clips.IndexOf(Selected);
                var changed = Project.Clone();
                changed.RemoveClipKeepingTransitions(selectedClip);
                selectedClip = changed.Clips.Count == 0 ? null : changed.Clips[Math.Min(at, changed.Clips.Count - 1)].Id;
                Publish(changed);
                Status("Clipe removido da sequência. O arquivo continua na biblioteca.");
            }
            catch (Exception ex) { Error(ex); }
        }

        void MarkFields()
        {
            if (updating) return;
            fieldsDirty = true;
            ClearSceneHistory(false);
            InvalidatePreview();
            EnableControls();
        }
        double Number(string field, string label)
        {
            double value;
            string input = Field(field).Text.Trim().Replace(',', '.');
            if (!double.TryParse(input, NumberStyles.AllowDecimalPoint | NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out value) || value < 0 || double.IsInfinity(value) || double.IsNaN(value))
                throw new InvalidDataException("Confira " + label + ". Use um número positivo ou zero.");
            return value;
        }
        long Ticks(string field, string label) { return checked((long)Math.Round(Number(field,label) * TimeSpan.TicksPerSecond)); }
        int Gain(string field, string label) { return checked((int)Math.Round(Number(field, label))); }

        bool Commit(SmartProject prepared = null)
        {
            if (!fieldsDirty && prepared == null) return true;
            try
            {
                var p = prepared ?? Project.Clone();
                var clip = p.Clips.FirstOrDefault(c => c.Id == selectedClip);
                if (clip != null)
                {
                    long from = Ticks("ClipIn","a entrada"), to = Ticks("ClipOut","a saída");
                    if (from != clip.InTicks || to != clip.OutTicks) p.TrimClip(clip.Id, from, to);
                    clip.Volume = Gain("ClipGain", "o volume do clipe");
                    clip.SceneRole = RoleValues[Math.Max(0,Choice("SceneRole").SelectedIndex)];
                }
                p.Fps = Convert.ToInt32(Choice("FrameRate").SelectedItem, CultureInfo.InvariantCulture);
                int ratio = Choice("Aspect").SelectedIndex;
                int size = Convert.ToInt32(Choice("Resolution").SelectedItem, CultureInfo.InvariantCulture);
                bool custom = ratio == AspectChoices.Length;
                if (size != Math.Min(p.Width,p.Height) || (!custom && ratio >= 0 && ratio != MatchRatio(p.Width,p.Height)))
                {
                    int w = custom ? p.Width : Ratios[ratio,0], h = custom ? p.Height : Ratios[ratio,1];
                    p.Width = checked((int)(Math.Round(size * (double)w / Math.Min(w,h) / 2) * 2));
                    p.Height = checked((int)(Math.Round(size * (double)h / Math.Min(w,h) / 2) * 2));
                }
                p.Fill = Choice("FillMode").SelectedIndex == 1;
                p.AudioMode = Modes[Choice("AudioMode").SelectedIndex];
                p.MusicVolume = Gain("MusicGain", "o volume da trilha");
                p.MusicStartTicks = Ticks("MusicStart", "o início da trilha");
                p.SetTarget(Choice("TargetMode").SelectedIndex == 0 ? (double?)null : Number("Target", "a duração desejada"));
                RememberSequenceEdit();
                InvalidatePreview();
                ClearSceneHistory(false);
                Project = p;
                fieldsDirty = false;
                dirty = true;
                QueueMontageDraft();
                Refresh();
                if (Selected != null) ShowSource(MediaFor(Selected), Selected);
                LoadPictures();
                return true;
            }
            catch (Exception ex) { Error(ex); return false; }
        }
        static int MatchRatio(int width, int height)
        {
            double ratio = width / (double)height;
            for (int i = 0; i < Ratios.GetLength(0); i++)
                if (Math.Abs(ratio - Ratios[i,0] / (double)Ratios[i,1]) < .005) return i;
            return -1;
        }
        void RevertSelection()
        {
            updating = true;
            List("Sequence").SelectedItem = List("Sequence").Items.Cast<Entry>().FirstOrDefault(x => x.Id == selectedClip);
            updating = false;
        }
        void Publish(SmartProject changed, bool fromGuide = false, bool remember = true)
        {
            if (remember) RememberSequenceEdit();
            if (!fromGuide) ClearSceneHistory(false);
            InvalidatePreview();
            Project = changed;
            dirty = true;
            QueueMontageDraft();
            fieldsDirty = false;
            Refresh();
            if (Selected != null) ShowSource(MediaFor(Selected), Selected);
            else SetMonitor(null, 0, 0, null);
            LoadPictures();
        }
        void ResetProject(SmartProject project, string file)
        {
            ClearMontageDraft();
            recoveredMontageDraft = null;
            ClearSceneHistory(true);
            ClearSequenceHistory();
            InvalidatePreview();
            previewStale = false;
            Project = project;
            exportedFile = null;
            projectPath = file;
            autoCanvas = file == null;
            dirty = fieldsDirty = false;
            selectedClip = Project.Clips.Count > 0 ? Project.Clips[0].Id : null;
            selectedMedia = Selected == null ? null : Selected.MediaId;
            pictures.Clear();
            SelectSceneGuide(false);
            Refresh();
            if (Selected == null) SetMonitor(null, 0, 0, null);
            else ShowSource(MediaFor(Selected), Selected);
            LoadPictures();
        }
        void Refresh(bool rebuildRows = true)
        {
            updating = true;
            var clip = Selected;
            if (clip != null) selectedMedia = clip.MediaId;
            else if (!Project.Media.Any(m => m.Id == selectedMedia)) selectedMedia = Project.Media.Select(m => m.Id).FirstOrDefault();
            Label("ClipName").Text = clip == null ? "Selecione um clipe na sequência" : Path.GetFileName(MediaFor(clip).Path);
            Field("ClipIn").Text = clip == null ? "" : Display(clip.InTicks);
            Field("ClipOut").Text = clip == null ? "" : Display(clip.OutTicks);
            Field("ClipGain").Text = (clip == null ? 100 : clip.Volume).ToString();
            Choice("SceneRole").SelectedIndex = Math.Max(0, Array.IndexOf(RoleValues,clip == null ? "" : clip.SceneRole));
            Choice("TargetMode").SelectedIndex = Project.TargetSeconds.HasValue ? 1 : 0;
            Field("Target").Text = Project.TargetSeconds.GetValueOrDefault(10).ToString("0.######", Pt);
            int ratio = MatchRatio(Project.Width, Project.Height);
            Choice("Aspect").ItemsSource = ratio < 0 ? AspectChoices.Concat(new[] {"Do projeto · " + Project.Width + " × " + Project.Height}).ToArray() : AspectChoices;
            Choice("Aspect").SelectedIndex = ratio < 0 ? AspectChoices.Length : ratio;
            SelectNumber("Resolution", new[]{720,1080}, Math.Min(Project.Width,Project.Height));
            SelectNumber("FrameRate", new[]{24,25,30,50,60}, Project.Fps);
            Choice("FillMode").SelectedIndex = Project.Fill ? 1 : 0;
            Choice("AudioMode").SelectedIndex = Math.Max(0,Array.IndexOf(Modes,Project.AudioMode));
            Field("MusicGain").Text = Project.MusicVolume.ToString();
            Field("MusicStart").Text = Display(Project.MusicStartTicks);
            Label("MusicName").Text = string.IsNullOrEmpty(Project.MusicPath) ? "Nenhuma música selecionada" : Path.GetFileName(Project.MusicPath);
            Label("MusicName").ToolTip = Project.MusicPath;
            ShowOptions();
            if (rebuildRows) RefreshRows();
            else List("MediaBin").SelectedItem = List("MediaBin").Items.Cast<Entry>().FirstOrDefault(x=>x.Id==selectedMedia);
            updating = false;
            EnableControls();
        }
        void SelectNumber(string name, int[] choices, int value)
        {
            Choice(name).ItemsSource = choices.Concat(new[]{value}).Distinct().OrderBy(n=>n).ToArray();
            Choice(name).SelectedItem = value;
        }
        void ShowOptions()
        {
            Find<StackPanel>("TargetFields").Visibility = Show(Choice("TargetMode").SelectedIndex == 1);
            Find<StackPanel>("MusicFields").Visibility = Show(Choice("AudioMode").SelectedIndex >= 2);
        }
        static string ImageKey(SmartMedia media, long ticks) { return media.Id + "/" + ticks; }
        BitmapSource Picture(SmartMedia media, long ticks)
        {
            BitmapSource value;
            return pictures.TryGetValue(ImageKey(media, ticks), out value) ? value : null;
        }
        void RefreshRows()
        {
            bool previous = updating;
            updating = true;
            var rows = new List<Entry>();
            var homonyms = new HashSet<string>(Project.Media.GroupBy(m=>Path.GetFileName(m.Path),StringComparer.OrdinalIgnoreCase)
                .Where(g=>g.Count()>1).Select(g=>g.Key),StringComparer.OrdinalIgnoreCase);
            var library = Project.Media.Select(m=>new Entry { Id=m.Id, Title=Path.GetFileName(m.Path),
                Detail=(homonyms.Contains(Path.GetFileName(m.Path)) ? Path.GetFileName(Path.GetDirectoryName(m.Path)) + " · " : "") +
                    TimeLabel(Seconds(m.DurationTicks)) + " · " + m.Width + " × " + m.Height, Picture=Picture(m,0) }).ToList();
            List("MediaBin").ItemsSource = library;
            List("MediaBin").SelectedItem = library.FirstOrDefault(m=>m.Id==selectedMedia);
            var spans = new Dictionary<string,SmartSpan>();
            string problem = null;
            if (Project.Clips.Count > 0) try { spans = Project.BuildPlan().ToDictionary(s=>s.Clip.Id); }
            catch (Exception ex) { problem = ex.Message; }
            double secondsTotal = spans.Count == 0 ? Project.Clips.Sum(c=>Seconds(c.OutTicks-c.InTicks)) :
                spans.Values.Max(s=>s.StartFrame+s.Frames)/(double)Project.Fps;
            double viewport = List("Sequence").ActualWidth;
            sequenceScale = Math.Max(30, (viewport - 3) / Math.Max(secondsTotal, .01)) * zoom;
            double nextStart = 0;
            foreach (var clip in Project.Clips)
            {
                var m = MediaFor(clip);
                SmartSpan span;
                spans.TryGetValue(clip.Id, out span);
                double length = span == null ? Seconds(clip.OutTicks - clip.InTicks) : span.Frames / (double)Project.Fps;
                double visible = length;
                if(span!=null && rows.Count+1<Project.Clips.Count) visible -= spans[Project.Clips[rows.Count+1].Id].OverlapFrames/(double)Project.Fps;
                double start = span == null ? nextStart : span.StartFrame / (double)Project.Fps;
                double width = sequenceScale * visible;
                var wave = WaveFor(m, clip.InTicks, VisibleAudioEnd(clip, visible), width);
                rows.Add(new Entry { Id=clip.Id, At=TimeLabel(start)+"  ·  "+TimeLabel(length), StartSeconds=start, DurationSeconds=visible,
                    Title=Path.GetFileNameWithoutExtension(m.Path), Width=width,
                    Detail=Path.GetFileName(m.Path)+"\nOrigem "+Display(clip.InTicks)+"–"+Display(clip.OutTicks)+" s · Duração "+TimeLabel(length),
                    Picture=Picture(m,clip.InTicks), AudioWave=wave,
                    AudioBackground=m.HasAudio ? SequenceAudioBrush : SequenceSilentBrush, AudioOpacity=OriginalTrackEnabled ? 1 : .35,
                    HasClipAudio=m.HasAudio, ShowOriginalAudio=HasOriginalSequenceAudio });
                nextStart = start + visible;
            }
            List("Sequence").ItemsSource = rows;
            var selected = rows.FirstOrDefault(r=>r.Id==selectedClip);
            List("Sequence").SelectedItem = selected;
            Label("BinEmpty").Visibility = Show(library.Count == 0);
            Label("SeqEmpty").Visibility = Show(rows.Count == 0);
            Label("ZoomLabel").Text = Math.Round(100*zoom) + "%";
            Label("SequenceSummary").Text = problem ?? (rows.Count + (rows.Count == 1 ? " clipe · " : " clipes · ") + TimeLabel(secondsTotal));
            Label("SequenceSummary").ToolTip = problem;
            SetTimelineEntries(rows);
            updating = previous;
        }
        void EnableControls()
        {
            bool available = !IsBusy && !disposed;
            Find<Grid>("WorkArea").IsEnabled = available;
            Button("SmartProjectMenu").IsEnabled = available;
            Button("SmartFocusMode").IsEnabled = Button("SmartPrecisionMode").IsEnabled = available;
            Button("SmartPreview").IsEnabled = Button("SmartExport").IsEnabled = available && Project.Clips.Count > 0;
            UpdateProjectHeader();
            Button("AddAgain").IsEnabled = Button("Relink").IsEnabled = selectedMedia != null;
            Find<StackPanel>("ClipFields").IsEnabled = Selected != null;
            int at = Project.Clips.FindIndex(c=>c.Id==selectedClip);
            Button("MoveLeft").IsEnabled = at > 0;
            Button("MoveRight").IsEnabled = at >= 0 && at < Project.Clips.Count - 1;
            Button("RemoveClip").IsEnabled = at >= 0;
            RefreshSequenceActions();
            RefreshTransitionPanel();
            RefreshTrackAudio();
            Button("UpdateSequence").IsEnabled = fieldsDirty;
            Find<WrapPanel>("MediaActions").Visibility=Show(selectedMedia != null);
            RefreshMediaInspector();
            Button("Cancel").Visibility = Find<ProgressBar>("Progress").Visibility = Show(IsBusy);
            Find<StackPanel>("ExportActions").Visibility = Show(available && exportedFile != null);
            RefreshSceneControls();
            if (SmartTutorialOpen) MontageTutorial.Refresh();
        }

        void WireMontagePanels()
        {
            var workArea = Find<Grid>("WorkArea");
            for (int panel = 0; panel < 2; panel++)
            {
                var column = workArea.ColumnDefinitions[panel == 0 ? 0 : 4];
                panelWidths[panel] = column.Width;
                panelMinimums[panel] = column.MinWidth;
            }
            Button("ToggleClipsPanel").Click += delegate { SetMontagePanelVisible(true, Find<DockPanel>("ClipsWorkspacePanel").Visibility != Visibility.Visible); };
            Button("ToggleInspectorPanel").Click += delegate { SetMontagePanelVisible(false, Find<DockPanel>("InspectorWorkspacePanel").Visibility != Visibility.Visible); };
        }

        void SetMontagePanelVisible(bool clips, bool visible)
        {
            var panel = Find<DockPanel>(clips ? "ClipsWorkspacePanel" : "InspectorWorkspacePanel");
            if (panel.Visibility == Show(visible)) return;
            var area = Find<Grid>("WorkArea");
            int index = clips ? 0 : 1;
            var column = area.ColumnDefinitions[clips ? 0 : 4];
            var divider = Find<GridSplitter>(clips ? "ClipsDivider" : "InspectorDivider");
            if (!visible) panelWidths[index] = column.Width;
            column.MinWidth = visible ? panelMinimums[index] : 0;
            column.Width = visible ? panelWidths[index] : new GridLength(0);
            area.ColumnDefinitions[clips ? 1 : 3].Width = new GridLength(visible ? 5 : 0);
            panel.Visibility = divider.Visibility = Show(visible);
            var toggle = Button(clips ? "ToggleClipsPanel" : "ToggleInspectorPanel");
            toggle.Content = (visible ? "Ocultar " : "Mostrar ") + (clips ? "clipes" : "ajustes");
            AutomationProperties.SetItemStatus(toggle, visible ? "Painel visível" : "Painel recolhido");
            if (SmartTutorialOpen) MontageTutorial.Refresh();
        }

        void RefreshMediaInspector()
        {
            var media = Project.Media.FirstOrDefault(item => item.Id == selectedMedia);
            Label("MediaInspectorName").Text = media == null ? "" : Path.GetFileName(media.Path);
            Label("MediaInspectorName").ToolTip = media == null ? null : media.Path;
            Label("MediaInspectorInfo").Text = media == null ? "Importe vídeos ou selecione um clipe à esquerda." :
                TimeLabel(Seconds(media.DurationTicks)) + "  ·  " + media.Width + " × " + media.Height;
        }

        void OpenExported(bool folder)
        {
            if (exportedFile == null) return;
            string target = folder ? Path.GetDirectoryName(exportedFile) : exportedFile;
            try
            {
                if (!(folder ? Directory.Exists(target) : File.Exists(target)))
                { Status("O destino da última exportação não está mais disponível."); return; }
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo { FileName=target, UseShellExecute=true });
            }
            catch (Exception ex) { Status("Não foi possível abrir a exportação. " + ex.Message); }
        }

        void UpdateProjectHeader()
        {
            var title = Label("ProjectTitle");
            title.Text = projectPath == null ? "Montagem sem título" : Path.GetFileNameWithoutExtension(projectPath);
            title.ToolTip = projectPath;
            Label("ProjectState").Text = HasUnsavedChanges ? "Alterações por salvar" : projectPath == null ? "" : "Salva";
            bool stale = Project.Clips.Count > 0 && (previewStale || (PreviewPath != null && fieldsDirty));
            Find<Border>("PreviewStatePanel").Visibility = Show(stale);
            var preview = Button("SmartPreview");
            var export = Button("SmartExport");
            preview.Content = stale ? "Atualizar prévia" : "Gerar prévia";
            bool previewFirst = Project.Clips.Count > 0 && (PreviewPath == null || stale);
            preview.ClearValue(StyleProperty);
            export.SetResourceReference(StyleProperty, "PrimaryAction");
            if (Project.Clips.Count > 0 && previewFirst) preview.SetResourceReference(StyleProperty, "PrimaryAction");
        }

        void Status(string message)
        {
            if (Label("SmartStatus").Text == message) return;
            Label("SmartStatus").Text = message;
            Label("SmartStatus").ToolTip = message;
            AutomationProperties.SetName(Label("SmartStatus"), message);
        }
        void Error(Exception ex)
        {
            Status(ex.GetBaseException().Message);
            Diagnostics.Failure("interface", "smart-edit", ex);
        }
        internal void CancelOperation()
        {
            if (current != null) { current.Cancel(); Status("Cancelando…"); }
        }
        async Task<bool> RunAsync(string title, Func<CancellationToken,Task> action)
        {
            if (IsBusy || disposed) return false;
            var complete = new TaskCompletionSource<bool>();
            var token = new CancellationTokenSource();
            current = token;
            idle = complete.Task;
            var bar = Find<ProgressBar>("Progress");
            bar.IsIndeterminate = true;
            bar.Value = 0;
            Pause();
            EnableControls();
            Status(title);
            try { await action(token.Token); return true; }
            catch (OperationCanceledException) { if (!disposed) Status("Operação cancelada."); return false; }
            catch (Exception ex) { if (!disposed) Error(ex); return false; }
            finally
            {
                current = null;
                token.Dispose();
                if (!disposed) EnableControls();
                complete.TrySetResult(true);
            }
        }
        internal Task<bool> ImportAsync(IEnumerable<string> files)
        {
            if (!Commit()) return Task.FromResult(false);
            var entries = files.ToArray();
            return RunAsync("Importando clipes…", async ct =>
            {
                var result = Project.Clone();
                string added = null;
                await Task.Run(delegate
                {
                    foreach (string path in entries) { ct.ThrowIfCancellationRequested(); added = result.AddFile(path,ct).Id; }
                },ct);
                ct.ThrowIfCancellationRequested();
                if (added != null)
                {
                    if (autoCanvas && Project.Clips.Count == 0 && result.Media.Count > 0 && result.Media[0].Height > result.Media[0].Width && result.Width > result.Height)
                    { int w=result.Width; result.Width=result.Height; result.Height=w; }
                    autoCanvas = false;
                    selectedClip = added;
                    Publish(result);
                    Status(entries.Length + (entries.Length == 1 ? " clipe adicionado." : " clipes adicionados na ordem de importação."));
                }
            });
        }
        internal Task<bool> RelinkAsync(string id, string path)
        {
            if (id == null || !Commit()) return Task.FromResult(false);
            return RunAsync("Verificando arquivo original…", async ct =>
            {
                var p = Project.Clone();
                await Task.Run(()=>p.Relink(id,path,ct),ct);
                ct.ThrowIfCancellationRequested();
                Publish(p);
                Status("Arquivo original localizado.");
            });
        }
        internal Task<bool> SetMusicAsync(string path, bool useInSequence = false)
        {
            if (useInSequence && !Commit()) return Task.FromResult(false);
            return RunAsync("Analisando trilha…", async ct =>
            {
                var p = Project.Clone();
                await Task.Run(()=>p.SetMusic(path,ct),ct);
                ct.ThrowIfCancellationRequested();
                if (useInSequence)
                {
                    p.AudioMode = OriginalTrackEnabled ? "mix" : "music";
                    Publish(p);
                }
                else
                {
                    if (!Commit(p)) throw new InvalidDataException(Label("SmartStatus").Text);
                    Refresh();
                }
                Status("Trilha carregada.");
            });
        }
        internal Task<bool> OpenProjectAsync(string file)
        {
            return RunAsync("Abrindo montagem…", async ct =>
            {
                var p = await Task.Run(()=>SmartProject.Load(file),ct);
                ct.ThrowIfCancellationRequested();
                ResetProject(p,Path.GetFullPath(file));
                if (ProjectVisited != null) ProjectVisited(projectPath);
                Status("Montagem aberta · " + Path.GetFileName(file));
            });
        }
        internal Task<bool> SaveProjectAsync(string file)
        {
            if (!Commit()) return Task.FromResult(false);
            return RunAsync("Salvando montagem…", async ct =>
            {
                var p = Project.Clone();
                await Task.Run(()=> { ct.ThrowIfCancellationRequested(); p.Save(file); },ct);
                dirty = false;
                ClearMontageDraft();
                FinishRecoveredMontage();
                projectPath = Path.GetFullPath(file);
                if (ProjectVisited != null) ProjectVisited(projectPath);
                Status("Montagem salva · " + projectPath);
            });
        }
        internal Task<bool> RenderPreviewAsync()
        {
            if (!Commit()) return Task.FromResult(false);
            double wantedPosition = sequencePosition;
            return RunAsync("Preparando prévia…", async ct =>
            {
                string path = Path.Combine(tempDirectory, Guid.NewGuid().ToString("N")+".mp4");
                var p = Project.Clone();
                p.Width = Math.Max(2, p.Width / (2 * previewScale) * 2);
                p.Height = Math.Max(2, p.Height / (2 * previewScale) * 2);
                bool retained = false;
                try
                {
                    await Task.Run(delegate { Directory.CreateDirectory(tempDirectory); SmartRender.Render(p,path,ct,Report(ct)); },ct);
                    ct.ThrowIfCancellationRequested();
                    InvalidatePreview();
                    var file = new FileInfo(path);
                    previewStamp = file.LastWriteTimeUtc;
                    previewSize = file.Length;
                    PreviewPath = path;
                    previewStale = false;
                    retained = true;
                    RefreshRows();
                    ShowResult(wantedPosition);
                    Status("Prévia pronta. Confira a montagem no monitor.");
                }
                finally { if (!retained) DeleteFile(path); }
            });
        }
        Action<double,string> Report(CancellationToken token)
        {
            var watch = System.Diagnostics.Stopwatch.StartNew();
            long previous = -500;
            return (fraction,message) =>
            {
                long now = watch.ElapsedMilliseconds;
                if (now - previous < 120 && fraction < 1) return;
                previous = now;
                Dispatcher.BeginInvoke(new Action(delegate
                {
                    if (disposed || current == null || current.Token != token || token.IsCancellationRequested) return;
                    var bar = Find<ProgressBar>("Progress");
                    bar.IsIndeterminate=false;
                    bar.Value = Math.Max(0,Math.Min(100,100*fraction));
                    Status(message);
                }));
            };
        }
        internal Task<bool> ExportAsync(string destination)
        {
            if (!Commit()) return Task.FromResult(false);
            return RunAsync("Exportando montagem…", async ct =>
            {
                string output = Path.GetFullPath(destination);
                if (!string.Equals(Path.GetExtension(output),".mp4",StringComparison.OrdinalIgnoreCase) || File.Exists(output))
                    throw new IOException("Escolha um novo nome com a extensão .mp4. O arquivo de destino deve estar livre.");
                var p = Project.Clone();
                string preview = previewScale == 1 ? PreviewPath : null;
                var report = Report(ct);
                await Task.Run(delegate
                {
                    var info = preview == null ? null : new FileInfo(preview);
                    if (info == null || !info.Exists || info.Length != previewSize || info.LastWriteTimeUtc != previewStamp)
                    { SmartRender.Render(p,output,ct,report); return; }
                    p.VerifySources(ct);
                    string stage = Path.Combine(Path.GetDirectoryName(output),".amk-" + Guid.NewGuid().ToString("N") + ".tmp");
                    try
                    {
                        using (var source = File.Open(preview,FileMode.Open,FileAccess.Read,FileShare.Read))
                        using (var dest = File.Open(stage,FileMode.CreateNew,FileAccess.Write,FileShare.None))
                        {
                            byte[] buf = new byte[256*1024];
                            int n;
                            while ((n = source.Read(buf,0,buf.Length)) > 0)
                            { ct.ThrowIfCancellationRequested(); dest.Write(buf,0,n); report(source.Position/(double)source.Length,"Gravando montagem…"); }
                        }
                        ct.ThrowIfCancellationRequested();
                        File.Move(stage,output);
                    }
                    finally { DeleteFile(stage); }
                },ct);
                exportedFile = output;
                if (ExportPublished != null) ExportPublished(output, projectPath);
                Status("Vídeo exportado · " + output);
            });
        }

        void LoadPictures()
        {
            if (thumbnails != null) thumbnails.Cancel();
            var cancel = new CancellationTokenSource();
            thumbnails = cancel;
            var spans=new Dictionary<string,SmartSpan>();
            if(Project.Clips.Count>0) try { spans=Project.BuildPlan().ToDictionary(s=>s.Clip.Id); }
            catch(InvalidDataException) {}
            catch(OverflowException) {}
            var footage=Project.Media.ToDictionary(m=>m.Id);
            var samples=Project.Media.Select(m=>Tuple.Create(m,0L)).ToList();
            foreach(var clip in Project.Clips)
            {
                var media=footage[clip.MediaId];
                samples.Add(Tuple.Create(media,clip.InTicks));
            }
            var unique=samples.GroupBy(x=>ImageKey(x.Item1,x.Item2)).ToDictionary(g=>g.Key,g=>g.First());
            var items=unique.Where(pair=>!pictures.ContainsKey(pair.Key)).Select(pair=>pair.Value).ToList();
            var wanted = new HashSet<string>(unique.Keys);
            foreach (string stale in pictures.Keys.Where(k=>!wanted.Contains(k)).ToList()) pictures.Remove(stale);
            pictureIdle = ReadTimelineMediaAsync(items, BuildWaveRequests(spans), cancel);
        }
        async Task ReadTimelineMediaAsync(List<Tuple<SmartMedia,long>> items, List<WaveRequest> requests, CancellationTokenSource cancel)
        {
            try
            {
                var ct = cancel.Token;
                var fresh = await Task.Run(delegate
                {
                    var images = new Dictionary<string,BitmapSource>();
                    foreach (var group in items.GroupBy(e=>e.Item1.Id))
                    {
                        ct.ThrowIfCancellationRequested();
                        var m = group.First().Item1;
                        if (!File.Exists(m.Path)) continue;
                        try
                        {
                            var probe = Media.Inspect(m.Path,ct);
                            var groupItems=group.OrderBy(e=>e.Item2).ToArray();
                            for(int start=0;start<groupItems.Length;start+=40)
                            {
                                var batch=groupItems.Skip(start).Take(40).ToArray();
                                var positions=batch.Select(x=>Math.Min(Seconds(x.Item2),Math.Max(0,probe.Duration-1/Math.Max(1,probe.Fps)))).ToArray();
                                var frames=thumbnailReader.ReadFrames(m.Path,probe,positions,160,92,ct);
                                for(int i=0;i<batch.Length;i++) images[ImageKey(m,batch[i].Item2)] = frames[i];
                            }
                        }
                        catch (OperationCanceledException) { throw; }
                        catch (Exception ex) { Diagnostics.Failure("interface","smart-thumbnail",ex); }
                    }
                    return images;
                },ct);
                if (disposed || cancel.IsCancellationRequested) return;
                foreach (var pair in fresh) pictures[pair.Key] = pair.Value;
                if (fresh.Count > 0)
                {
                    RefreshRows();
                    if (!hasResult && !opened && !showingSceneFrame && playerPath != null)
                    {
                        var m = Project.Media.FirstOrDefault(x=>x.Path==playerPath);
                        if (m != null) Find<Image>("MonitorPoster").Source = Picture(m,TimeSpan.FromSeconds(playerStart).Ticks) ?? Picture(m,0);
                    }
                }
                await ReadTimelineWavesAsync(requests, cancel.Token);
            }
            catch (OperationCanceledException) {}
            catch (Exception ex) { if (!disposed) Diagnostics.Failure("interface","smart-thumbnail",ex); }
            finally { if (thumbnails == cancel) thumbnails = null; cancel.Dispose(); }
        }

        void WirePlayer()
        {
            Player.MediaOpened += delegate
            {
                if (disposed || playerPath == null || Player.Source == null || !string.Equals(playerPath,Player.Source.LocalPath,StringComparison.OrdinalIgnoreCase)) return;
                opened = true;
                Player.Position = TimeSpan.FromSeconds(pendingSeek);
                if (!showingSceneFrame) Find<Image>("MonitorPoster").Visibility = Visibility.Collapsed;
                Player.Pause();
                Button("SmartPlay").IsEnabled = true;
                Tick();
            };
            Player.MediaEnded += delegate { Pause(); };
            Player.MediaFailed += (s,e) => { if (!disposed && playerPath!=null) { Pause(); opened=false; Button("SmartPlay").IsEnabled=false; Find<Image>("MonitorPoster").Visibility=Visibility.Visible; Status("O Windows não conseguiu reproduzir este arquivo. Gere a prévia da montagem para assistir em MP4."); } };
            Button("SmartPlay").Click += delegate
            {
                if (playing) Pause();
                else if (opened) { if (showingSceneFrame) SetPosition(pendingSeek); else if (Player.Position.TotalSeconds >= playerEnd-.025) SetPosition(playerStart); playing=true; Player.Play(); Button("SmartPlay").Content="Ⅱ"; clock.Start(); }
            };
            var seek = Find<Slider>("SmartSeek");
            seek.ValueChanged += delegate { if (!seekUpdate && !updating && playerPath != null) SetPosition(seek.Value); };
            clock.Tick += delegate { Tick(); };
            Choice("MonitorMode").SelectionChanged += delegate
            {
                if (updating) return;
                if (Choice("MonitorMode").SelectedIndex == 1 && PreviewPath != null) { ShowResult(0); return; }
                if (Selected != null) ShowSource(MediaFor(Selected),Selected);
                else if (selectedMedia != null) ShowSource(Project.Media.First(m=>m.Id==selectedMedia),null);
                else SetMonitor(null,0,0,null);
            };
            SetMonitor(null,0,0,null);
        }
        void SelectMode(bool result)
        {
            bool previous = updating; updating = true;
            Choice("MonitorMode").SelectedIndex = result ? 1 : 0;
            Choice("MonitorMode").IsEnabled = PreviewPath != null;
            updating = previous;
            hasResult = result;
        }
        void ShowSource(SmartMedia media, SmartClip clip)
        {
            SelectMode(false);
            long begin = clip == null ? 0 : clip.InTicks;
            SetMonitor(media.Path, Seconds(begin), Seconds(clip == null ? media.DurationTicks : clip.OutTicks), Picture(media,begin));
        }
        void ShowResult(double position)
        {
            var last = Project.BuildPlan().Last();
            SelectMode(true);
            SetMonitor(PreviewPath,0,(last.StartFrame+last.Frames)/(double)Project.Fps,null);
            SetPosition(position);
        }
        void SeekToClip()
        {
            var span = Project.BuildPlan().First(s=>s.Clip.Id==selectedClip);
            SetPosition(span.StartFrame/(double)Project.Fps);
        }
        void SetMonitor(string file, double from, double to, BitmapSource poster)
        {
            Pause();
            showingSceneFrame=false;
            playerStart = from; playerEnd=to; pendingSeek=from;
            seekUpdate=true;
            var slider=Find<Slider>("SmartSeek");
            slider.Minimum=from; slider.Maximum=Math.Max(from,to); slider.Value=from; slider.IsEnabled=file!=null; slider.SmallChange=1.0/Math.Max(1,Project.Fps);
            seekUpdate=false;
            var image=Find<Image>("MonitorPoster");
            image.Source=poster;
            bool empty = file == null && Project.Clips.Count == 0 && Project.Media.Count == 0;
            Find<StackPanel>("EmptyStart").Visibility = Show(empty);
            Label("MonitorEmpty").Visibility=Show(file==null && !empty);
            Label("MonitorTime").Text=TimeLabel(from) + " / " + TimeLabel(to);
            if (file!=null && playerPath == file && opened) { SetPosition(from); image.Visibility=Visibility.Collapsed; return; }
            playerPath=null; opened=false;
            Player.Close();
            Player.Source=null;
            image.Visibility=Visibility.Visible;
            Button("SmartPlay").IsEnabled=false;
            playerPath=file;
            if (file!=null && File.Exists(file)) { Player.Source=new Uri(file,UriKind.Absolute); Player.Pause(); }
            else if (file!=null) { Label("MonitorEmpty").Text="Localize o arquivo original na biblioteca"; Label("MonitorEmpty").Visibility=Visibility.Visible; }
            else Label("MonitorEmpty").Text="Selecione um clipe para visualizar";
            UpdateSequencePlayhead(from);
        }
        void SetPosition(double value)
        {
            if (showingSceneFrame) { showingSceneFrame=false; Find<Image>("MonitorPoster").Visibility=Visibility.Collapsed; }
            pendingSeek=Math.Max(playerStart,Math.Min(playerEnd,value));
            if(opened) Player.Position=TimeSpan.FromSeconds(pendingSeek);
            Label("MonitorTime").Text=TimeLabel(pendingSeek) + " / " + TimeLabel(playerEnd);
            seekUpdate=true; Find<Slider>("SmartSeek").Value=pendingSeek; seekUpdate=false;
            UpdateSequencePlayhead(pendingSeek);
        }
        void Tick()
        {
            if (!opened) return;
            double seconds=Player.Position.TotalSeconds;
            if (playing && seconds >= playerEnd) { Pause(); SetPosition(playerEnd); return; }
            seekUpdate=true; Find<Slider>("SmartSeek").Value=seconds; seekUpdate=false;
            Label("MonitorTime").Text=TimeLabel(seconds) + " / " + TimeLabel(playerEnd);
            UpdateSequencePlayhead(seconds);
        }
        void Pause()
        {
            if (opened) Player.Pause();
            playing=false; clock.Stop(); Button("SmartPlay").Content="▶";
        }
        internal void Deactivate() { CloseTutorial(); Pause(); }
        void InvalidatePreview()
        {
            if (PreviewPath == null) return;
            previewStale = true;
            string path=PreviewPath;
            if(hasResult)
            {
                if(Selected!=null) ShowSource(MediaFor(Selected),Selected);
                else SetMonitor(null,0,0,null);
            }
            hasResult=false;
            PreviewPath=null;
            SelectMode(false);
            DeleteFile(path);
        }
        static void DeleteFile(string file)
        {
            try { if (File.Exists(file)) File.Delete(file); }
            catch (IOException) {} catch (UnauthorizedAccessException) {}
        }
        public void Dispose()
        {
            if (disposed) return;
            disposed=true;
            HaloTheme.Changed -= MontageThemeChanged;
            ClearMontageDraft(true);
            CloseTutorial();
            CancelOperation();
            if (thumbnails!=null) thumbnails.Cancel();
            clock.Stop();
            playerPath=null;
            Player.Close();
            Player.Source=null;
            if (WhenIdle.IsCompleted) RemoveCache();
            else WhenIdle.ContinueWith(delegate { RemoveCache(); },TaskScheduler.Default);
        }
        void RemoveCache()
        {
            try
            {
                if(Directory.Exists(tempDirectory)) Directory.Delete(tempDirectory,true);
            }
            catch(IOException) {} catch(UnauthorizedAccessException) {}
        }
    }
}
