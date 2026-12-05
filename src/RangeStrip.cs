using System;
using System.Collections.Generic;
using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;

namespace Amk
{
    internal enum RangePart { Start, End, Selection, Key, Cursor }

    // The graphic and the focusable native sliders share one set of time constraints.
    internal sealed class RangeStrip
    {
        const double Inset = 9;
        readonly double railHeight;
        readonly Canvas host;
        readonly bool video;
        readonly Rail rail;
        readonly Grid values = new Grid();
        readonly Dictionary<RangePart, Slider> sliders = new Dictionary<RangePart, Slider>();
        readonly Dictionary<RangePart, string> labels = new Dictionary<RangePart, string>();
        readonly Dictionary<RangePart, long> displayedMilliseconds = new Dictionary<RangePart, long>();
        readonly List<RangePart> order = new List<RangePart>();
        double minimum, step = .01, downX, startAtDown, endAtDown, cursorAtDown;
        double? keyAtDown;
        bool dragging, relative, updating, moved, initialized;
        double[] waveform;
        double? excerptStart, excerptEnd;

        internal double Duration { get; private set; }
        internal double Start { get; private set; }
        internal double End { get; private set; }
        internal double? KeyTime { get; private set; }
        internal double CursorTime { get; private set; }
        internal bool IsDragging { get { return dragging; } }
        internal RangePart ActivePart { get; private set; }
        internal event Action<double> Preview;
        internal event Action Committed;

        internal RangeStrip(Canvas host, bool video)
        {
            this.host = host;
            this.video = video;
            railHeight = video ? 24 : 30;
            host.Cursor = video ? Cursors.Cross : Cursors.Hand;
            host.ToolTip = video
                ? "Arraste os limites do trecho ou clique para ver o quadro original."
                : "Arraste o início, o fim ou o trecho inteiro da música.";
            rail = new Rail(this);
            host.Children.Add(rail);
            host.Children.Add(values);
            Canvas.SetTop(values, railHeight + 2);
            values.Height = video ? 21 : 23;
            Add(RangePart.Start, "Início");
            Add(RangePart.End, "Fim");
            Add(RangePart.Selection, "Mover");
            if (video)
            {
                Add(RangePart.Key, "Chave");
                Add(RangePart.Cursor, "Cursor");
            }

            host.SizeChanged += delegate { Layout(); };
            host.MouseLeftButtonDown += OnDown;
            host.MouseMove += OnMove;
            host.MouseLeftButtonUp += delegate(object sender, MouseButtonEventArgs e)
            {
                if (!dragging) return;
                double x = e.GetPosition(host).X;
                if (Math.Abs(x - downX) > 1) moved = true;
                if (moved || (ActivePart == RangePart.Cursor && !relative)) DragTo(x);
                // A click inside the selected picture inspects its absolute position.
                if (!moved)
                {
                    if (video && ActivePart == RangePart.Selection && !relative)
                    {
                        sliders[RangePart.Cursor].Focus();
                        Apply(RangePart.Cursor, TimeAt(x));
                    }
                    else if (ActivePart != RangePart.Cursor || relative)
                    {
                        CursorTime = Current(ActivePart);
                        Refresh();
                        if (Preview != null) Preview(CursorTime);
                    }
                }
                EndDrag();
                e.Handled = true;
            };
            host.LostMouseCapture += delegate { if (dragging && !host.IsMouseCaptured) EndDrag(); };
            Layout();
            Set(0, 0, 0);
        }

        static readonly CultureInfo Pt = CultureInfo.GetCultureInfo("pt-BR");

        static string TimeText(double seconds)
        {
            long ms = (long)Math.Round(seconds * 1000);
            return string.Format(Pt, "{0}:{1:00},{2:000}", ms / 60000, ms / 1000 % 60, ms % 1000);
        }

        static bool Finite(double n) { return !double.IsNaN(n) && !double.IsInfinity(n); }
        static double Clamp(double n, double lo, double hi) { return Math.Max(lo, Math.Min(hi, n)); }

