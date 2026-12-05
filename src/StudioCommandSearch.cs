using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace Amk
{
    internal sealed partial class Studio
    {
        sealed class SearchCommand
        {
            internal readonly string Title, Detail, Terms;
            internal readonly Action Run;

            internal SearchCommand(string title, string detail, string keywords, Action run)
            {
                Title = title;
                Detail = detail;
                Terms = title + " " + detail + " " + keywords;
                Run = run;
            }
        }

        void WireCommandSearch()
        {
            var menu = new Button {
                Content = "Buscar comandos", Tag = "\uE721", ToolTip = "Buscar comandos (Ctrl + K)",
                Style = (Style)Window.FindResource("WorkspaceMenuAction")
            };
            AutomationProperties.SetAutomationId(menu, "WorkspaceCommandSearch");
            menu.Click += (s, e) => { CloseWorkspaceMenu(true); OpenCommandSearch(); };
            ((StackPanel)workspaceMenuPanel.Child).Children.Add(menu);
            workspaceMenuItems = workspaceMenuItems.Concat(new[] { menu }).ToArray();
            Window.PreviewKeyDown += (s, e) => {
                if (e.Handled || !CommandSearchKey(e)) return;
                e.Handled = true;
                if (!e.IsRepeat) OpenCommandSearch();
            };
        }

        static bool CommandSearchKey(KeyEventArgs e)
        {
            return e.Key == Key.K && Keyboard.Modifiers == ModifierKeys.Control;
        }

        static void ClickCommand(Button button)
        {
            if (button.IsEnabled) button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent, button));
        }

        IEnumerable<SearchCommand> AvailableCommands()
        {
            if (currentPage == StudioPage.Editor)
            {
                if (!busy)
                    yield return new SearchCommand("Biblioteca de áudios", "Faixas salvas", "áudio música abrir importar Beat Sync", async () => await LibraryDialog());
                yield return new SearchCommand("Mixer de áudio", "Volume geral e por camada", "música trilha volume som silenciar", OpenTimelineMixer);
                if (B("Add").IsEnabled)
                    yield return new SearchCommand("Abrir vídeo", "Corte rápido", "adicionar importar arquivo", () => ClickCommand(B("Add")));
                if (B("Export").IsEnabled)
                    yield return new SearchCommand("Exportar MP4", "Corte rápido", "salvar vídeo renderizar", () => ClickCommand(B("Export")));
            }
            if (currentPage == StudioPage.Smart)
            {
                if (smartEdit.Find<Button>("SmartPreview").IsEnabled)
                    yield return new SearchCommand("Gerar prévia", "Montagem", "reproduzir conferir sequência", () => ClickCommand(smartEdit.Find<Button>("SmartPreview")));
                if (smartEdit.Find<Button>("SmartExport").IsEnabled)
                    yield return new SearchCommand("Exportar MP4", "Montagem", "salvar vídeo renderizar", () => ClickCommand(smartEdit.Find<Button>("SmartExport")));
            }
            if (smartEdit == null || !smartEdit.IsBusy)
            {
                yield return new SearchCommand("Importar vídeos", "Montagem", "adicionar mídia clipe arquivo",
                    () => { Navigate(StudioPage.Smart); ClickCommand(smartEdit.Find<Button>("AddMedia")); });
                yield return new SearchCommand("Abrir montagem…", "Projeto salvo", "arquivo amksmart continuar recente",
                    () => ClickCommand(B("HomeOpenMontage")));
                yield return new SearchCommand("Nova montagem", "Começar um projeto", "novo juntar vários vídeos",
                    () => ClickCommand(B("HomeSmart")));
            }
            yield return new SearchCommand("Montagem", "Sequência de vários clipes", "editar vídeo timeline",
                () => Navigate(StudioPage.Smart));
            yield return new SearchCommand("Corte rápido", "Editar um vídeo de 10 segundos", "cortar edição Beat Sync",
                () => Navigate(StudioPage.Editor));
            yield return new SearchCommand("Baixar", "Vídeo ou áudio", "download link música mp3 wav",
                () => Navigate(StudioPage.Download));
            yield return new SearchCommand("Início", "Projetos recentes e vídeos locais", "voltar home",
                () => Navigate(StudioPage.Home));
            if (currentPage == StudioPage.Smart)
                yield return new SearchCommand("Tutorial da montagem", "Ajuda passo a passo", "guia começar aprender", OpenSmartTutorial);
            else
                yield return new SearchCommand("Tutorial do editor", "Ajuda passo a passo", "guia começar aprender corte",
                    () => OpenGuide(currentPage == StudioPage.Editor));
            yield return new SearchCommand("Atalhos de teclado", "Ajuda", "teclas comandos F1", ShowEditingShortcuts);
        }

        void OpenCommandSearch()
        {
            if (closed || !Window.IsEnabled) return;
            CloseWorkspaceMenu(false);
            StackPanel body;
            var dialog = Dialog("Buscar comandos", 520, 443, out body);
            var muted = (Brush)Window.Resources["Muted"];
            var edge = (Brush)Window.Resources["Edge"];
            var surface = (Brush)Window.Resources["Surface"];
            var query = new TextBox { Background = surface, Foreground = dialog.Foreground, CaretBrush = dialog.Foreground,
                BorderBrush = edge, Padding = new Thickness(10, 7, 10, 7), Margin = new Thickness(0, 4, 0, 8), MaxLength = 120 };
            AutomationProperties.SetName(query, "Pesquisar comandos por nome ou função");
            AutomationProperties.SetAutomationId(query, "CommandSearchQuery");
            var results = new ListBox { Background = surface, Foreground = dialog.Foreground, BorderBrush = edge,
                MaxHeight = 251, MinHeight = 52, Padding = new Thickness(3), ItemContainerStyle = CommandRowStyle() };
            AutomationProperties.SetName(results, "Comandos encontrados");
            AutomationProperties.SetAutomationId(results, "CommandSearchResults");
            results.SetValue(ScrollViewer.HorizontalScrollBarVisibilityProperty, ScrollBarVisibility.Disabled);
            var empty = new TextBlock { Text = "Nenhum comando encontrado.", Foreground = muted,
                Margin = new Thickness(4, 9, 0, 4), Visibility = Visibility.Collapsed };
            AutomationProperties.SetLiveSetting(empty, AutomationLiveSetting.Polite);
            var hint = new TextBlock { Text = "↑ ↓ para escolher   ·   Enter para abrir   ·   Esc para fechar",
                Foreground = muted, Margin = new Thickness(0, 9, 0, 0), TextWrapping = TextWrapping.Wrap };
            body.Children.Add(query);
            body.Children.Add(results);
            body.Children.Add(empty);
            body.Children.Add(hint);
            Action selected = null;
            Action<SearchCommand> run = command => { selected = command.Run; dialog.Close(); };
            var commands = AvailableCommands().ToArray();
            var compare = CultureInfo.GetCultureInfo("pt-BR").CompareInfo;
            const CompareOptions options = CompareOptions.IgnoreCase | CompareOptions.IgnoreNonSpace;
            Action filter = () => {
                string text = query.Text.Trim();
                var terms = text.Split((char[])null, StringSplitOptions.RemoveEmptyEntries);
                var matching = commands.Where(c => terms.All(t => compare.IndexOf(c.Terms, t, options) >= 0));
                if (text.Length > 0)
                    matching = matching.OrderBy(c => compare.Compare(c.Title, text, options) == 0 ? 0 :
                        compare.IsPrefix(c.Title, text, options) ? 1 : 2);
                results.Items.Clear();
                foreach (var command in matching)
                {
                    var content = new StackPanel();
                    content.Children.Add(new TextBlock { Text = command.Title, FontWeight = FontWeights.SemiBold });
                    content.Children.Add(new TextBlock { Text = command.Detail, Foreground = muted });
                    var item = new ListBoxItem { Content = content, Tag = command };
                    AutomationProperties.SetName(item, command.Title + ", " + command.Detail);
                    item.PreviewMouseLeftButtonUp += (s, e) => { e.Handled = true; run(command); };
                    results.Items.Add(item);
                }
                var hasResults = results.Items.Count > 0;
                results.Visibility = hasResults ? Visibility.Visible : Visibility.Collapsed;
                empty.Visibility = hasResults ? Visibility.Collapsed : Visibility.Visible;
                results.SelectedIndex = hasResults ? 0 : -1;
                if (hasResults) results.ScrollIntoView(results.SelectedItem);
            };
            query.TextChanged += (s, e) => filter();
            dialog.Loaded += (s, e) => { filter(); query.Focus(); };
            dialog.PreviewKeyDown += (s, e) => {
                if (CommandSearchKey(e))
                {
                    e.Handled = true;
                    if (!e.IsRepeat) dialog.Close();
                }
                else if (Keyboard.Modifiers == ModifierKeys.None && results.Items.Count > 0)
                {
                    if (e.Key == Key.Down || e.Key == Key.Up)
                    {
                        int next = results.SelectedIndex + (e.Key == Key.Down ? 1 : -1);
                        results.SelectedIndex = Math.Max(0, Math.Min(results.Items.Count - 1, next));
                        results.ScrollIntoView(results.SelectedItem);
                        e.Handled = true;
                    }
                    else if (e.Key == Key.Enter)
                    {
                        var item = results.SelectedItem as ListBoxItem;
                        if (item != null) { e.Handled = true; run((SearchCommand)item.Tag); }
                    }
                }
            };
            dialog.ShowDialog();
            if (selected != null) selected();
        }

        static Style CommandRowStyle()
        {
            var template = new ControlTemplate(typeof(ListBoxItem));
            var border = new FrameworkElementFactory(typeof(Border), "CommandRow");
            border.SetValue(Border.BorderThicknessProperty, new Thickness(1));
            border.SetValue(Border.CornerRadiusProperty, new CornerRadius(4));
            border.SetValue(Border.PaddingProperty, new Thickness(8, 5, 8, 5));
            border.SetValue(Border.BackgroundProperty, Brushes.Transparent);
            border.AppendChild(new FrameworkElementFactory(typeof(ContentPresenter)));
            template.VisualTree = border;
            var selected = new Trigger { Property = ListBoxItem.IsSelectedProperty, Value = true };
            selected.Setters.Add(new Setter(Border.BackgroundProperty, Brush("#422C36"), "CommandRow"));
            selected.Setters.Add(new Setter(Border.BorderBrushProperty, Brush("#BC667E"), "CommandRow"));
            template.Triggers.Add(selected);
            var style = new Style(typeof(ListBoxItem));
            style.Setters.Add(new Setter(Control.TemplateProperty, template));
            style.Setters.Add(new Setter(Control.HorizontalContentAlignmentProperty, HorizontalAlignment.Stretch));
            return style;
        }
    }
}
