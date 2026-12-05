using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Win32;

namespace Amk
{
    internal sealed partial class Studio
    {
        const int HomeLimit = 24;
        const int HomeMontageLimit = 32;
        const string HomeVideoHistory = "inicio-recentes.txt";
        const string HomeMontageHistory = "inicio-montagens-recentes.txt";
        readonly SemaphoreSlim homeDecoder = new SemaphoreSlim(1, 1);
        readonly Dictionary<string, HomePreview> homePosters = new Dictionary<string, HomePreview>(StringComparer.OrdinalIgnoreCase);
        static readonly object homeHistoryLock = new object();
        Task homeWrite = Task.FromResult(0);
        CancellationTokenSource homeReading;

        sealed class HomeFile
        {
            internal string File, Origin, Identity;
        }

        sealed class HomeMontage
        {
            internal string File, Details, Modified, PreviewMedia;
            internal bool Valid;
            internal DateTime Changed;
            internal BitmapSource Picture;
        }

        sealed class HomePreview
        {
            internal BitmapSource Picture;
            internal string Details;
        }

        sealed class HomeVideoCard
        {
            internal Image Image;
            internal TextBlock Status, Details;
            internal Button Button;
        }

        void InitHomeWorkspace()
        {
            var backdrop = C<Image>("HomeBackdrop");
            HaloHomeBackdrop.Attach(backdrop);
            EventHandler backdropTheme = delegate { backdrop.Visibility = HaloTheme.HighContrast ? Visibility.Collapsed : Visibility.Visible; };
            backdropTheme(null, EventArgs.Empty);
            HaloTheme.Changed += backdropTheme;
            InitHaloHomeMotion();
            InitHaloHomeData();
            var music = B("HomeMusic");
            music.Click += async delegate
            {
                if (busy || !music.IsEnabled || (smartEdit != null && smartEdit.IsBusy)) return;
                await LibraryDialog();
            };
            var page = C<Grid>("HomePage");
            var scroll = C<ScrollViewer>("HomeScroll");
            var content = C<Grid>("HomeContent");
            page.SizeChanged += delegate { FitHomeHeader(); };
            content.SizeChanged += delegate { FitHomeRecents(); };
            scroll.SizeChanged += delegate { FitHomeCards(); };
            page.IsVisibleChanged += async (s, e) =>
            {
                if ((bool)e.NewValue && App.TemporaryProfile)
                {
                    L("HomeCount").Text = "Perfil temporário. Use Abrir arquivos para editar.";
                }
                else if ((bool)e.NewValue) await ReadHomeFiles();
                else if (homeReading != null) homeReading.Cancel();
            };
            Window.Closed += delegate
            {
                HaloTheme.Changed -= backdropTheme;
                if (homeReading != null) homeReading.Cancel();
                homeWrite.Wait(350);
            };
            B("HomeOpen").Click += async delegate
            {
                if (busy) return;
                var picker = new OpenFileDialog { Title = "Abrir vídeos", Multiselect = true, InitialDirectory = Library.VideoInbox,
                    Filter = "Vídeos|*.mp4;*.mov;*.m4v;*.mkv;*.avi;*.webm" };
                if (picker.ShowDialog(Window) == true) await OpenFromHome(picker.FileNames);
            };
        }

        void FitHomeHeader()
        {
            // Reflow and dimensions belong to the shared home layout. Do not scale
            // individual headings, the rail or the mascot independently here.
        }

        void FitHomeCards()
        {
            FitHomeRecents();
            var scroll = C<ScrollViewer>("HomeScroll");
            // Reserve room for the scrollbar even before it appears.
            double width = Math.Max(1, scroll.ActualWidth - SystemParameters.VerticalScrollBarWidth);
            int columns = Math.Max(1, (int)(width / 205));
            double cellWidth = Math.Min(248, Math.Floor(width / columns));
            C<WrapPanel>("HomeVideos").ItemWidth = cellWidth;
            C<Grid>("HomePage").Resources["HomePreviewHeight"] = Math.Round(Math.Max(112, Math.Min(184, cellWidth * .78)));
        }

        void FitHomeRecents()
        {
            var main=C<StackPanel>("HomeMainColumn");
            double available=Math.Max(220,main.ActualWidth);
            int columns=available>=850?4:available>=640?3:2;
            double cell=Math.Max(210,Math.Min(330,Math.Floor(available/columns)-12));
            foreach(string id in new[]{"HomeMontageList","HomeSavedProjects","HomeExports"})
            {
                var panel=C<WrapPanel>(id);
                panel.Orientation=Orientation.Horizontal;
                panel.ItemWidth=cell+12;
                foreach(FrameworkElement element in panel.Children)
                {
                    element.Width=cell;
                    var grid=element as Grid;
                    var button=grid==null?null:grid.Children.OfType<Button>().FirstOrDefault();
                    var border=button==null?null:button.Content as Border;
                    var body=border==null?null:border.Child as Grid;
                    if(body!=null&&body.RowDefinitions.Count>0) body.RowDefinitions[0].Height=new GridLength(Math.Round(cell*.48));
                }
            }
        }

