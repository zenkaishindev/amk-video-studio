using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Globalization;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Markup;

namespace Amk
{
    internal sealed class ExportDestination
    {
        internal readonly string Folder;
        internal readonly string[] Stems;
        ExportDestination(string folder, string[] stems) { Folder = folder; Stems = stems; }

        internal static string Stem(string name)
        {
            if (string.IsNullOrWhiteSpace(name) || name.Length > 200 || name != name.Trim() || name.EndsWith(".") ||
                name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 ||
                Regex.IsMatch(name, @"^(?:CON|PRN|AUX|NUL|CONIN\$|CONOUT\$|(?:COM|LPT)[0-9¹²³]) *(?:\.|$)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant))
                throw new ArgumentException("Digite um nome de arquivo válido para o Windows.");
            return name;
        }

        internal static ExportDestination Resolve(string folder, string name, string extension, string[] defaults, bool originalNames)
        {
            if (!Media.SupportedContainer(extension) || defaults == null || defaults.Length == 0)
                throw new ArgumentException("Selecione um vídeo e um formato de saída.");
            if (string.IsNullOrWhiteSpace(folder) || !Path.IsPathRooted(folder) || Path.GetPathRoot(folder).Length < 3)
                throw new ArgumentException("Informe o caminho completo da pasta de destino.");
            folder = Path.GetFullPath(folder);
            if (File.Exists(folder)) throw new IOException("Escolha uma pasta como destino.");
            string baseName = name ?? "";
            if (!originalNames)
            {
                if (baseName.EndsWith("." + extension, StringComparison.OrdinalIgnoreCase))
                    baseName = Path.GetFileNameWithoutExtension(Stem(baseName));
                Stem(baseName);
            }
            string[] stems = new string[defaults.Length];
            var taken = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < stems.Length; i++)
            {
                string initial = originalNames ? Stem(defaults[i]) :
                    baseName + (defaults.Length > 1 ? " " + (i + 1).ToString("00") : "");
                string stem = initial;
                for (int suffix = 2; ; suffix++)
                {
                    string path = Path.Combine(folder, stem + "." + extension);
                    if (!File.Exists(path) && !Directory.Exists(path) && taken.Add(stem)) break;
                    if (!originalNames) throw new IOException("Já existe “" + Path.GetFileName(path) + "”. Escolha outro nome ou outra pasta.");
                    stem = initial + " (" + suffix + ")";
                }
                stems[i] = stem;
            }
            return new ExportDestination(folder, stems);
        }
    }

    internal sealed class ExportVideoSource
    {
        internal readonly Probe Info;
        internal readonly OutputFraming Framing;

        internal ExportVideoSource(Probe info, OutputFraming framing)
        {
            Info = info;
            Framing = framing.Clone();
        }
    }

    internal sealed class ExportDestinationWindow : Window
    {
        readonly Grid form;
        string extension;
        readonly string[] defaults;
        readonly ExportVideoSource[] sources;
        internal ExportDestination Selection { get; private set; }
        internal string Container { get { return extension; } }
        internal int? Resolution { get { return SelectedNumber(Field<ComboBox>("OutputResolution")); } }
        internal int? FrameRate { get { return SelectedNumber(Field<ComboBox>("OutputFps")); } }
        internal ContextTutorial Tutorial { get; private set; }
        internal void OpenTutorial() { Tutorial.StartWhenLoaded(); }
        internal T Field<T>(string name) where T : FrameworkElement { return (T)form.FindName(name); }

