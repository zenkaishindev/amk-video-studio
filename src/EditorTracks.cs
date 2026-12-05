using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using System.Windows.Threading;
using Path = System.IO.Path;

namespace Amk
{
    internal sealed partial class Studio
    {
        readonly TimelineFrames trackReader = new TimelineFrames();
        readonly DispatcherTimer trackDelay = new DispatcherTimer();
        CancellationTokenSource trackWork;
        Filmstrip trackDrawing;
        Line trackNeedle;
        Job trackJob;
        string trackFile;
        Probe trackInfo;
        bool trackResult, trackPending, writingTrackScroll, automaticTrackPanel, userTrackPanel;
        int trackGeneration;
        double trackFirst, trackLast, trackCursor;
        internal double TracksStart { get; private set; }
        internal double TracksSpan { get; private set; }
        internal int TracksFrameCount { get { return trackDrawing == null ? 0 : trackDrawing.FrameCount; } }
        internal int TracksWaveCount { get { return trackDrawing == null || trackDrawing.Wave == null ? 0 : trackDrawing.Wave.Length; } }
        internal double TracksWavePeak { get { return TracksWaveCount == 0 ? 0 : trackDrawing.Wave.Max(); } }

        double TrackFps { get { return trackInfo != null && trackInfo.Fps > 0 ? trackInfo.Fps : 24; } }
        double TrackLength { get { return Math.Max(0, trackLast - trackFirst); } }
        double MinTrackSpan { get { return Math.Min(TrackLength, 4 / TrackFps); } }

        internal void InitTracks()
        {
            var host = C<Canvas>("TrackSurface");
            trackDrawing = new Filmstrip { Focusable = true, Height = host.Height };
            AutomationProperties.SetName(trackDrawing, "Linha do tempo de vídeo e áudio");
            AutomationProperties.SetAutomationId(trackDrawing, "TrackTimeline");
            AutomationProperties.SetHelpText(trackDrawing, AutomationProperties.GetHelpText(host));
            KeyboardNavigation.SetIsTabStop(host, false);
            trackNeedle = new Line { Y1 = 1, Y2 = host.Height, Stroke = Brushes.White, StrokeThickness = 1, IsHitTestVisible = false };
            host.Children.Add(trackDrawing);
            host.Children.Add(trackNeedle);
            trackDelay.Interval = TimeSpan.FromMilliseconds(110);
            trackDelay.Tick += delegate { trackDelay.Stop(); StartTrackReader(); };
            var panel = C<Expander>("TracksPanel");
            RoutedEventHandler changed = (s, e) =>
            {
                if (e.OriginalSource != panel) return;
                if (!automaticTrackPanel) userTrackPanel = true;
                if (!panel.IsExpanded) StopTracks();
                else UpdateTracks();
            };
            panel.Expanded += changed;
            panel.Collapsed += changed;
            var page = C<Grid>("EditorPage");
            page.SizeChanged += (s, e) =>
            {
                if (userTrackPanel || e.NewSize.Height <= 0) return;
                automaticTrackPanel = true;
                try { panel.IsExpanded = DefaultLayersOpen(e.NewSize.Width, e.NewSize.Height); }
                finally { automaticTrackPanel = false; }
            };
            page.IsVisibleChanged += delegate { UpdateTracks(); };
            host.SizeChanged += (s, e) =>
            {
                trackDrawing.Width = Math.Max(0, e.NewSize.Width);
                trackDrawing.Height = Math.Max(0, e.NewSize.Height);
                trackNeedle.Y2 = e.NewSize.Height;
                if (CanReadTracks() && (Math.Abs(e.NewSize.Width - e.PreviousSize.Width) > 1 ||
                    Math.Abs(e.NewSize.Height - e.PreviousSize.Height) > 1)) QueueTracks(true);
            };
            host.MouseLeftButtonDown += (s, e) =>
            {
                if (!CanReadTracks()) return;
                trackDrawing.Focus();
                SeekTrackFraction(Fraction(e.GetPosition(host).X));
                host.CaptureMouse();
                e.Handled = true;
            };
            host.MouseMove += (s, e) =>
            {
                if (host.IsMouseCaptured && e.LeftButton == MouseButtonState.Pressed && CanReadTracks())
                    SeekTrackFraction(Fraction(e.GetPosition(host).X));
            };
            host.MouseLeftButtonUp += (s, e) => { if (host.IsMouseCaptured) host.ReleaseMouseCapture(); };
            host.PreviewMouseWheel += (s, e) =>
            {
                if (!CanReadTracks() || e.Delta == 0) return;
                var mods = Keyboard.Modifiers;
                if (mods != ModifierKeys.None && !ZoomWheelModifiers(mods)) return;
                ScrollTrackWheel(e.Delta, Fraction(e.GetPosition(host).X), mods != ModifierKeys.None, (mods & ModifierKeys.Shift) != 0);
                e.Handled = true;
            };
            host.PreviewKeyDown += TrackKey;
            host.IsKeyboardFocusWithinChanged += delegate { trackDrawing.Focused = host.IsKeyboardFocusWithin; trackDrawing.InvalidateVisual(); };
            B("TrackZoomIn").Click += delegate { if(layerEditing) ZoomLayerEdit(1.25); else ZoomTrackSteps(1, CursorFraction(), Keyboard.Modifiers.HasFlag(ModifierKeys.Control)); };
            B("TrackZoomOut").Click += delegate { if(layerEditing) ZoomLayerEdit(.8); else ZoomTrackSteps(-1, CursorFraction(), Keyboard.Modifiers.HasFlag(ModifierKeys.Control)); };
            C<ScrollBar>("TrackScroll").ValueChanged += (s, e) =>
            {
                if (!writingTrackScroll && CanReadTracks()) PanTracks(e.NewValue - TracksStart);
            };
            UpdateTracks();
        }