        internal void Set(double duration, double start, double end, double? key = null, double[] waveform = null,
            double minimumLength = 10, double step = .01)
        {
            duration = Finite(duration) ? Math.Max(0, duration) : 0;
            step = Finite(step) && step > 0 ? step : .01;
            minimumLength = Clamp(Finite(minimumLength) ? minimumLength : 10, 0, duration);
            start = Clamp(Finite(start) ? start : 0, 0, duration - minimumLength);
            end = Clamp(Finite(end) ? end : duration, start + minimumLength, duration);
            key = video && key.HasValue && Finite(key.Value) && duration > 0 ? (double?)Clamp(key.Value, start, end) : null;
            if (initialized && Duration == duration && this.step == step && minimum == minimumLength &&
                Start == start && End == end && KeyTime == key && object.ReferenceEquals(this.waveform, waveform)) return;
            initialized = true;
            Duration = duration;
            this.step = step;
            minimum = minimumLength;
            Start = start;
            End = end;
            KeyTime = key;
            if (!object.ReferenceEquals(this.waveform, waveform))
            {
                this.waveform = waveform;
                rail.InvalidateWave();
            }
            CursorTime = Clamp(CursorTime, 0, Duration);
            Refresh();
        }

        internal void SetCursor(double absolute)
        {
            if (!Finite(absolute)) return;
            double next = Clamp(absolute, 0, Duration);
            if (CursorTime == next && (!video || sliders[RangePart.Cursor].Value == next)) return;
            CursorTime = next;
            if (video)
            {
                updating = true;
                try { UpdatePosition(RangePart.Cursor); }
                finally { updating = false; }
                rail.InvalidateVisual();
            }
        }

        internal void SetExcerpt(double? start, double? end)
        {
            if (video) return;
            bool valid = start.HasValue && end.HasValue && Finite(start.Value) &&
                Finite(end.Value) && start.Value >= 0 && end.Value > start.Value;
            if (!valid) start = end = null;
            if (excerptStart == start && excerptEnd == end) return;
            excerptStart = start;
            excerptEnd = end;
            string description = valid ? "Prévia sugerida de " + TimeText(start.Value) + " até " + TimeText(end.Value) : "";
            AutomationProperties.SetItemStatus(host, description);
            host.ToolTip = valid ? "Linha dourada · " + description : "Arraste o início, o fim ou o trecho inteiro da música.";
            rail.InvalidateVisual();
        }

        void Layout()
        {
            double width = Math.Max(0, host.ActualWidth);
            rail.Width = values.Width = width;
            rail.Height = railHeight;
            rail.InvalidateVisual();
        }

        double TrackWidth { get { return Math.Max(1, host.ActualWidth - 2 * Inset); } }
        double XAt(double time) { return Inset + (Duration > 0 ? time / Duration : 0) * TrackWidth; }
        double TimeAt(double x) { return Clamp((x - Inset) / TrackWidth * Duration, 0, Duration); }

        void Add(RangePart part, string label)
        {
            var box = new FrameworkElementFactory(typeof(Border), "Readout");
            box.SetValue(Border.CornerRadiusProperty, new CornerRadius(4));
            box.SetValue(Border.BorderThicknessProperty, new Thickness(1));
            box.SetValue(Border.BorderBrushProperty, new TemplateBindingExtension(Control.BorderBrushProperty));
            box.SetValue(Border.BackgroundProperty, new TemplateBindingExtension(Control.BackgroundProperty));
            var text = new FrameworkElementFactory(typeof(TextBlock));
            text.SetValue(FrameworkElement.HorizontalAlignmentProperty, HorizontalAlignment.Center);
            text.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
            text.SetBinding(TextBlock.TextProperty, new Binding("Tag") { RelativeSource = RelativeSource.TemplatedParent });
            box.AppendChild(text);
            var template = new ControlTemplate(typeof(Slider)) { VisualTree = box };
            var focus = new Trigger { Property = UIElement.IsKeyboardFocusedProperty, Value = true };
            focus.Setters.Add(new Setter(Border.BorderBrushProperty, Brushes.White, "Readout"));
            template.Triggers.Add(focus);
            var item = new Slider
            {
                Template = template, FontSize = 11, Foreground = part == RangePart.Key ? Rail.Gold : Brushes.WhiteSmoke,
                Background = Rail.PanelBrush, BorderBrush = Brushes.Transparent, Height = 22,
                Margin = new Thickness(0, 0, 3, 0), Focusable = true, Cursor = Cursors.SizeWE
            };
            string name = part == RangePart.Selection ? "Mover trecho" : part == RangePart.Key ? "Momento-chave" : label;
            string help = "Arraste para ajustar. Use as setas para ajuste fino, Shift para um segundo, Home e End para os limites.";
            item.ToolTip = name + ". " + help;
            AutomationProperties.SetName(item, name + (video ? " do vídeo" : " da música"));
            AutomationProperties.SetAutomationId(item, (video ? "Video" : "Music") + part);
            AutomationProperties.SetHelpText(item, help);
            sliders.Add(part, item);
            labels.Add(part, label);
            order.Add(part);
            values.ColumnDefinitions.Add(new ColumnDefinition());
            Grid.SetColumn(item, values.ColumnDefinitions.Count - 1);
            values.Children.Add(item);
            item.PreviewMouseLeftButtonDown += delegate(object sender, MouseButtonEventArgs e)
            {
                if (Duration <= 0) return;
                BeginDrag(part, e.GetPosition(host).X, true);
                e.Handled = true;
            };
            item.PreviewKeyDown += delegate(object sender, KeyEventArgs e) { KeyInput(part, e); };
            item.ValueChanged += delegate(object sender, RoutedPropertyChangedEventArgs<double> e)
            {
                if (updating || !item.IsEnabled || Duration <= 0) return;
                // Native UI Automation RangeValue changes take the same path as a keyboard edit.
                CommitEdit(part, e.NewValue);
            };
        }

