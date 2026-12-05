using System;
using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace Amk
{
    internal sealed partial class Studio
    {
        enum GuideStage { Home, Add, OpenColor, Brightness, Layers, Prepare, Export }
        const int GuideCount = (int)GuideStage.Export + 1;
        GuideStage guideStage, editorGuideStage = GuideStage.Add;
        bool guideReady, guideActive, movingGuide;
        DispatcherOperation guideScroll;
        bool assistantGuide;
        int assistantStep;
        static readonly string[] AssistantTargets = { "AssistantQuestion", "AssistantAsk", "AssistantTopics", "AssistantReport" };
        static readonly string[] AssistantTitles = { "Pergunte sobre sua edição", "Consulte o assistente", "Explore as perguntas sugeridas", "Registre uma dificuldade" };
        static readonly string[] AssistantCaptions = {
            "Escreva sua dúvida. Com uma montagem aberta, experimente “Qual é a duração da minha montagem?”.",
            "Depois de escrever, clique em Perguntar ou pressione Enter. A resposta mostra os dados consultados e o próximo passo.",
            "Abra Perguntas sugeridas e escolha um assunto, como foco, legendas ou pasta de exportação.",
            "Use Reclame Aqui para deixar sua opinião ou relatar um problema. Revise o texto e use Enviar por e-mail para abrir uma mensagem ao desenvolvedor."
        };

        void InitGuide()
        {
            var card = GuideElement(new Border {
                Style = (Style)Window.FindResource("Card"), Width = 272, Padding = new Thickness(11, 8, 11, 8),
                BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(6)
            }, "GuideCard");
            card.SetResourceReference(Border.BorderBrushProperty, "Muted");
            var body = new StackPanel();
            card.Child = body;
            var heading = new DockPanel();
            body.Children.Add(heading);
            var progress = GuideElement(new TextBlock { Style = (Style)Window.FindResource("Small"),
                Margin = new Thickness(7, 1, 0, 0), VerticalAlignment = VerticalAlignment.Center }, "GuideProgress");
            DockPanel.SetDock(progress, Dock.Right);
            heading.Children.Add(progress);
            var title = GuideElement(new TextBlock { FontSize = 14, FontWeight = FontWeights.SemiBold,
                TextWrapping = TextWrapping.Wrap }, "GuideTitle");
            AutomationProperties.SetLiveSetting(title, AutomationLiveSetting.Polite);
            heading.Children.Add(title);
            var caption = GuideElement(new TextBlock { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 6) }, "GuideText");
            AutomationProperties.SetLiveSetting(caption, AutomationLiveSetting.Polite);
            body.Children.Add(caption);

            var courses = GuideElement(new WrapPanel { Margin = new Thickness(0,0,0,4) }, "GuideHomeRoutes");
            body.Children.Add(courses);
            AddGuideButton(courses, "GuideHomeSmart", "Montagem", false, delegate { OpenSmartTutorial(); });
            AddGuideButton(courses, "GuideHomeAssistant", "REAPER", false, delegate { OpenAssistantTutorial(); });

            var hide = GuideElement(new CheckBox { Content = "Não mostrar novamente", IsChecked = Settings.HideTutorial,
                VerticalAlignment = VerticalAlignment.Center, Foreground = Window.Foreground, Margin = new Thickness(0, 1, 0, 5) }, "GuideNoMore");
            hide.Checked += SaveGuidePreference;
            hide.Unchecked += SaveGuidePreference;
            body.Children.Add(hide);
            var actions = new WrapPanel();
            body.Children.Add(actions);
            AddGuideButton(actions, "GuideBack", "Anterior", false, delegate { MoveGuideStep(-1); });
            AddGuideButton(actions, "GuideNext", "Próximo", true, delegate { MoveGuideStep(1); });
            AddGuideButton(actions, "GuideFinish", "Concluir", true, delegate { CloseGuide(true); });
            AddGuideButton(actions, "GuideSkip", "Pular tutorial", false, delegate { CloseGuide(true); });
            AddGuideButton(actions, "GuideLocate", "Localizar", false, delegate
            {
                var target = CurrentGuideTarget;
                if (target == null) return;
                target.BringIntoView();
                if (target.IsEnabled && target.Focusable) target.Focus();
            });
            B("GuideLocate").ToolTip = "Mostrar e focar o controle indicado pela seta";
            var error = GuideElement(new TextBlock { Visibility = Visibility.Collapsed, TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 5, 0, 0) }, "GuideError");
            AutomationProperties.SetLiveSetting(error, AutomationLiveSetting.Polite);
            body.Children.Add(error);

            InitGuideOverlay(card);
            B("TutorialLink").Click += delegate { OpenGuide(false); };
            B("EditorTutorialLink").Click += delegate { OpenGuide(true); };
            B("AssistantTutorial").Click += delegate { OpenAssistantTutorial(); };
            C<TabControl>("EditTabs").SelectionChanged += (sender, e) =>
            {
                if (e.OriginalSource != sender || movingGuide || !GuideInEditor()) return;
                if (assistantGuide)
                {
                    if (!C<TabItem>("AssistantTab").IsSelected) CloseGuide(false);
                    return;
                }
                if (InReferenceTool()) { StopGuideScroll(); HideGuideOverlay(); return; }
                bool adjust = C<TabItem>("AdjustTab").IsSelected;
                if (guideStage == GuideStage.OpenColor && adjust) SetGuideStage(GuideStage.Brightness);
                else if (guideStage == GuideStage.Brightness && !adjust) SetGuideStage(GuideStage.OpenColor);
                else DrawGuide();
            };
            var brightness = C<Slider>("GradeBrightness");
            double? dragStart = null;
            bool editedDuringDrag = false;
            brightness.GotMouseCapture += delegate
            {
                dragStart = brightness.Value;
                editedDuringDrag = false;
            };
            brightness.ValueChanged += delegate
            {
                if (writingPhotoControls) return;
                if (brightness.IsMouseCaptureWithin) editedDuringDrag = true;
                else GuideActionDone(GuideStage.Brightness);
            };
            brightness.LostMouseCapture += delegate
            {
                bool changed = editedDuringDrag && dragStart.HasValue && brightness.Value != dragStart.Value;
                dragStart = null;
                editedDuringDrag = false;
                if (changed && !writingPhotoControls) GuideActionDone(GuideStage.Brightness);
            };
            var tracks = C<Expander>("TracksPanel");
            RoutedEventHandler expanded = (sender, e) =>
            {
                if (e.OriginalSource == tracks && GuideInEditor() && guideStage == GuideStage.Layers) DrawGuide();
            };
            tracks.Expanded += expanded;
            tracks.Collapsed += expanded;
            var adjustments = C<Expander>("SpecificAdjustments");
            RoutedEventHandler colorSectionChanged = (sender, e) =>
            {
                if (e.OriginalSource != adjustments || movingGuide || !GuideInEditor()) return;
                if (guideStage == GuideStage.OpenColor && C<TabItem>("AdjustTab").IsSelected && adjustments.IsExpanded)
                    SetGuideStage(GuideStage.Brightness);
                else if (guideStage == GuideStage.Brightness || guideStage == GuideStage.OpenColor) DrawGuide();
            };
            adjustments.Expanded += colorSectionChanged;
            adjustments.Collapsed += colorSectionChanged;
            foreach (string id in new[] { "BuildMontage", "Sync", "Export" })
                B(id).IsEnabledChanged += (sender, e) => {
                    if (!movingGuide && GuideInEditor() && CurrentGuideTarget == sender) DrawGuide(false);
                };
            Window.KeyDown += (sender, e) =>
            {
                if (e.Key == Key.Escape && guideActive && C<Canvas>("GuideLayer").IsVisible)
                { e.Handled = true; CloseGuide(true); }
            };
            Window.Closed += delegate { guideActive = false; StopGuideScroll(); HideGuideOverlay(); };
            guideReady = true;
            guideActive = !deferStartupTutorial && !Settings.HideTutorial;
            Window.Loaded += delegate { GuidePageChanged(); };
        }

        T GuideElement<T>(T element, string name) where T : FrameworkElement
        {
            element.Name = name;
            AutomationProperties.SetAutomationId(element, name);
            Window.RegisterName(name, element);
            return element;
        }

        void AddGuideButton(Panel parent, string name, string label, bool primary, RoutedEventHandler click)
        {
            var button = GuideElement(new Button { Content = label, Margin = new Thickness(0, 1, 5, 1), Padding = new Thickness(8, 3, 8, 3) }, name);
            if (primary) { button.Background = Brush("#A52A40"); button.BorderBrush = Brush("#C74458"); }
            else button.Background = Brushes.Transparent;
            button.Click += click;
            parent.Children.Add(button);
        }

        void SaveGuidePreference(object sender, RoutedEventArgs e)
        {
            var hide = (CheckBox)sender;
            bool value = hide.IsChecked == true;
            if (Settings.HideTutorial == value) return;
            Settings.HideTutorial = value;
            try { Settings.Save(); Announce("GuideError", ""); }
            catch (Exception error)
            {
                if (!(error is IOException) && !(error is UnauthorizedAccessException)) throw;
                Settings.HideTutorial = !value;
                hide.IsChecked = Settings.HideTutorial;
                Announce("GuideError", "A preferência não foi salva. Confira a permissão de escrita na pasta Dados.");
            }
        }

        bool GuideInEditor() { return guideReady && guideActive && currentPage == StudioPage.Editor; }
        bool GuideOnHome { get { return guideReady && guideActive && currentPage == StudioPage.Home && guideStage == GuideStage.Home; } }
        bool GuideOnExport { get { return GuideInEditor() && !assistantGuide && guideStage == GuideStage.Export && CurrentGuideTarget == B("Export"); } }
        bool GuideOnReport { get { return GuideInEditor() && assistantGuide && CurrentGuideTarget == B("AssistantReport"); } }

        bool InReferenceTool()
        {
            return C<TabItem>("AssistantTab").IsSelected || C<TabItem>("EffectsTab").IsSelected;
        }

        void GuideActionDone(GuideStage completed)
        {
            if (!guideReady || !guideActive || movingGuide || assistantGuide || editorGuideStage != completed) return;
            if (completed == GuideStage.Export) CloseGuide(false);
            else if (currentPage == StudioPage.Editor && !InReferenceTool()) SetGuideStage(completed + 1);
            else editorGuideStage = completed + 1;
        }

        void StopGuideScroll()
        {
            if (guideScroll != null) guideScroll.Abort();
            guideScroll = null;
        }

        void GuidePageChanged()
        {
            if (!guideReady || !guideActive || movingGuide) return;
            if (assistantGuide)
            {
                if (currentPage == StudioPage.Editor && C<TabItem>("AssistantTab").IsSelected) DrawGuide();
                else CloseGuide(false);
                return;
            }
            if (currentPage == StudioPage.Home) SetGuideStage(GuideStage.Home);
            else if (currentPage == StudioPage.Editor && !InReferenceTool()) SetGuideStage(editorGuideStage);
            else { StopGuideScroll(); HideGuideOverlay(); }
        }

        void OpenGuide(bool fromEditor)
        {
            if (currentPage == StudioPage.Smart) { OpenSmartTutorial(); return; }
            if (fromEditor) RevealHaloInspector();
            if (fromEditor && C<TabItem>("AssistantTab").IsSelected) { OpenAssistantTutorial(); return; }
            if (fromEditor && InReferenceTool()) C<TabItem>("MontageTab").IsSelected = true;
            guideActive = true;
            editorGuideStage = fromEditor && Active != null && Active.OriginalInfo != null ? GuideStage.OpenColor : GuideStage.Add;
            SetGuideStage(fromEditor ? editorGuideStage : GuideStage.Home);
            B("GuideNext").Focus();
        }

        void MoveGuideStep(int delta)
        {
            if (assistantGuide)
            {
                assistantStep = Math.Max(0, Math.Min(AssistantTargets.Length - 1, assistantStep + delta));
                DrawGuide();
                B(assistantStep == AssistantTargets.Length - 1 ? "GuideFinish" : "GuideNext").Focus();
                return;
            }
            int index = Math.Max(0, Math.Min(GuideCount - 1, (int)guideStage + delta));
            SetGuideStage(guideStage == GuideStage.Home && delta > 0 ? editorGuideStage : (GuideStage)index);
            B(guideStage == GuideStage.Export ? "GuideFinish" : "GuideNext").Focus();
        }

        void SetGuideStage(GuideStage stage)
        {
            movingGuide = true;
            try
            {
                var page = stage == GuideStage.Home ? StudioPage.Home : StudioPage.Editor;
                if (page != currentPage) Navigate(page);
                guideStage = stage;
                if (stage != GuideStage.Home) editorGuideStage = stage;
                if (stage == GuideStage.Brightness)
                {
                    C<TabItem>("AdjustTab").IsSelected = true;
                    C<Expander>("SpecificAdjustments").IsExpanded = true;
                }
            }
            finally { movingGuide = false; }
            DrawGuide();
        }

        void OpenSmartTutorial()
        {
            CloseGuide(false);
            if (currentPage != StudioPage.Smart) Navigate(StudioPage.Smart);
            smartEdit.OpenTutorial();
        }

        void OpenAssistantTutorial()
        {
            guideActive = true;
            assistantGuide = true;
            assistantStep = 0;
            OpenEditorAssistant();
            DrawGuide();
            B("GuideNext").Focus();
        }

        void DrawGuide(bool bringIntoView = true)
        {
            FrameworkElement target;
            string title, caption;
            if (assistantGuide)
            {
                PresentGuideStep(C<FrameworkElement>(AssistantTargets[assistantStep]), AssistantTitles[assistantStep],
                    AssistantCaptions[assistantStep], assistantStep, AssistantTargets.Length, bringIntoView);
                return;
            }
            switch (guideStage)
            {
                case GuideStage.Home:
                    target = B("HomeSmart"); title = "Comece a editar";
                    caption = "Use Novo projeto ou Montagem para juntar clipes. Escolha Corte rápido para editar um trecho de 10 segundos."; break;
                case GuideStage.Add:
                    target = B("Add"); title = "Abra um vídeo";
                    caption = "Clique em Abrir para escolher o arquivo. Você também pode arrastar um vídeo para o monitor."; break;
                case GuideStage.OpenColor:
                    bool montage = C<TabItem>("MontageTab").IsSelected;
                    target = montage ? (FrameworkElement)B("MontageGrade") : C<TabItem>("AdjustTab");
                    title = "Abra os ajustes de imagem";
                    caption = montage ? "Clique em Imagem para abrir os controles de luz e cor à direita." :
                        "Escolha Imagem à esquerda para abrir os controles à direita do monitor.";
                    if (C<TabItem>("AdjustTab").IsSelected)
                    {
                        var section = C<Expander>("SpecificAdjustments");
                        section.ApplyTemplate();
                        if (section.IsExpanded) caption = "Você está em Imagem. Use Próximo para localizar o controle Brilho.";
                        else
                        {
                            target = section.Template.FindName("HeaderSite", section) as FrameworkElement ?? section;
                            caption = "Clique em Luz e cor para abrir os controles de imagem.";
                        }
                    }
                    break;
                case GuideStage.Brightness:
                    target = C<Slider>("GradeBrightness"); title = "Experimente o brilho";
                    caption = "Mova Brilho ou use as setas. A imagem muda no monitor e o ajuste já faz parte da edição."; break;
                case GuideStage.Layers:
                    var panel = C<Expander>("TracksPanel");
                    panel.ApplyTemplate();
                    target = panel.IsExpanded ? (FrameworkElement)C<Canvas>("TrackSurface") :
                        (panel.Template.FindName("HeaderSite", panel) as FrameworkElement ?? panel);
                    title = "Navegue pelas camadas";
                    caption = panel.IsExpanded ? "Clique na trilha para ver um quadro. V1 mostra o vídeo e A1, o áudio. Ctrl + roda amplia o tempo." :
                        "Abaixo do monitor, abra Camadas para ver as miniaturas do vídeo e a onda do áudio."; break;
                case GuideStage.Prepare:
                    bool beat = C<TabItem>("BeatTab").IsSelected;
                    var prepare = B(beat ? "Sync" : "BuildMontage");
                    target = prepare; title = beat ? "Sincronize com a música" : "Gere a prévia";
                    caption = beat ? "Com vídeo e música escolhidos, clique em Sincronizar vídeo. Aguarde a prévia." :
                        "Use " + (prepare.Content as string ?? "Gerar prévia") + " para conferir o corte de 10 segundos."; break;
                default:
                    target = B("Export"); title = "Exporte o vídeo";
                    caption = "Clique em Exportar para escolher a qualidade, o formato, o nome e a pasta. Confira o caminho antes de salvar."; break;
            }
            if (guideStage == GuideStage.Prepare && !target.IsEnabled)
            {
                if (busy) caption = "Aguarde a operação terminar. O programa indica quando a prévia estiver pronta.";
                else if (Jobs.Count == 0) caption = "Adicione um vídeo para continuar. Use Próximo se quiser conhecer a etapa de exportação.";
                else if (Jobs.TrueForAll(j => j.Exported != null)) caption = "Os vídeos já foram exportados. No menu da área de trabalho, escolha Abrir pasta de exportação.";
                else if (Jobs.Exists(j => j.Preview != null && j.Exported == null)) caption = "Há uma prévia pronta na fila. Use Próximo para localizar Exportar.";
                else if (C<TabItem>("BeatTab").IsSelected && Music == null) caption = "Escolha uma música em Beat Sync para habilitar Sincronizar vídeo.";
                else caption = "Confira os ajustes e a fila para liberar a prévia.";
            }
            if (guideStage == GuideStage.Brightness && !C<Expander>("SpecificAdjustments").IsExpanded)
            {
                var section = C<Expander>("SpecificAdjustments");
                section.ApplyTemplate();
                target = section.Template.FindName("HeaderSite", section) as FrameworkElement ?? section;
                caption = "Abra Luz e cor para continuar neste controle.";
            }
            if (guideStage == GuideStage.Export && Jobs.Count > 0 && Jobs.TrueForAll(j => j.Exported != null))
                caption = "Os vídeos já foram exportados. Abra a pasta pela área de trabalho ou clique em Exportar para criar outra saída.";
            else if (guideStage == GuideStage.Export && !target.IsEnabled)
                caption = Jobs.Count == 0 ? "Abra um vídeo para liberar a exportação." : "Aguarde o editor ficar disponível.";
            PresentGuideStep(target, title, caption, (int)guideStage, GuideCount, bringIntoView);
        }

        void PresentGuideStep(FrameworkElement target, string title, string caption, int index, int count, bool bringIntoView)
        {
            bool last = index == count - 1;
            C<WrapPanel>("GuideHomeRoutes").Visibility = GuideOnHome ? Visibility.Visible : Visibility.Collapsed;
            C<CheckBox>("GuideNoMore").Visibility = assistantGuide ? Visibility.Collapsed : Visibility.Visible;
            B("GuideBack").IsEnabled = index > 0;
            L("GuideProgress").Text = (index + 1) + " de " + count;
            B("GuideNext").Content = GuideOnHome ? "Corte rápido" : "Próximo";
            B("GuideNext").Visibility = last ? Visibility.Collapsed : Visibility.Visible;
            B("GuideFinish").Visibility = last ? Visibility.Visible : Visibility.Collapsed;
            Announce("GuideTitle", title);
            Announce("GuideText", caption);
            PointGuideAt(target);
            if (!bringIntoView) return;
            StopGuideScroll();
            guideScroll = Window.Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(delegate
            {
                guideScroll = null;
                if (guideActive && CurrentGuideTarget == target && target.IsVisible) target.BringIntoView();
            }));
        }

        void CloseGuide(bool restoreFocus)
        {
            bool fromAssistant = assistantGuide;
            assistantGuide = false;
            guideActive = false;
            StopGuideScroll();
            HideGuideOverlay();
            if (restoreFocus) B(fromAssistant && B("AssistantTutorial").IsVisible ? "AssistantTutorial" : "WorkspaceMenuButton").Focus();
        }
    }
}