        internal ExportDestinationWindow(Window owner, string folder, string[] defaultStems, string format,
            string summary = null, ExportVideoSource[] videoSources = null, Action<Window> openFeedback = null)
        {
            Owner = owner;
            Title = "Exportar vídeo";
            WindowStartupLocation = WindowStartupLocation.CenterOwner;
            ShowInTaskbar = false;
            Width = Math.Min(530, SystemParameters.WorkArea.Width);
            Height = Math.Min(videoSources == null ? 335 : 440, SystemParameters.WorkArea.Height);
            MinWidth = 335; MinHeight = 270;
            Resources.MergedDictionaries.Add(owner.Resources);
            SetResourceReference(BackgroundProperty, "Surface");
            Foreground = owner.Foreground; FontFamily = owner.FontFamily;
            extension = format;
            defaults = defaultStems.Select(value => value.Length > 176 ? value.Substring(0,176).TrimEnd(' ','.') : value).ToArray();
            sources = videoSources;
            using (var resource = typeof(ExportDestinationWindow).Assembly.GetManifestResourceStream("ExportDestination.xaml"))
                form = (Grid)XamlReader.Load(resource);
            Content = form;
            App.DarkTitle(this);
            var original = Field<CheckBox>("OriginalNames");
            var filename = Field<TextBox>("FileName");
            var location = Field<TextBox>("Folder");
            bool batch = defaults.Length > 1;
            Field<TextBlock>("TitleLabel").Text = batch ? "Exportar " + defaults.Length + " vídeos" : Title;
            if (!string.IsNullOrEmpty(summary))
            {
                Field<TextBlock>("ExportSummary").Text = summary;
                Field<TextBlock>("ExportSummary").Visibility = Visibility.Visible;
            }
            Field<Label>("FileLabel").Content = batch ? "_Nome da série" : "_Nome do arquivo";
            Field<TextBlock>("Extension").Text = "." + format;
            original.Visibility = batch ? Visibility.Visible : Visibility.Collapsed;
            original.IsChecked = batch;
            Field<StackPanel>("NameSettings").Visibility = batch ? Visibility.Collapsed : Visibility.Visible;
            location.Text = string.IsNullOrWhiteSpace(folder) ? Environment.GetFolderPath(Environment.SpecialFolder.MyVideos) : folder;
            if (string.IsNullOrEmpty(location.Text)) location.Text = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
            filename.Text = batch ? "Vídeo AMK" : defaults[0];
            if (!batch && Directory.Exists(location.Text))
                filename.Text = ExportDestination.Resolve(location.Text, "", format, defaults, true).Stems[0];
            if (sources != null) InitializeOutputOptions(batch);
            Tutorial=new ContextTutorial(Field<ContentControl>("TutorialHost"), Field<Button>("TutorialStart"),
                new ContextTutorial.Step(() => Field<ComboBox>("OutputResolution"),
                    "Escolha resolução, quadros por segundo e formato. As três opções ficam aqui, junto do nome e da pasta."),
                new ContextTutorial.Step(() => original, "Em lote, mantenha os nomes dos clipes ou desmarque esta opção para dar um nome à série."),
                new ContextTutorial.Step(() => filename, batch ? "Digite o nome da série. O AMK numera os arquivos na ordem do lote." : "Digite o nome do vídeo. A extensão aparece ao lado."),
                new ContextTutorial.Step(() => location, "Digite a pasta ou clique em Escolher pasta. Confira o caminho que aparece abaixo."),
                new ContextTutorial.Step(() => Field<Button>("Confirm"), "Quando o destino estiver correto, clique em Exportar para gravar. Cancelar fecha esta janela."));
            original.Click += delegate {
                Field<StackPanel>("NameSettings").Visibility = original.IsChecked == true ? Visibility.Collapsed : Visibility.Visible;
                RefreshDestination();
                Tutorial.Refresh();
            };
            filename.TextChanged += delegate { RefreshDestination(); };
            location.TextChanged += delegate { RefreshDestination(); };
            Field<Button>("Browse").Click += delegate {
                using (var picker = new System.Windows.Forms.FolderBrowserDialog {
                    Description = "Pasta dos vídeos exportados", SelectedPath = Directory.Exists(location.Text) ? location.Text : ""
                })
                {
                    if (picker.ShowDialog(new PickerOwner(this)) == System.Windows.Forms.DialogResult.OK) location.Text = picker.SelectedPath;
                }
            };
            Field<Button>("Confirm").Click += delegate {
                if (RefreshDestination()) DialogResult = true;
            };
            if (openFeedback != null)
            {
                var feedback = Field<Button>("ExportFeedback");
                feedback.Visibility = Visibility.Visible;
                feedback.Click += delegate { openFeedback(this); };
            }
            Loaded += delegate { if (batch) location.Focus(); else { filename.Focus(); filename.SelectAll(); } };
            RefreshDestination();
        }

        void InitializeOutputOptions(bool batch)
        {
            var resolution = Field<ComboBox>("OutputResolution");
            var frameRate = Field<ComboBox>("OutputFps");
            var format = Field<ComboBox>("OutputFormat");
            if (batch)
            {
                resolution.Items.Insert(0,new ComboBoxItem { Content="Manter por vídeo" });
                frameRate.Items.Insert(0,new ComboBoxItem { Content="Manter por vídeo" });
                resolution.SelectedIndex = frameRate.SelectedIndex = 0;
            }
            else
            {
                SelectTag(resolution,sources[0].Framing.Resolution.ToString(CultureInfo.InvariantCulture));
                SelectTag(frameRate,sources[0].Framing.Fps.ToString(CultureInfo.InvariantCulture));
            }
            SelectTag(format,extension);
            Field<StackPanel>("OutputOptions").Visibility = Visibility.Visible;
            resolution.SelectionChanged += delegate { UpdateOutputSummary(); };
            frameRate.SelectionChanged += delegate { UpdateOutputSummary(); };
            format.SelectionChanged += delegate
            {
                var selected = format.SelectedItem as ComboBoxItem;
                if (selected == null) return;
                string previous = extension;
                extension = (string)selected.Tag;
                var name = Field<TextBox>("FileName");
                if (previous != extension && name.Text.EndsWith("." + previous, StringComparison.OrdinalIgnoreCase))
                    name.Text = name.Text.Substring(0,name.Text.Length-previous.Length-1);
                Field<TextBlock>("Extension").Text = "." + extension;
                UpdateOutputSummary();
                RefreshDestination();
            };
            UpdateOutputSummary();
        }