        double Fraction(double x) { return Within(x / Math.Max(1, trackDrawing.Width), 0, 1); }
        internal void SeekTrackFraction(double fraction)
        {
            if (!CanReadTracks()) return;
            SeekTimelineMonitor(FrameAt(TracksStart + Within(fraction, 0, 1) * TracksSpan));
            GuideActionDone(GuideStage.Layers);
        }

        internal void ScrollTrackWheel(int delta, double fraction, bool zoom, bool fine = false)
        {
            if (!CanReadTracks() || delta == 0) return;
            if (zoom) ZoomTrackSteps(Math.Max(-8, Math.Min(8, delta / 120d)), Within(fraction, 0, 1), fine);
            else PanTracks(-delta / 120d * TracksSpan * .18);
        }
        void ZoomTrackSteps(double steps, double anchor, bool fine)
        {
            ZoomTracks(Math.Pow(fine ? 1.05 : 1.2, steps), anchor);
        }

        double CursorFraction()
        {
            return TracksSpan > 0 && trackCursor >= TracksStart && trackCursor <= TracksStart + TracksSpan
                ? (trackCursor - TracksStart) / TracksSpan : .5;
        }

        void TrackKey(object sender, KeyEventArgs e)
        {
            if (!CanReadTracks() || Keyboard.Modifiers.HasFlag(ModifierKeys.Alt)) return;
            int direction = ZoomDirection(e.Key);
            if (direction != 0)
            {
                ZoomTrackSteps(direction, CursorFraction(), Keyboard.Modifiers.HasFlag(ModifierKeys.Control));
                e.Handled = true;
                return;
            }
            if (Keyboard.Modifiers != ModifierKeys.None) return;
            switch (e.Key)
            {
                case Key.D0: case Key.NumPad0: SetTrackWindow(trackFirst, TrackLength); break;
                case Key.Space: if (!e.IsRepeat) Play(showResult); break;
                case Key.Left: RevealTrackTime(trackCursor - 1 / TrackFps); break;
                case Key.Right: RevealTrackTime(trackCursor + 1 / TrackFps); break;
                case Key.Home: RevealTrackTime(trackFirst); break;
                case Key.End: RevealTrackTime(trackLast); break;
                case Key.PageUp: PanTracks(-TracksSpan * .85); break;
                case Key.PageDown: PanTracks(TracksSpan * .85); break;
                default: return;
            }
            e.Handled = true;
        }

