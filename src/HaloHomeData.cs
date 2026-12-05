using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace Amk
{
    internal sealed partial class Studio
    {
        const string HomeExportHistory = "inicio-exportacoes.json";
        readonly DispatcherTimer homeStorageTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(30) };
        readonly List<HomeMontage> homeProjectItems = new List<HomeMontage>();
        readonly List<HomeExportItem> homeExportItems = new List<HomeExportItem>();
        bool homeStorageReading, homeFilesMenuBusy, homeRecoveryDismissed;
        string homeStorageRoot;

        sealed class HomeExportItem
        {
            public string File { get; set; }
            public string Project { get; set; }
            public long Length { get; set; }
            public long Stamp { get; set; }
            internal BitmapSource Picture;
            internal string Details;
        }

        sealed class HomeStorageState
        {
            internal string Root, Error;
            internal long Used, Total;
            internal double Ratio;
        }

        T HomeControl<T>(string id) where T : FrameworkElement { return Window.FindName(id) as T; }

        void InitHaloHomeData()
        {
            WireHomeAction("HomeProjects", ShowAllHomeProjects);
            WireHomeAction("HomeAllProjects", ShowAllHomeProjects);
            WireHomeAction("HomeAllSavedProjects", ShowAllHomeProjects);
            WireHomeAction("HomeAllExports", ShowAllHomeExports);
            WireHomeAction("HomeDismissRecovery", delegate {
                homeRecoveryDismissed = true;
                RefreshHomeRecovery();
            });
            var recovery = HomeControl<Button>("HomeRecovery");
            if (recovery != null) recovery.Click += async delegate {
                if (busy || (smartEdit != null && smartEdit.IsBusy)) return;
                EnsureMontageView();
                await smartEdit.RecoverMontageDraftAsync();
                // Recovery uses the existing discard/save confirmation and never
                // deletes a draft merely because its notice was dismissed.
                if (smartEdit.HasUnsavedChanges) Navigate(StudioPage.Smart);
                RefreshHomeRecovery();
            };
            homeStorageTimer.Tick += async delegate { await RefreshHomeStorageAsync(); };
            Window.StateChanged += delegate { UpdateHomeDataActivity(); };
            C<Grid>("HomePage").IsVisibleChanged += delegate { UpdateHomeDataActivity(); };
            Window.Closed += delegate { homeStorageTimer.Stop(); };
            UpdateHomeDataActivity();
        }

        void WireHomeAction(string id, Action action)
        {
            var button = HomeControl<Button>(id);
            if (button != null) button.Click += delegate { action(); };
        }

        bool HomeDataVisible
        {
            get { return !closed && C<Grid>("HomePage").IsVisible && Window.WindowState != WindowState.Minimized; }
        }

        void UpdateHomeDataActivity()
        {
            if (HomeDataVisible) homeStorageTimer.Start();
            else homeStorageTimer.Stop();
        }

        void RefreshHomeRecovery()
        {
            var notice = HomeControl<FrameworkElement>("HomeRecoveryPanel");
            if (notice == null) return;
            bool available = false;
            if (!homeRecoveryDismissed && !App.TemporaryProfile)
            {
                string folder = Path.Combine(Library.Data, "Montagens recuperáveis");
                try
                {
                    // Avoid constructing the editor unless a real draft exists.
                    if (Directory.Exists(folder) && Directory.EnumerateFiles(folder, "*.amksmart").Any())
                    {
                        EnsureMontageView();
                        available = smartEdit.HasHomeRecoverable;
                    }
                }
                catch (Exception error) { if (!HomeFileError(error)) throw; }
            }
            notice.Visibility = available ? Visibility.Visible : Visibility.Collapsed;
        }

        static HomeStorageState ReadHomeStorage(string folder)
        {
            var state = new HomeStorageState();
            try
            {
                if (string.IsNullOrWhiteSpace(folder)) throw new IOException("Pasta de dados indisponível.");
                string full = Path.GetFullPath(folder);
                if (full.StartsWith(@"\\", StringComparison.Ordinal))
                    throw new IOException("Armazenamento de rede: capacidade indisponível.");
                state.Root = Path.GetPathRoot(full);
                var drive = new DriveInfo(state.Root);
                if (!drive.IsReady) throw new IOException("Unidade indisponível.");
                state.Total = drive.TotalSize;
                state.Used = Math.Max(0, state.Total - drive.TotalFreeSpace);
                if (state.Total <= 0) throw new IOException("Capacidade indisponível.");
                state.Ratio = Math.Max(0, Math.Min(1, state.Used / (double)state.Total));
            }
            catch (Exception error)
            {
                if (!HomeFileError(error) && !(error is System.Security.SecurityException)) throw;
                state.Error = "Armazenamento indisponível";
            }
            return state;
        }

        async Task RefreshHomeStorageAsync()
        {
            if (homeStorageReading || !HomeDataVisible) return;
            homeStorageReading = true;
            try
            {
                // Query only volume metadata; never scan media or inspect disk per frame.
                string folder = Library.Data;
                if (smartEdit != null && !string.IsNullOrEmpty(smartEdit.CurrentHomeProjectPath))
                    folder = Path.GetDirectoryName(smartEdit.CurrentHomeProjectPath);
                else if (homeProjectItems.Count > 0) folder = Path.GetDirectoryName(homeProjectItems[0].File);
                var state = await Task.Run(() => ReadHomeStorage(folder));
                if (!HomeDataVisible) return;
                homeStorageRoot = state.Root;
                var drive = HomeControl<TextBlock>("HomeStorageDrive");
                var percent = HomeControl<TextBlock>("HomeStoragePercent");
                var usage = HomeControl<TextBlock>("HomeStorageUsage");
                if (drive != null) drive.Text = string.IsNullOrEmpty(state.Root) ? "Unidade indisponível" : "Disco " + state.Root.TrimEnd('\\');
                if (percent != null) percent.Text = state.Error == null ? (state.Ratio * 100).ToString("0", CultureInfo.GetCultureInfo("pt-BR")) + "%" : "—";
                if (usage != null) usage.Text = state.Error ?? HomeStorageUsage(state.Used, state.Total);
                RefreshHomeStorageVisual(state.Error == null ? state.Ratio : -1);
            }
            finally { homeStorageReading = false; }
        }

        static string HomeStorageUsage(long used, long total)
        {
            // Both operands use the same unit. Values derive from DriveInfo, not examples.
            double unit = total >= 1024L * 1024 * 1024 * 1024 ? Math.Pow(1024, 4) : Math.Pow(1024, 3);
            string suffix = unit > Math.Pow(1024, 3) ? " TiB" : " GiB";
            return (used / unit).ToString("0.00", CultureInfo.GetCultureInfo("pt-BR")) + " / " +
                (total / unit).ToString("0.00", CultureInfo.GetCultureInfo("pt-BR")) + suffix;
        }

        void ShowHaloHomeProjects(List<HomeMontage> files)
        {
            homeProjectItems.Clear();
            homeProjectItems.AddRange(files);
            var recent = C<WrapPanel>("HomeMontageList");
            var saved = HomeControl<WrapPanel>("HomeSavedProjects");
            recent.Children.Clear();
            if (saved != null) saved.Children.Clear();
            // The two rows are distinct views of the same files. No physical copies
            // are created to fill a second section and no demo projects are injected.
            foreach (var montage in files.Take(4)) recent.Children.Add(CreateHomeProjectCard(montage));
            if (saved != null) foreach (var montage in files.Skip(4).Take(4)) saved.Children.Add(CreateHomeProjectCard(montage));
            var recents = HomeControl<FrameworkElement>("HomeRecentMontages");
            if (recents != null) recents.Visibility = Visibility.Visible;
            SetHomeEmpty("HomeRecentEmpty", files.Count == 0);
            SetHomeEmpty("HomeSavedEmpty", files.Count <= 4);
            FitHomeRecents();
        }

        void SetHomeEmpty(string id, bool empty)
        {
            var item = HomeControl<FrameworkElement>(id);
            if (item != null) item.Visibility = empty ? Visibility.Visible : Visibility.Collapsed;
        }

        FrameworkElement CreateHomeProjectCard(HomeMontage project)
        {
            string title = Path.GetFileNameWithoutExtension(project.File);
            Button main;
            var card = CreateHaloCard(title, project.Details, project.Modified, project.Picture, "Retomar", out main);
            main.Tag = project.File;
            AutomationProperties.SetName(main, "Retomar projeto " + title);
            AutomationProperties.SetHelpText(main, string.Join(". ", new[] { project.Details, project.Modified }.Where(s => !string.IsNullOrEmpty(s))));
            main.Click += async delegate { await OpenHomeProjectAsync(project.File); };
            var menu = CreateDarkEditorMenu();
            var locate = new MenuItem { Header = "Localizar arquivo" };
            locate.Click += delegate { LocateHomeFile(project.File); };
            var rename = new MenuItem { Header = "Renomear projeto…" };
            rename.Click += async delegate { await ChangeHomeProjectAsync(project.File, false); };
            var duplicate = new MenuItem { Header = "Duplicar projeto…" };
            duplicate.Click += async delegate { await ChangeHomeProjectAsync(project.File, true); };
            menu.Items.Add(rename);
            menu.Items.Add(duplicate);
            menu.Items.Add(new Separator());
            menu.Items.Add(locate);
            menu.Opened += delegate {
                bool exists = File.Exists(project.File);
                bool available = exists && !busy && (smartEdit == null || !smartEdit.IsBusy);
                rename.IsEnabled = available && !IsOpenHomeProject(project.File);
                rename.ToolTip = rename.IsEnabled ? null : "Feche este projeto no editor antes de renomeá-lo.";
                duplicate.IsEnabled = available;
                locate.IsEnabled = exists;
            };
            AttachHomeMenu(card, main, menu, title);
            return card;
        }

        Grid CreateHaloCard(string title, string details, string modified, BitmapSource picture, string action, out Button main)
        {
            var grid = new Grid { Width = 232, Margin = new Thickness(0, 0, 10, 8) };
            var body = new Grid();
            body.RowDefinitions.Add(new RowDefinition { Height = new GridLength(116) });
            body.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            var preview = new Grid { ClipToBounds = true };
            preview.SetResourceReference(Panel.BackgroundProperty, "Halo.Background");
            var image = new Image { Source = picture, Stretch = Stretch.UniformToFill, IsHitTestVisible = false };
            preview.Children.Add(image);
            if (picture == null)
            {
                var fallback = new System.Windows.Shapes.Path {
                    Width = 26, Height = 24, Stretch = Stretch.Uniform, StrokeThickness = 1.3,
                    Data = Geometry.Parse("M1,2 H21 V18 H1 Z M6,2 V18 M16,2 V18 M1,7 H6 M16,7 H21 M1,13 H6 M16,13 H21"),
                    HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center
                };
                fallback.SetResourceReference(System.Windows.Shapes.Shape.StrokeProperty, "Halo.Text.Secondary");
                preview.Children.Add(fallback);
                preview.ToolTip = "Miniatura indisponível. O arquivo pode continuar acessível.";
            }
            var resume = new Border { Opacity = 0, CornerRadius = new CornerRadius(5), Padding = new Thickness(14, 7, 14, 7),
                HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
                IsHitTestVisible = false };
            resume.SetResourceReference(Border.BackgroundProperty, "Halo.Accent");
            resume.Child = new TextBlock { Text = action, Foreground = Brushes.White, FontWeight = FontWeights.SemiBold };
            preview.Children.Add(resume);
            body.Children.Add(preview);
            var labels = new StackPanel { Margin = new Thickness(10, 7, 31, 8) };
            labels.Children.Add(new TextBlock { Text = title, FontWeight = FontWeights.SemiBold, FontSize = 14, TextTrimming = TextTrimming.CharacterEllipsis });
            foreach (string value in new[] { details, modified })
            {
                if (string.IsNullOrEmpty(value)) continue;
                var label = new TextBlock { Text = value, FontSize = 12, Margin = new Thickness(0, 3, 0, 0), TextTrimming = TextTrimming.CharacterEllipsis };
                label.SetResourceReference(TextBlock.ForegroundProperty, "Halo.Text.Secondary");
                labels.Children.Add(label);
            }
            Grid.SetRow(labels, 1);
            body.Children.Add(labels);
            var border = new Border { CornerRadius = new CornerRadius(7), BorderThickness = new Thickness(1), ClipToBounds = true, Child = body };
            border.SetResourceReference(Border.BorderBrushProperty, "Halo.Border");
            border.SetResourceReference(Border.BackgroundProperty, "Halo.Surface");
            main = new Button { Content = border, Padding = new Thickness(0), BorderThickness = new Thickness(0),
                Background = Brushes.Transparent, HorizontalContentAlignment = HorizontalAlignment.Stretch,
                VerticalContentAlignment = VerticalAlignment.Stretch, ToolTip = title };
            grid.Children.Add(main);
            HookHomeCardMotion(main, image, resume, border);
            return grid;
        }

        void AttachHomeMenu(Grid card, Button main, ContextMenu menu, string title)
        {
            PrepareHomeMenu(menu);
            main.ContextMenu = menu;
            var more = new Button { Content = "⋮", Width = 26, Height = 28, FontSize = 20, Padding = new Thickness(0),
                HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(0, 0, 5, 11),
                Background = Brushes.Transparent, BorderThickness = new Thickness(0), ToolTip = "Opções de " + title };
            AutomationProperties.SetName(more, "Opções de " + title);
            more.Click += delegate { OpenHomeMenu(more, menu); };
            // Keyboard activation on the main card preserves WPF's default return
            // target. OpenHomeMenu restores the explicit three-dot invoker.
            card.Children.Add(more);
        }

        async Task OpenHomeProjectAsync(string path)
        {
            if (busy || (smartEdit != null && smartEdit.IsBusy)) return;
            if (!File.Exists(path)) { HomeNotice("O projeto foi movido ou excluído. Use Abrir projeto para localizá-lo."); await ReadHomeFiles(); return; }
            EnsureMontageView();
            if (await smartEdit.OpenProjectFromHomeAsync(path) && currentPage == StudioPage.Home)
                Navigate(StudioPage.Smart);
        }

        bool IsOpenHomeProject(string path)
        {
            return smartEdit != null && string.Equals(path, smartEdit.CurrentHomeProjectPath, StringComparison.OrdinalIgnoreCase);
        }

        async Task ChangeHomeProjectAsync(string path, bool duplicate)
        {
            if (homeFilesMenuBusy || busy || (smartEdit != null && smartEdit.IsBusy)) return;
            if (!duplicate && IsOpenHomeProject(path)) { HomeNotice("Feche este projeto no editor antes de renomeá-lo."); return; }
            string name = AskHomeProjectName(path, duplicate);
            if (name == null) return;
            homeFilesMenuBusy = true;
            try
            {
                string destination = await Task.Run(() => ChangeHomeProjectFile(path, name, duplicate));
                RememberHomeMontage(destination);
                HomeNotice(duplicate ? "Cópia do projeto salva." : "Projeto renomeado.");
                await ReadHomeFiles();
            }
            catch (Exception error)
            {
                if (!HomeFileError(error) && !(error is InvalidOperationException)) throw;
                HomeNotice("Não foi possível " + (duplicate ? "duplicar" : "renomear") + " o projeto. " + error.Message);
            }
            finally { homeFilesMenuBusy = false; }
        }

        static string ChangeHomeProjectFile(string path, string name, bool duplicate)
        {
            if (string.IsNullOrWhiteSpace(name) || name.Length > 100 || name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 ||
                name.EndsWith(".", StringComparison.Ordinal) || name.EndsWith(" ", StringComparison.Ordinal) ||
                name == "." || name == "..")
                throw new InvalidDataException("Use um nome de arquivo válido, com até 100 caracteres.");
            string destination = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(path)), name + ".amksmart");
            if (File.Exists(destination)) throw new IOException("Já existe um arquivo com esse nome. O original foi preservado.");
            // Re-save through the project serializer to preserve relative media paths.
            var snapshot = SmartProject.Load(path);
            if (duplicate) snapshot.Id = Guid.NewGuid().ToString("N");
            snapshot.Save(destination);
            if (!duplicate)
            {
                try { File.Delete(path); }
                catch
                {
                    // Keep both complete files if the source cannot be removed. Do not
                    // roll back by deleting a destination which may already be in use.
                    throw new IOException("A cópia foi salva, mas o arquivo anterior não pôde ser removido. Ambos foram preservados.");
                }
            }
            return destination;
        }

        string AskHomeProjectName(string path, bool duplicate)
        {
            StackPanel body;
            var dialog = Dialog(duplicate ? "Duplicar projeto" : "Renomear projeto", 460, 290, out body);
            var field = new TextBox { Text = Path.GetFileNameWithoutExtension(path) + (duplicate ? " - cópia" : ""), Margin = new Thickness(0, 12, 0, 10), MaxLength = 100 };
            AutomationProperties.SetName(field, "Nome do projeto");
            body.Children.Add(field);
            var error = new TextBlock { TextWrapping = TextWrapping.Wrap };
            error.SetResourceReference(TextBlock.ForegroundProperty, "Halo.Error");
            body.Children.Add(error);
            string answer = null;
            var confirm = Action(body, duplicate ? "Salvar cópia" : "Renomear", delegate {
                string proposed = field.Text.Trim();
                if (proposed.Length == 0 || proposed.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
                { error.Text = "Digite um nome válido."; return; }
                answer = proposed;
                dialog.Close();
            });
            confirm.IsDefault = true;
            Action(body, "Cancelar", delegate { dialog.Close(); });
            dialog.Loaded += delegate { field.Focus(); field.SelectAll(); };
            dialog.ShowDialog();
            return answer;
        }

        void HomeNotice(string text)
        {
            var label = HomeControl<TextBlock>("HomeActionMessage") ?? HomeControl<TextBlock>("HomeCount");
            if (label != null) { label.Text = text; label.Visibility = Visibility.Visible; }
            Status(text);
        }

        void LocateHomeFile(string file)
        {
            if (!File.Exists(file)) { HomeNotice("O arquivo foi movido ou excluído."); return; }
            try { Process.Start(new ProcessStartInfo("explorer.exe", "/select,\"" + file + "\"") { UseShellExecute = true }); }
            catch (Exception error)
            {
                if (!(error is System.ComponentModel.Win32Exception) && !HomeFileError(error)) throw;
                HomeNotice("Não foi possível localizar o arquivo. " + error.Message);
            }
        }

        void ShowAllHomeProjects()
        {
            if (homeProjectItems.Count == 0) { B("HomeOpenMontage").RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); return; }
            StackPanel body;
            var dialog = Dialog("Seus projetos", 820, 600, out body);
            var list = new WrapPanel();
            foreach (var project in homeProjectItems)
            {
                var card = CreateHomeProjectCard(project);
                // Close the chooser before opening the actual editor.
                ((Button)((Grid)card).Children[0]).Click += delegate { dialog.Close(); };
                list.Children.Add(card);
            }
            body.Children.Add(list);
            dialog.ShowDialog();
        }

        void ShowAllHomeExports()
        {
            if (homeExportItems.Count == 0) { HomeNotice("As exportações concluídas aparecerão aqui."); return; }
            StackPanel body;
            var dialog = Dialog("Projetos exportados", 820, 600, out body);
            var list = new WrapPanel();
            foreach (var item in homeExportItems) list.Children.Add(CreateHomeExportCard(item));
            body.Children.Add(list);
            dialog.ShowDialog();
        }

        void RememberHomeExport(string file, string project)
        {
            if (App.TemporaryProfile || string.IsNullOrEmpty(file)) return;
            string data = Library.Data;
            homeWrite = homeWrite.ContinueWith(previous => {
                try
                {
                    var info = new FileInfo(file);
                    if (!info.Exists) return;
                    lock (homeHistoryLock)
                    {
                        var items = ReadHomeExportHistory(data);
                        items.RemoveAll(item => string.Equals(item.File, info.FullName, StringComparison.OrdinalIgnoreCase));
                        items.Insert(0, new HomeExportItem { File = info.FullName, Project = project, Length = info.Length, Stamp = info.LastWriteTimeUtc.Ticks });
                        string target = Path.Combine(data, HomeExportHistory), stage = target + "." + Guid.NewGuid().ToString("N") + ".tmp";
                        try
                        {
                            File.WriteAllText(stage, new JavaScriptSerializer().Serialize(items.Take(48).ToArray()));
                            if (File.Exists(target)) File.Replace(stage, target, null); else File.Move(stage, target);
                        }
                        finally { if (File.Exists(stage)) File.Delete(stage); }
                    }
                }
                catch (Exception error) { if (!HomeFileError(error)) throw; Diagnostics.Failure("home", "export-history", error); }
            }, TaskScheduler.Default);
        }

        static List<HomeExportItem> ReadHomeExportHistory(string data)
        {
            string path = Path.Combine(data, HomeExportHistory);
            if (!File.Exists(path)) return new List<HomeExportItem>();
            if (new FileInfo(path).Length > 256 * 1024) throw new InvalidDataException("Histórico de exportações excede o limite. O arquivo foi preservado.");
            try
            {
                return (new JavaScriptSerializer().Deserialize<HomeExportItem[]>(File.ReadAllText(path)) ?? new HomeExportItem[0])
                    .Where(item => item != null && !string.IsNullOrEmpty(item.File) && Path.IsPathRooted(item.File))
                    .Take(48).ToList();
            }
            catch (ArgumentException error) { throw new InvalidDataException("Histórico de exportações inválido. O arquivo foi preservado.", error); }
            catch (InvalidOperationException error) { throw new InvalidDataException("Histórico de exportações inválido. O arquivo foi preservado.", error); }
        }

        async Task ReadHaloHomeExports(CancellationToken ct)
        {
            var panel = HomeControl<WrapPanel>("HomeExports");
            if (panel == null) return;
            var queued = Jobs.Where(j => !string.IsNullOrEmpty(j.Exported)).Select(j => new HomeExportItem { File = j.Exported }).ToArray();
            var items = await Task.Run(() => {
                List<HomeExportItem> history;
                lock (homeHistoryLock) history = ReadHomeExportHistory(Library.Data);
                var found = new List<HomeExportItem>();
                foreach (var item in queued.Concat(history).GroupBy(i => i.File, StringComparer.OrdinalIgnoreCase).Select(g => g.Last()).Take(48))
                {
                    ct.ThrowIfCancellationRequested();
                    try
                    {
                        if (!HomeVideoExtension(item.File) || !IsLocalHomeFile(item.File)) continue;
                        var info = new FileInfo(item.File);
                        item.Length = info.Length;
                        item.Stamp = info.LastWriteTimeUtc.Ticks;
                        if (found.Count < 4)
                        {
                            var preview = ReadHomePreview(item.File, ct);
                            item.Picture = preview.Picture;
                            item.Details = preview.Details;
                        }
                        found.Add(item);
                    }
                    catch (Exception error) { if (!HomeFileError(error)) throw; }
                }
                return found;
            }, ct);
            ct.ThrowIfCancellationRequested();
            homeExportItems.Clear();
            homeExportItems.AddRange(items);
            panel.Children.Clear();
            foreach (var item in items.Take(4)) panel.Children.Add(CreateHomeExportCard(item));
            SetHomeEmpty("HomeExportsEmpty", items.Count == 0);
            FitHomeRecents();
        }

        FrameworkElement CreateHomeExportCard(HomeExportItem item)
        {
            string size = (item.Length / (1024d * 1024)).ToString("0.0", CultureInfo.GetCultureInfo("pt-BR")) + " MiB";
            string details = Path.GetExtension(item.File).TrimStart('.').ToUpperInvariant() + " · " + size;
            if (!string.IsNullOrEmpty(item.Details)) details = item.Details + " · " + details;
            Button open;
            var card = CreateHaloCard(Path.GetFileName(item.File), details, null, item.Picture, "Reproduzir", out open);
            open.Tag = item.File;
            AutomationProperties.SetName(open, "Reproduzir exportação " + Path.GetFileName(item.File));
            open.Click += delegate { PlayHomeExport(item.File); };
            var menu = CreateDarkEditorMenu();
            var play = new MenuItem { Header = "Reproduzir vídeo" };
            play.Click += delegate { PlayHomeExport(item.File); };
            var locate = new MenuItem { Header = "Localizar arquivo" };
            locate.Click += delegate { LocateHomeFile(item.File); };
            menu.Items.Add(play); menu.Items.Add(locate);
            if (!string.IsNullOrEmpty(item.Project))
            {
                var project = new MenuItem { Header = "Abrir projeto de origem" };
                project.Click += async delegate { await OpenHomeProjectAsync(item.Project); };
                menu.Opened += delegate { project.IsEnabled = File.Exists(item.Project); };
                menu.Items.Add(project);
            }
            AttachHomeMenu(card, open, menu, Path.GetFileName(item.File));
            return card;
        }

        void PlayHomeExport(string file)
        {
            if (!File.Exists(file)) { HomeNotice("O vídeo exportado foi movido ou excluído."); return; }
            StackPanel body;
            var dialog = Dialog(Path.GetFileName(file), 860, 580, out body);
            var player = new MediaElement {
                LoadedBehavior = MediaState.Manual, UnloadedBehavior = MediaState.Close,
                Height = 340, Stretch = Stretch.Uniform,
                IsMuted = string.Equals(Environment.GetEnvironmentVariable("AMK_TESTE_SEM_SOM"), "1", StringComparison.Ordinal),
                Volume = string.Equals(Environment.GetEnvironmentVariable("AMK_TESTE_SEM_SOM"), "1", StringComparison.Ordinal) ? 0 : .5
            };
            AutomationProperties.SetName(player, "Prévia do vídeo exportado");
            var stage = new Border { Background = Brushes.Black, Child = player };
            body.Children.Add(stage);
            var clock = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(200) };
            var seek = new Slider { Minimum = 0, Maximum = 1, IsEnabled = false, Margin = new Thickness(0, 8, 0, 5) };
            AutomationProperties.SetName(seek, "Posição do vídeo exportado");
            bool updating = false, playing = false;
            var play = Action(body, "Reproduzir", delegate {
                if (playing) player.Pause(); else player.Play();
                playing = !playing;
            });
            AutomationProperties.SetName(play, "Reproduzir ou pausar vídeo exportado");
            body.Children.Add(seek);
            var volume = new Slider { Minimum = 0, Maximum = 1, Value = player.Volume, Width = 150, HorizontalAlignment = HorizontalAlignment.Left };
            AutomationProperties.SetName(volume, "Volume da prévia exportada");
            volume.IsEnabled = !player.IsMuted;
            volume.ValueChanged += delegate { if (!player.IsMuted) player.Volume = volume.Value; };
            body.Children.Add(new TextBlock { Text = "Volume", FontSize = 11 });
            body.Children.Add(volume);
            var info = new TextBlock { TextWrapping = TextWrapping.Wrap };
            info.SetResourceReference(TextBlock.ForegroundProperty, "Halo.Text.Secondary");
            body.Children.Add(info);
            player.MediaOpened += delegate {
                if (player.NaturalDuration.HasTimeSpan) { seek.Maximum = Math.Max(.001, player.NaturalDuration.TimeSpan.TotalSeconds); seek.IsEnabled = true; }
                player.Pause();
                info.Text = "Use Reproduzir para conferir a exportação.";
            };
            player.MediaEnded += delegate { playing = false; player.Pause(); player.Position = TimeSpan.Zero; play.Content = "Reproduzir"; };
            player.MediaFailed += (sender, args) => { playing = false; info.Text = "Não foi possível reproduzir este arquivo. " + args.ErrorException.Message; };
            seek.ValueChanged += delegate {
                if (!updating && seek.IsEnabled) player.Position = TimeSpan.FromSeconds(seek.Value);
            };
            clock.Tick += delegate {
                updating = true;
                try { if (seek.IsEnabled) seek.Value = Math.Min(seek.Maximum, Math.Max(0, player.Position.TotalSeconds)); }
                finally { updating = false; }
                play.Content = playing ? "Pausar" : "Reproduzir";
            };
            dialog.Loaded += delegate { player.Source = new Uri(file); player.Play(); player.Pause(); clock.Start(); };
            dialog.Closed += delegate { clock.Stop(); player.Stop(); player.Close(); player.Source = null; };
            dialog.ShowDialog();
        }
    }
}