        void Bounds(RangePart p, out double lo, out double hi)
        {
            lo = 0; hi = Duration;
            if (p == RangePart.Start) hi = End - minimum;
            if (p == RangePart.End) lo = Start + minimum;
            if (p == RangePart.Selection) hi = Duration - (End - Start);
            if (p == RangePart.Key) { lo = Start; hi = End; }
            hi = Math.Max(lo, hi);
        }

        double Current(RangePart p)
        {
            if (p == RangePart.End) return End;
            if (p == RangePart.Key) return KeyTime.GetValueOrDefault();
            if (p == RangePart.Cursor) return CursorTime;
            return Start;
        }

        void UpdatePosition(RangePart p)
        {
            var item = sliders[p];
            double value = Current(p);
            if (item.Value != value) item.Value = value;
            double seconds = p == RangePart.Selection ? End - Start : value;
            long ms = Duration > 0 ? (long)Math.Round(seconds * 1000) : -1;
            long last;
            if (displayedMilliseconds.TryGetValue(p, out last) && last == ms) return;
            displayedMilliseconds[p] = ms;
            string time = ms >= 0 ? TimeText(seconds) : "—";
            item.Tag = labels[p] + "  " + time;
            AutomationProperties.SetItemStatus(item, p == RangePart.Selection ? "Duração " + time : time);
        }

        void Refresh()
        {
            updating = true;
            try
            {
                foreach (var p in order)
                {
                    var item = sliders[p];
                    bool visible = p != RangePart.Key || KeyTime.HasValue;
                    var visibility = visible ? Visibility.Visible : Visibility.Collapsed;
                    if (item.Visibility != visibility)
                    {
                        item.Visibility = visibility;
                        values.ColumnDefinitions[Grid.GetColumn(item)].Width = visible ? new GridLength(1, GridUnitType.Star) : new GridLength(0);
                    }
                    item.IsEnabled = Duration > 0;
                    double lo, hi;
                    Bounds(p, out lo, out hi);
                    if (item.Minimum != lo) item.Minimum = lo;
                    if (item.Maximum != hi) item.Maximum = hi;
                    if (item.SmallChange != step) item.SmallChange = step;
                    if (item.LargeChange != Math.Max(step, 1)) item.LargeChange = Math.Max(step, 1);
                    UpdatePosition(p);
                }
                rail.InvalidateVisual();
            }
            finally { updating = false; }
        }

        void KeyInput(RangePart p, KeyEventArgs e)
        {
            if (Duration <= 0) return;
            double lo, hi;
            Bounds(p, out lo, out hi);
            double delta = (Keyboard.Modifiers & ModifierKeys.Shift) != 0 ? Math.Max(step, 1) : step;
            double t = Current(p);
            switch (e.Key)
            {
                case Key.Left: case Key.Down: t -= delta; break;
                case Key.Right: case Key.Up: t += delta; break;
                case Key.Home: t = lo; break;
                case Key.End: t = hi; break;
                case Key.PageDown: t -= Math.Max(1, Duration / 20); break;
                case Key.PageUp: t += Math.Max(1, Duration / 20); break;
                default: return;
            }
            CommitEdit(p, t);
            e.Handled = true;
        }

        void CommitEdit(RangePart part, double value)
        {
            double old = Current(part);
            Apply(part, value);
            if (part != RangePart.Cursor && Current(part) != old && Committed != null) Committed();
        }