        void RevealTrackTime(double seconds)
        {
            double time = FrameAt(seconds);
            if (time < TracksStart || time >= TracksStart + TracksSpan)
                SetTrackWindow(time - TracksSpan / 2, TracksSpan);
            SeekTimelineMonitor(time);
            GuideActionDone(GuideStage.Layers);
        }

        double FrameAt(double seconds)
        {
            double frame = 1 / TrackFps;
            return Within(Math.Round(seconds * TrackFps) * frame, trackFirst, Math.Max(trackFirst, trackLast - frame));
        }

        void ZoomTracks(double factor, double anchor)
        {
            if (trackJob == null || busy || TrackLength <= 0) return;
            C<Expander>("TracksPanel").IsExpanded = true;
            double span = Within(TracksSpan / factor, MinTrackSpan, TrackLength);
            double position = TracksStart + TracksSpan * anchor;
            SetTrackWindow(position - span * anchor, span);
        }

        void PanTracks(double delta) { SetTrackWindow(TracksStart + delta, TracksSpan); }

        void SetTrackWindow(double start, double span)
        {
            start = Within(start, trackFirst, Math.Max(trackFirst, trackLast - span));
            if (Math.Abs(start - TracksStart) < 1e-7 && Math.Abs(span - TracksSpan) < 1e-7) return;
            TracksStart = start;
            TracksSpan = span;
            QueueTracks();
        }

        bool CanReadTracks()
        {
            return trackDrawing != null && !layerEditing && !closed && !busy && trackJob != null && TrackLength > 0 &&
                C<Expander>("TracksPanel").IsExpanded && C<Grid>("EditorPage").IsVisible;
        }

        internal void UpdateTracks()
        {
            if (trackDrawing == null) return;
            var job = Active;
            bool result = showResult && job != null && job.Preview != null;
            string file = job == null || job.OriginalInfo == null ? null : result ? job.Preview : job.File;
            double first = file == null || result ? 0 : job.TrimStart;
            double last = file == null ? 0 : result ? 10 : Math.Min(job.OriginalInfo.Duration, job.TrimEnd);
            bool changed = trackJob != job || trackFile != file || trackResult != result;
            bool rangeChanged = changed || trackFirst != first || trackLast != last;
            if (rangeChanged)
            {
                trackJob = job; trackFile = file; trackResult = result;
                if (changed) trackInfo = result || file == null ? null : job.OriginalInfo;
                trackFirst = first; trackLast = last;
                TracksStart = first; TracksSpan = TrackLength;
                trackCursor = result ? 0 : job == null ? 0 : job.Cursor ?? first;
                InvalidateTrackWork();
                trackDrawing.Reset(0, "");
            }
            TrackLabels();
            bool available = CanReadTracks();
            trackDrawing.Width = Math.Max(0, C<Canvas>("TrackSurface").ActualWidth);
            TrackNavigation();
            if (available)
            {
                if (rangeChanged || (!trackDrawing.Requested && !trackPending && (trackWork == null || trackWork.IsCancellationRequested))) QueueTracks();
            }
            else if (trackPending || (trackWork != null && !trackWork.IsCancellationRequested)) StopTracks();
            else if (file == null) { trackDrawing.Message = "Adicione um vídeo"; trackDrawing.InvalidateVisual(); }
        }