        static int? SelectedNumber(ComboBox choice)
        {
            var item = choice.SelectedItem as ComboBoxItem;
            int value;
            return item != null && int.TryParse(item.Tag as string,out value) ? (int?)value : null;
        }

        static void SelectTag(ComboBox choice,string tag)
        {
            choice.SelectedItem = choice.Items.OfType<ComboBoxItem>().First(item => (string)item.Tag == tag);
        }

        void UpdateOutputSummary()
        {
            var summaries = sources.Where(source => source.Info != null).Select(source =>
            {
                var framing = source.Framing.Clone();
                framing.Resolution = Resolution ?? framing.Resolution;
                framing.Fps = FrameRate ?? framing.Fps;
                int width, height;
                framing.Size(source.Info,out width,out height);
                double fps = framing.Fps > 0 ? framing.Fps : source.Info.Fps;
                return width + " × " + height + (fps > 0 ? " · " + fps.ToString("0.##",CultureInfo.GetCultureInfo("pt-BR")) + " fps" : "");
            }).Distinct().ToArray();
            string summary = summaries.Length == 1 ? summaries[0] : summaries.Length > 1 ? "Dimensões e cadência calculadas por vídeo." : "";
            if (sources.Length > 1) summary = sources.Length + " vídeos" + (summary.Length > 0 ? " · " + summary : "");
            if (extension == "mkv") summary += (summary.Length > 0 ? "\n" : "") + "Áudio PCM de 32 bits.";
            Field<TextBlock>("OutputSummary").Text = summary;
        }

        sealed class PickerOwner : System.Windows.Forms.IWin32Window
        {
            public IntPtr Handle { get; private set; }
            internal PickerOwner(Window dialog) { Handle = new WindowInteropHelper(dialog).Handle; }
        }

        bool RefreshDestination()
        {
            try
            {
                Selection = ExportDestination.Resolve(Field<TextBox>("Folder").Text, Field<TextBox>("FileName").Text,
                    extension, defaults, Field<CheckBox>("OriginalNames").IsChecked == true);
                Field<TextBlock>("Destination").Text = Path.Combine(Selection.Folder, Selection.Stems[0] + "." + extension) +
                    (defaults.Length == 1 ? "" : "  (1 de " + defaults.Length + ")");
                Field<TextBlock>("ErrorText").Visibility = Visibility.Collapsed;
                return true;
            }
            catch (Exception ex)
            {
                if (!(ex is ArgumentException || ex is IOException || ex is NotSupportedException || ex is UnauthorizedAccessException)) throw;
                Selection = null;
                Field<TextBlock>("Destination").Text = "";
                Field<TextBlock>("ErrorText").Text = ex.Message;
                Field<TextBlock>("ErrorText").Visibility = Visibility.Visible;
                return false;
            }
        }
    }

    internal sealed partial class SmartEditView
    {
        internal Library ExportPreferences { private get; set; }
        internal Action<Window> ExportFeedback { private get; set; }

        internal async Task ShowSmartExportDialogAsync()
        {
            if (IsBusy || Project.Clips.Count == 0 || !Commit()) return;
            string stem = string.IsNullOrWhiteSpace(projectPath) ? "Montagem AMK" : Path.GetFileNameWithoutExtension(projectPath);
            SmartSpan last;
            try { last = Project.BuildPlan().Last(); }
            catch (InvalidDataException error) { Status(error.Message); return; }
            string summary = TimeLabel((last.StartFrame + last.Frames) / (double)Project.Fps) + "  ·  " +
                Project.Width + " × " + Project.Height + "  ·  " + Project.Fps + " fps";
            var dialog = new ExportDestinationWindow(Owner, ExportPreferences == null ? null : ExportPreferences.Folder,
                new[] { stem }, "mp4", summary, openFeedback: ExportFeedback);
            if (SmartTutorialOpen) dialog.OpenTutorial();
            if (dialog.ShowDialog() != true) return;
            var chosen = dialog.Selection;
            try { Directory.CreateDirectory(chosen.Folder); }
            catch (Exception ex) { Status("Confira a pasta de destino. " + ex.Message); return; }
            if (await ExportAsync(Path.Combine(chosen.Folder, chosen.Stems[0] + ".mp4")) && ExportPreferences != null)
            {
                ExportPreferences.Folder = chosen.Folder;
                try { ExportPreferences.Save(); }
                catch (Exception ex) { Status("Vídeo exportado. A pasta não pôde ser memorizada: " + ex.Message); }
            }
        }
    }
}