        void Apply(RangePart p, double value)
        {
            ActivePart = p;
            double lo, hi;
            Bounds(p, out lo, out hi);
            double t = value <= lo ? lo : value >= hi ? hi : Clamp(Math.Round(value / step) * step, lo, hi);
            if (p == RangePart.Cursor)
            {
                SetCursor(t);
                if (Preview != null) Preview(t);
                return;
            }
            if (p == RangePart.Key) KeyTime = t;
            else
            {
                if (p == RangePart.Selection)
                {
                    double delta = t - Start;
                    End = Clamp(End + delta, 0, Duration);
                    Start = t;
                    if (KeyTime.HasValue) KeyTime += delta;
                }
                else if (p == RangePart.Start) Start = t;
                else End = t;
                if (KeyTime.HasValue) KeyTime = Clamp(KeyTime.Value, Start, End);
            }
            CursorTime = t;
            Refresh();
            if (Preview != null) Preview(t);
        }

        RangePart HitPart(Point pt)
        {
            double left = XAt(Start), right = XAt(End);
            if (video && pt.Y >= 23) return RangePart.Cursor;
            if (video && KeyTime.HasValue && pt.Y < 11 && Math.Abs(pt.X - XAt(KeyTime.Value)) <= 9) return RangePart.Key;
            double toStart = Math.Abs(pt.X - (left - 3)), toEnd = Math.Abs(pt.X - (right + 3));
            if (toStart <= 6 && toStart <= toEnd) return RangePart.Start;
            if (toEnd <= 6) return RangePart.End;
            if (pt.X >= left && pt.X <= right) return RangePart.Selection;
            return video ? RangePart.Cursor : RangePart.Selection;
        }

        void OnDown(object sender, MouseButtonEventArgs e)
        {
            Point pt = e.GetPosition(host);
            if (Duration <= 0 || pt.Y > railHeight || !host.IsEnabled) return;
            RangePart part = HitPart(pt);
            BeginDrag(part, pt.X, false);
            if (part == RangePart.Selection && !video && (pt.X < XAt(Start) || pt.X > XAt(End)))
            {
                Apply(part, TimeAt(pt.X) - (End - Start) / 2);
                // Subsequent dragging follows the newly centred range.
                selectionOrigin = Start;
            }
            else if (part == RangePart.Cursor) Apply(part, TimeAt(pt.X));
            e.Handled = true;
        }

        double selectionOrigin;

        void BeginDrag(RangePart part, double x, bool onReadout)
        {
            ActivePart = part;
            sliders[part].Focus();
            downX = x;
            relative = onReadout;
            moved = false;
            startAtDown = selectionOrigin = Start;
            endAtDown = End;
            keyAtDown = KeyTime;
            cursorAtDown = CursorTime;
            dragging = host.CaptureMouse();
        }

        void OnMove(object sender, MouseEventArgs e)
        {
            var point = e.GetPosition(host);
            if (dragging)
            {
                if (Math.Abs(point.X - downX) > 1) moved = true;
                if (moved) DragTo(point.X);
            }
            else if (Duration > 0 && point.Y <= railHeight)
            {
                RangePart part = HitPart(point);
                host.Cursor = part == RangePart.Cursor ? Cursors.Cross : part == RangePart.Selection ? Cursors.Hand : Cursors.SizeWE;
            }
        }

        void DragTo(double x)
        {
            double delta = (x - downX) / TrackWidth * Duration;
            if (ActivePart == RangePart.Selection)
            {
                if (moved) Apply(ActivePart, selectionOrigin + delta);
            }
            else if (relative || ActivePart == RangePart.Start || ActivePart == RangePart.End || ActivePart == RangePart.Key)
            {
                double origin = ActivePart == RangePart.Start ? startAtDown : ActivePart == RangePart.End ? endAtDown :
                    ActivePart == RangePart.Key ? keyAtDown.GetValueOrDefault() : cursorAtDown;
                Apply(ActivePart, origin + delta);
            }
            else Apply(ActivePart, TimeAt(x));
        }

        void EndDrag()
        {
            if (!dragging) return;
            dragging = false;
            if (host.IsMouseCaptured) host.ReleaseMouseCapture();
            if ((Start != startAtDown || End != endAtDown || KeyTime != keyAtDown) && Committed != null) Committed();
        }