        void TrackLabels()
        {
            bool loaded = trackFile != null;
            string video = !loaded ? "—" : trackResult ? "Resultado" : Path.GetFileName(trackFile);
            string audio = !loaded ? "—" : trackInfo != null && string.IsNullOrEmpty(trackInfo.Aud) ? "Sem áudio" :
                trackDrawing.Wave != null && trackDrawing.Wave.Length > 0 && trackDrawing.Wave.All(x => x == 0) ? "Silêncio" :
                !trackResult ? "Original" : trackJob.Manual ? "Da montagem" : "Do Beat Sync";
            L("TrackVideoName").Text = video;
            L("TrackVideoName").ToolTip = !loaded ? null : (trackResult ? "Resultado de " + Path.GetFileName(trackJob.File) : video);
            L("TrackAudioName").Text = audio;
            // Empty rows are presentation only. Never remove clips, sound or history
            // merely because there is no media in this source/result view.
            trackDrawing.HasVideo = loaded;
            trackDrawing.HasAudio = loaded && audio != "Sem áudio";
            var videoHeader = (FrameworkElement)L("TrackVideoName").Parent;
            var audioHeader = (FrameworkElement)L("TrackAudioName").Parent;
            videoHeader.Visibility = loaded ? Visibility.Visible : Visibility.Collapsed;
            audioHeader.Visibility = trackDrawing.HasAudio ? Visibility.Visible : Visibility.Collapsed;
            var headerGrid = (Grid)videoHeader.Parent;
            headerGrid.RowDefinitions[1].Height = new GridLength(loaded ? 1 : 0, GridUnitType.Star);
            headerGrid.RowDefinitions[2].Height = new GridLength(trackDrawing.HasAudio ? 1 : 0, GridUnitType.Star);
            trackDrawing.AudioTitle = audio;
            L("TrackAudioName").ToolTip = !loaded ? null : audio == "Sem áudio" ? "O arquivo não tem uma faixa de áudio." :
                (trackResult ? "Som do MP4 preparado" : "Som do vídeo original") + (audio == "Silêncio" ? " · silêncio no intervalo visível" : "");
        }

        void TrackNavigation()
        {
            var scroll = C<ScrollBar>("TrackScroll");
            writingTrackScroll = true;
            try
            {
                scroll.Minimum = trackFirst;
                scroll.Maximum = Math.Max(trackFirst, trackLast - TracksSpan);
                scroll.ViewportSize = TracksSpan;
                scroll.SmallChange = Math.Max(1 / TrackFps, TracksSpan / 12);
                scroll.LargeChange = Math.Max(1 / TrackFps, TracksSpan * .8);
                scroll.Value = TracksStart;
                scroll.IsEnabled = CanReadTracks() && scroll.Maximum > scroll.Minimum;
                scroll.Visibility = scroll.IsEnabled ? Visibility.Visible : Visibility.Collapsed;
            }
            finally { writingTrackScroll = false; }
            if (layerEditing) DrawLayerNavigation();
            else
            {
                B("TrackZoomIn").IsEnabled = !busy && TrackLength > 0 && TracksSpan > MinTrackSpan + 1e-7;
                B("TrackZoomOut").IsEnabled = !busy && TrackLength > 0 && TracksSpan < TrackLength - 1e-7;
            }
            trackDrawing.First = TracksStart;
            trackDrawing.Span = TracksSpan;
            trackDrawing.Fps = TrackFps;
            trackDrawing.ClipTitle = trackFile == null ? "" : Path.GetFileName(trackResult ? trackJob.File : trackFile);
            trackDrawing.AudioTitle = L("TrackAudioName").Text;
            AutomationProperties.SetItemStatus(trackDrawing, trackFile == null ? "Sem vídeo" :
                (trackResult ? "Resultado" : "Origem") + " · " + TrackTimeText(TracksStart) + " a " + TrackTimeText(TracksStart + TracksSpan));
            UpdateTrackCursor(trackCursor);
            trackDrawing.InvalidateVisual();
        }

