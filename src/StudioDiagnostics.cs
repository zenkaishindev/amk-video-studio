using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Forms = System.Windows.Forms;

namespace Amk
{
    internal sealed partial class Studio
    {
        DiagnosticForm diagnosticForm;
        static string diagnosticStartupNotice;

        static string DiagnosticPreferenceFile { get { return Path.Combine(Library.Data, "diagnosticos-projeto.txt"); } }

        internal static string DiagnosticStartupDirectory()
        {
            diagnosticStartupNotice = null;
            try
            {
                using (var input = new FileStream(DiagnosticPreferenceFile, FileMode.Open, FileAccess.Read, FileShare.Read))
                {
                    if (input.Length > 65536) throw new InvalidDataException();
                    using (var reader = new StreamReader(input, Encoding.UTF8, true))
                    {
                        string path = reader.ReadToEnd().Trim();
                        if (path.Length < 3 || path[1] != ':' || !char.IsLetter(path[0]) ||
                            (path[2] != Path.DirectorySeparatorChar && path[2] != Path.AltDirectorySeparatorChar))
                            throw new InvalidDataException();
                        return Path.GetFullPath(path);
                    }
                }
            }
            catch (FileNotFoundException) { return null; }
            catch (DirectoryNotFoundException) { return null; }
            catch (Exception ex)
            {
                if (!(ex is IOException) && !(ex is InvalidDataException) && !(ex is UnauthorizedAccessException) &&
                    !(ex is ArgumentException) && !(ex is NotSupportedException) && !(ex is System.Security.SecurityException)) throw;
                diagnosticStartupNotice = "A preferência de pasta não pôde ser lida. Confira o destino dos diagnósticos.";
                return null;
            }
        }

        private void WireDiagnostics()
        {
            B("WorkspaceHealth").Click += delegate { ShowHealthWindow(); };
            B("HomeDiagnostics").Click += delegate { OpenDiagnosticForm(); };
            B("EditorDiagnostics").Click += delegate { OpenDiagnosticForm(); };
            Window.PreviewKeyDown += (sender, e) =>
            {
                if (e.Key == Key.D && Keyboard.Modifiers == (ModifierKeys.Control | ModifierKeys.Shift))
                {
                    e.Handled = true;
                    if (!e.IsRepeat) OpenDiagnosticForm();
                }
            };
        }

        void OpenDiagnosticForm()
        {
            if (diagnosticForm != null)
            {
                diagnosticForm.Show();
                return;
            }
            diagnosticForm = new DiagnosticForm(this);
            diagnosticForm.Show();
        }

        static void SaveDiagnosticProject(string project)
        {
            string file = DiagnosticPreferenceFile;
            Directory.CreateDirectory(Path.GetDirectoryName(file));
            string temp = file + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                File.WriteAllText(temp, project, new UTF8Encoding(false));
                if (File.Exists(file)) File.Replace(temp, file, null);
                else File.Move(temp, file);
            }
            finally { if (File.Exists(temp)) File.Delete(temp); }
        }

        sealed class DiagnosticForm
        {
            readonly Studio studio;
            readonly Window dialog;
            readonly TextBox description, notes, occurred, project;
            readonly CheckBox consent, associate;
            readonly Image preview;
            readonly Expander queuePanel, pathPanel;
            readonly ListBox queue;
            readonly TextBlock destination, queueSummary, feedback;
            readonly Button create, applyPath, openFolder, reload, browse;
            readonly StackPanel form;
            BitmapSource capture;
            string actualProject, lastPackage;
            bool working = true, open;

