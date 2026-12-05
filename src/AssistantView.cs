using System;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace Amk
{
    internal sealed partial class Studio
    {
        internal static readonly string[][] AssistantSuggestionGroups = {
            new[] { "Como faço o efeito de foco seguir a peça?", "Como gerar e posicionar legendas?",
                "Como separo o áudio nas camadas?", "Como mudo a velocidade da prévia?" },
            new[] { "Qual é a duração da minha montagem?", "Onde escolho o nome e a pasta do vídeo?",
                "Meu vídeo está em 60 fps?", "Como confiro o resultado da edição?" },
            new[] { "A exportação está avançando?", "Qual foi a última falha?",
                "Qual codificador foi usado?", "Quais formatos posso baixar?" }
        };

        int assistantRequest;
        bool assistantReading;
        HaloReaper assistantReaperMark;
        Button assistantFocusAction;
        string assistantFocusInstruction;
        Button assistantCaptionAction;
        Job captionCommandJob;
        CaptionCommand captionCommand;
        AssistantAnswer reportAnswer;
        string reportPrompt;
        int reportSelectionVersion;

        void InitAssistantView()
        {
            var assistantMark = new HaloReaper { Width=44, Height=46, Focusable=false,
                IdleEnabled=true, OccasionalGlitchEnabled=true };
            assistantReaperMark=assistantMark;
            C<ContentControl>("AssistantReaperMark").Content=assistantMark;
            var focusMark = new HaloReaper { Width=24, Height=28, Focusable=false,
                IdleEnabled=true, OccasionalGlitchEnabled=false };
            C<ContentControl>("FocusAssistantReaperMark").Content=focusMark;
            // Decorative feedback only. The same existing commands own all editing behavior.
            B("FocusAssistantButton").Click += delegate { focusMark.TryGlitch(); };
            var question = C<TextBox>("AssistantQuestion");
            var suggestions = C<StackPanel>("AssistantSuggestions");
            var scroll = C<ScrollViewer>("AssistantScroll");
            assistantFocusAction = new Button { Content = "Abrir no Assistente IA", HorizontalAlignment = HorizontalAlignment.Left,
                Visibility = Visibility.Collapsed, Margin = new Thickness(0,7,0,0) };
            System.Windows.Automation.AutomationProperties.SetAutomationId(assistantFocusAction,"AssistantOpenFocus");
            assistantFocusAction.Click += delegate { OpenFocusAssistant(assistantFocusInstruction); };
            C<StackPanel>("AssistantAnswerPanel").Children.Add(assistantFocusAction);
            assistantCaptionAction = new Button { HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0,7,0,0), Visibility = Visibility.Collapsed };
            System.Windows.Automation.AutomationProperties.SetAutomationId(assistantCaptionAction, "AssistantEditCaptions");
            assistantCaptionAction.Click += async delegate {
                if (captionCommandJob != Active || busy || captionCommand == null ||
                    captionCommandPrompt != question.Text.Trim()) { Announce("AssistantFeedback","Consulte novamente para usar a seleção atual."); return; }
                var command = captionCommand;
                C<TabItem>("CaptionsTab").IsSelected = true;
                if (command.Kind == "generate") await GenerateCaptions();
                else if (command.Kind == "add") AddCaptionAtCursor(command.Text);
                else if (command.Kind == "style" && !StyleCaptions(command.All, command.Font, command.Size, command.X, command.Y))
                    Status("Confira a seleção de legendas e os valores no painel Legendas.");
            };
            C<StackPanel>("AssistantAnswerPanel").Children.Add(assistantCaptionAction);
            InitAssistantSuggestions(question, suggestions);
            question.TextChanged += delegate { ClearAssistantReportContext(); UpdateAssistantInput(); };
            question.PreviewKeyDown += async (sender, e) => {
                if (e.Key != Key.Enter || Keyboard.Modifiers != ModifierKeys.None) return;
                e.Handled = true;
                if (!e.IsRepeat) await SubmitAssistantQuestion();
            };
            B("AssistantAsk").Click += async delegate { await SubmitAssistantQuestion(); };
            B("AssistantReport").Click += delegate { OpenAssistantReport(Window, GuideOnReport); };
            B("WorkspaceAssistant").Click += delegate { OpenEditorAssistant(); };
            B("HomeAssistant").Click += delegate { if (GuideOnHome) OpenAssistantTutorial(); else OpenEditorAssistant(); };
            scroll.IsVisibleChanged += (sender, e) => {
                if ((bool)e.NewValue) return;
                // A later answer belongs to the context that requested it.
                ++assistantRequest;
                assistantReading = false;
                ClearAssistantReportContext();
                C<StackPanel>("AssistantAnswerPanel").Visibility = Visibility.Collapsed;
                Announce("AssistantFeedback", "");
                UpdateAssistantInput();
            };
            Window.Closed += delegate { ++assistantRequest; };
            UpdateAssistantInput();
        }

        void OpenAssistantReport(Window owner, bool withTutorial)
        {
            var dialog = new AssistantFeedbackWindow(owner, CurrentAssistantReportContext);
            if (owner is DevelopmentNoticeWindow) dialog.Field<Button>("TutorialStart").Visibility = Visibility.Collapsed;
            else if (withTutorial) dialog.OpenTutorial();
            dialog.ShowDialog();
            if (dialog.SavedPath != null) Announce("AssistantFeedback", "Relato salvo no computador.");
        }

        void InitAssistantSuggestions(TextBox question, StackPanel suggestions)
        {
            int group = 0;
            string[] categories = { "Edição", "Projeto e saída", "Diagnóstico e downloads" };
            var category = new TextBlock { Foreground=Brush("#D1C8D0"), FontSize=11, Margin=new Thickness(3,1,0,4) };
            AutomationProperties.SetLiveSetting(category,AutomationLiveSetting.Polite);
            suggestions.Children.Add(category);
            var actions = new Button[AssistantSuggestionGroups[group].Length];
            for (int i = 0; i < actions.Length; i++)
            {
                var action = new Button {
                    HorizontalContentAlignment = HorizontalAlignment.Left,
                    ContentTemplate = (DataTemplate)Window.FindResource("AssistantSuggestionText"),
                    Padding = new Thickness(7,4,7,4), Margin = new Thickness(0,0,0,3)
                };
                action.Click += async delegate {
                    question.Text = (string)action.Content;
                    await SubmitAssistantQuestion();
                };
                actions[i] = action;
                suggestions.Children.Add(action);
            }

            var label = new StackPanel { Orientation = Orientation.Horizontal };
            label.Children.Add(new TextBlock { Text = "\uE72C", FontFamily = new FontFamily("Segoe MDL2 Assets"),
                Margin = new Thickness(0,0,6,0), VerticalAlignment = VerticalAlignment.Center });
            label.Children.Add(new TextBlock { Text = "Mais perguntas", VerticalAlignment = VerticalAlignment.Center });
            var more = new Button { Content = label, HorizontalAlignment = HorizontalAlignment.Left,
                Padding = new Thickness(7,4,7,4), ToolTip = "Mostrar outras perguntas sugeridas" };
            AutomationProperties.SetAutomationId(more, "AssistantMoreSuggestions");
            AutomationProperties.SetName(more, "Mais perguntas");
            suggestions.Children.Add(more);

            Action showQuestions = delegate {
                category.Text = categories[group];
                for (int i = 0; i < actions.Length; i++) actions[i].Content = AssistantSuggestionGroups[group][i];
                AutomationProperties.SetItemStatus(more, (group + 1) + " de " + AssistantSuggestionGroups.Length);
            };
            more.Click += delegate {
                group = (group + 1) % AssistantSuggestionGroups.Length;
                showQuestions();
            };
            showQuestions();
        }

        void OpenEditorAssistant()
        {
            var tool = C<TabItem>("AssistantTab");
            tool.IsSelected = true;
            if (currentPage != StudioPage.Editor) Navigate(StudioPage.Editor);
            Window.Dispatcher.BeginInvoke(DispatcherPriority.Input, new Action(() => {
                var question = C<TextBox>("AssistantQuestion");
                if (!tool.IsSelected || !question.IsVisible || assistantGuide) return;
                C<ScrollViewer>("AssistantScroll").ScrollToTop();
                question.Focus();
            }));
        }

        void UpdateAssistantInput()
        {
            B("AssistantAsk").IsEnabled = !assistantReading && !string.IsNullOrWhiteSpace(C<TextBox>("AssistantQuestion").Text);
            C<StackPanel>("AssistantSuggestions").IsEnabled = !assistantReading;
        }

        async Task SubmitAssistantQuestion()
        {
            var question = C<TextBox>("AssistantQuestion");
            string prompt = question.Text.Trim();
            if (assistantReading || prompt.Length == 0 || !question.IsVisible) return;
            if (assistantReaperMark != null) assistantReaperMark.TryGlitch();
            var originalJob = Active;
            int originalSelection = selectionVersion;
            int request = ++assistantRequest;
            ClearAssistantReportContext();
            assistantReading = true;
            UpdateAssistantInput();
            C<Expander>("AssistantTopics").IsExpanded = false;
            C<StackPanel>("AssistantAnswerPanel").Visibility = Visibility.Collapsed;
            Announce("AssistantFeedback", "Consultando os dados locais…");
            try
            {
                var answer = await GetAssistantAnswerAsync(prompt);
                if (request != assistantRequest || !question.IsVisible) return;
                if (originalSelection != selectionVersion || !ReferenceEquals(originalJob, Active) || !string.Equals(prompt, question.Text.Trim(), StringComparison.Ordinal))
                {
                    Announce("AssistantFeedback", "A pergunta ou o vídeo mudou. Consulte novamente para ver os dados atuais.");
                    return;
                }
                Announce("AssistantFeedback", "");
                L("AssistantFacts").Text = answer.Facts;
                SetAssistantDetail("AssistantHypothesis", answer.Hypothesis);
                SetAssistantDetail("AssistantGuidance", answer.Guidance);
                SetAssistantDetail("AssistantSource", answer.Source);
                L("AssistantSourceLabel").Text = "Fonte · " + DateTime.Now.ToString("HH:mm:ss");
                assistantFocusInstruction = prompt.EndsWith("?") ? "" : prompt;
                assistantFocusAction.Visibility = answer.Topic == "effects" ? Visibility.Visible : Visibility.Collapsed;
                captionCommandJob = originalJob;
                captionCommandPrompt = prompt;
                captionCommand = answer.Topic == "captions" ? CaptionCommand.Parse(prompt) : null;
                assistantCaptionAction.Visibility = captionCommand != null ? Visibility.Visible : Visibility.Collapsed;
                if (captionCommand != null)
                    assistantCaptionAction.Content = captionCommand.Kind == "generate" ? "Gerar legendas pela voz" :
                        captionCommand.Kind == "add" ? "Inserir legenda no cursor" :
                        captionCommand.Kind == "style" ? (captionCommand.All ? "Aplicar a todas as legendas" : "Aplicar à legenda selecionada") : "Abrir Legendas";
                C<StackPanel>("AssistantAnswerPanel").Visibility = Visibility.Visible;
                Announce("AssistantTitle", answer.Title);
                reportAnswer=answer;
                reportPrompt=prompt;
                reportSelectionVersion=selectionVersion;
                L("AssistantReportHint").Visibility=answer.Topic=="unresolved" || answer.Topic=="help" ? Visibility.Visible : Visibility.Collapsed;
                L("AssistantTitle").BringIntoView();
            }
            catch (Exception ex)
            {
                Diagnostics.Failure("assistant", "inspect", ex);
                if (request == assistantRequest)
                    Announce("AssistantFeedback", "Não foi possível consultar os dados locais. Tente novamente ou abra o autodiagnóstico.");
            }
            finally
            {
                if (request == assistantRequest)
                {
                    assistantReading = false;
                    UpdateAssistantInput();
                }
            }
        }

        string captionCommandPrompt;

        void ClearAssistantReportContext()
        {
            reportAnswer=null;
            reportPrompt=null;
            L("AssistantReportHint").Visibility=Visibility.Collapsed;
        }

        string CurrentAssistantReportContext()
        {
            if (reportAnswer==null || reportSelectionVersion!=selectionVersion || assistantReading ||
                !C<StackPanel>("AssistantAnswerPanel").IsVisible || C<TextBox>("AssistantQuestion").Text.Trim()!=reportPrompt) return "";
            var answerParts=new[] { reportAnswer.Title,reportAnswer.Facts,reportAnswer.Hypothesis,reportAnswer.Guidance,reportAnswer.Source };
            string text="Pergunta" + Environment.NewLine + reportPrompt + Environment.NewLine + Environment.NewLine +
                "Resposta" + Environment.NewLine + string.Join(Environment.NewLine,answerParts.Where(s=>!string.IsNullOrWhiteSpace(s)));
            if (text.Length<=AssistantFeedback.ContextLimit) return text;
            const string end=" […]";
            int count=AssistantFeedback.ContextLimit-end.Length;
            if (char.IsHighSurrogate(text[count-1])) count--;
            return text.Substring(0,count)+end;
        }

        void SetAssistantDetail(string id, string value)
        {
            L(id).Text = value ?? "";
            C<StackPanel>(id + "Group").Visibility = string.IsNullOrWhiteSpace(value) ? Visibility.Collapsed : Visibility.Visible;
        }
    }
}