        async Task OpenFromHome(string[] paths)
        {
            if (busy || paths.Length == 0) return;
            var available = await Task.Run(() => paths.Where(File.Exists).ToArray());
            if (closed || busy || !C<Grid>("HomePage").IsVisible) return;
            if (available.Length == 0)
            {
                await ReadHomeFiles();
                if (!closed && C<Grid>("HomePage").IsVisible) L("HomeCount").Text = "O arquivo foi movido ou excluído. Use Abrir arquivos para localizá-lo.";
                return;
            }
            Navigate(StudioPage.Editor);
            var existing = Jobs.Find(j => string.Equals(j.File, available[0], StringComparison.OrdinalIgnoreCase));
            if (existing != null && available.All(p => Jobs.Exists(j => string.Equals(j.File, p, StringComparison.OrdinalIgnoreCase))))
            {
                await Select(existing);
                if (!closed && Active == existing && existing.OriginalInfo != null && C<Image>("PosterA").Source != null)
                    GuideActionDone(GuideStage.Add);
            }
            else await AddVideos(available);
        }

        static bool HomeVideoExtension(string path)
        {
            switch (Path.GetExtension(path).ToLowerInvariant())
            {
                case ".mp4": case ".mov": case ".m4v": case ".mkv": case ".avi": case ".webm": return true;
                default: return false;
            }
        }

        static string HomeRoot(string path)
        {
            return Path.GetFullPath(path).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        }

        static string HomeProject(string candidate)
        {
            return string.IsNullOrEmpty(candidate) ? null : HomeRoot(candidate);
        }

        static IEnumerable<string> RecentHomeFiles(string data, string project, string history, int limit)
        {
            var state = new FileInfo(Path.Combine(data, history));
            if (!state.Exists || state.Length > 2 * 1024 * 1024) yield break;
            string dataRoot = HomeRoot(data);
            foreach (var line in File.ReadLines(state.FullName).Take(limit))
            {
                if (line.StartsWith("local\t", StringComparison.Ordinal) && Path.IsPathRooted(line.Substring(6)))
                    yield return line.Substring(6);
                else
                {
                    bool inData = line.StartsWith("dados\t", StringComparison.Ordinal);
                    string root = inData ? dataRoot : line.StartsWith("projeto\t", StringComparison.Ordinal) ? project : null;
                    if (root == null) continue;
                    string path = null;
                    try { path = Path.GetFullPath(Path.Combine(root, line.Substring(inData ? 6 : 8))); }
                    catch (Exception ex) { if (!HomeFileError(ex)) throw; }
                    if (path != null && path.StartsWith(root, StringComparison.OrdinalIgnoreCase)) yield return path;
                }
            }
        }

        void RememberHomeVideo(string file)
        {
            RememberHomeFile(file, HomeVideoHistory, HomeLimit);
        }

        void RememberHomeMontage(string file)
        {
            if (!App.TemporaryProfile) RememberHomeFile(file, HomeMontageHistory, HomeMontageLimit);
        }

        void RememberHomeFile(string file, string history, int limit)
        {
            // Serialize small, atomic updates in opening order. Round trips between pages can
            // read the previous complete file while the newer selection is being written.
            string data = Library.Data, candidate = HomeProjectRoot;
            homeWrite = homeWrite.ContinueWith(previous =>
            {
                try
                {
                    lock (homeHistoryLock)
                    {
                        string project = HomeProject(candidate);
                        var paths = new[] { Path.GetFullPath(file) }.Concat(RecentHomeFiles(data, project, history, limit))
                            .Distinct(StringComparer.OrdinalIgnoreCase).Take(limit).ToArray();
                        string root = HomeRoot(data);
                        string dest = Path.Combine(data, history);
                        string temp = dest + "." + Guid.NewGuid().ToString("N") + ".tmp";
                        try
                        {
                            File.WriteAllLines(temp, paths.Select(p => p.StartsWith(root,StringComparison.OrdinalIgnoreCase) ?
                                "dados\t" + p.Substring(root.Length) : project != null && p.StartsWith(project,StringComparison.OrdinalIgnoreCase) ?
                                "projeto\t" + p.Substring(project.Length) : "local\t" + p));
                            if (File.Exists(dest)) File.Replace(temp,dest,null);
                            else File.Move(temp,dest);
                        }
                        finally { if (File.Exists(temp)) File.Delete(temp); }
                    }
                }
                catch (Exception ex) { if (!HomeFileError(ex)) throw; Diagnostics.Failure("library","save",ex); }
            }, TaskScheduler.Default);
        }