        internal void UpdateTrackCursor(double seconds)
        {
            if (trackDrawing == null) return;
            trackCursor = seconds;
            var time = L("TrackTime");
            string display = trackFile == null ? "" : TrackTimeText(seconds);
            if (time.Text != display) time.Text = display;
            double x = TracksSpan <= 0 ? -1 : (seconds - TracksStart) / TracksSpan * trackDrawing.Width;
            trackNeedle.Visibility = x < 0 || x > trackDrawing.Width || trackFile == null ? Visibility.Collapsed : Visibility.Visible;
            if (trackNeedle.Visibility == Visibility.Visible)
                trackNeedle.X1 = trackNeedle.X2 = Math.Max(.5, Math.Min(trackDrawing.Width - .5, x));
        }

        static string TrackTimeText(double seconds)
        {
            long milliseconds = (long)Math.Round(Math.Max(0, seconds) * 1000);
            return string.Format(CultureInfo.InvariantCulture, "{0}:{1:00},{2:000}", milliseconds / 60000, milliseconds / 1000 % 60, milliseconds % 1000);
        }

        void InvalidateTrackWork()
        {
            ++trackGeneration;
            trackDelay.Stop();
            trackPending = false;
            if (trackWork != null && !trackWork.IsCancellationRequested) trackWork.Cancel();
        }

        internal void StopTracks()
        {
            if (trackDrawing == null) return;
            InvalidateTrackWork();
            trackDrawing.Requested = false;
        }

        void QueueTracks(bool retainFrames = false)
        {
            InvalidateTrackWork();
            C<Canvas>("TrackSurface").ToolTip = "Roda para percorrer o tempo. Ctrl + roda para ampliar no ponteiro. Setas para avançar ou voltar um quadro.";
            if (!retainFrames) trackDrawing.Reset(0, "Carregando…");
            TrackNavigation();
            if (!CanReadTracks() || trackDrawing.Width < 12 || trackFile == null) return;
            trackPending = true;
            trackDelay.Start();
        }

        async void StartTrackReader()
        {
            if (!trackPending || trackWork != null || !CanReadTracks()) return;
            trackPending = false;
            int generation = trackGeneration;
            string file = trackFile;
            Probe probe = trackInfo;
            double start = TracksStart, span = TracksSpan, width = trackDrawing.Width;
            int bins = Math.Max(12, Math.Min(1024, (int)Math.Ceiling(width / 2)));
            var owner = new CancellationTokenSource();
            trackWork = owner;
            var ct = owner.Token;
            trackDrawing.Requested = true;
            try
            {
                if (probe == null) probe = await Task.Run(() => Media.Inspect(file, ct), ct);
                if (ct.IsCancellationRequested || generation != trackGeneration) return;
                trackInfo = probe;
                double aspect = (double)probe.W * (probe.Sar > 0 ? probe.Sar : 1) / Math.Max(1, probe.H);
                double lane = trackDrawing.VideoHeight;
                int thumbHeight = Math.Max(54, Math.Min(240, 16 * (int)Math.Ceiling(lane / 16)));
                int thumbWidth = Math.Min(256, Math.Max(96, (int)Math.Ceiling(aspect * thumbHeight)));
                int count = Math.Max(1, Math.Min(24, (int)Math.Ceiling(width / Within(lane * aspect + 2, 19, 150))));
                trackDrawing.Reset(count, "Carregando…");
                trackDrawing.Requested = true;
                TrackLabels();
                for (int offset = 0; offset < count; offset += 4)
                {
                    int n = Math.Min(4, count - offset);
                    var positions = new double[n];
                    for (int i = 0; i < n; i++)
                        positions[i] = Math.Min(probe.Duration, start + (offset + i + .5) * span / count);
                    var frames = await Task.Run(() => trackReader.ReadFrames(file, probe, positions, thumbWidth, thumbHeight, ct), ct);
                    if (ct.IsCancellationRequested || generation != trackGeneration) return;
                    trackDrawing.AddFrames(offset, frames);
                }
                if (!string.IsNullOrEmpty(probe.Aud))
                {
                    var wave = await Task.Run(() => trackReader.ReadWave(file, probe, start, Math.Min(probe.Duration, start + span), bins, ct), ct);
                    if (ct.IsCancellationRequested || generation != trackGeneration) return;
                    trackDrawing.Wave = wave;
                    TrackLabels();
                }
                trackDrawing.Message = "";
                trackDrawing.InvalidateVisual();
            }
            catch (OperationCanceledException) { }
            catch (Exception ex)
            {
                if (!ct.IsCancellationRequested && generation == trackGeneration)
                {
                    trackDrawing.Message = "Leitura indisponível";
                    C<Canvas>("TrackSurface").ToolTip = ex.Message;
                    trackDrawing.InvalidateVisual();
                }
            }
            finally
            {
                owner.Dispose();
                trackWork = null;
                if (trackPending && !trackDelay.IsEnabled) StartTrackReader();
            }
        }

