using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;

namespace Amk
{
    internal sealed partial class SmartEditView
    {
        Brush RulerMark { get { return (Brush)layout.FindResource("Halo.Border"); } }
        Brush RulerText { get { return (Brush)layout.FindResource("Halo.Text.Secondary"); } }
        List<Entry> rulerEntries = new List<Entry>();
        double sequenceScale = 30, sequencePosition;
        bool rulerRefreshPending;
        ScrollViewer SequenceScroll { get { return FindChild<ScrollViewer>(List("Sequence")); } }
        double SequenceOffset { get { var scroll = SequenceScroll; return scroll == null ? 0 : scroll.HorizontalOffset; } }
        double SequenceLength { get { var last = rulerEntries.LastOrDefault(); return last == null ? 0 : last.StartSeconds + last.DurationSeconds; } }
        bool SequenceSnap { get { return Find<CheckBox>("SequenceSnap").IsChecked == true; } }

        void WireSequenceRuler()
        {
            var ruler = Find<Canvas>("SequenceRuler");
            ruler.SizeChanged += delegate { QueueRulerRefresh(); };
            IsVisibleChanged += delegate { if (IsVisible) QueueRulerRefresh(); };
            List("Sequence").AddHandler(ScrollViewer.ScrollChangedEvent, new ScrollChangedEventHandler(delegate { QueueRulerRefresh(); }));
            ruler.MouseLeftButtonDown += (sender,e) =>
            {
                if (IsBusy || rulerEntries.Count == 0 || !Commit()) return;
                ruler.Focus();
                ruler.CaptureMouse();
                SeekSequence(SequenceTime(e.GetPosition(ruler).X));
                e.Handled = true;
            };
            ruler.MouseMove += (sender,e) =>
            {
                if (ruler.IsMouseCaptured && e.LeftButton == MouseButtonState.Pressed)
                    SeekSequence(SequenceTime(e.GetPosition(ruler).X));
            };
            ruler.MouseLeftButtonUp += (sender,e) =>
            {
                if (ruler.IsMouseCaptured) ruler.ReleaseMouseCapture();
            };
            ruler.KeyDown += (sender,e) =>
            {
                if (IsBusy || Keyboard.Modifiers != ModifierKeys.None) return;
                double frame = 1.0 / Project.Fps;
                if (e.Key == Key.Left) SeekSequence(sequencePosition - frame, false);
                else if (e.Key == Key.Right) SeekSequence(sequencePosition + frame, false);
                else if (e.Key == Key.Home) SeekSequence(0, false);
                else if (e.Key == Key.End) SeekSequence(SequenceLength, false);
                else return;
                e.Handled = true;
            };
        }

        double SequenceTime(double x) { return (x + SequenceOffset) / sequenceScale; }
        double RulerX(double seconds) { return seconds * sequenceScale - SequenceOffset; }

        double SnapSequenceTime(double seconds, IEnumerable<double> edges)
        {
            if (SequenceSnap)
            {
                double closest = edges.OrderBy(edge => Math.Abs(seconds - edge)).FirstOrDefault();
                if (Math.Abs(seconds - closest) * sequenceScale <= 8) seconds = closest;
            }
            return Math.Round(seconds * Project.Fps, MidpointRounding.AwayFromZero) / Project.Fps;
        }

        void SeekSequence(double seconds, bool snap = true)
        {
            if (IsBusy || rulerEntries.Count == 0) return;
            if (snap) seconds = SnapSequenceTime(seconds, rulerEntries.Select(r => r.StartSeconds).Concat(new[] { SequenceLength }));
            seconds = Math.Max(0, Math.Min(SequenceLength, seconds));
            if (PreviewPath != null && hasResult) SetPosition(seconds);
            else
            {
                var entry = rulerEntries.Last(r => r.StartSeconds <= seconds + .000001);
                if (selectedClip != entry.Id) List("Sequence").SelectedItem = entry;
                var clip = Selected;
                if (clip != null && clip.Id == entry.Id) SetPosition(Seconds(clip.InTicks) + seconds - entry.StartSeconds);
            }
            sequencePosition = seconds;
            PaintSequencePlayhead();
        }