        static bool IsLocalHomeFile(string path)
        {
            return !path.StartsWith(@"\\", StringComparison.Ordinal) &&
                new DriveInfo(Path.GetPathRoot(path)).DriveType != DriveType.Network && File.Exists(path);
        }

        static void CollectHome(List<HomeFile> files, HashSet<string> seen, IEnumerable<string> paths, string origin, CancellationToken ct)
        {
            try
            {
                foreach (string path in paths)
                {
                    ct.ThrowIfCancellationRequested();
                    if (files.Count >= HomeLimit + 1) break;
                    try
                    {
                        if (!HomeVideoExtension(path) || !IsLocalHomeFile(path)) continue;
                        var item = new FileInfo(path);
                        if (seen.Contains(item.FullName)) continue;
                        files.Add(new HomeFile { File=item.FullName, Origin=origin, Identity=item.FullName+"|"+item.Length+"|"+item.LastWriteTimeUtc.Ticks });
                        seen.Add(item.FullName);
                    }
                    catch (Exception ex) { if (!HomeFileError(ex)) throw; }
                }
            }
            catch (Exception ex) { if (!HomeFileError(ex)) throw; Diagnostics.Event("library","inspect"); }
        }

        static bool HomeFileError(Exception ex)
        {
            return ex is IOException || ex is InvalidDataException || ex is UnauthorizedAccessException ||
                ex is ArgumentException || ex is NotSupportedException;
        }

        static IEnumerable<string> HomeFolder(string directory)
        {
            // Directory.EnumerateFiles may open the directory before returning its iterator.
            // Defer that operation inside CollectHome's error boundary as well.
            foreach (string file in Directory.EnumerateFiles(directory)) yield return file;
        }

        static List<HomeFile> FindHomeFiles(string[] queued, string data, string inbox, string project, CancellationToken ct)
        {
            var files = new List<HomeFile>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            CollectHome(files,seen,queued,"Na fila",ct);
            project = HomeProject(project);
            lock (homeHistoryLock) CollectHome(files, seen, RecentHomeFiles(data, project, HomeVideoHistory, HomeLimit), "Aberto recentemente", ct);
            if (Directory.Exists(inbox)) CollectHome(files,seen,HomeFolder(inbox),"Vídeos originais",ct);
            if (project != null) CollectHome(files,seen,HomeFolder(project),"Pasta do projeto",ct);
            return files;
        }

        static string HomeMediaDetails(double seconds, int width, int height)
        {
            string duration = null;
            if (seconds >= 0 && seconds < TimeSpan.MaxValue.TotalSeconds)
            {
                long n = (long)Math.Round(seconds, MidpointRounding.AwayFromZero);
                duration = n >= 3600 ? string.Format(CultureInfo.InvariantCulture, "{0}:{1:00}:{2:00}", n/3600, n/60%60, n%60) :
                    string.Format(CultureInfo.InvariantCulture, "{0}:{1:00}", n/60, n%60);
            }
            string resolution = width > 0 && height > 0 ? width + " × " + height : null;
            return duration == null ? resolution : resolution == null ? duration : duration + " · " + resolution;
        }