            internal DiagnosticForm(Studio owner)
            {
                studio = owner;
                dialog = owner.Dialog(ProductEdition.IsDeveloper ? "Gerar diagnóstico para o Codex" : "Gerar diagnóstico", 660, 720, out form);
                NameScope.SetNameScope(dialog, new NameScope());
                var scroll = (ScrollViewer)dialog.Content;
                dialog.Content = null;
                var layout = new Grid();
                layout.RowDefinitions.Add(new RowDefinition());
                layout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                layout.Children.Add(scroll);
                dialog.Content = layout;
                form.Children.Add(Hint(ProductEdition.IsDeveloper ? "O ZIP e a fila de investigação ficam no computador. O Codex pode consultar o pacote em uma sessão do projeto." : "O diagnóstico fica neste computador. Você pode revisar o arquivo e compartilhá-lo com o suporte da AMK."));
                description = Field(form, "DiagDescription", "O que aconteceu?", 58, 4096);
                notes = Field(form, "DiagNotes", "Observações (opcional)", 42, 4096);
                Label(form, "Data e hora locais do problema (opcional)");
                var timeRow = new DockPanel();
                var now = Named(new Button { Content = "Agora", Padding = new Thickness(8,3,8,3), Margin = new Thickness(6,0,0,0) }, "DiagNow", "Usar data e hora atuais");
                DockPanel.SetDock(now, Dock.Right); timeRow.Children.Add(now);
                occurred = Entry("DiagOccurred", "Data e hora locais do problema", 27, 32);
                timeRow.Children.Add(occurred); form.Children.Add(timeRow);
                form.Children.Add(Hint("Use dia/mês/ano e hora local, por exemplo 27/11/2026 14:05."));
                now.Click += delegate { occurred.Text = DateTime.Now.ToString("dd/MM/yyyy HH:mm:ss", CultureInfo.InvariantCulture); };
                consent = Named(new CheckBox { Content = new TextBlock { Text = "Autorizo incluir uma captura da janela principal do AMK neste ZIP", TextWrapping = TextWrapping.Wrap }, Foreground = dialog.Foreground,
                    VerticalContentAlignment = VerticalAlignment.Center, Margin = new Thickness(0,11,0,3), IsChecked = false }, "DiagCaptureConsent", "Autorizo incluir uma captura da janela do AMK");
                form.Children.Add(consent);
                form.Children.Add(Hint("A imagem pode mostrar o quadro do vídeo, nomes e textos visíveis. Confira a prévia abaixo ao marcar."));
                preview = Named(new Image { Height = 104, HorizontalAlignment = HorizontalAlignment.Left, MaxWidth = 300, Stretch = Stretch.Uniform,
                    Visibility = Visibility.Collapsed, Margin = new Thickness(0,5,0,0) }, "DiagCapturePreview", "Prévia da captura autorizada");
                form.Children.Add(preview);
                consent.Checked += delegate { CaptureAuthorizedWindow(); };
                consent.Unchecked += delegate { ClearCapture(); };

                pathPanel = Named(new Expander { Header = "Pasta dos diagnósticos", Foreground = dialog.Foreground, Margin = new Thickness(0,11,0,0) }, "DiagDestinationPanel", "Pasta dos diagnósticos");
                var paths = new StackPanel { Margin = new Thickness(3,1,0,4) }; pathPanel.Content = paths;
                project = Field(paths, "DiagProject", ProductEdition.IsDeveloper ? "Diretório do projeto" : "Pasta de destino", 27, 32767);
                var pathActions = Row(paths);
                browse = FormButton(pathActions, "DiagBrowse", "Escolher pasta…", delegate { Browse(); });
                applyPath = FormButton(pathActions, "DiagApplyPath", "Usar esta pasta", async delegate { await ApplyPath(); });
                form.Children.Add(pathPanel);
                destination = Named(Hint(""), "DiagDestination", "Destino dos pacotes locais");
                form.Children.Add(destination);
                project.TextChanged += delegate { Controls(); };

                queuePanel = Named(new Expander { Header = "Fila de investigação", Foreground = dialog.Foreground, Margin = new Thickness(0,11,0,0) }, "DiagQueuePanel", "Fila de investigação local");
                var records = new StackPanel { Margin = new Thickness(3,2,0,4) }; queuePanel.Content = records;
                queue = Named(List(records, 94), "DiagQueue", "Problemas registrados");
                associate = Named(new CheckBox { Content = new TextBlock { Text = "Associar o ZIP ao problema selecionado", TextWrapping = TextWrapping.Wrap }, Foreground = dialog.Foreground, Margin = new Thickness(0,4,0,0) }, "DiagAssociate", "Associar ao problema selecionado");
                records.Children.Add(associate);
                reload = FormButton(Row(records), "DiagReload", "Atualizar fila", async delegate { await Reload(); });
                form.Children.Add(queuePanel);
                queueSummary = Named(Hint("Lendo a fila local…"), "DiagQueueSummary", "Resumo da fila local");
                form.Children.Add(queueSummary);
                queue.SelectionChanged += delegate { if (queue.SelectedItem == null) associate.IsChecked = false; Controls(); };

                var bottom = new StackPanel { Margin = new Thickness(20,5,20,12) };
                Grid.SetRow(bottom,1); layout.Children.Add(bottom);
                feedback = Named(Hint(""), "DiagFeedback", "Resultado da operação");
                AutomationProperties.SetLiveSetting(feedback, AutomationLiveSetting.Polite);
                bottom.Children.Add(feedback);
                var buttons = Row(bottom);
                create = FormButton(buttons, "DiagCreate", "Gerar ZIP local", async delegate { await Generate(); });
                create.Background = Brush("#A52A40"); create.FontWeight = FontWeights.SemiBold;
                openFolder = FormButton(buttons, "DiagOpen", "Abrir pasta dos pacotes", delegate { OpenPackages(); });
                FormButton(buttons, "DiagClose", "Fechar", delegate { dialog.Close(); });
                dialog.Closed += delegate { ClearCapture(); studio.diagnosticForm = null; };
                Busy(true);
            }

