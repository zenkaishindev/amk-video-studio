using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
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
        sealed class MonitorRequest
        {
            public Job Job;
            public PhotoAdjustments Color;
            public CameraFocus Focus;
            public int FocusRevision;
            public double Position;
            public int Width, Height;
            public bool Playing, Displayed;
        }

        static readonly PhotoAdjustments neutralMonitor = new PhotoAdjustments();
        readonly DispatcherTimer monitorThrottle = new DispatcherTimer();
        readonly DispatcherTimer seekDiagnostic = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(400) };
        double soughtPosition;
        bool soughtResult;
        readonly object monitorClockLock = new object();
        MonitorRequest nextMonitor, runningMonitor;
        CancellationTokenSource monitorCancel;
        bool monitorReady, showResult, writingSeek;
        double? pendingResultSeek, inspectedResult;
        double previewSpeed = 1;
        double monitorClockSeconds;
        long monitorClockTick;

        void InitMonitor()
        {
            monitorReady = true;
            B("ViewOriginal").Click += (s, e) => ChooseMonitor(false);
            B("ViewResult").Click += (s, e) => ChooseMonitor(true);
            B("MonitorPrevFrame").Click += delegate { MovePreview(-1, true); };
            B("MonitorNextFrame").Click += delegate { MovePreview(1, true); };
            B("MonitorBack").Click += delegate { MovePreview(-1, false); };
            B("MonitorForward").Click += delegate { MovePreview(1, false); };
            var speed = C<ComboBox>("MonitorSpeed");
            speed.SelectionChanged += delegate
            {
                var choice = speed.SelectedItem as ComboBoxItem;
                double ratio;
                if (choice == null || !double.TryParse(choice.Tag as string, System.Globalization.NumberStyles.AllowDecimalPoint,
                    System.Globalization.CultureInfo.InvariantCulture, out ratio) || ratio < .5 || ratio > 2) return;
                var original = C<MediaElement>("Original");
                lock (monitorClockLock)
                {
                    monitorClockSeconds = pendingOriginalSeek ?? original.Position.TotalSeconds;
                    monitorClockTick = Stopwatch.GetTimestamp();
                    previewSpeed = ratio;
                }
                original.SpeedRatio = ratio;
                C<MediaElement>("Result").SpeedRatio = ratio;
            };
            monitorThrottle.Interval = TimeSpan.FromMilliseconds(35);
            monitorThrottle.Tick += (s, e) => { monitorThrottle.Stop(); StartMonitorRequest(); };
            seekDiagnostic.Tick += delegate
            {
                seekDiagnostic.Stop();
                Diagnostics.Event("playback", "seek", new Dictionary<string,object> { { "position", soughtPosition }, { "view", soughtResult ? "result" : "origin" } });
            };
            C<Slider>("MonitorSeek").ValueChanged += (s, e) =>
            {
                if (writingSeek || busy || Active == null || Active.OriginalInfo == null) return;
                NoteSeek(e.NewValue);
                if (!showResult) InspectOriginal(e.NewValue);
                else SeekResult(e.NewValue);
                UpdateMonitorTransport();
            };
            C<MediaElement>("Result").MediaOpened += (s, e) =>
            {
                if (pendingResultSeek.HasValue && Active != null && Active.Preview != null)
                    C<MediaElement>("Result").Position = TimeSpan.FromSeconds(pendingResultSeek.Value);
                pendingResultSeek = null;
            };
            C<Grid>("VideoViewport").SizeChanged += (s, e) => RequestMonitor(false);
            Window.Closed += (s, e) => { monitorReady = false; seekDiagnostic.Stop(); CancelMonitor(true); };
            DisplayMonitor(false);
        }

        void DisplayMonitor(bool result)
        {
            if (!monitorReady) return;
            showResult = result && Active != null && Active.Preview != null;
            C<Grid>("MonitorOriginal").Visibility = showResult ? Visibility.Collapsed : Visibility.Visible;
            C<Grid>("MonitorResult").Visibility = showResult ? Visibility.Visible : Visibility.Collapsed;
            foreach (bool right in new[] { false, true })
            {
                var button = B(right ? "ViewResult" : "ViewOriginal");
                bool selected = right == showResult;
                button.FontWeight = selected ? FontWeights.Bold : FontWeights.Normal;
                button.Background = selected ? Brush("#542834") : Brushes.Transparent;
                AutomationProperties.SetItemStatus(button, selected ? "Selecionado" : "");
            }
            if (showResult) CancelMonitor(true);
            UpdateMonitorTransport();
            UpdateTracks();
            RefreshFraming();
        }

        void ChooseMonitor(bool result)
        {
            if (!monitorReady || Active == null || (result && Active.Preview == null)) return;
            if (result != showResult)
            {
                Diagnostics.Event("playback", "switch", new Dictionary<string,object> { { "view", result ? "result" : "origin" } });
                if (playingA) { var p = C<MediaElement>("Original"); RememberPlaybackCursor(p); p.Pause(); SetPlaying(false, false); }
                if (playingB) { C<MediaElement>("Result").Pause(); SetPlaying(true, false); }
                DisplayMonitor(result);
            }
            if (!result) RequestMonitor(false);
        }

        void SeekResult(double position)
        {
            if (Active == null || Active.Preview == null) return;
            var player = C<MediaElement>("Result");
            var uri = new Uri(Active.Preview);
            inspectedResult = position;
            if (player.Source != uri) { pendingResultSeek = position; player.Source = uri; }
            if (pendingResultSeek.HasValue) pendingResultSeek = position;
            player.Visibility = Visibility.Visible;
            player.Pause();
            player.Position = TimeSpan.FromSeconds(position);
            SetPlaying(true, false);
        }

        double MonitorPosition(Job job)
        {
            var player = C<MediaElement>(showResult ? "Result" : "Original");
            if (showResult) return pendingResultSeek ?? (playingB ? player.Position.TotalSeconds : inspectedResult ?? player.Position.TotalSeconds);
            return playingA ? pendingOriginalSeek ?? player.Position.TotalSeconds : job.Cursor ?? job.TrimStart;
        }

        void MovePreview(int direction, bool oneFrame)
        {
            var job = Active;
            if (busy || job == null || job.OriginalInfo == null) return;
            double position = MonitorPosition(job), frame = MonitorFrameDuration(job);
            double target = position + direction;
            if (oneFrame)
            {
                double index = position / frame;
                target = frame * (direction > 0 ? Math.Floor(index + .00001) + 1 : Math.Ceiling(index - .00001) - 1);
            }
            bool resume = !oneFrame && (showResult ? playingB : playingA);
            SeekTimelineMonitor(target);
            if (resume && target < (showResult ? 10 : job.TrimEnd) - frame) Play(showResult);
        }

        internal void SeekTimelineMonitor(double absoluteTime)
        {
            if (busy || Active == null || Active.OriginalInfo == null) return;
            double at = showResult ? Within(absoluteTime, 0, Math.Max(0, 10 - MonitorFrameDuration(Active))) :
                Within(absoluteTime, Active.TrimStart, Math.Max(Active.TrimStart, Active.TrimEnd - 1 / Math.Max(1, Active.OriginalInfo.Fps)));
            NoteSeek(at);
            if (showResult) SeekResult(at); else InspectOriginal(at);
            UpdateMonitorTransport();
        }

        void NoteSeek(double position)
        {
            soughtPosition = position;
            soughtResult = showResult;
            seekDiagnostic.Stop();
            seekDiagnostic.Start();
        }

        void UpdateMonitorTransport()
        {
            if (!monitorReady) return;
            var job = Active;
            bool loaded = job != null && job.OriginalInfo != null;
            B("ViewResult").IsEnabled = !busy && loaded && job.Preview != null;
            B("ViewOriginal").IsEnabled = !busy && loaded;
            var seek = C<Slider>("MonitorSeek");
            double first = loaded && !showResult ? job.TrimStart : 0;
            double end = !loaded ? 0 : showResult ? 10 : job.TrimEnd;
            double frame = loaded ? MonitorFrameDuration(job) : .04;
            double last = Math.Max(first, end - frame);
            double position = loaded ? MonitorPosition(job) : 0;
            bool usable = loaded && !busy && last > first;
            B("MonitorPrevFrame").IsEnabled = B("MonitorBack").IsEnabled = usable && position > first + .000001;
            B("MonitorNextFrame").IsEnabled = B("MonitorForward").IsEnabled = usable && position < last - .000001;
            C<ComboBox>("MonitorSpeed").IsEnabled = loaded && !busy;
            writingSeek = true;
            try
            {
                seek.IsEnabled = loaded && !busy && last > first;
                seek.Minimum = first;
                seek.Maximum = last;
                seek.SmallChange = frame;
                if (!seek.IsMouseCaptureWithin) seek.Value = Within(position, first, last);
            }
            finally { writingSeek = false; }
            L("MonitorTime").Text = Clip.TimeLabel(position) + "  /  " + Clip.TimeLabel(end);
            if (loaded && showResult) L("CaptionB").Text = job.Layers.Changed ? "Resultado · Camadas editadas" :
                job.Manual ? "Resultado · Montagem" : "Resultado · Beat Sync";
            UpdateTrackCursor(position);
            if (playingA) SetMonitorClock(position);
            RefreshFocusEditor();
            RefreshCaptionEditor();
            RefreshLayerClock();
        }

        void SetMonitorClock(double seconds)
        {
            lock (monitorClockLock) { monitorClockSeconds = seconds; monitorClockTick = Stopwatch.GetTimestamp(); }
        }

        double ReadMonitorClock()
        {
            lock (monitorClockLock)
                return monitorClockSeconds + previewSpeed * (Stopwatch.GetTimestamp() - monitorClockTick) / (double)Stopwatch.Frequency;
        }

        void PreviewPhotoDraft(PhotoAdjustments color)
        {
            if (!monitorReady || closed || busy || Active == null || Active.OriginalInfo == null) return;
            UseSourceForEditing();
            RequestMonitor(false, color);
        }

        double MonitorFrameDuration(Job job)
        {
            return 1 / Math.Max(1, showResult && job.Check != null ? job.Check.Frames / 10.0 : job.OriginalInfo.Fps);
        }

        double FocusSourceTime()
        {
            var job = Active;
            if (job == null || job.OriginalInfo == null) return 0;
            double position = MonitorPosition(job);
            if (!showResult) return position;
            position = job.Layers.PictureTime(position);
            double offset = job.Plan != null ? job.Plan.SourceAt(position)
                : position * (job.UsedVideoEnd - job.UsedVideoStart) / 10;
            return Within(job.UsedVideoStart + offset, job.TrimStart, job.TrimEnd);
        }

        void UseSourceForEditing()
        {
            if (showResult)
            {
                bool resume = playingB;
                double source = FocusSourceTime();
                ChooseMonitor(false);
                InspectOriginal(source);
                if (resume) Play(false);
            }
        }

        void RequestMonitor(bool force, PhotoAdjustments color = null)
        {
            if (monitorReady && !closed) RefreshRenderActions(color ?? CurrentMonitorGrade());
            if (!monitorReady || closed || busy || currentPage != StudioPage.Editor || showResult ||
                Active == null || Active.OriginalInfo == null) return;
            var viewport = C<Grid>("VideoViewport");
            if (!viewport.IsVisible || viewport.ActualWidth < 4 || viewport.ActualHeight < 4) return;
            var grade = color ?? CurrentMonitorGrade();
            bool inspectingFrame = !playingA && C<TabItem>("MontageTab").IsSelected && C<Expander>("FramingPanel").IsExpanded;
            if (!Active.Focus.Enabled && grade.SameColor(neutralMonitor) && !inspectingFrame && !C<TabItem>("AdjustTab").IsSelected && !C<TabItem>("PresetsTab").IsSelected)
            {
                CancelMonitor(true);
                return;
            }
            var player = C<MediaElement>("Original");
            double time = playingA ? pendingOriginalSeek ?? player.Position.TotalSeconds : Active.Cursor ?? Active.TrimStart;
            time = Within(time, Active.TrimStart, Math.Max(Active.TrimStart, Active.TrimEnd - 1 / Math.Max(1, Active.OriginalInfo.Fps)));
            var sourceLayer = C<Grid>("FrameSourceLayer");
            double width = sourceLayer.Width > 0 ? Math.Max(viewport.ActualWidth, sourceLayer.Width) : viewport.ActualWidth;
            double height = sourceLayer.Height > 0 ? Math.Max(viewport.ActualHeight, sourceLayer.Height) : viewport.ActualHeight;
            var request = new MonitorRequest { Job = Active, FocusRevision = Active.FocusRevision, Position = time, Playing = playingA,
                Width = (int)Math.Min(960, width), Height = (int)Math.Min(720, height), Color = new PhotoAdjustments() };
            grade.CopyColorTo(request.Color);
            if (playingA) SetMonitorClock(time);
            if (!force && runningMonitor != null && nextMonitor == null && runningMonitor.Job == request.Job &&
                runningMonitor.Playing == request.Playing && runningMonitor.FocusRevision == request.FocusRevision && runningMonitor.Color.SameColor(grade) &&
                runningMonitor.Width == request.Width && runningMonitor.Height == request.Height &&
                (request.Playing || Math.Abs(request.Position-runningMonitor.Position) < .0001)) return;
            request.Focus = Active.Focus.Enabled ? Active.Focus.Clone() : null;
            nextMonitor = request;
            if (runningMonitor != null && (runningMonitor.Job != request.Job || runningMonitor.Playing != request.Playing ||
                runningMonitor.FocusRevision != request.FocusRevision))
                monitorCancel.Cancel();
            if (!monitorThrottle.IsEnabled) monitorThrottle.Start();
        }

        void RefreshRenderActions(PhotoAdjustments draft)
        {
            bool pending = !draft.SameColor(Settings);
            bool permitted = !busy && !pending;
            B("Sync").IsEnabled = permitted && Music != null && Jobs.Any(j => j.Preview == null || j.Manual);
            B("BuildMontage").IsEnabled = permitted && Jobs.Any(j => j.Preview == null || !j.Manual);
            B("Export").IsEnabled = permitted && CanExportVideos();
            B("Export").ToolTip = pending ? "Feche o editor do preset ou salve e use o preset para preparar a saída." :
                busy ? "Aguarde a operação em andamento." : !CanExportVideos() ? "Abra um vídeo para começar." :
                "Escolha resolução, cadência, formato, nome e pasta.";
            ToolTipService.SetShowOnDisabled(B("Export"), true);
        }

        void CancelMonitor(bool clear)
        {
            monitorThrottle.Stop();
            nextMonitor = null;
            if (monitorCancel != null) monitorCancel.Cancel();
            if (clear && Window != null)
            {
                var layer = C<Image>("LiveImage");
                layer.Visibility = Visibility.Collapsed;
                layer.Source = null;
            }
        }

        async void StartMonitorRequest()
        {
            if (nextMonitor == null || closed || !monitorReady) return;
            if (runningMonitor != null)
            {
                if (runningMonitor.Displayed) monitorCancel.Cancel();
                return;
            }
            var request = nextMonitor;
            nextMonitor = null;
            runningMonitor = request;
            var owner = monitorCancel = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
            var ct = owner.Token;
            var watch = Stopwatch.StartNew();
            try
            {
                if (request.Playing) request.Position = Math.Max(request.Position, Math.Min(request.Job.TrimEnd, ReadMonitorClock()));
                await Task.Run(() => LiveVideoPreview.Read(request.Job.File, request.Job.OriginalInfo, request.Position,
                    request.Color, request.Width, request.Height, ct, (frame, timestamp) =>
                    {
                        // One dispatcher operation per decoder. Back-pressure keeps at most one bitmap waiting.
                        Window.Dispatcher.InvokeAsync(() =>
                        {
                            if (ct.IsCancellationRequested || closed || showResult || Active != request.Job || Active.FocusRevision != request.FocusRevision) return;
                            var layer = C<Image>("LiveImage");
                            layer.Source = frame;
                            layer.Visibility = Visibility.Visible;
                            request.Displayed = true;
                            if (nextMonitor != null && request.Playing) owner.Cancel();
                        }, DispatcherPriority.Render, ct).Task.GetAwaiter().GetResult();
                    }, request.Playing, request.Playing ? (Func<double>)ReadMonitorClock : null, focus: request.Focus), ct);
            }
            catch (OperationCanceledException) { }
            catch (Exception ex)
            {
                if (!ct.IsCancellationRequested && !closed)
                {
                    Diagnostics.Failure("playback", "preview", ex, new Dictionary<string,object> { { "playing", request.Playing }, { "width", request.Width },
                        { "height", request.Height }, { "position", request.Position } }, watch.Elapsed.TotalMilliseconds);
                    CancelMonitor(true);
                    Status("O monitor não conseguiu mostrar o ajuste. " + ex.Message);
                }
            }
            finally
            {
                runningMonitor = null;
                monitorCancel = null;
                owner.Dispose();
                if (nextMonitor != null && !closed) StartMonitorRequest();
            }
        }
    }
}