        sealed class Filmstrip : FrameworkElement
        {
            static readonly Brush Lane = new SolidColorBrush(Color.FromRgb(32, 35, 44));
            static readonly Brush AudioLane = new SolidColorBrush(Color.FromRgb(28, 39, 41));
            static readonly Brush ClipBody = Brush("#26384D");
            static readonly Brush SoundBody = Brush("#214440");
            static readonly Pen ClipOutline = new Pen(Brush("#4A678B"), 1);
            static readonly Pen SoundOutline = new Pen(Brush("#3B726A"), 1);
            static readonly Pen Rule = new Pen(Brushes.DimGray, 1);
            static readonly Typeface Face = new Typeface("Segoe UI");
            internal bool Requested, Focused, HasVideo, HasAudio;
            internal double First, Span, Fps;
            internal string Message = "", ClipTitle = "", AudioTitle = "";
            internal double[] Wave;
            BitmapSource[] pictures = new BitmapSource[0];
            internal int FrameCount { get { return pictures.Count(p => p != null); } }
            internal double VideoHeight { get { return Math.Max(1, (ActualHeight - 16) / (HasAudio ? 2 : 1)); } }
            internal Filmstrip()
            {
                Loaded += delegate { HaloTheme.Changed += ThemeChanged; };
                Unloaded += delegate { HaloTheme.Changed -= ThemeChanged; };
            }
            void ThemeChanged(object sender, EventArgs args) { InvalidateVisual(); }
            Brush Ink(string key, Brush fallback) { return TryFindResource(key) as Brush ?? fallback; }
            protected override AutomationPeer OnCreateAutomationPeer() { return new TrackPeer(this); }

            sealed class TrackPeer : FrameworkElementAutomationPeer
            {
                internal TrackPeer(Filmstrip owner) : base(owner) { }
                protected override string GetClassNameCore() { return "Linha do tempo"; }
                protected override bool IsControlElementCore() { return true; }
                protected override bool IsContentElementCore() { return true; }
            }

            internal void Reset(int count, string message)
            {
                pictures = new BitmapSource[count]; Wave = null; Message = message; Requested = false; InvalidateVisual();
            }
            internal void AddFrames(int offset, BitmapSource[] frames)
            {
                Array.Copy(frames, 0, pictures, offset, frames.Length);
                InvalidateVisual();
            }