            T Named<T>(T control, string id, string name) where T : FrameworkElement
            {
                control.Name = id;
                dialog.RegisterName(id, control);
                AutomationProperties.SetAutomationId(control, id);
                AutomationProperties.SetName(control, name);
                return control;
            }

            TextBlock Hint(string value)
            {
                return new TextBlock { Text = value, Foreground = studio.Window.Resources["Muted"] as Brush ?? Brushes.LightGray,
                    TextWrapping = TextWrapping.Wrap, FontSize = 12, Margin = new Thickness(0,3,0,0) };
            }

            TextBox Entry(string id, string name, int height, int length)
            {
                return Named(new TextBox { Height = height, MaxLength = length, AcceptsReturn = height > 32, TextWrapping = height > 32 ? TextWrapping.Wrap : TextWrapping.NoWrap,
                    VerticalScrollBarVisibility = height > 32 ? ScrollBarVisibility.Auto : ScrollBarVisibility.Hidden, Padding = new Thickness(6,3,6,3),
                    Background = Brush("#141418"), Foreground = Brushes.White, CaretBrush = Brushes.White, BorderBrush = Brush("#57545E") }, id, name);
            }

            TextBox Field(Panel parent, string id, string title, int height, int max)
            {
                Label(parent, title);
                var field = Entry(id, title, height, max); parent.Children.Add(field); return field;
            }

            Button FormButton(Panel parent, string id, string title, RoutedEventHandler click)
            {
                return Named(Action(parent, title, click), id, title);
            }

            internal async void Show()
            {
                if (open) { if (dialog.WindowState == WindowState.Minimized) dialog.WindowState = WindowState.Normal; dialog.Activate(); return; }
                open = true;
                dialog.Show();
                description.Focus();
                try
                {
                    SetDestination();
                    await ReadQueue();
                    feedback.Text = Diagnostics.StorageNotice ?? diagnosticStartupNotice ?? "";
                }
                catch (Exception ex) { Report("Não foi possível abrir a fila local.", ex); }
                finally { Busy(false); }
            }

            void Busy(bool value)
            {
                working = value;
                form.IsEnabled = !value;
                Controls();
            }

            void Controls()
            {
                if (create == null) return;
                bool changed = !string.Equals((project.Text ?? "").Trim(), actualProject, StringComparison.OrdinalIgnoreCase);
                applyPath.IsEnabled = !working && changed && !string.IsNullOrWhiteSpace(project.Text);
                create.IsEnabled = !working && !changed && actualProject != null;
                create.ToolTip = changed ? "Confirme o diretório em Usar esta pasta." : "Salvar o diagnóstico localmente e registrar na fila";
                ToolTipService.SetShowOnDisabled(create, true);
                openFolder.IsEnabled = !working && actualProject != null;
                openFolder.ToolTip = queue.SelectedItem == null ? "Abrir a pasta do último pacote ou dos pendentes" : "Abrir a pasta do pacote do problema selecionado, quando disponível";
                browse.IsEnabled = reload.IsEnabled = !working;
                associate.IsEnabled = !working && queue.SelectedItem != null;
            }

