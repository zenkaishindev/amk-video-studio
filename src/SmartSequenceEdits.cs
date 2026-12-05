using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace Amk
{
    internal sealed partial class SmartEditView
    {
        enum SequenceGestureMode { Move, TrimStart, TrimEnd }

        sealed class SequenceGesture
        {
            internal string Id;
            internal Point Pointer;
            internal double OriginalPointerTime;
            internal SequenceGestureMode Mode;
            internal long TrimTicks;
            internal int MoveTo = -1;
        }

        sealed class SequenceSnapshot
        {
            internal SmartProject Project;
            internal string Selection;
            internal double Position;
        }

        const int SequenceHistoryLimit = 40;
        readonly List<SequenceSnapshot> sequenceUndo = new List<SequenceSnapshot>();
        readonly List<SequenceSnapshot> sequenceRedo = new List<SequenceSnapshot>();
        SequenceGesture sequenceGesture;

        void WireSequenceEdits()
        {
            Button("SequenceUndo").Click += delegate { TravelSequenceHistory(false); };
            Button("SequenceRedo").Click += delegate { TravelSequenceHistory(true); };
            Button("SequenceSplit").Click += delegate { SplitAtPlayhead(); };
            layout.PreviewKeyDown += (sender,e) =>
            {
                if (e.Handled || IsBusy || e.OriginalSource is TextBox) return;
                var modifier = Keyboard.Modifiers;
                if (e.Key == Key.B && modifier == ModifierKeys.Control) SplitAtPlayhead();
                else if (e.Key == Key.Z && modifier == ModifierKeys.Control) TravelSequenceHistory(false);
                else if ((e.Key == Key.Y && modifier == ModifierKeys.Control) ||
                    (e.Key == Key.Z && modifier == (ModifierKeys.Control | ModifierKeys.Shift))) TravelSequenceHistory(true);
                else return;
                e.Handled = true;
            };

            var list = List("Sequence");
            list.PreviewMouseLeftButtonDown += (sender,e) =>
            {
                if (IsBusy) return;
                var item = ItemsControl.ContainerFromElement(list,e.OriginalSource as DependencyObject) as ListBoxItem;
                var entry = item == null ? null : item.Content as Entry;
                if (entry == null) return;
                var inItem = e.GetPosition(item);
                double grip = Math.Min(9,item.ActualWidth / 4);
                var mode = SequenceGestureMode.Move;
                if (inItem.Y < 58)
                {
                    if (inItem.X <= grip) mode = SequenceGestureMode.TrimStart;
                    else if (inItem.X >= item.ActualWidth - grip) mode = SequenceGestureMode.TrimEnd;
                }
                var at = e.GetPosition(list);
                sequenceGesture = new SequenceGesture { Id=entry.Id, Pointer=at, OriginalPointerTime=SequenceTime(at.X), Mode=mode };
            };
            list.PreviewMouseMove += (sender,e) =>
            {
                if (IsBusy || sequenceGesture == null || e.LeftButton != MouseButtonState.Pressed) return;
                var point = e.GetPosition(list);
                if (!sorting)
                {
                    if (Math.Abs(point.X-sequenceGesture.Pointer.X) < SystemParameters.MinimumHorizontalDragDistance) return;
                    if (!Commit() || !list.CaptureMouse()) { CancelSequenceGesture(); return; }
                    sorting = true;
                    list.Cursor = sequenceGesture.Mode == SequenceGestureMode.Move ? Cursors.SizeAll : Cursors.SizeWE;
                    var row = rulerEntries.FirstOrDefault(r => r.Id == sequenceGesture.Id);
                    if (row != null && selectedClip != row.Id) list.SelectedItem = row;
                    if (sequenceGesture.Mode != SequenceGestureMode.Move && Selected != null)
                        ShowSource(MediaFor(Selected), Selected);
                }
                UpdateSequenceGesture(point);
                e.Handled = true;
            };
            list.PreviewMouseLeftButtonUp += (sender,e) =>
            {
                var gesture = sequenceGesture;
                if (!sorting || gesture == null) { CancelSequenceGesture(); return; }
                var at = e.GetPosition(list);
                UpdateSequenceGesture(at);
                CancelSequenceGesture(false);
                if (at.Y >= -32 && at.Y <= list.ActualHeight+32)
                {
                    if (gesture.Mode == SequenceGestureMode.Move) MoveTo(gesture.Id,gesture.MoveTo);
                    else CommitSequenceTrim(gesture);
                }
                else if (gesture.Mode != SequenceGestureMode.Move && opened && !hasResult) SetPosition(pendingSeek);
                e.Handled = true;
            };
            list.LostMouseCapture += delegate { if (sorting && !list.IsMouseCaptured) CancelSequenceGesture(); };
        }

        void UpdateSequenceGesture(Point pointer)
        {
            var gesture = sequenceGesture;
            var clip = Project.Clips.FirstOrDefault(c => c.Id == gesture.Id);
            var row = rulerEntries.FirstOrDefault(r => r.Id == gesture.Id);
            var list = List("Sequence");
            var scroll = SequenceScroll;
            if (clip == null || row == null) return;
            if (scroll != null && (pointer.X < 14 || pointer.X > list.ActualWidth - 14))
                scroll.ScrollToHorizontalOffset(scroll.HorizontalOffset + (pointer.X < 14 ? -20 : 20));
            double seconds = SequenceTime(pointer.X);
            if (gesture.Mode == SequenceGestureMode.Move)
            {
                int start = Project.Clips.IndexOf(clip);
                int boundary = rulerEntries.Count(r => seconds >= r.StartSeconds + r.DurationSeconds / 2);
                gesture.MoveTo = Math.Min(rulerEntries.Count - 1, Math.Max(0,boundary - (start < boundary ? 1 : 0)));
                double insertion = boundary == rulerEntries.Count ? SequenceLength : rulerEntries[boundary].StartSeconds;
                DrawSequenceGesture(RulerX(insertion), double.NaN, gesture.MoveTo == start ? "Mover clipe" : "Solte para mover");
                return;
            }

            bool incoming = gesture.Mode == SequenceGestureMode.TrimStart;
            double baseEdge = row.StartSeconds + (incoming ? 0 : row.DurationSeconds);
            double proposed = baseEdge + seconds - gesture.OriginalPointerTime;
            var edges = rulerEntries.Where(r => r.Id != row.Id).SelectMany(r => new[] { r.StartSeconds, r.StartSeconds+r.DurationSeconds });
            var targets = edges.Concat(new[] { sequencePosition, baseEdge });
            double delta = SnapSequenceTime(proposed, targets) - baseEdge;
            long oldEdge = incoming ? clip.InTicks : clip.OutTicks;
            long source = oldEdge + (long)Math.Round(delta * TimeSpan.TicksPerSecond);
            long oneFrame = Math.Max(1, TimeSpan.TicksPerSecond / Project.Fps);
            long limit = incoming ? clip.OutTicks - oneFrame : clip.InTicks + oneFrame;
            if (incoming) gesture.TrimTicks = Math.Max(0, Math.Min(limit, source));
            else gesture.TrimTicks = Math.Min(MediaFor(clip).DurationTicks, Math.Max(limit, source));
            double visualEdge = baseEdge + Seconds(gesture.TrimTicks - oldEdge);
            DrawSequenceGesture(RulerX(visualEdge), RulerX(baseEdge), (incoming ? "Início · " : "Fim · ") + TimeLabel(Seconds(gesture.TrimTicks)));
            if (opened && !hasResult && playerPath == MediaFor(clip).Path)
                Player.Position = TimeSpan.FromSeconds(Math.Max(0,Math.Min(Seconds(gesture.TrimTicks),Seconds(MediaFor(clip).DurationTicks - oneFrame))));
        }

        void DrawSequenceGesture(double x, double origin, string message)
        {
            var canvas = Find<Canvas>("SequenceGestureOverlay");
            canvas.Children.Clear();
            if (!double.IsNaN(origin))
            {
                var area = new Border { Width=Math.Abs(x-origin), Height=56, Background=(Brush)layout.FindResource("Halo.Selection") };
                Canvas.SetLeft(area,Math.Min(x,origin));
                canvas.Children.Add(area);
            }
            var line = new Border { Width=2, Height=Math.Max(58,Math.Min(90,canvas.ActualHeight)), Background=(Brush)layout.FindResource("Halo.Accent") };
            Canvas.SetLeft(line,x);
            canvas.Children.Add(line);
            var text = new Border { Padding=new Thickness(5,2,5,2), CornerRadius=new CornerRadius(3),
                Background=(Brush)layout.FindResource("Halo.Surface"),
                Child=new TextBlock { Text=message, Foreground=(Brush)layout.FindResource("Halo.Text"), FontSize=11 } };
            Canvas.SetLeft(text,Math.Max(0,Math.Min(canvas.ActualWidth - 100,x+4)));
            Canvas.SetTop(text,5);
            canvas.Children.Add(text);
        }

        void CancelSequenceGesture(bool restoreFrame = true)
        {
            var old = sequenceGesture;
            bool restore = sorting && restoreFrame && old != null && old.Mode != SequenceGestureMode.Move;
            sorting = false;
            sequenceGesture = null;
            var list = List("Sequence");
            list.Cursor = null;
            Find<Canvas>("SequenceGestureOverlay").Children.Clear();
            if (list.IsMouseCaptured) list.ReleaseMouseCapture();
            if (restore && opened && !hasResult) SetPosition(pendingSeek);
        }

        void CommitSequenceTrim(SequenceGesture gesture)
        {
            var clip = Project.Clips.FirstOrDefault(c => c.Id == gesture.Id);
            if (clip == null) return;
            bool incoming = gesture.Mode == SequenceGestureMode.TrimStart;
            if (gesture.TrimTicks == (incoming ? clip.InTicks : clip.OutTicks))
            {
                if (opened && !hasResult) SetPosition(pendingSeek);
                return;
            }
            try
            {
                var changed = Project.Clone();
                changed.TrimClip(clip.Id,incoming ? gesture.TrimTicks : clip.InTicks,incoming ? clip.OutTicks : gesture.TrimTicks);
                ValidateSequenceEdit(changed);
                selectedClip = clip.Id;
                Publish(changed);
                if (!incoming) SetPosition(Math.Max(Seconds(clip.InTicks),Seconds(gesture.TrimTicks) - 1.0 / Project.Fps));
                Status(incoming ? "Início do clipe aparado." : "Fim do clipe aparado.");
            }
            catch (Exception ex) { if (opened && !hasResult) SetPosition(pendingSeek); Error(ex); }
        }

        long PlayheadSourceTicks(SmartClip clip, Entry row)
        {
            double frames = Math.Round((sequencePosition-row.StartSeconds) * Project.Fps, MidpointRounding.AwayFromZero);
            return clip.InTicks + (long)Math.Round(frames * TimeSpan.TicksPerSecond / Project.Fps);
        }

        void SplitAtPlayhead()
        {
            if (!Commit()) return;
            var clip = Selected;
            var row = clip == null ? null : rulerEntries.FirstOrDefault(r => r.Id == clip.Id);
            if (row == null || sequencePosition <= row.StartSeconds || sequencePosition >= row.StartSeconds + row.DurationSeconds)
            {
                Status("Selecione um clipe e posicione a agulha dentro dele.");
                return;
            }
            try
            {
                var changed = Project.Clone();
                var right = changed.SplitClip(clip.Id,PlayheadSourceTicks(clip,row));
                selectedClip = right.Id;
                Publish(changed);
                Status("Clipe dividido na agulha.");
            }
            catch (Exception ex) { Error(ex); }
        }

        static void ValidateSequenceEdit(SmartProject project)
        {
            if (project.Clips.Count != 0) project.BuildPlan();
        }

        SequenceSnapshot SequenceState()
        {
            var selected = List("Sequence").SelectedItem as Entry;
            return new SequenceSnapshot { Project=Project, Selection=selected == null ? null : selected.Id, Position=sequencePosition };
        }

        void RememberSequenceEdit()
        {
            sequenceUndo.Add(SequenceState());
            if (sequenceUndo.Count > SequenceHistoryLimit) sequenceUndo.RemoveAt(0);
            sequenceRedo.Clear();
        }

        void ClearSequenceHistory()
        {
            sequenceUndo.Clear();
            sequenceRedo.Clear();
            sequencePosition = 0;
        }

        void TravelSequenceHistory(bool redo)
        {
            if (IsBusy || !Commit()) return;
            var from = redo ? sequenceRedo : sequenceUndo;
            var to = redo ? sequenceUndo : sequenceRedo;
            if (from.Count == 0) return;
            var state = from[from.Count - 1];
            from.RemoveAt(from.Count - 1);
            to.Add(SequenceState());
            selectedClip = state.Selection;
            Publish(state.Project, false, false);
            SeekSequence(state.Position, false);
            Status(redo ? "Edição refeita." : "Edição desfeita.");
        }

        void RefreshSequenceSplit()
        {
            var clip = Selected;
            var row = clip == null ? null : rulerEntries.FirstOrDefault(r => r.Id == clip.Id);
            double frame = 1.0 / Project.Fps;
            Button("SequenceSplit").IsEnabled = !IsBusy && row != null &&
                sequencePosition >= row.StartSeconds + frame - .000001 &&
                sequencePosition <= row.StartSeconds + row.DurationSeconds - frame + .000001;
        }

        void RefreshSequenceActions()
        {
            Button("SequenceUndo").IsEnabled = !IsBusy && (sequenceUndo.Count != 0 || fieldsDirty);
            Button("SequenceRedo").IsEnabled = !IsBusy && sequenceRedo.Count != 0 && !fieldsDirty;
            RefreshSequenceSplit();
        }
    }
}