            protected override void OnRender(DrawingContext dc)
            {
                double w = ActualWidth;
                if (w < 2 || ActualHeight < 18) return;
                double lane = VideoHeight;
                double waveTop = 16 + lane, waveMid = waveTop + lane / 2;
                var videoBody = Ink("Halo.Layer.Video", ClipBody);
                var audioBody = Ink("Halo.Layer.Audio", SoundBody);
                var blockInk = Ink("Halo.Track.Text", Brushes.Black);
                var videoEdge = new Pen(Ink("Halo.Layer.Video", ClipOutline.Brush), 1);
                var audioEdge = new Pen(Ink("Halo.Layer.Audio", SoundOutline.Brush), 1);
                if (HasVideo) dc.DrawRectangle(Ink("Halo.Surface", Lane), null, new Rect(0, 14, w, lane));
                if (HasAudio) dc.DrawRectangle(Ink("Halo.Surface", AudioLane), null, new Rect(0, waveTop, w, lane));
                if (Span > 0)
                {
                    double target = Span * 65 / w;
                    double unit = Math.Pow(10, Math.Floor(Math.Log10(target)));
                    double step = target < .12 && Fps > 0 ? Math.Max(1, Math.Ceiling(target * Fps)) / Fps :
                        (target <= unit ? 1 : target <= unit * 2 ? 2 : target <= unit * 5 ? 5 : 10) * unit;
                    double tick = Math.Ceiling(First / step - .0000001) * step;
                    for (; tick < First + Span - 1e-9; tick += step)
                    {
                        double x = Math.Max(0, (tick - First) / Span * w);
                        dc.DrawLine(Rule, new Point(x, 11), new Point(x, 14));
                        if (x + 45 < w) Label(dc, TrackTimeText(tick), x + 2, -1);
                    }
                }
                if (!string.IsNullOrEmpty(ClipTitle))
                {
                    DrawTrackBlock(dc, videoBody, videoEdge, 15, lane - 2, w);
                    var cover = pictures.Length == 0 ? null : pictures[pictures.Length / 2];
                    if (cover == null) cover = pictures.FirstOrDefault(picture => picture != null);
                    double titleX = 6;
                    if (cover != null && lane >= 12)
                    {
                        double high = lane - 6;
                        double wide = Math.Min(w / 4, high * cover.PixelWidth / cover.PixelHeight);
                        dc.DrawImage(cover, new Rect(4, 17, wide, high));
                        titleX = wide + 9;
                    }
                    if (w > titleX + 15) Label(dc, ClipTitle, titleX, 17, w - titleX - 6, blockInk);
                    if (lane >= 26 && w > titleX + 54)
                        Label(dc, TrackTimeText(First) + " – " + TrackTimeText(First + Span), titleX, 29, w - titleX - 6, blockInk);
                    if (HasAudio) DrawTrackBlock(dc, audioBody, audioEdge, waveTop + 1, lane - 2, w);
                }
                if (!string.IsNullOrEmpty(Message) && (string.IsNullOrEmpty(ClipTitle) || Message != "Carregando…"))
                    Label(dc, Message, 5, 19);
                if (HasAudio && Wave != null && Wave.Length > 0)
                {
                    dc.DrawLine(Rule, new Point(0, waveMid), new Point(w, waveMid));
                    for (int i = 0; i < Wave.Length; i++)
                    {
                        double half = Math.Min(1, Wave[i]) * Math.Max(1, lane / 2 - 2);
                        if (half <= 0) continue;
                        double x = (i + .5) * w / Wave.Length;
                        dc.DrawLine(new Pen(blockInk,1), new Point(x, waveMid - half), new Point(x, waveMid + half));
                    }
                }
                if (Focused) dc.DrawRectangle(null, new Pen(Ink("Halo.Focus", Brushes.WhiteSmoke), 1), new Rect(.5, .5, w - 1, ActualHeight - 1));
            }

            static void DrawTrackBlock(DrawingContext dc, Brush fill, Pen outline, double top, double height, double width)
            {
                if (height > 0 && width > 2) dc.DrawRoundedRectangle(fill, outline, new Rect(1, top, width - 2, height), 4, 4);
            }

            void Label(DrawingContext dc, string value, double x, double y, double maxWidth = double.PositiveInfinity, Brush textInk = null)
            {
                var label = new FormattedText(value, CultureInfo.GetCultureInfo("pt-BR"), FlowDirection.LeftToRight, Face, 10, textInk ?? Ink("Halo.Text", Brushes.LightGray), VisualTreeHelper.GetDpi(this).PixelsPerDip);
                if (!double.IsPositiveInfinity(maxWidth))
                {
                    label.MaxTextWidth = Math.Max(1, maxWidth);
                    label.Trimming = TextTrimming.CharacterEllipsis;
                    label.MaxLineCount = 1;
                }
                dc.DrawText(label, new Point(x, y));
            }
        }
    }
}