            void SetDestination()
            {
                string root = Diagnostics.Root;
                if (string.IsNullOrWhiteSpace(root))
                {
                    actualProject = null; destination.Text = "Escolha uma pasta local gravável para os diagnósticos.";
                    pathPanel.IsExpanded = true; Controls(); return;
                }
                actualProject = Directory.GetParent(root).FullName;
                project.Text = actualProject;
                destination.Text = "Destino atual · " + root;
                destination.ToolTip = root;
                Controls();
            }

            void Browse()
            {
                using (var picker = new Forms.FolderBrowserDialog { Description = "Escolha a pasta local do projeto. Os diagnósticos ficarão em DIAGNOSTICOS_CODEX.",
                    SelectedPath = actualProject ?? "", ShowNewFolderButton = true })
                {
                    if (picker.ShowDialog() == Forms.DialogResult.OK) project.Text = picker.SelectedPath;
                }
            }

            async Task ApplyPath()
            {
                if (working) return;
                string entered = project.Text.Trim();
                Busy(true); feedback.Text = "Verificando a pasta…";
                try
                {
                    await Task.Run(() => Diagnostics.UseProject(entered));
                    diagnosticStartupNotice = null;
                    SetDestination(); lastPackage = null;
                    string accepted = actualProject;
                    string message = "Pasta de diagnósticos atualizada.";
                    try { await Task.Run(() => SaveDiagnosticProject(accepted)); }
                    catch (Exception) { message = "A pasta está em uso nesta sessão. Não foi possível salvar a preferência para a próxima abertura."; }
                    await ReadQueue();
                    feedback.Text = message;
                }
                catch (Exception ex) { Report("Não foi possível usar a pasta escolhida.", ex); }
                finally { Busy(false); }
            }

            sealed class IssueItem
            {
                internal DiagnosticIssue Issue;
                public override string ToString()
                {
                    DateTimeOffset date;
                    string stamp = DateTimeOffset.TryParse(Issue.LastUtc, CultureInfo.InvariantCulture, DateTimeStyles.None, out date)
                        ? date.ToLocalTime().ToString("dd/MM HH:mm", CultureInfo.InvariantCulture) + " · " : "";
                    string what = Issue.Code == "user_report" ? "Relato do usuário" : Issue.Module + " · " + Issue.Operation;
                    return Issue.Status + " · " + stamp + what + " · " + Issue.Count +
                        (Issue.Count == 1 ? " ocorrência" : " ocorrências") + " · " + Issue.Id;
                }
            }

            async Task ReadQueue()
            {
                var issues = await Task.Run(() => Diagnostics.Issues());
                if (!dialog.IsVisible) return;
                string root = Diagnostics.Root;
                if (!string.IsNullOrWhiteSpace(root) && !string.Equals(actualProject, Directory.GetParent(root).FullName,
                    StringComparison.OrdinalIgnoreCase)) SetDestination();
                var was = queue.SelectedItem as IssueItem;
                var items = issues.Select(i => new IssueItem { Issue = i }).ToList();
                queue.ItemsSource = items;
                queue.SelectedItem = was == null ? null : items.FirstOrDefault(i => i.Issue.Id == was.Issue.Id);
                int pending = issues.Count(i => i.Status == "Pendentes");
                int investigating = issues.Count(i => i.Status == "Em investigação");
                int fixedCount = issues.Count(i => i.Status == "Corrigidos");
                queueSummary.Text = pending + (pending == 1 ? " pendente" : " pendentes") + " · " + investigating + " em investigação · " + fixedCount + (fixedCount == 1 ? " corrigido" : " corrigidos");
            }

            async Task Reload()
            {
                if (working) return;
                Busy(true);
                try { await ReadQueue(); feedback.Text = "Fila atualizada."; }
                catch (Exception ex) { Report("Não foi possível atualizar a fila.", ex); }
                finally { Busy(false); }
            }

            void CaptureAuthorizedWindow()
            {
                if (consent.IsChecked != true) return;
                try
                {
                    var element = studio.Window.Content as FrameworkElement;
                    if (element == null || element.ActualWidth < 1 || element.ActualHeight < 1) throw new InvalidOperationException("A janela principal precisa estar visível.");
                    double scale = Math.Min(1, 1440 / Math.Max(element.ActualWidth, element.ActualHeight));
                    int width = Math.Max(1, (int)Math.Round(element.ActualWidth * scale)), height = Math.Max(1, (int)Math.Round(element.ActualHeight * scale));
                    var drawing = new DrawingVisual();
                    using (var dc = drawing.RenderOpen())
                        dc.DrawRectangle(new VisualBrush(element) { Stretch = Stretch.Fill }, null, new Rect(0,0,width,height));
                    var image = new RenderTargetBitmap(width,height,96,96,PixelFormats.Pbgra32); image.Render(drawing); image.Freeze();
                    capture = image;
                    preview.Source = image; preview.Visibility = Visibility.Visible;
                }
                catch (Exception ex) { consent.IsChecked = false; Report("Não foi possível capturar a janela.", ex); }
            }