        static List<HomeMontage> FindHomeMontages(string data, string project, CancellationToken ct)
        {
            var files = new List<HomeMontage>();
            try
            {
                project = HomeProject(project);
                string[] paths;
                lock (homeHistoryLock)
                    paths = RecentHomeFiles(data, project, HomeMontageHistory, HomeMontageLimit).ToArray();
                var roots = paths.Select(p => Path.GetDirectoryName(p)).Concat(new[] { Path.Combine(data, "Projetos") })
                    .Where(p => !string.IsNullOrEmpty(p)).Distinct(StringComparer.OrdinalIgnoreCase).Take(12).ToArray();
                var all = new List<string>(paths);
                foreach (var folder in roots)
                {
                    ct.ThrowIfCancellationRequested();
                    try
                    {
                        if (!Directory.Exists(folder)) continue;
                        all.AddRange(Directory.EnumerateFiles(folder, "*.amksmart", SearchOption.TopDirectoryOnly).Take(96));
                    }
                    catch (Exception error) { if (!HomeFileError(error)) throw; }
                }
                foreach (string path in all.Distinct(StringComparer.OrdinalIgnoreCase).Take(96))
                {
                    ct.ThrowIfCancellationRequested();
                    try
                    {
                        if (string.Equals(Path.GetExtension(path), ".amksmart", StringComparison.OrdinalIgnoreCase) &&
                            IsLocalHomeFile(path))
                        {
                            var montage = ReadHomeMontage(path);
                            ct.ThrowIfCancellationRequested();
                            ct.ThrowIfCancellationRequested();
                            if (montage.Valid) files.Add(montage);
                        }
                    }
                    catch (Exception ex)
                    {
                        if (!HomeFileError(ex)) throw;
                    }
                }
            }
            catch (Exception ex)
            {
                if (!HomeFileError(ex)) throw;
                Diagnostics.Event("library", "inspect");
            }
            var ordered = files.OrderByDescending(item => item.Changed).Take(HomeMontageLimit).ToList();
            foreach (var montage in ordered.Take(8))
            {
                ct.ThrowIfCancellationRequested();
                try
                {
                    if (!string.IsNullOrEmpty(montage.PreviewMedia) && IsLocalHomeFile(montage.PreviewMedia))
                        montage.Picture = ReadHomePreview(montage.PreviewMedia, ct).Picture;
                }
                catch (Exception error) { if (!HomeFileError(error)) throw; }
            }
            return ordered;
        }

        static HomeMontage ReadHomeMontage(string path)
        {
            var file = new HomeMontage { File = path };
            var changed = new FileInfo(path).LastWriteTime;
            file.Changed = changed;
            if (changed.Year > 1601)
                file.Modified = "Alterado " + changed.ToString("dd/MM/yyyy · HH:mm", CultureInfo.GetCultureInfo("pt-BR"));
            try
            {
                var project = SmartProject.Load(path);
                file.Valid = true;
                file.Details = HomeMediaDetails(project.Clips.Count == 0 ? 0 : -1, project.Width, project.Height);
                if (project.Clips.Count != 0)
                {
                    var plan = project.BuildPlan();
                    var first = plan.FirstOrDefault();
                    file.PreviewMedia = first == null ? null : first.Media.Path;
                    var last = plan.Last();
                    var seconds = checked(last.StartFrame + last.Frames) / (double)project.Fps;
                    file.Details = HomeMediaDetails(seconds, project.Width, project.Height);
                }
            }
            catch (Exception ex)
            {
                if (!HomeFileError(ex) && !(ex is InvalidOperationException) && !(ex is OverflowException)) throw;
            }
            return file;
        }

        void ShowHomeMontages(List<HomeMontage> files)
        {
            ShowHaloHomeProjects(files);
        }

        HomeVideoCard AddHomeCard(HomeFile file)
        {
            var contents = new StackPanel();
            var image = new Image { Stretch=Stretch.Uniform };
            var status = new TextBlock { Text="Carregando…", FontSize=11,
                HorizontalAlignment=HorizontalAlignment.Center, VerticalAlignment=VerticalAlignment.Center };
            status.SetResourceReference(TextBlock.ForegroundProperty,"Halo.Text");
            var frame = new Grid { ClipToBounds=true };
            frame.SetResourceReference(Panel.BackgroundProperty,"Halo.Background");
            frame.SetResourceReference(FrameworkElement.HeightProperty,"HomePreviewHeight");
            frame.Children.Add(status); frame.Children.Add(image); contents.Children.Add(frame);
            contents.Children.Add(new TextBlock { Text=Path.GetFileName(file.File), FontWeight=FontWeights.SemiBold,
                Margin=new Thickness(9,6,9,0), TextTrimming=TextTrimming.CharacterEllipsis });
            var details = new TextBlock { FontSize=11, Margin=new Thickness(9,2,9,0), TextTrimming=TextTrimming.CharacterEllipsis, Visibility=Visibility.Collapsed };
            details.SetResourceReference(TextBlock.ForegroundProperty,"Muted");
            contents.Children.Add(details);
            var origin = new TextBlock { Text=file.Origin, FontSize=11, Margin=new Thickness(9,2,9,7) };
            origin.SetResourceReference(TextBlock.ForegroundProperty,"Muted"); contents.Children.Add(origin);
            var button = new Button { Style=(Style)C<Grid>("HomePage").FindResource("HomeVideoButton"),
                ToolTip=file.File, Tag=file.File, Content=contents };
            button.SetBinding(UIElement.IsEnabledProperty, new Binding("IsEnabled"){Source=B("Add")});
            AutomationProperties.SetName(button,"Abrir " + Path.GetFileName(file.File));
            button.Click += async delegate { await OpenFromHome(new[] { file.File }); };
            C<WrapPanel>("HomeVideos").Children.Add(button);
            return new HomeVideoCard { Image = image, Status = status, Details = details, Button = button };
        }

