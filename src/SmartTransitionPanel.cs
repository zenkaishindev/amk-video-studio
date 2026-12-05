using System;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace Amk
{
    internal sealed partial class SmartEditView
    {
        enum TransitionPlacement { Default = -1, Join, Start, End }

        static readonly SmartTransitionKind[] TransitionKinds =
            { SmartTransitionKind.Dissolve, SmartTransitionKind.FadeBlack, SmartTransitionKind.Slide, SmartTransitionKind.Zoom };
        static readonly string[] TransitionNames = { "Dissolver", "Fade preto", "Deslizar", "Zoom" };
        readonly Brush transitionRangeColor = new SolidColorBrush(Color.FromArgb(110,129,81,161));
        bool updatingTransitions;
        string transitionSelection;

        static int TransitionIndex(string key) { return Array.IndexOf(TransitionKinds,SmartTransitions.Read(key)); }

        TransitionPlacement CurrentPlacement
        {
            get { return Choice("TransitionPlacement").SelectedIndex < 0 ? TransitionPlacement.Join : (TransitionPlacement)Choice("TransitionPlacement").SelectedIndex; }
        }

        void WireTransitionPanel()
        {
            foreach (string id in new[] { "TransitionPlacement", "TransitionEffect" }) Choice(id).SetResourceReference(StyleProperty,"MonitorSpeedChoice");
            Choice("TransitionPlacement").ItemsSource = new[] { "Junção com o anterior", "Início do clipe", "Fim do clipe" };
            Choice("TransitionPlacement").SelectionChanged += delegate { if (!updatingTransitions) RefreshTransitionPanel(true); };
            Find<Slider>("TransitionLength").ValueChanged += delegate { UpdateTransitionLength(); };
            Button("ApplyTransition").Click += delegate { EditTransition(false); };
            Button("ClearTransition").Click += delegate { EditTransition(true); };
            UpdateTransitionLength();
        }

        void OpenTransitionPanel(TransitionPlacement placement)
        {
            if (placement != TransitionPlacement.Default)
            {
                transitionSelection = selectedClip;
                updatingTransitions = true;
                Choice("TransitionPlacement").SelectedIndex = (int)placement;
                updatingTransitions = false;
            }
            SelectMontageTool(MontageTool.Transitions);
            RefreshTransitionPanel(true);
        }

        void UpdateTransitionLength()
        {
            Label("TransitionLengthValue").Text = Find<Slider>("TransitionLength").Value.ToString("0.0",Pt) + " s";
        }

        void RefreshTransitionPanel(bool reset = false)
        {
            var clip = Selected;
            int index = clip == null ? -1 : Project.Clips.IndexOf(clip);
            string id = clip == null ? null : clip.Id;
            bool selectionChanged = id != transitionSelection;
            updatingTransitions = true;
            var placement = Choice("TransitionPlacement");
            if (selectionChanged || placement.SelectedIndex < 0)
                placement.SelectedIndex = (int)(index > 0 ? TransitionPlacement.Join : TransitionPlacement.Start);
            transitionSelection = id;
            bool join = CurrentPlacement == TransitionPlacement.Join;
            long ticks = clip == null ? 0 : join ? clip.DissolveTicks :
                CurrentPlacement == TransitionPlacement.Start ? clip.FadeInTicks : clip.FadeOutTicks;
            if (selectionChanged || reset || Choice("TransitionEffect").ItemsSource == null)
            {
                var effect = Choice("TransitionEffect");
                effect.ItemsSource = join ? TransitionNames : new[] { "Fade preto" };
                effect.SelectedIndex = join && clip != null ? TransitionIndex(clip.Transition) : 0;
                Find<Slider>("TransitionLength").Value = ticks > 0 ? Seconds(ticks) : .3;
            }
            bool available = clip != null && !IsBusy && (!join || index > 0);
            placement.IsEnabled = clip != null && !IsBusy;
            Choice("TransitionEffect").IsEnabled = available && join;
            Find<Slider>("TransitionLength").IsEnabled = available;
            Button("ApplyTransition").IsEnabled = available;
            Button("ClearTransition").IsEnabled = available && ticks > 0;
            Label("TransitionHint").Text = clip == null ? "Selecione um clipe ou clique entre dois clipes na linha do tempo." :
                join && index == 0 ? "Selecione outro clipe para usar a junção, ou aplique um fade na borda." :
                (join ? "Entre " + (index).ToString(Pt) + " e " + (index + 1).ToString(Pt) + " · os clipes se sobrepõem." :
                "Clipe " + (index + 1).ToString(Pt) + " · o fade mantém a duração.");
            updatingTransitions = false;
        }

        void EditTransition(bool remove)
        {
            if (Selected == null || !Commit()) return;
            var clip = Selected;
            var edge = CurrentPlacement;
            double seconds = Find<Slider>("TransitionLength").Value;
            long ticks = remove ? 0 : (long)Math.Round(seconds * TimeSpan.TicksPerSecond);
            try
            {
                var changed = Project.Clone();
                if (edge == TransitionPlacement.Join)
                    changed.SetTransition(clip.Id,TransitionKinds[Math.Max(0,Choice("TransitionEffect").SelectedIndex)],ticks);
                else changed.SetEdgeFade(clip.Id,edge == TransitionPlacement.Start,ticks);
                Publish(changed);
                RefreshTransitionPanel(true);
                var row = rulerEntries.First(r => r.Id == clip.Id);
                if (edge == TransitionPlacement.End) SeekSequence(row.StartSeconds + Math.Max(0,row.DurationSeconds - seconds),false);
                else SeekSequence(row.StartSeconds,false);
                Status(remove ? "Transição removida." : "Transição aplicada. Gere a prévia para conferir.");
            }
            catch (Exception ex) { Error(ex); }
        }

        void DrawSequenceMarks()
        {
            var canvas = Find<Canvas>("SequenceMarks");
            canvas.Children.Clear();
            DrawMusicTrack(canvas);
            for (int i = 0; i < rulerEntries.Count; i++)
            {
                var row = rulerEntries[i];
                var clip = Project.Clips[i];
                if (i > 0 || clip.FadeInTicks > 0)
                {
                    var placement = clip.FadeInTicks > 0 ? TransitionPlacement.Start : TransitionPlacement.Join;
                    var time = placement == TransitionPlacement.Join ? clip.DissolveTicks : clip.FadeInTicks;
                    bool shared = i > 0 && Project.Clips[i-1].FadeOutTicks > 0;
                    AddTransitionMark(canvas,row,placement,row.StartSeconds,Seconds(time),shared ? 10 : 0,
                        placement == TransitionPlacement.Join ? TransitionNames[TransitionIndex(clip.Transition)] : "Fade preto");
                }
                if (clip.FadeOutTicks > 0)
                    AddTransitionMark(canvas,row,TransitionPlacement.End,row.StartSeconds+row.DurationSeconds,Seconds(clip.FadeOutTicks),
                        i+1 < rulerEntries.Count ? -10 : 0,"Fade preto");
            }
        }

        void AddTransitionMark(Canvas canvas, Entry row, TransitionPlacement placement, double at, double duration, double markerOffset, string title)
        {
            double x = RulerX(at), width = duration * sequenceScale;
            bool trailing = placement == TransitionPlacement.End;
            if (x + (trailing ? 12 : width + 12) < 0 || x - (trailing ? width+12 : 12) > canvas.ActualWidth) return;
            if (duration > 0)
            {
                double left = trailing ? x-width : x;
                var band = new Border { Background=transitionRangeColor, Width=width, Height=10,
                    CornerRadius=new CornerRadius(2), IsHitTestVisible=false };
                Canvas.SetLeft(band,left);
                Canvas.SetTop(band,47);
                canvas.Children.Add(band);
            }
            string label = duration <= 0 ? "Adicionar transição entre clipes" :
                title + " · " + duration.ToString("0.##",Pt) + " s";
            if (x < -9 || x > canvas.ActualWidth + 9) return;
            var marker = new Button { Width=20, Height=19, Padding=new Thickness(0), FontSize=12,
                Content=duration > 0 ? "◆" : "+", ToolTip=label, Cursor=System.Windows.Input.Cursors.Hand,
                Background=new SolidColorBrush(duration > 0 ? Color.FromRgb(87,55,116) : Color.FromRgb(36,41,49)),
                BorderBrush=new SolidColorBrush(Color.FromRgb(151,125,170)), Foreground=Brushes.White };
            System.Windows.Automation.AutomationProperties.SetName(marker,label);
            Canvas.SetLeft(marker,Math.Max(0,Math.Min(canvas.ActualWidth-20,x-10+markerOffset)));
            Canvas.SetTop(marker,46);
            marker.Click += delegate
            {
                if (!Commit()) return;
                List("Sequence").SelectedItem = rulerEntries.FirstOrDefault(r => r.Id == row.Id);
                OpenTransitionPanel(placement);
                SeekSequence(trailing ? Math.Max(0,at-duration) : at,false);
            };
            canvas.Children.Add(marker);
        }
    }
}