        void SetTimelineEntries(List<Entry> entries)
        {
            rulerEntries = entries;
            var ruler = Find<Canvas>("SequenceRuler");
            ruler.Visibility = Show(entries.Count > 0);
            sequencePosition = Math.Min(sequencePosition, SequenceLength);
            QueueRulerRefresh();
        }

        void QueueRulerRefresh()
        {
            if (rulerRefreshPending || disposed) return;
            rulerRefreshPending = true;
            Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(delegate
            {
                rulerRefreshPending = false;
                if (disposed) return;
                var ruler = Find<Canvas>("SequenceRuler");
                ruler.Children.Clear();
                if (ruler.IsVisible && ruler.ActualWidth > 0) DrawRulerTicks(ruler);
                DrawSequenceMarks();
                PaintSequencePlayhead();
            }));
        }

        void DrawRulerTicks(Canvas ruler)
        {
            double from = Math.Max(0, SequenceTime(0));
            double to = Math.Min(SequenceLength, SequenceTime(ruler.ActualWidth));
            double desired = 77 / sequenceScale;
            double power = Math.Pow(10, Math.Floor(Math.Log10(desired)));
            double units = desired / power;
            double stride = power * (units <= 1 ? 1 : units <= 2 ? 2 : units <= 5 ? 5 : 10);
            double frame = 1.0 / Project.Fps;
            if (stride < 1) stride = Math.Max(frame, Math.Ceiling(stride / frame) * frame);
            double step = stride >= 1 ? stride / 5 : frame;
            if (step * sequenceScale < 5) step = stride;
            for (double tick = Math.Ceiling((from - .000001) / step) * step; tick <= to + .000001; tick += step)
            {
                double x = RulerX(tick);
                bool major = Math.Abs(tick / stride - Math.Round(tick / stride)) < .000001;
                ruler.Children.Add(new Line { X1=x, X2=x, Y1=ruler.Height-(major ? 7 : 4), Y2=ruler.Height, Stroke=RulerMark, StrokeThickness=1, IsHitTestVisible=false });
                if (!major || x + 46 > ruler.ActualWidth) continue;
                string time = stride < 1 ? TimelineTimecode(tick) : TimeLabel(tick).Split(',')[0];
                var label = new TextBlock { Text=time, Foreground=RulerText, FontSize=10, IsHitTestVisible=false };
                Canvas.SetLeft(label, x + 4);
                Canvas.SetTop(label, 2);
                ruler.Children.Add(label);
            }
        }

        string TimelineTimecode(double seconds)
        {
            long frames = (long)Math.Round(Math.Max(0, seconds) * Project.Fps);
            long whole = frames / Project.Fps;
            return string.Format(CultureInfo.InvariantCulture, "{0:00}:{1:00}:{2:00}", whole / 60, whole % 60, frames % Project.Fps);
        }

        void UpdateSequencePlayhead(double seconds)
        {
            if (hasResult && PreviewPath != null) sequencePosition = seconds;
            else
            {
                var clip = Selected;
                var row = clip == null ? null : rulerEntries.FirstOrDefault(r => r.Id == clip.Id);
                if (row != null && string.Equals(playerPath, MediaFor(clip).Path, StringComparison.OrdinalIgnoreCase))
                    sequencePosition = row.StartSeconds + Math.Max(0, Math.Min(row.DurationSeconds, seconds - Seconds(clip.InTicks)));
            }
            PaintSequencePlayhead();
        }

        void PaintSequencePlayhead()
        {
            var pointer = Find<Border>("SequencePlayhead");
            var tip = Find<Polygon>("SequenceNeedle");
            var ruler = Find<Canvas>("SequenceRuler");
            double x = RulerX(sequencePosition);
            pointer.Visibility = tip.Visibility = Show(rulerEntries.Count > 0 && x >= 0 && x < ruler.ActualWidth);
            Canvas.SetLeft(pointer, x);
            Canvas.SetLeft(tip, x - 4);
            Label("SequenceTimecode").Text = TimelineTimecode(sequencePosition);
            RefreshSequenceSplit();
        }
    }
}