        static HomePreview ReadHomePreview(string file, CancellationToken ct)
        {
            var preview = new HomePreview();
            try
            {
                var info = Media.Inspect(file, ct);
                preview.Details = HomeMediaDetails(info.Duration > 0 ? info.Duration : -1, info.W, info.H);
                double time = Math.Min(.75, info.Duration * .12);
                preview.Picture = new TimelineFrames().ReadFrames(file, info, new[] { time }, 240, 184, ct)[0];
            }
            catch (Exception ex)
            {
                ct.ThrowIfCancellationRequested();
                if (!HomeFileError(ex) && !(ex is InvalidOperationException) &&
                    !(ex is System.ComponentModel.Win32Exception) && !(ex is KeyNotFoundException)) throw;
            }
            return preview;
        }

        async Task ReadHomeFiles()
        {
            if (homeReading != null) homeReading.Cancel();
            var source = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
            homeReading = source;
            var ct = source.Token;
            try
            {
                var queued = Jobs.Select(j => j.File).ToArray();
                string data=Library.Data, inbox=Library.VideoInbox, project=HomeProjectRoot;
                await homeWrite;
                var content = await Task.Run(() => new {
                    Videos = FindHomeFiles(queued, data, inbox, project, ct),
                    Montages = FindHomeMontages(data, project, ct)
                }, ct);
                ct.ThrowIfCancellationRequested();
                ShowHomeMontages(content.Montages);
                try { await ReadHaloHomeExports(ct); }
                catch (Exception error)
                {
                    if (!HomeFileError(error)) throw;
                    var exportNotice = HomeControl<TextBlock>("HomeExportsEmpty");
                    if (exportNotice != null)
                    {
                        exportNotice.Text = "Não foi possível ler o histórico de exportações. O arquivo foi preservado.";
                        exportNotice.Visibility = Visibility.Visible;
                    }
                }
                RefreshHomeRecovery();
                await RefreshHomeStorageAsync();
                var files = content.Videos;
                C<WrapPanel>("HomeVideos").Children.Clear();
                L("HomeEmpty").Visibility = files.Count==0 ? Visibility.Visible : Visibility.Collapsed;
                L("HomeCount").Text = files.Count>HomeLimit ? "Primeiros " + HomeLimit + " arquivos" :
                    files.Count==1 ? "1 arquivo" : files.Count.ToString(CultureInfo.CurrentCulture)+" arquivos";
                FitHomeCards();
                // Original media remains accessible through Abrir arquivos. Its
                // hidden legacy surface must not launch decoders on every home visit.
                if (!C<ScrollViewer>("HomeScroll").IsVisible) return;
                var requests = files.Take(HomeLimit).Select(f => new { File=f, Card=AddHomeCard(f) }).ToArray();
                await homeDecoder.WaitAsync(ct);
                try
                {
                    foreach (var item in requests)
                    {
                        ct.ThrowIfCancellationRequested();
                        HomePreview preview;
                        if (!homePosters.TryGetValue(item.File.Identity,out preview))
                        {
                            preview = await Task.Run(() => ReadHomePreview(item.File.File, ct), ct);
                            ct.ThrowIfCancellationRequested();
                            if (preview.Picture != null)
                            {
                                if (homePosters.Count>=HomeLimit) homePosters.Remove(homePosters.Keys.First());
                                homePosters[item.File.Identity]=preview;
                            }
                        }
                        item.Card.Image.Source = preview.Picture;
                        if (preview.Picture == null) item.Card.Status.Text = "Prévia indisponível";
                        else item.Card.Status.Visibility = Visibility.Collapsed;
                        if (!string.IsNullOrEmpty(preview.Details))
                        {
                            item.Card.Details.Text = preview.Details;
                            item.Card.Details.Visibility = Visibility.Visible;
                            AutomationProperties.SetHelpText(item.Card.Button, preview.Details);
                        }
                    }
                }
                finally { homeDecoder.Release(); }
            }
            catch (OperationCanceledException) { }
            catch (Exception ex)
            {
                if (!HomeFileError(ex)) throw;
                if (!ct.IsCancellationRequested) L("HomeCount").Text = "Não foi possível ler os arquivos. Use Abrir arquivos para escolher um.";
            }
            finally
            {
                if (ReferenceEquals(homeReading,source)) homeReading=null;
                source.Dispose();
            }
        }
    }
}
