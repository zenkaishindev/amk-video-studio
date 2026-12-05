using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;

namespace Amk
{
    internal sealed partial class Studio
    {
        DownloadSource downloadSource;
        CancellationTokenSource downloading;
        TaskCompletionSource<bool> downloadIdle;
        string lastDownloadFolder;
        string downloadedFile;
        bool? downloadedAudio;
        bool usingDownloadedMedia, usedDownloadInMontage, usedDownloadInBeatSync, downloadLibraryDecisionMade;

        void InitDownloads()
        {
            B("InspectLink").Click += async (s, e) => await DownloadAction(false);
            var urlBox = C<TextBox>("ResearchUrl");
            B("PasteDownload").Click += async (s, e) =>
            {
                try
                {
                    string text = Clipboard.GetText().Trim();
                    if (text.Length == 0) { L("DownloadMessage").Text = "Copie o link do vídeo ou da música antes de colar."; urlBox.Focus(); return; }
                    urlBox.Text = text;
                    if (B("InspectLink").IsEnabled) await DownloadAction(false);
                }
                catch (System.Runtime.InteropServices.COMException) { L("DownloadMessage").Text = "A área de transferência está ocupada. Tente Ctrl+V no campo do link."; }
            };
            DataObject.AddPastingHandler(urlBox, (s, e) =>
                urlBox.Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(async () =>
                {
                    if (currentPage == StudioPage.Download && B("InspectLink").IsEnabled) await DownloadAction(false);
                })));
            urlBox.KeyDown += async (s, e) =>
            {
                if (e.Key == Key.Enter && B("InspectLink").IsEnabled) { e.Handled = true; await DownloadAction(false); }
            };
            B("DownloadSave").Click += async (s, e) => await DownloadAction(true);
            B("DownloadCancel").Click += (s, e) => { if (downloading != null) downloading.Cancel(); };
            B("UseDownloaded").Click += async (s, e) => await UseDownloadAsync(false);
            B("BeatDownloaded").Click += async (s, e) => await UseDownloadAsync(true);
        }

        internal void OfferDownload(string file, bool? audio = null)
        {
            downloadedFile = file;
            downloadedAudio = file == null ? null : audio;
            usedDownloadInMontage = usedDownloadInBeatSync = downloadLibraryDecisionMade = false;
            C<StackPanel>("DownloadedOffer").Visibility = file == null ? Visibility.Collapsed : Visibility.Visible;
            UpdateDownloadEditActions();
        }

        void UpdateDownloadEditActions()
        {
            var edit = B("UseDownloaded");
            var beat = B("BeatDownloaded");
            edit.Visibility = downloadedAudio.HasValue ? Visibility.Visible : Visibility.Collapsed;
            beat.Visibility = downloadedAudio == true ? Visibility.Visible : Visibility.Collapsed;
            edit.IsEnabled = !usingDownloadedMedia && !usedDownloadInMontage;
            beat.IsEnabled = !usingDownloadedMedia && !usedDownloadInBeatSync;
        }

        async Task UseDownloadAsync(bool beatSync)
        {
            if (usingDownloadedMedia || !downloadedAudio.HasValue ||
                (beatSync ? !downloadedAudio.Value || usedDownloadInBeatSync : usedDownloadInMontage)) return;
            string file = downloadedFile;
            bool audio = downloadedAudio.Value;
            var message = L("DownloadMessage");
            if (!File.Exists(file))
            {
                message.Text = "O arquivo foi movido. Localize-o na sua pasta ou baixe novamente.";
                return;
            }
            if (!beatSync) EnsureMontageView();
            if (beatSync ? busy : smartEdit.IsBusy)
            {
                message.Text = "Aguarde a operação da edição terminar e tente novamente.";
                return;
            }
            bool replacesTrack = beatSync ? Music != null : audio && !string.IsNullOrEmpty(smartEdit.Project.MusicPath) &&
                !string.Equals(file, smartEdit.Project.MusicPath, StringComparison.OrdinalIgnoreCase);
            if (replacesTrack && MessageBox.Show(Window,
                "Já existe uma música selecionada. Quer substituí-la pelo arquivo baixado?",
                beatSync ? "Beat Sync" : "Montar clipes", MessageBoxButton.YesNo, MessageBoxImage.Question,
                MessageBoxResult.No) != MessageBoxResult.Yes) return;

            usingDownloadedMedia = true;
            UpdateDownloadEditActions();
            message.Text = audio ? "Preparando o áudio para a edição…" : "Adicionando o clipe à montagem…";
            try
            {
                bool imported = beatSync ? await UseTrack(null, file) : audio
                    ? await smartEdit.SetMusicAsync(file, useInSequence: true)
                    : await smartEdit.ImportAsync(new[] { file });
                if (closed || file != downloadedFile) return;
                if (!imported)
                {
                    message.Text = beatSync ? L("Status").Text : smartEdit.Find<TextBlock>("SmartStatus").Text;
                    return;
                }
                if (beatSync) usedDownloadInBeatSync = true;
                else usedDownloadInMontage = true;
                message.Text = beatSync ? "Música pronta no Beat Sync." : audio ?
                    "Trilha adicionada à montagem." : "Clipe adicionado à montagem.";
                if (currentPage != StudioPage.Download) return;
                Navigate(beatSync ? StudioPage.Editor : StudioPage.Smart);
                if (beatSync)
                {
                    C<TabItem>("BeatTab").IsSelected = true;
                    C<Expander>("BeatMusicPanel").IsExpanded = true;
                }
            }
            finally
            {
                usingDownloadedMedia = false;
                if (!closed) UpdateDownloadEditActions();
            }
        }