            void ClearCapture()
            {
                capture = null;
                preview.Source = null; preview.Visibility = Visibility.Collapsed;
            }

            static string WriteCapture(BitmapSource image)
            {
                string path = Path.Combine(Path.GetTempPath(), "amk-diagnostico-" + Guid.NewGuid().ToString("N") + ".png");
                try
                {
                    var encoder = new PngBitmapEncoder(); encoder.Frames.Add(BitmapFrame.Create(image));
                    using (var file = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None)) encoder.Save(file);
                    return path;
                }
                catch { if (File.Exists(path)) File.Delete(path); throw; }
            }

            async Task Generate()
            {
                if (working || !create.IsEnabled) return;
                DateTimeOffset? when = null;
                if (!string.IsNullOrWhiteSpace(occurred.Text))
                {
                    DateTime val;
                    if (!DateTime.TryParseExact(occurred.Text.Trim(), new[] { "d/M/yyyy H:mm", "d/M/yyyy H:mm:ss" }, CultureInfo.InvariantCulture, DateTimeStyles.AllowWhiteSpaces, out val))
                    {
                        feedback.Text = "Confira a data e a hora, por exemplo 27/11/2026 14:05.";
                        occurred.Focus(); return;
                    }
                    when = new DateTimeOffset(DateTime.SpecifyKind(val, DateTimeKind.Local));
                }
                var chosen = associate.IsChecked == true ? queue.SelectedItem as IssueItem : null;
                string issue = chosen == null ? null : chosen.Issue.Id;
                string text = description.Text, remarks = notes.Text;
                BitmapSource image = consent.IsChecked == true ? capture : null;
                if (consent.IsChecked == true && image == null) { feedback.Text = "Confira a captura autorizada antes de gerar."; return; }
                string cleanup = null;
                Busy(true); feedback.Text = "Gerando o ZIP e registrando na fila…";
                try
                {
                    string package = await Task.Run(() =>
                    {
                        string png = null;
                        try
                        {
                            if (image != null) png = WriteCapture(image);
                            return Diagnostics.Generate(text, remarks, when, png, issue);
                        }
                        finally
                        {
                            if (png != null)
                            {
                                try { File.Delete(png); }
                                catch (IOException) { cleanup = png; }
                                catch (UnauthorizedAccessException) { cleanup = png; }
                            }
                        }
                    });
                    lastPackage = package;
                    consent.IsChecked = false;
                    if (!dialog.IsVisible) return;
                    feedback.Text = "ZIP salvo · " + Path.GetFileName(package);
                    try { await ReadQueue(); }
                    catch (Exception) { feedback.Text += " · O pacote foi gravado. Atualize a fila para consultar seu estado."; }
                }
                catch (Exception ex) { Report("Não foi possível gerar o diagnóstico.", ex); }
                finally
                {
                    if (cleanup != null) feedback.Text += " · Não foi possível apagar a captura temporária em " + cleanup;
                    Busy(false);
                }
            }

            void OpenPackages()
            {
                try
                {
                    var selected = queue.SelectedItem as IssueItem;
                    string package = selected == null ? lastPackage : selected.Issue.PackagePath;
                    string folder = !string.IsNullOrEmpty(package) && File.Exists(package) ? Path.GetDirectoryName(package) : Path.Combine(Diagnostics.Root,"Pendentes");
                    if (!Directory.Exists(folder)) { feedback.Text = "A pasta de pacotes ainda não está disponível."; return; }
                    Process.Start(new ProcessStartInfo { FileName = folder, UseShellExecute = true });
                }
                catch (Exception ex) { Report("Não foi possível abrir a pasta.", ex); }
            }

            void Report(string summary, Exception ex)
            {
                feedback.Text = summary + " " + ex.GetBaseException().Message;
            }
        }
    }
}
