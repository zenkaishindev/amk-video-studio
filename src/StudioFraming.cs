using System;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;

namespace Amk
{
    internal sealed partial class Studio
    {
        static readonly CultureInfo FrameCulture = CultureInfo.GetCultureInfo("pt-BR");
        static readonly OutputFraming NeutralFrame = new OutputFraming();
        bool framingReady, writingFraming, draggingPicture;
        Job frameEditJob;
        OutputFraming frameDraft;
        Point frameDragPoint;
        double frameStartX, frameStartY, panTravelX, panTravelY;

        internal void InitFraming()
        {
            var panel = C<Expander>("FramingPanel");
            var grip = C<Border>("FrameGesture");
            var zoom = C<Slider>("FrameZoom");
            zoom.TickFrequency = zoom.SmallChange = .1;
            zoom.LargeChange = 1;
            foreach (string id in new[] { "FrameAspect", "FrameFit" })
                C<ComboBox>(id).SelectionChanged += delegate { EditFrameControls(); };
            foreach (string id in new[] { "FrameZoom", "FramePanX", "FramePanY" })
            {
                var slider = C<Slider>(id);
                slider.ValueChanged += delegate { EditFrameControls(); };
                slider.AddHandler(Thumb.DragStartedEvent, new DragStartedEventHandler((s, e) => BeginFrameEdit()));
                slider.AddHandler(Thumb.DragCompletedEvent, new DragCompletedEventHandler((s, e) => FinishFrameEdit(!e.Canceled)));
            }
            B("MonitorFraming").Click += delegate
            {
                if (!CanFrameEdit()) return;
                UseSourceForEditing();
                C<TabItem>("MontageTab").IsSelected = true;
                panel.IsExpanded = true;
                var aspect = C<ComboBox>("FrameAspect");
                aspect.Focus();
                FocusFramePanel(panel);
                RefreshFraming();
            };
            panel.Expanded += (s, e) =>
            {
                if (e.OriginalSource != panel) return;
                Diagnostics.Event("montage", "open");
                if (CanFrameEdit()) UseSourceForEditing();
                RefreshFraming();
                RequestMonitor(false);
            };
            panel.Collapsed += (s, e) =>
            {
                if (e.OriginalSource != panel) return;
                Diagnostics.Event("montage", "close");
                FinishFrameEdit(true);
                RefreshFraming();
                RequestMonitor(false);
            };
            C<TabControl>("EditTabs").SelectionChanged += (s, e) =>
            {
                if (e.OriginalSource == s) { FinishFrameEdit(true); RefreshFraming(); }
            };
            C<Grid>("VideoViewport").SizeChanged += delegate { if (framingReady) LayoutFrame(ShownFraming()); };
            B("FrameReset").Click += delegate
            {
                if (!CanFrameEdit()) return;
                var reset = new OutputFraming { Resolution = Active.Framing.Resolution, Fps = Active.Framing.Fps };
                ApplyOutputFraming(reset);
            };
            grip.MouseLeftButtonDown += (s, e) =>
            {
                if (!CanFrameEdit() || !BeginFrameEdit()) return;
                grip.Focus();
                frameDragPoint = e.GetPosition(C<Grid>("FrameCanvas"));
                frameStartX = frameDraft.PanX;
                frameStartY = frameDraft.PanY;
                draggingPicture = grip.CaptureMouse();
                if (!draggingPicture) FinishFrameEdit(false);
                e.Handled = true;
            };
            grip.MouseMove += (s, e) =>
            {
                if (!draggingPicture || frameDraft == null || !grip.IsMouseCaptured) return;
                var point = e.GetPosition(C<Grid>("FrameCanvas"));
                MoveFrameDraft(point.X - frameDragPoint.X, point.Y - frameDragPoint.Y);
            };
            grip.MouseLeftButtonUp += (s, e) =>
            {
                if (!draggingPicture) return;
                var point = e.GetPosition(C<Grid>("FrameCanvas"));
                MoveFrameDraft(point.X - frameDragPoint.X, point.Y - frameDragPoint.Y);
                FinishFrameEdit(true);
                e.Handled = true;
            };
            grip.LostMouseCapture += delegate { if (draggingPicture) FinishFrameEdit(true); };
            grip.PreviewKeyDown += FrameKey;
            grip.IsKeyboardFocusedChanged += delegate { if (framingReady) LayoutFrame(ShownFraming()); };
            framingReady = true;
            RefreshFraming();
        }

