using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace Amk
{
    internal sealed partial class SmartEditView
    {
        static readonly string[] RoleValues = { "", "exterior", "interior", "produto", "detalhe", "outro" };
        static readonly string[] SceneNames = { "Exterior do veículo", "Interior do veículo", "Produto ou peça", "Detalhe" };
        static readonly string[] RoleNames = { "Por identificar", SceneNames[0], SceneNames[1], SceneNames[2], SceneNames[3], "Outro" };

        sealed class SceneEdit
        {
            internal SmartProject Before, After;
            internal string Description;
        }

        readonly List<SceneEdit> sceneEdits = new List<SceneEdit>();
        int historyPosition;
        DirectorScene foundScene;
        SmartProject searchedProject;
        string searchedClip, feedback;
        bool guideVisible, reviewVisible, guideWired, showingSceneFrame;

        internal Func<bool> AllowDirectorMotion;
        internal Action OpenAssistant;

        void WireSceneGuide()
        {
            Choice("GuideCategory").ItemsSource = SceneNames;
            Choice("GuideCategory").SelectedIndex = 0;
            Choice("GuideCategory").SelectionChanged += delegate { ResetSearch(); RefreshSceneControls(); };
            Choice("SceneRole").ItemsSource = RoleNames;
            Choice("SceneRole").SelectionChanged += delegate {
                if (updating || Selected == null) return;
                MarkFields();
                if (Commit()) { Refresh(); Status("Categoria salva neste recorte."); }
            };
            var memory = Button("SceneMemory");
            var menu = new ContextMenu { PlacementTarget=memory, Placement=PlacementMode.Bottom };
            AddMenu(menu, "Lembrar este trecho em outros projetos", () => ChangeSceneMemory(true));
            AddMenu(menu, "Esquecer este trecho", () => ChangeSceneMemory(false));
            memory.ContextMenu = menu;
            menu.Opened += delegate { ((MenuItem)menu.Items[0]).IsEnabled = Selected != null && !String.IsNullOrEmpty(Selected.SceneRole); };
            memory.Click += delegate { menu.IsOpen = true; };
            Button("DirectorTab").Click += delegate { OpenSceneGuide(); };
            Button("MediaTab").Click += delegate { SelectMontageTool(MontageTool.Clips); };
            Button("InspectTab").Click += delegate { SelectMontageTool(MontageTool.ClipSettings); };
            Button("OutputTab").Click += delegate { SelectMontageTool(MontageTool.Output); };
            Button("TransitionsTab").Click += delegate { OpenTransitionPanel(TransitionPlacement.Default); };
            Button("DirectorHelp").Click += delegate {
                var help=Find<StackPanel>("GuideHelpPanel");
                Button("SceneOpenAssistant").Visibility=Show(OpenAssistant!=null);
                help.Visibility=Show(help.Visibility!=Visibility.Visible);
            };
            Button("SceneOpenAssistant").Click += delegate { if (OpenAssistant!=null) OpenAssistant(); };
            Button("GuideFind").Click += async delegate { await FindSceneAsync(); };
            Button("DirectorIdentify").Click += delegate {
                SelectMontageTool(MontageTool.ClipSettings);
                Find<Expander>("ClipSection").IsExpanded = true;
                Choice("SceneRole").BringIntoView();
                Choice("SceneRole").Focus();
                Status("Ajuste a entrada e a saída do clipe e escolha a categoria desse recorte.");
            };
            Button("ScenePreview").Click += async delegate { await PreviewSceneAsync(); };
            Button("DirectorApply").Click += async delegate { await UseSceneAsync(); };
            Button("DirectorDiscard").Click += delegate { ResetSearch(); ShowSceneReview(false); if(Selected!=null) ShowSource(MediaFor(Selected),Selected); };
            Button("DirectorUndo").Click += delegate { TravelSceneHistory(-1); };
            Button("DirectorRedo").Click += delegate { TravelSceneHistory(1); };
            layout.PreviewKeyDown += (sender,e) => {
                if (!guideVisible || e.OriginalSource is TextBox || Keyboard.Modifiers!=ModifierKeys.Control || IsBusy || foundScene!=null) return;
                if (e.Key==Key.Z && historyPosition>0) { TravelSceneHistory(-1); e.Handled=true; }
                else if (e.Key==Key.Y && historyPosition<sceneEdits.Count) { TravelSceneHistory(1); e.Handled=true; }
            };
            WireShotInspection();
            guideWired=true;
            SelectSceneGuide(false);
        }

        async Task ChangeSceneMemory(bool remember)
        {
            if (Selected==null || !Commit()) return;
            var clip=Selected;
            if (remember && String.IsNullOrEmpty(clip.SceneRole)) { Status("Escolha a categoria deste recorte."); return; }
            var media=MediaFor(clip);
            await RunAsync("Atualizando memória de cenas…",async ct=>{
                await Task.Run(delegate {
                    if (remember) DirectorScenes.Remember(media,clip.SceneRole,clip.InTicks,clip.OutTicks,ct);
                    else DirectorScenes.Forget(media,clip.InTicks,clip.OutTicks,ct);
                },ct);
                ResetSearch();
                Status(remember ? "Categoria e intervalo salvos para esta mídia em outros projetos." : "Marcação pessoal removida para este intervalo.");
            });
        }

        async Task PreviewSceneAsync()
        {
            if (!CurrentScene() || IsBusy) return;
            var scene=foundScene;
            var media=MediaFor(Selected);
            double from=Seconds(scene.InTicks);
            var shot=SelectedShot;
            double poster=shot==null ? from : Seconds(shot.PosterTicks);
            bool success=await RunAsync("Abrindo o quadro da cena…",async ct=>{
                var picture=await Task.Run(delegate {
                    if (shot!=null) SmartProject.Verify(media.Path,media.Sha256,ct);
                    return thumbnailReader.ReadMonitorFrame(media.Path,Media.Inspect(media.Path,ct),poster,ct);
                },ct);
                ct.ThrowIfCancellationRequested();
                if (disposed || !CurrentScene() || scene!=foundScene) return;
                SelectMode(false);
                SetMonitor(media.Path,from,Seconds(scene.OutTicks),picture);
                showingSceneFrame=true;
                Find<Image>("MonitorPoster").Visibility=Visibility.Visible;
                Status(shot==null ? "Trecho da cena no monitor. Pressione Reproduzir para conferir." :
                    "Quadro de " + TimeLabel(poster) + " no monitor. Reproduzir começa na entrada da tomada.");
            });
            if (!success && shot!=null && scene==foundScene && !disposed) { ResetSearch(); RefreshSceneControls(); }
        }

        internal void OpenSceneGuide()
        {
            SelectMontageTool(MontageTool.Scenes);
            Choice("GuideCategory").Focus();
        }

        enum MontageTool { Clips, Scenes, ClipSettings, Output, Transitions }
        MontageTool montageTool;

        void SelectSceneGuide(bool guide)
        {
            SelectMontageTool(guide ? MontageTool.Scenes : MontageTool.Clips, false);
        }

        void SelectMontageTool(MontageTool tool, bool userAction = true)
        {
            bool changed = montageTool != tool;
            montageTool = tool;
            guideVisible = tool == MontageTool.Scenes;
            bool clips = tool == MontageTool.Clips;
            bool adjustments = tool == MontageTool.ClipSettings;
            bool output = tool == MontageTool.Output;
            bool transitions = tool == MontageTool.Transitions;
            SetGuideTab("MediaTab", clips);
            SetGuideTab("DirectorTab", guideVisible);
            SetGuideTab("InspectTab", adjustments);
            SetGuideTab("OutputTab", output);
            SetGuideTab("TransitionsTab", transitions);
            Label("InspectorTitle").Text = clips ? "Clipes" : guideVisible ? "Cenas" : adjustments ? "Ajustes do clipe" : transitions ? "Transições" : "Saída";
            Find<StackPanel>("MediaInspector").Visibility = Show(clips);
            Find<Grid>("DirectorWorkspace").Visibility = Show(guideVisible);
            Find<ScrollViewer>("InspectorScroll").Visibility = Show(adjustments || output);
            Find<ScrollViewer>("TransitionsInspector").Visibility = Show(transitions);
            Label("HelpText").Text = transitions
                ? "Escolha uma junção ou borda, selecione o efeito e a duração. Use Gerar prévia para conferir no monitor."
                : "Clique ou arraste na régua para mover a agulha. Arraste as bordas do clipe para aparar ou o centro para reordenar. Ctrl+B divide.";
            Find<Expander>("ClipSection").Visibility = Show(adjustments);
            Find<Expander>("OutputSection").Visibility = Find<Expander>("AudioSection").Visibility = Show(output);
            Find<Expander>("PreviewSection").Visibility = Show(output);
            if (adjustments) Find<Expander>("ClipSection").IsExpanded = true;
            if (output) Find<Expander>("OutputSection").IsExpanded = true;
            if (changed) Find<ScrollViewer>(transitions ? "TransitionsInspector" : "InspectorScroll").ScrollToTop();
            if (userAction) SetMontagePanelVisible(false, true);
            ShowSceneReview(guideVisible && (CurrentScene() || sceneEdits.Count > 0));
            if (changed && userAction) AnimateGuide(Find<Grid>("InspectorDetail"));
        }
        void SetGuideTab(string id,bool selected)
        {
            var button=Button(id);
            button.Tag=selected ? "Selected" : null;
            AutomationProperties.SetItemStatus(button,selected ? "Selecionado" : "");
        }
        void AnimateGuide(UIElement element)
        {
            if (!IsVisible || !SystemParameters.ClientAreaAnimation || SystemParameters.HighContrast || (AllowDirectorMotion!=null && !AllowDirectorMotion())) return;
            element.BeginAnimation(OpacityProperty,new DoubleAnimation(.80,1,TimeSpan.FromMilliseconds(165)) {
                FillBehavior=FillBehavior.Stop, EasingFunction=new CubicEase { EasingMode=EasingMode.EaseOut }
            });
            var offset=element.RenderTransform as TranslateTransform;
            if (offset == null) { offset = new TranslateTransform(); element.RenderTransform = offset; }
            offset.BeginAnimation(TranslateTransform.XProperty,new DoubleAnimation(18,0,TimeSpan.FromMilliseconds(165)) {
                FillBehavior=FillBehavior.Stop, EasingFunction=new QuadraticEase { EasingMode=EasingMode.EaseInOut }
            });
        }
        void ShowSceneReview(bool show)
        {
            bool entering=show && !reviewVisible;
            reviewVisible=show;
            RefreshSceneControls();
            if (entering && reviewVisible)
            {
                Find<ScrollViewer>("DirectorPlanScroll").ScrollToTop();
                AnimateGuide(Find<DockPanel>("DirectorReview"));
            }
        }
        bool CurrentScene() { return foundScene!=null && searchedProject==Project && searchedClip==selectedClip; }
        void ResetSearch()
        {
            foundScene=null;
            searchedProject=null;
            searchedClip=null;
            feedback=null;
            ClearShotInspection();
        }
        void ClearSceneHistory(bool reset)
        {
            if (!guideWired) return;
            ResetSearch();
            sceneEdits.Clear();
            historyPosition=0;
            if (reset) reviewVisible=false;
            RefreshSceneControls();
        }
        string SceneDescription()
        {
            int role=Array.IndexOf(RoleValues,foundScene.Role);
            return RoleNames[Math.Max(0,role)] + " · " + TimeLabel(Seconds(foundScene.InTicks)) +
                " – " + TimeLabel(Seconds(foundScene.OutTicks)) + Environment.NewLine + foundScene.Evidence;
        }
        void RefreshSceneControls()
        {
            if (!guideWired) return;
            if (searchedProject!=null && (searchedProject!=Project || searchedClip!=selectedClip)) ResetSearch();
            var clip=Selected;
            bool ready=!disposed && !IsBusy && clip!=null;
            bool hasScene=CurrentScene();
            bool review=hasScene || sceneEdits.Count>0;
            if (!review) reviewVisible=false;
            Button("AnalyzeShots").IsEnabled=ready;
            Find<StackPanel>("ShotDetails").Visibility=Show(hasScene && SelectedShot!=null);
            Button("GuideFind").IsEnabled=ready && Choice("GuideCategory").SelectedIndex>=0;
            var selection=Label("GuideSelection");
            selection.Text=clip==null ? "Importe um vídeo para começar." : "Clipe " + (Project.Clips.IndexOf(clip)+1) + " · " + Path.GetFileName(MediaFor(clip).Path);
            selection.ToolTip=selection.Text;
            Label("DirectorFeedback").Text=feedback ?? "";
            Label("DirectorFeedback").Visibility=Show(!String.IsNullOrEmpty(feedback));
            Button("DirectorIdentify").Visibility=Show(clip!=null && searchedProject!=null && !hasScene);
            Find<DockPanel>("DirectorReview").Visibility=Show(guideVisible && reviewVisible);
            Button("DirectorApply").Visibility=Button("DirectorDiscard").Visibility=Button("ScenePreview").Visibility=Show(hasScene);
            Button("DirectorApply").IsEnabled=ready && hasScene && (clip.InTicks!=foundScene.InTicks || clip.OutTicks!=foundScene.OutTicks || clip.SceneRole!=foundScene.Role);
            Button("DirectorUndo").Visibility=Show(!hasScene && historyPosition>0);
            Button("DirectorRedo").Visibility=Show(!hasScene && historyPosition<sceneEdits.Count);
            if (!review) return;
            Label("DirectorPlanTitle").Text=hasScene ? "Conferir trecho" : (historyPosition==0 ? "Recorte desfeito" : "Trecho em uso");
            Label("DirectorPlanText").Text=hasScene ? SceneDescription() : sceneEdits[Math.Max(0,historyPosition-1)].Description;
        }
        async Task FindSceneAsync()
        {
            int category=Choice("GuideCategory").SelectedIndex;
            if (category<0 || Selected==null || IsBusy || !Commit()) return;
            var basis=Project;
            var clip=Selected;
            var media=MediaFor(clip);
            string role=RoleValues[category+1];
            ResetSearch();
            await RunAsync("Consultando marcações desta mídia…",async ct=>{
                var scene=await Task.Run(delegate {
                    SmartProject.Verify(media.Path,media.Sha256,ct);
                    if (String.IsNullOrEmpty(clip.SceneRole)) return DirectorScenes.Find(media,role,clip.InTicks,clip.OutTicks);
                    return clip.SceneRole==role ? new DirectorScene(role,clip.InTicks,clip.OutTicks,"Categoria informada neste recorte.") : null;
                },ct);
                ct.ThrowIfCancellationRequested();
                if (disposed || basis!=Project || clip.Id!=selectedClip || Choice("GuideCategory").SelectedIndex!=category) return;
                searchedProject=basis;
                searchedClip=clip.Id;
                foundScene=scene;
                feedback=scene==null ? "Nenhuma marcação dessa categoria neste recorte." :
                    (clip.InTicks==scene.InTicks && clip.OutTicks==scene.OutTicks && clip.SceneRole==scene.Role ? "O clipe já usa este trecho." : "Confira os tempos e a imagem antes de usar.");
                ShowSceneReview(scene!=null);
                Status(scene==null ? "Escolha outra categoria ou identifique o recorte." : "Trecho localizado.");
            });
            if (!disposed && IsVisible && CurrentScene()) Button("ScenePreview").Focus();
        }
        async Task UseSceneAsync()
        {
            if (!CurrentScene() || IsBusy || !Button("DirectorApply").IsEnabled) return;
            if (SelectedShot==null) { ApplyReviewedScene(); return; }
            var scene=foundScene;
            var media=MediaFor(Selected);
            bool ok=await RunAsync("Conferindo a mídia da tomada…",async ct=>{
                await Task.Run(()=>SmartProject.Verify(media.Path,media.Sha256,ct),ct);
                ct.ThrowIfCancellationRequested();
                if (!disposed && foundScene==scene && CurrentScene()) ApplyReviewedScene();
            });
            if (!ok && !disposed && foundScene==scene) { ResetSearch(); RefreshSceneControls(); }
        }
        void ApplyReviewedScene()
        {
            try
            {
                var edited=Project.Clone();
                edited.TrimClip(selectedClip,foundScene.InTicks,foundScene.OutTicks);
                edited.Clips.Find(c=>c.Id==selectedClip).SceneRole=foundScene.Role;
                edited.BuildPlan();
                if (historyPosition<sceneEdits.Count) sceneEdits.RemoveRange(historyPosition,sceneEdits.Count-historyPosition);
                sceneEdits.Add(new SceneEdit { Before=Project, After=edited, Description=SceneDescription() });
                if (sceneEdits.Count>12) sceneEdits.RemoveAt(0);
                historyPosition=sceneEdits.Count;
                ResetSearch();
                Publish(edited,true);
                ShowSceneReview(true);
                Status("Recorte aplicado à sequência.");
            }
            catch(Exception ex) { feedback=ex.GetBaseException().Message; RefreshSceneControls(); Error(ex); }
        }
        void TravelSceneHistory(int direction)
        {
            if (IsBusy || fieldsDirty || foundScene!=null) return;
            bool undo=direction<0;
            if ((undo && historyPosition==0) || (!undo && historyPosition==sceneEdits.Count)) return;
            var edit=sceneEdits[undo ? historyPosition-1 : historyPosition];
            if (Project!=(undo ? edit.After : edit.Before)) { ClearSceneHistory(false); return; }
            historyPosition+=direction;
            ResetSearch();
            Publish(undo ? edit.Before : edit.After,true);
            ShowSceneReview(true);
            Status(undo ? "Recorte desfeito." : "Recorte refeito.");
        }
    }
}