        sealed class Rail : FrameworkElement
        {
            readonly RangeStrip strip;
            internal static readonly Brush PanelBrush = ColorBrush("#242429"), Gold = ColorBrush("#FFCD7B");
            static readonly Brush Back = ColorBrush("#15151A"), Selection = ColorBrush("#552735"), Accent = ColorBrush("#F486A0"),
                Dim = ColorBrush("#57525F"), Video = ColorBrush("#8EA8C1"), VideoSelection = ColorBrush("#29394A");
            static readonly Pen DimWave = PenFor(Dim, 1.7), SelectedWave = PenFor(Accent, 1.7), KeyPen = PenFor(Gold, 1),
                StartPen = PenFor(Accent, 2), VideoPen = PenFor(Video, 2), Tick = PenFor(Dim, 1), CursorPen = PenFor(Brushes.WhiteSmoke, 1),
                ExcerptPen = PenFor(Gold, 2.5);
            StreamGeometry wave;
            double graphWidth = -1;
            static Brush ColorBrush(string html)
            {
                var b = new SolidColorBrush((Color)ColorConverter.ConvertFromString(html)); b.Freeze(); return b;
            }
            static Pen PenFor(Brush b, double width) { var p = new Pen(b, width); p.Freeze(); return p; }
            internal Rail(RangeStrip strip) { this.strip = strip; IsHitTestVisible = false; }
            internal void InvalidateWave() { graphWidth = -1; }

            void MakeWave()
            {
                if (graphWidth == ActualWidth) return;
                graphWidth = ActualWidth;
                wave = new StreamGeometry();
                var samples = strip.waveform;
                if (samples != null && samples.Length != 0)
                {
                    int count = Math.Max(1, Math.Min(samples.Length, (int)(strip.TrackWidth / 3)));
                    using (var graph = wave.Open())
                    {
                        for (int i = 0; i < count; i++)
                        {
                            int from = (int)((long)i * samples.Length / count), end = (int)((long)(i + 1) * samples.Length / count);
                            // Cache a peak per display column so dragging does not rescan the song.
                            double peak = 0;
                            for (int j = from; j < end; j++) if (Finite(samples[j])) peak = Math.Max(peak, Math.Abs(samples[j]));
                            double x = Inset + (i + .5) * strip.TrackWidth / count, height = .8 + 8.5 * Math.Min(1, peak);
                            graph.BeginFigure(new Point(x, 16 - height), false, false);
                            graph.LineTo(new Point(x, 16 + height), true, false);
                        }
                    }
                }
                wave.Freeze();
            }

            protected override void OnRender(DrawingContext g)
            {
                if (ActualWidth <= 2 * Inset) return;
                double left = strip.XAt(strip.Start), right = strip.XAt(strip.End);
                g.DrawRoundedRectangle(Back, null, new Rect(0, 3, ActualWidth, 25), 4, 4);
                if (strip.Duration <= 0) return;
                var sel = new Rect(left, 4, Math.Max(1, right - left), 23);
                g.DrawRectangle(strip.video ? VideoSelection : Selection, null, sel);
                if (strip.video)
                {
                    int ticks = Math.Max(2, (int)(strip.TrackWidth / 34));
                    for (int i = 0; i <= ticks; i++)
                    {
                        double x = Inset + i * strip.TrackWidth / ticks;
                        g.DrawLine(Tick, new Point(x, 21), new Point(x, i % 2 == 0 ? 15 : 18));
                    }
                }
                else
                {
                    MakeWave();
                    g.DrawGeometry(null, DimWave, wave);
                    g.PushClip(new RectangleGeometry(sel));
                    g.DrawGeometry(null, SelectedWave, wave);
                    g.Pop();
                    if (strip.excerptStart.HasValue && strip.excerptEnd.HasValue)
                    {
                        double from = Math.Max(strip.Start, strip.excerptStart.Value);
                        double to = Math.Min(strip.End, strip.excerptEnd.Value);
                        if (to > from)
                            g.DrawLine(ExcerptPen, new Point(strip.XAt(from), 26), new Point(strip.XAt(to), 26));
                    }
                }
                var pen = strip.video ? VideoPen : StartPen;
                g.DrawLine(pen, new Point(left, 6), new Point(left, 24));
                g.DrawLine(pen, new Point(left - 4, 6), new Point(left + 1, 6));
                g.DrawLine(pen, new Point(right, 6), new Point(right, 24));
                g.DrawLine(pen, new Point(right - 1, 24), new Point(right + 4, 24));
                if (strip.video)
                {
                    double x = strip.XAt(strip.CursorTime);
                    g.DrawLine(CursorPen, new Point(x, 13), new Point(x, 28));
                    g.DrawLine(CursorPen, new Point(x - 3, 27), new Point(x + 3, 27));
                    if (strip.KeyTime.HasValue)
                    {
                        x = strip.XAt(strip.KeyTime.Value);
                        g.DrawLine(KeyPen, new Point(x, 8), new Point(x, 23));
                        g.PushTransform(new RotateTransform(45, x, 7));
                        g.DrawRectangle(Gold, null, new Rect(x - 3.5, 3.5, 7, 7));
                        g.Pop();
                    }
                }
            }
        }
    }
}