        bool CanFrameEdit() { return framingReady && !busy && Active != null && Active.OriginalInfo != null; }

        void FocusFramePanel(Expander panel)
        {
            var scroll = C<ScrollViewer>("MontageInspectorScroll");
            scroll.UpdateLayout();
            double top = panel.TranslatePoint(new Point(), (UIElement)scroll.Content).Y;
            scroll.ScrollToVerticalOffset(Math.Max(0, top - 2));
        }

        OutputFraming ShownFraming()
        {
            return frameDraft != null && frameEditJob == Active ? frameDraft : Active == null ? NeutralFrame : Active.Framing;
        }

        string FrameTag(string id)
        {
            var selected = C<ComboBox>(id).SelectedItem as ComboBoxItem;
            return selected == null ? null : (string)selected.Tag;
        }

        void SelectFrameTag(string id, string value)
        {
            var combo = C<ComboBox>(id);
            if (FrameTag(id) == value) return;
            foreach (ComboBoxItem item in combo.Items)
                if ((string)item.Tag == value) { combo.SelectedItem = item; return; }
        }

        void EditFrameControls()
        {
            if (writingFraming || !CanFrameEdit()) return;
            var f = ShownFraming().Clone();
            f.Aspect = FrameTag("FrameAspect") ?? f.Aspect;
            f.Fill = FrameTag("FrameFit") == "fill";
            f.Zoom = C<Slider>("FrameZoom").Value / 100;
            f.PanX = C<Slider>("FramePanX").Value / 100;
            f.PanY = C<Slider>("FramePanY").Value / 100;
            if (frameEditJob == Active && frameDraft != null)
            {
                frameDraft = f;
                RefreshFraming();
            }
            else ApplyOutputFraming(f);
        }

        bool BeginFrameEdit()
        {
            if (!CanFrameEdit()) return false;
            if (frameEditJob == Active && frameDraft != null) return true;
            UseSourceForEditing();
            frameEditJob = Active;
            frameDraft = Active.Framing.Clone();
            return true;
        }

        void FinishFrameEdit(bool commit)
        {
            if (frameDraft == null) return;
            var value = frameDraft;
            var job = frameEditJob;
            draggingPicture = false;
            frameDraft = null;
            frameEditJob = null;
            var grip = C<Border>("FrameGesture");
            if (grip.IsMouseCaptured) grip.ReleaseMouseCapture();
            if (commit && CanFrameEdit() && Active == job) ApplyOutputFraming(value);
            RefreshFraming();
        }

        internal void MoveFrameDraft(double dx, double dy)
        {
            if (frameDraft == null || frameEditJob != Active) return;
            if (panTravelX > .001) frameDraft.PanX = Within(frameStartX + dx / panTravelX, -1, 1);
            if (panTravelY > .001) frameDraft.PanY = Within(frameStartY + dy / panTravelY, -1, 1);
            RefreshFraming();
        }

        void FrameKey(object sender, KeyEventArgs e)
        {
            if (!CanFrameEdit()) return;
            if (e.Key == Key.Escape && frameDraft != null) { FinishFrameEdit(false); e.Handled = true; return; }
            var f = ShownFraming().Clone();
            double step = (Keyboard.Modifiers & ModifierKeys.Shift) != 0 ? .10 : .01;
            switch (e.Key)
            {
                case Key.Left: if (panTravelX > .001) f.PanX = Within(f.PanX - step, -1, 1); break;
                case Key.Right: if (panTravelX > .001) f.PanX = Within(f.PanX + step, -1, 1); break;
                case Key.Up: if (panTravelY > .001) f.PanY = Within(f.PanY - step, -1, 1); break;
                case Key.Down: if (panTravelY > .001) f.PanY = Within(f.PanY + step, -1, 1); break;
                default: return;
            }
            ApplyOutputFraming(f);
            e.Handled = true;
        }