        void ClearDownload()
        {
            downloadSource = null;
            OfferDownload(null);
            C<StackPanel>("DownloadOptions").Visibility = Visibility.Collapsed;
            L("DownloadMessage").Text = "";
        }

        async Task DownloadAction(bool save)
        {
            if (downloading != null || closingSmart || closed) return;
            string url = C<TextBox>("ResearchUrl").Text.Trim();
            string folder = null;
            var source = downloadSource;
            var format = C<ComboBox>("DownloadFormat").SelectedItem as DownloadFormat;
            string subtitle = C<ComboBox>("DownloadSub").SelectedIndex > 0 ? C<ComboBox>("DownloadSub").SelectedItem as string : null;
            if (save)
            {
                if (source == null || format == null) return;
                using (var picker = new System.Windows.Forms.FolderBrowserDialog {
                    Description = "Escolha a pasta para guardar esta mídia autorizada",
                    SelectedPath = lastDownloadFolder ?? Environment.GetFolderPath(Environment.SpecialFolder.MyVideos) })
                {
                    if (picker.ShowDialog() != System.Windows.Forms.DialogResult.OK) return;
                    folder = lastDownloadFolder = picker.SelectedPath;
                }
            }
            else ClearDownload();
            OfferDownload(null);
            string saved = null;
            string operation = save ? "download" : "inspect";
            var elapsed = System.Diagnostics.Stopwatch.StartNew();
            Diagnostics.Event("downloads", operation);
            downloading = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
            var idle = downloadIdle = new TaskCompletionSource<bool>();
            var token = downloading.Token;
            var bar = C<ProgressBar>("DownloadProgress");
            C<TextBox>("ResearchUrl").IsReadOnly = true;
            C<ComboBox>("DownloadFormat").IsEnabled = C<ComboBox>("DownloadSub").IsEnabled = false;
            C<DockPanel>("DownloadProgressRow").Visibility = Visibility.Visible;
            bar.IsIndeterminate = true;
            bar.Value = 0;
            L("DownloadMessage").Text = !save ? "Consultando a fonte…" :
                string.IsNullOrEmpty(format.origem) ? "Baixando a mídia…" :
                "Baixando e convertendo o áudio para " + format.ext.ToUpperInvariant() + "…";
            ResearchControls();
            try
            {
                if (save)
                {
                    var progress = new Progress<double>(p => { if (!token.IsCancellationRequested && downloading != null) { bar.IsIndeterminate = false; bar.Value = p; } });
                    saved = await Task.Run(() => DownloadService.Save(source, format, subtitle, folder, ((IProgress<double>)progress).Report, token), token);
                    L("DownloadMessage").Text = "Arquivo salvo em " + saved;
                }
                else
                {
                    downloadSource = await Task.Run(() => DownloadService.Inspect(url, token), token);
                    C<ComboBox>("DownloadFormat").ItemsSource = downloadSource.formatos;
                    var originals = downloadSource.formatos.Where(f => string.IsNullOrEmpty(f.origem)).ToArray();
                    bool music = new Uri(url).Host.Equals("music.youtube.com", StringComparison.OrdinalIgnoreCase);
                    var initial = music ? (originals.FirstOrDefault(f => f.audio && f.ext == "m4a") ?? originals.FirstOrDefault(f => f.audio)) :
                        originals.FirstOrDefault(f => !f.audio && f.altura > 0 && f.altura <= 720);
                    C<ComboBox>("DownloadFormat").SelectedItem = initial ?? originals.FirstOrDefault() ?? downloadSource.formatos.First();
                    C<ComboBox>("DownloadSub").ItemsSource = new[] { "Sem legenda" }.Concat(downloadSource.legendas).ToArray();
                    C<ComboBox>("DownloadSub").SelectedIndex = 0;
                    C<DockPanel>("SubtitleRow").Visibility = downloadSource.legendas.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
                    L("DownloadTitle").Text = string.Join("  ·  ", new[] { downloadSource.titulo, downloadSource.autor, downloadSource.duracao.HasValue ? TimeSpan.FromSeconds(downloadSource.duracao.Value).ToString("g") : "" }.Where(t => !string.IsNullOrWhiteSpace(t)));
                    C<StackPanel>("DownloadOptions").Visibility = Visibility.Visible;
                    L("DownloadMessage").Text = originals.Length < downloadSource.formatos.Length
                        ? "Escolha o formato. MP3 é mais compacto. WAV guarda o áudio sem compressão."
                        : "Escolha um formato disponível na fonte.";
                }
                Diagnostics.Event("downloads", "complete", null, elapsed.Elapsed.TotalMilliseconds);
            }
            catch (Exception ex)
            {
                if (token.IsCancellationRequested) Diagnostics.Event("downloads", "cancel", null, elapsed.Elapsed.TotalMilliseconds);
                else Diagnostics.Failure("downloads", operation, ex, null, elapsed.Elapsed.TotalMilliseconds);
                L("DownloadMessage").Text = token.IsCancellationRequested ? "Operação cancelada." : ex.Message;
            }
            finally
            {
                downloading.Dispose();
                downloading = null;
                C<TextBox>("ResearchUrl").IsReadOnly = false;
                C<ComboBox>("DownloadFormat").IsEnabled = C<ComboBox>("DownloadSub").IsEnabled = true;
                C<DockPanel>("DownloadProgressRow").Visibility = Visibility.Collapsed;
                ResearchControls();
                idle.TrySetResult(true);
            }
            if (saved != null) OfferDownload(saved, format.audio);
        }
    }
}