        static string SignedFrameValue(double value)
        {
            int percent = (int)Math.Round(value * 100);
            return (percent > 0 ? "+" : "") + percent + "%";
        }

        internal void RefreshFraming()
        {
            if (!framingReady || writingFraming) return;
            if (frameDraft != null && (frameEditJob != Active || busy)) { FinishFrameEdit(false); return; }
            var f = ShownFraming();
            writingFraming = true;
            try
            {
                SelectFrameTag("FrameAspect", f.Aspect); SelectFrameTag("FrameFit", f.Fill ? "fill" : "fit");
                var aspectChoice = C<ComboBox>("FrameAspect").SelectedItem as ComboBoxItem;
                C<ComboBox>("FrameAspect").ToolTip = aspectChoice == null ? null : aspectChoice.Content;
                C<Slider>("FrameZoom").Value = f.Zoom * 100;
                C<Slider>("FramePanX").Value = f.PanX * 100;
                C<Slider>("FramePanY").Value = f.PanY * 100;
                L("FrameZoomValue").Text = (f.Zoom * 100).ToString("0.#", FrameCulture) + "%";
                L("FramePanXValue").Text = SignedFrameValue(f.PanX);
                L("FramePanYValue").Text = SignedFrameValue(f.PanY);
                bool enabled = CanFrameEdit();
                B("MonitorFraming").IsEnabled = enabled;
                C<StackPanel>("FrameTools").IsEnabled = enabled;
                B("FrameReset").IsEnabled = enabled && (f.Aspect != "original" || f.Fill || f.Zoom != 1 || f.PanX != 0 || f.PanY != 0);
                LayoutFrame(f);
            }
            finally { writingFraming = false; }
        }

        void LayoutFrame(OutputFraming f)
        {
            var viewport = C<Grid>("VideoViewport");
            var canvas = C<Grid>("FrameCanvas");
            var source = C<Grid>("FrameSourceLayer");
            var gesture = C<Border>("FrameGesture");
            var info = Active == null ? null : Active.OriginalInfo;
            double availableW = Math.Max(0, viewport.ActualWidth), availableH = Math.Max(0, viewport.ActualHeight);
            if (info == null || info.W < 1 || info.H < 1)
            {
                canvas.Width = source.Width = availableW; canvas.Height = source.Height = availableH;
                Canvas.SetLeft(source, 0); Canvas.SetTop(source, 0);
                gesture.Visibility = C<Border>("FrameOutline").Visibility = Visibility.Collapsed;
                return;
            }
            int w, h, iw, ih, left, top;
            f.Placement(info, out w, out h, out iw, out ih, out left, out top);
            double aspect = f.DisplayAspect(info);
            double cw = Math.Min(availableW, availableH * aspect);
            double ch = cw / aspect;
            double sx = cw / w, sy = ch / h;
            canvas.Width = cw; canvas.Height = ch;
            source.Width = iw * sx; source.Height = ih * sy;
            Canvas.SetLeft(source, left * sx); Canvas.SetTop(source, top * sy);
            panTravelX = Math.Abs(w - iw) * sx / 2;
            panTravelY = Math.Abs(h - ih) * sy / 2;
            bool canX = w != iw, canY = h != ih;
            bool editing = CanFrameEdit() && !showResult && C<TabItem>("MontageTab").IsSelected && C<Expander>("FramingPanel").IsExpanded;
            gesture.Visibility = editing ? Visibility.Visible : Visibility.Collapsed;
            gesture.Cursor = canX || canY ? Cursors.SizeAll : Cursors.Arrow;
            gesture.BorderThickness = new Thickness(gesture.IsKeyboardFocused ? 2 : 1);
            C<Border>("FrameOutline").Visibility = editing ? Visibility.Collapsed : Visibility.Visible;
            C<Slider>("FramePanX").IsEnabled = canX; C<Slider>("FramePanY").IsEnabled = canY;
        }
    }
}
