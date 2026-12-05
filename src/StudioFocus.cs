using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace Amk
{
    internal sealed partial class Studio
    {
        enum FocusPick { None, Manual, Track }
        static readonly string[] focusFields = { "Distance", "Strength", "Feather", "X", "Y", "Radius" };
        readonly Dictionary<string, Slider> focusSliders = new Dictionary<string, Slider>();
        bool focusReady, writingFocus, focusAssistant;
        Job focusJob;
        FocusPick focusPick;
        Point focusPointer;
        CancellationTokenSource focusAnalysis;
        double analysisStart, analysisEnd;
        Job analysisJob;
        string focusMessage = "";
        FocusPlot focusGraph;
        DateTime focusPainted;
        static readonly Brush focusModeSelected = new SolidColorBrush(Color.FromRgb(84,40,52));

        internal void InitCameraFocus()
        {
            foreach (string field in focusFields.Concat(new[] { "InAmount", "OutAmount", "InSlope", "OutSlope" }))
            {
                string property = field;
                var slider = C<Slider>("Focus" + property);
                focusSliders.Add(field, slider);
                slider.ValueChanged += delegate { EditFocusValue(property, slider.Value / 100); };
            }
            foreach (bool incoming in new[] { true, false })
            {
                bool side = incoming;
                var menu = C<ComboBox>(side ? "FocusCurveIn" : "FocusCurveOut");
                AddFocusCurve(menu, FocusCurve.Linear, "Linear");
                if (!side) AddFocusCurve(menu, FocusCurve.Hold, "Manter valor");
                AddFocusCurve(menu, FocusCurve.Auto, "Bézier automático");
                AddFocusCurve(menu, FocusCurve.Continuous, "Bézier contínuo");
                AddFocusCurve(menu, FocusCurve.Bezier, "Bézier livre");
                menu.SelectionChanged += delegate { ChangeFocusCurve(side, menu.SelectedItem as ComboBoxItem); };
            }
            var enable = C<CheckBox>("FocusEnabled");
            enable.Click += delegate {
                if (!CanChangeFocus()) return;
                Active.Focus.Enabled = enable.IsChecked == true;
                focusMessage = "";
                FocusChanged(Active);
            };
            B("FocusManualButton").Click += delegate { ShowFocusMode(false); };
            B("FocusAssistantButton").Click += delegate { ShowFocusMode(true); };
            B("FocusPrevKey").Click += delegate { FindFocusKey(-1); };
            B("FocusNextKey").Click += delegate { FindFocusKey(1); };
            B("FocusAddKey").Click += delegate { MarkFocusKey(); };
            B("FocusDeleteKey").Click += delegate { DeleteFocusKey(); };
            B("FocusMoveKey").Click += delegate { MoveFocusKeyFromInput(); };
            B("FocusRecoverGap").Click += delegate {
                if (!CanChangeFocus()) return;
                double t=FocusSourceTime();
                Active.Focus.Gaps.RemoveAll(g=>t>=g.Start && t<g.End);
                FocusChanged(Active); FocusNote("Foco manual reativado.");
            };
            B("FocusEaseIn").Click += delegate { EaseFocusKey(true,false); };
            B("FocusEaseOut").Click += delegate { EaseFocusKey(false,true); };
            B("FocusEaseBoth").Click += delegate { EaseFocusKey(true,true); };
            C<TextBox>("FocusKeyTime").PreviewKeyDown += (s, e) => {
                if (e.Key == Key.Enter) { e.Handled = true; MoveFocusKeyFromInput(); }
            };
            B("FocusPickManual").Click += delegate { BeginFocusPick(FocusPick.Manual); };
            B("FocusPickTrack").Click += delegate { BeginFocusPick(FocusPick.Track); };
            B("FocusCancelPick").Click += delegate { CancelFocusPick(true); };
            B("FocusDetect").Click += async delegate { await TrackFocus("", null, null); };
            B("FocusFollow").Click += async delegate { await FollowFocusInstruction(); };
            C<TextBox>("FocusInstruction").PreviewKeyDown += async (s,e) => {
                if (e.Key == Key.Enter) { e.Handled = true; await FollowFocusInstruction(); }
            };
            B("FocusCancel").Click += delegate { if (focusAnalysis != null) focusAnalysis.Cancel(); };
            var pickSurface = C<Border>("FocusPickSurface");
            pickSurface.MouseLeftButtonDown += async (s,e) => {
                if (focusPick == FocusPick.None || !CanChangeFocus()) return;
                e.Handled = true;
                var source = C<Grid>("FrameSourceLayer");
                var p = e.GetPosition(source);
                if (source.ActualWidth <= 0 || source.ActualHeight <= 0 || p.X < 0 || p.Y < 0 ||
                    p.X > source.ActualWidth || p.Y > source.ActualHeight)
                { FocusNote("Escolha um ponto dentro da imagem do vídeo."); return; }
                focusPointer = new Point(p.X / source.ActualWidth, p.Y / source.ActualHeight);
                await AcceptFocusPick();
            };
            Window.PreviewKeyDown += async (s,e) => {
                if (focusPick == FocusPick.None || !pickSurface.IsVisible) return;
                double step = (Keyboard.Modifiers & ModifierKeys.Shift) == 0 ? .01 : .05;
                switch (e.Key)
                {
                    case Key.Escape: e.Handled = true; CancelFocusPick(true); return;
                    case Key.Enter: if (!pickSurface.IsKeyboardFocused) return; e.Handled = true; await AcceptFocusPick(); return;
                    case Key.Left: if (!pickSurface.IsKeyboardFocused) return; focusPointer.X -= step; break;
                    case Key.Right: if (!pickSurface.IsKeyboardFocused) return; focusPointer.X += step; break;
                    case Key.Up: if (!pickSurface.IsKeyboardFocused) return; focusPointer.Y -= step; break;
                    case Key.Down: if (!pickSurface.IsKeyboardFocused) return; focusPointer.Y += step; break;
                    default: return;
                }
                e.Handled = true;
                focusPointer = new Point(Within(focusPointer.X,0,1), Within(focusPointer.Y,0,1));
                DrawFocusReticle(focusPointer);
            };
            focusGraph = new FocusPlot(this);
            C<Border>("FocusGraphHost").Child = focusGraph;
            B("FocusGraphMode").Click += delegate {
                focusGraph.ShowSpeed = !focusGraph.ShowSpeed;
                B("FocusGraphMode").Content = focusGraph.ShowSpeed ? "Velocidade ⇄" : "Curva de valor ⇄";
                focusGraph.InvalidateVisual();
            };
            C<ComboBox>("FocusProperty").SelectionChanged += delegate { focusGraph.InvalidateVisual(); RefreshFocusEditor(); };
            C<Expander>("FocusKeysPanel").Expanded += delegate { RefreshFocusEditor(); };
            C<Grid>("FrameSourceLayer").SizeChanged += delegate { RefreshFocusEditor(); };
            C<ScrollViewer>("EffectsInspectorScroll").IsVisibleChanged += delegate { RefreshFocusEditor(); };
            C<StackPanel>("FocusPanel").IsVisibleChanged += delegate { RefreshFocusEditor(); };
            Window.Closed += delegate { if (focusAnalysis != null) focusAnalysis.Cancel(); };
            focusReady = true;
            RefreshFocusEditor();
        }

        static void AddFocusCurve(ComboBox menu, FocusCurve curve, string title)
        { menu.Items.Add(new ComboBoxItem { Tag = curve, Content = title }); }

        internal void OpenFocusAssistant(string instruction)
        {
            C<TabItem>("EffectsTab").IsSelected = true;
            C<Expander>("CameraFocusEffect").IsExpanded = true;
            ShowFocusMode(true);
            var field = C<TextBox>("FocusInstruction");
            if (!string.IsNullOrWhiteSpace(instruction)) field.Text = instruction;
            field.BringIntoView();
            field.Focus();
        }

        void ShowFocusMode(bool assistant)
        {
            if (focusAnalysis != null && !assistant) focusAnalysis.Cancel();
            CancelFocusPick(false);
            focusAssistant = assistant;
            focusMessage = "";
            RefreshFocusEditor();
        }

        bool CanChangeFocus()
        { return focusReady && !writingFocus && !busy && !closed && Active != null && Active.OriginalInfo != null && focusAnalysis == null; }

        void FocusNote(string message)
        {
            focusMessage = message;
            RefreshFocusStatus(message);
        }

        void RefreshFocusStatus(string message)
        {
            var status = L("FocusStatus");
            if (status.Text != message) status.Text = message;
            status.Visibility = VisibleWhen(!string.IsNullOrEmpty(message));
        }

        double FocusFrame { get { return 1 / Math.Max(1, Active.OriginalInfo.Fps); } }
        double LastFocusTime { get { return Math.Max(Active.TrimStart, Active.TrimEnd - FocusFrame); } }
        double SnapFocus(double time) { return Within(Math.Round(time / FocusFrame) * FocusFrame, Active.TrimStart, LastFocusTime); }
        FocusKey KeyAtCursor(double time)
        { return Active.Focus.Keys.Where(k=>Math.Abs(k.Time-time)<FocusFrame*.49).OrderBy(k=>Math.Abs(k.Time-time)).FirstOrDefault(); }

        void FreezeFocusFrame()
        {
            UseSourceForEditing();
            if (playingA) InspectOriginal(SnapFocus(FocusSourceTime()));
        }

        FocusKey FullFocusKey(FocusKey key)
        {
            var result = key.Clone();
            if (!key.PositionOnly) return result;
            var lens = Active.Focus.At(key.Time,false);
            result.Distance=lens.Distance; result.Radius=lens.Radius;
            result.Strength=lens.Strength; result.Feather=lens.Feather;
            result.PositionOnly=false;
            return result;
        }

        void UpdateFocusKey(Action<FocusKey> edit, bool position=false)
        {
            if (!CanChangeFocus()) return;
            UseSourceForEditing();
            var f = Active.Focus;
            if (f.Keys.Count == 0) edit(f.Base);
            else
            {
                FreezeFocusFrame();
                double t = SnapFocus(FocusSourceTime());
                var key = KeyAtCursor(t);
                if (key == null) { key = f.At(t,false); key.Time = t; key.PositionOnly=position; }
                else key = position ? key.Clone() : FullFocusKey(key);
                edit(key);
                f.SetKey(key, FocusFrame * .49);
            }
            f.Enabled = true;
            FocusChanged(Active);
        }

        static double ReadFocusValue(FocusKey key, int property)
        {
            switch (property) {
                case 1: return key.Strength;
                case 2: return key.Feather;
                case 3: return key.X;
                case 4: return key.Y;
                case 5: return key.Radius;
                default: return key.Distance;
            }
        }

        static void WriteFocusValue(FocusKey key, int property, double value)
        {
            value = Within(value,0,1);
            switch (property) {
                case 1: key.Strength = value; break;
                case 2: key.Feather = value; break;
                case 3: key.X = value; break;
                case 4: key.Y = value; break;
                case 5: key.Radius = value; break;
                default: key.Distance = value; break;
            }
        }

        static void SetFocusSlope(FocusKey key, bool incoming, double slope)
        {
            slope = Within(slope,-3,3);
            if (incoming) key.InSlope = slope; else key.OutSlope = slope;
            if (key.In == FocusCurve.Continuous && key.Out == FocusCurve.Continuous)
                key.InSlope = key.OutSlope = slope;
        }

        void EditFocusValue(string property, double value)
        {
            if (!CanChangeFocus()) return;
            int index = Array.IndexOf(focusFields, property);
            if (index >= 0) { UpdateFocusKey(k => WriteFocusValue(k, index, value),IsFocusPosition(index)); return; }
            UpdateSelectedFocusKey(k => {
                switch (property) {
                    case "InAmount": k.InHandle = value; break;
                    case "OutAmount": k.OutHandle = value; break;
                case "InSlope": k.SetTangent(C<ComboBox>("FocusProperty").SelectedIndex,true,value); break;
                case "OutSlope": k.SetTangent(C<ComboBox>("FocusProperty").SelectedIndex,false,value); break;
                }
            });
        }

        void UpdateSelectedFocusKey(Action<FocusKey> edit)
        {
            if (!CanChangeFocus()) return;
            double t = SnapFocus(FocusSourceTime());
            var key = KeyAtCursor(t);
            if (key == null) return;
            key = key.Clone();
            FreezeFocusFrame();
            edit(key);
            Active.Focus.SetKey(key, FocusFrame * .49);
            FocusChanged(Active);
        }

        void ChangeFocusCurve(bool incoming, ComboBoxItem item)
        {
            if (item == null || !CanChangeFocus()) return;
            var curve = (FocusCurve)item.Tag;
            bool position=IsFocusPosition(FocusGraphProperty);
            UpdateSelectedFocusKey(k => {
                if (position) { if (incoming) k.PositionIn=curve; else k.PositionOut=curve; }
                else if (incoming) k.In = curve; else k.Out = curve;
                if (curve == FocusCurve.Continuous)
                {
                    if (position) k.PositionIn=k.PositionOut=FocusCurve.Continuous;
                    else k.In = k.Out = FocusCurve.Continuous;
                    if (!position) SetFocusSlope(k,incoming,incoming ? k.InSlope : k.OutSlope);
                }
            });
        }

        void FindFocusKey(int direction)
        {
            if (!CanChangeFocus()) return;
            UseSourceForEditing();
            double t = FocusSourceTime();
            var key = GraphKeys().Where(k => direction * (k.Time - t) > FocusFrame * .49)
                .OrderBy(k => direction * k.Time).FirstOrDefault();
            if (key != null) SeekTimelineMonitor(key.Time);
        }

        void EaseFocusKey(bool incoming, bool outgoing)
        {
            int prop = C<ComboBox>("FocusProperty").SelectedIndex;
            UpdateSelectedFocusKey(key => {
                if (incoming) {
                    if(IsFocusPosition(prop)) key.PositionIn=FocusCurve.Bezier; else key.In=FocusCurve.Bezier;
                    key.InHandle=1.0/3; key.SetTangent(prop,true,0);
                }
                if (outgoing) {
                    if(IsFocusPosition(prop)) key.PositionOut=FocusCurve.Bezier; else key.Out=FocusCurve.Bezier;
                    key.OutHandle=1.0/3; key.SetTangent(prop,false,0);
                }
            });
        }

        IEnumerable<FocusKey> VisibleFocusKeys()
        { return Active.Focus.Keys.Where(k => k.Time >= Active.TrimStart - .000001 && k.Time <= LastFocusTime + .000001); }
        static bool IsFocusPosition(int property) { return property==3 || property==4; }
        int FocusGraphProperty { get { return Math.Max(0,C<ComboBox>("FocusProperty").SelectedIndex); } }
        IEnumerable<FocusKey> GraphKeys()
        { return VisibleFocusKeys().Where(k=>!k.PositionOnly || IsFocusPosition(FocusGraphProperty)); }

        void MarkFocusKey()
        {
            if (!CanChangeFocus()) return;
            FreezeFocusFrame();
            double t = SnapFocus(FocusSourceTime());
            var previous = KeyAtCursor(t);
            if (previous == null || previous.PositionOnly)
            {
                var key = previous==null ? Active.Focus.At(t,false) : FullFocusKey(previous);
                key.Time = t;
                key.PositionOnly=false;
                Active.Focus.SetKey(key, FocusFrame * .49);
            }
            Active.Focus.Enabled = true;
            FocusChanged(Active);
        }

        void DeleteFocusKey()
        {
            if (!CanChangeFocus()) return;
            FreezeFocusFrame();
            var key = KeyAtCursor(SnapFocus(FocusSourceTime()));
            if (key == null) return;
            if (Active.Focus.Keys.Count == 1 || !key.PositionOnly && Active.Focus.Keys.Count(k=>!k.PositionOnly)==1)
                Active.Focus.Base = Active.Focus.At(key.Time,false);
            Active.Focus.RemoveKey(key.Time, FocusFrame * .49);
            FocusChanged(Active);
        }

        void MoveFocusKeyFromInput()
        {
            double time;
            var field = C<TextBox>("FocusKeyTime");
            if (!double.TryParse(field.Text.Trim().Replace(',', '.'),NumberStyles.AllowDecimalPoint,CultureInfo.InvariantCulture,out time))
            { FocusNote("Digite o tempo do keyframe em segundos."); return; }
            if (!CanChangeFocus()) return;
            var key = KeyAtCursor(SnapFocus(FocusSourceTime()));
            if (key == null) return;
            if (time < Active.TrimStart || time > LastFocusTime + .00001)
            { FocusNote("Escolha um quadro dentro do trecho de vídeo."); return; }
            double frameTime = SnapFocus(time);
            if (Active.Focus.Keys.Any(k => k != key && Math.Abs(k.Time - frameTime) < FocusFrame * .49))
            { FocusNote("Já existe um keyframe nesse quadro."); return; }
            C<Border>("FocusGraphHost").Child.Focus();
            MoveFocusKey(key,frameTime,null,0);
        }

        void MoveFocusKey(FocusKey old, double newTime, double? newValue, int property)
        {
            var updated = old.Clone();
            updated.Time = SnapFocus(newTime);
            if (newValue.HasValue) WriteFocusValue(updated,property,newValue.Value);
            Active.Focus.RemoveKey(old.Time, .00001);
            Active.Focus.SetKey(updated, FocusFrame * .49);
            UseSourceForEditing();
            SeekTimelineMonitor(updated.Time);
            FocusChanged(Active);
        }

        void BeginFocusPick(FocusPick mode)
        {
            if (!CanChangeFocus()) return;
            FreezeFocusFrame();
            var current = Active.Focus.At(FocusSourceTime());
            focusPointer = new Point(current.X,current.Y);
            focusPick = mode;
            FocusNote("Aponte no monitor ou use as setas e pressione Enter.");
            RefreshFocusEditor();
            C<Border>("FocusPickSurface").Focus();
        }

        void CancelFocusPick(bool announce)
        {
            if (focusPick == FocusPick.None) return;
            focusPick = FocusPick.None;
            if (announce) FocusNote("Seleção cancelada.");
            RefreshFocusEditor();
        }

        async Task AcceptFocusPick()
        {
            var pick = focusPick;
            var p = focusPointer;
            CancelFocusPick(false);
            if (pick == FocusPick.Track) await TrackFocus(C<TextBox>("FocusInstruction").Text, p.X, p.Y);
            if (pick == FocusPick.Manual)
            {
                UpdateFocusKey(k => { k.X = p.X; k.Y = p.Y; },true);
                FocusNote("Ponto marcado.");
                B("FocusPickManual").Focus();
            }
        }

        async Task FollowFocusInstruction()
        {
            string prompt = C<TextBox>("FocusInstruction").Text.Trim();
            if (prompt.Length == 0) { FocusNote("Descreva uma cor ou região, ou aponte o objeto no vídeo."); return; }
            await TrackFocus(prompt,null,null);
        }

        async Task TrackFocus(string prompt, double? pickedX, double? pickedY)
        {
            if (!CanChangeFocus()) return;
            FreezeFocusFrame();
            CancelFocusPick(false);
            var job = Active;
            double start = job.TrimStart, end = job.TrimEnd, seed = FocusSourceTime();
            int revision = job.FocusRevision;
            var owner = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
            focusAnalysis = owner;
            analysisJob = job;
            analysisStart = start; analysisEnd = end;
            C<ProgressBar>("FocusProgress").Value = 0;
            FocusNote("Analisando movimento…");
            RefreshFocusEditor();
            var reporter = new Progress<double>(value => {
                if (focusAnalysis == owner && !closed) C<ProgressBar>("FocusProgress").Value = Within(value,0,1);
            });
            try
            {
                var result = await Task.Run(() => FocusTracker.Analyze(job.File,job.OriginalInfo,start,end,seed,prompt,
                    pickedX,pickedY,owner.Token,((IProgress<double>)reporter).Report),owner.Token);
                if (closed || busy || owner.IsCancellationRequested || job != Active || job.FocusRevision != revision ||
                    start != job.TrimStart || end != job.TrimEnd)
                {
                    if (!closed && job == Active)
                        FocusNote(owner.IsCancellationRequested && focusAssistant ? "Análise cancelada." : "");
                    return;
                }
                if (result.Points.Count > 0)
                {
                    MergeFocusTrack(result, !string.IsNullOrWhiteSpace(prompt) || pickedX.HasValue);
                    FocusChanged(job);
                }
                if (result.NeedsPick)
                {
                    // Keep the described target in the field and let the operator identify it in this frame.
                    focusAnalysis = null;
                    BeginFocusPick(FocusPick.Track);
                    FocusNote(result.Message + " Use Enter para confirmar pelo teclado.");
                }
                else if (result.Breaks > 0)
                    FocusNote("Rastreamento interrompido após corte ou perda do alvo. Revise os keyframes.");
                else
                    FocusNote("Foco aplicado.");
            }
            catch (OperationCanceledException) { if (!closed && job == Active && focusAssistant) FocusNote("Análise cancelada."); }
            catch (Exception ex)
            {
                if (!closed && job == Active) FocusNote("A análise de movimento falhou. Tente um trecho menor ou indique o ponto manualmente.");
                Diagnostics.Failure("effects","analyze",ex);
            }
            finally
            {
                if (focusAnalysis == owner) focusAnalysis = null;
                owner.Dispose();
                if (!closed) RefreshFocusEditor();
            }
        }

        void MergeFocusTrack(FocusTrackResult result, bool guided)
        {
            var next = Active.Focus.Clone();
            // Replacing tracking within the trim discards its old target and gates, including on a second analysis.
            var gaps = new List<FocusGap>();
            foreach (var gap in next.Gaps)
            {
                if (gap.Start < Active.TrimStart) gaps.Add(new FocusGap { Start=gap.Start, End=Math.Min(gap.End,Active.TrimStart) });
                if (gap.End > Active.TrimEnd) gaps.Add(new FocusGap { Start=Math.Max(gap.Start,Active.TrimEnd), End=gap.End });
            }
            foreach (var gap in result.Gaps) gaps.Add(new FocusGap { Start=gap.Start,End=gap.End });
            next.Gaps.Clear();
            var centers = new SortedDictionary<double,FocusTrackPoint>();
            foreach (var point in result.Points)
            {
                // A measured cut can have a timestamp between two nominal frame ticks on VFR media.
                // Preserve that instant; the export samples the trajectory on each output frame.
                double t = point.CutBefore ? Within(point.Time,Active.TrimStart,LastFocusTime) : SnapFocus(point.Time);
                centers[t] = point;
            }
            var ordered = centers.ToArray();
            double frame = FocusFrame;
            double first = ordered.First().Key, last = ordered.Last().Key;
            if (guided && first > Active.TrimStart + frame/2)
                gaps.Add(new FocusGap { Start=Active.TrimStart,End=first });
            if (guided && last + frame < Active.TrimEnd - .00001)
                gaps.Add(new FocusGap { Start=last+frame,End=Active.TrimEnd });
            next.Gaps.AddRange(gaps.Where(g=>g.End>g.Start).OrderBy(g=>g.Start));
            next.Keys.RemoveAll(k => k.PositionOnly && k.Time >= Active.TrimStart - .000001 && k.Time < Active.TrimEnd);
            var manual = next.Keys.Where(k=>k.Time >= Active.TrimStart-.000001 && k.Time < Active.TrimEnd).ToList();
            var times = new SortedSet<double>(centers.Keys);
            foreach(var key in manual)
            {
                // Preserve the exact time and value of any existing lens key.
                times.RemoveWhere(t=>Math.Abs(t-key.Time)<.00001);
                times.Add(key.Time);
            }
            int index=0;
            foreach(var time in times)
            {
                while(index+1<ordered.Length && ordered[index+1].Key<=time) index++;
                var a=ordered[index];var b=ordered[Math.Min(ordered.Length-1,index+1)];
                var key = manual.FirstOrDefault(k=>Math.Abs(k.Time-time)<.00001);
                var value = key==null ? new FocusKey { Time=time,PositionOnly=true } : key.Clone();
                double f=b.Key<=a.Key || b.Value.CutBefore ? 0 : Within((time-a.Key)/(b.Key-a.Key),0,1);
                value.X=a.Value.X+(b.Value.X-a.Value.X)*f; value.Y=a.Value.Y+(b.Value.Y-a.Value.Y)*f;
                value.PositionIn=FocusCurve.Linear;
                value.PositionOut=b.Value.CutBefore ? FocusCurve.Hold : FocusCurve.Linear;
                value.ClearTangent(3,true);value.ClearTangent(3,false);value.ClearTangent(4,true);value.ClearTangent(4,false);
                next.SetKey(value);
            }
            next.Enabled = true;
            Active.Focus = next;
        }

        void DrawFocusReticle(Point p)
        {
            var source = C<Grid>("FrameSourceLayer");
            var marker = C<Grid>("FocusReticle");
            Canvas.SetLeft(marker, p.X * source.ActualWidth - marker.Width / 2);
            Canvas.SetTop(marker, p.Y * source.ActualHeight - marker.Height / 2);
        }

        static bool HasHandles(FocusCurve mode) { return mode == FocusCurve.Bezier || mode == FocusCurve.Continuous; }
        static Visibility VisibleWhen(bool show) { return show ? Visibility.Visible : Visibility.Collapsed; }
        void SetFocusSlider(string property, double value)
        {
            var slider = focusSliders[property];
            double display = Math.Round(value * 100, 1);
            if (Math.Abs(display - slider.Value) > .0001) slider.Value = display;
            L("Focus" + property + "Value").Text = display.ToString("0.#",FrameCulture) +
                (property.EndsWith("Slope",StringComparison.Ordinal) ? "%/s" : "%");
        }

        internal void RefreshFocusEditor()
        {
            if (!focusReady || writingFocus || closed) return;
            var active = Active;
            bool effectsVisible = C<ScrollViewer>("EffectsInspectorScroll").IsVisible;
            bool visible = C<StackPanel>("FocusPanel").IsVisible;
            bool loaded = active != null && active.OriginalInfo != null && active.TrimEnd > active.TrimStart;
            if (focusAnalysis != null && (!effectsVisible || !loaded || busy || analysisJob != active ||
                active.TrimStart != analysisStart || active.TrimEnd != analysisEnd)) focusAnalysis.Cancel();
            if (focusPick != FocusPick.None && (!visible || !loaded || busy || focusJob != active || showResult))
            {
                focusPick = FocusPick.None;
                focusMessage = "";
            }
            if (active != focusJob) { focusJob = active; focusMessage = ""; C<TextBox>("FocusInstruction").Clear(); }
            C<Border>("FocusPickSurface").Visibility = VisibleWhen(visible && focusPick != FocusPick.None);
            double t = visible && loaded ? FocusSourceTime() : 0;
            bool inGap = visible && loaded && active.Focus.Gaps.Any(g=>g.Start<=t && t<g.End);
            bool reticle = visible && loaded && !showResult && !playingA && (active.Focus.Enabled && !inGap || focusPick != FocusPick.None);
            C<Canvas>("FocusReticleLayer").Visibility = VisibleWhen(reticle);
            if (!visible) return;
            bool editable = loaded && !busy && focusAnalysis == null;
            writingFocus = true;
            try
            {
                bool enabled = loaded && active.Focus.Enabled;
                var toggle = C<CheckBox>("FocusEnabled");
                toggle.IsChecked = enabled;
                toggle.IsEnabled = editable;
                C<StackPanel>("FocusManualPanel").Visibility = VisibleWhen(!focusAssistant);
                C<StackPanel>("FocusAutomaticPanel").Visibility = VisibleWhen(focusAssistant);
                B("FocusManualButton").Background = focusAssistant ? Brushes.Transparent : focusModeSelected;
                B("FocusAssistantButton").Background = focusAssistant ? focusModeSelected : Brushes.Transparent;
                B("FocusCancelPick").Visibility = VisibleWhen(focusPick != FocusPick.None);
                B("FocusRecoverGap").Visibility=VisibleWhen(enabled && inGap && !focusAssistant);
                C<StackPanel>("FocusManualPanel").IsEnabled = editable;
                C<StackPanel>("FocusTrackingStatus").Visibility = VisibleWhen(focusAnalysis != null);
                B("FocusDetect").IsEnabled = B("FocusFollow").IsEnabled = B("FocusPickTrack").IsEnabled = B("FocusSpeak").IsEnabled = editable;
                C<TextBox>("FocusInstruction").IsEnabled = editable;
                RefreshFocusStatus(enabled && inGap && focusMessage.Length == 0 ? "Alvo perdido neste trecho." : focusMessage);
                if (!loaded) return;
                var value = active.Focus.At(t,false);
                if (reticle) DrawFocusReticle(focusPick == FocusPick.None ? new Point(value.X,value.Y) : focusPointer);
                if (focusAssistant) return;
                // Updating hidden graphs and labels at media-frame cadence needlessly competes with preview decoding.
                if ((playingA || playingB) && (DateTime.UtcNow - focusPainted).TotalMilliseconds < 110) return;
                focusPainted = DateTime.UtcNow;
                for (int i = 0; i < focusFields.Length; i++) SetFocusSlider(focusFields[i],ReadFocusValue(value,i));
                var keysPanel = C<Expander>("FocusKeysPanel");
                if (!keysPanel.IsExpanded) return;
                var key = KeyAtCursor(t);
                int prop=FocusGraphProperty;
                if (key != null && key.PositionOnly && !IsFocusPosition(prop)) key=null;
                var presented=GraphKeys().ToList();
                int count = presented.Count;
                int n = key == null ? -1 : active.Focus.Keys.IndexOf(key);
                L("FocusKeySummary").Text = (n >= 0 ? "Keyframe " + (presented.IndexOf(key)+1) + " de " + count : count + (count == 1 ? " keyframe" : " keyframes")) + "   ·   " + Clip.TimeLabel(t) + " s";
                B("FocusAddKey").IsEnabled = key == null;
                B("FocusDeleteKey").IsEnabled = key != null;
                B("FocusPrevKey").IsEnabled = presented.Any(k => k.Time < t - FocusFrame*.49);
                B("FocusNextKey").IsEnabled = presented.Any(k => k.Time > t + FocusFrame*.49);
                C<StackPanel>("FocusKeyOptions").IsEnabled = key != null;
                focusGraph.UpdateRangeLabel();
                var timeBox = C<TextBox>("FocusKeyTime");
                if (!timeBox.IsKeyboardFocused) timeBox.Text = key == null ? "" : key.Time.ToString("0.###",FrameCulture);
                if (key != null)
                {
                    foreach (bool incoming in new[] { true, false })
                    {
                        var combo = C<ComboBox>(incoming ? "FocusCurveIn" : "FocusCurveOut");
                        FocusCurve mode = key.CurveFor(prop,incoming);
                        combo.SelectedItem = combo.Items.Cast<ComboBoxItem>().FirstOrDefault(item => (FocusCurve)item.Tag == mode);
                    }
                    bool hasIn = active.Focus.Neighbor(n,-1,prop)>=0 && HasHandles(key.CurveFor(prop,true));
                    bool hasOut = active.Focus.Neighbor(n,1,prop)>=0 && HasHandles(key.CurveFor(prop,false));
                    C<StackPanel>("FocusInHandles").Visibility = VisibleWhen(hasIn);
                    C<StackPanel>("FocusOutHandles").Visibility = VisibleWhen(hasOut);
                    SetFocusSlider("InAmount",key.InHandle); SetFocusSlider("OutAmount",key.OutHandle);
                    if (hasIn) SetFocusSlider("InSlope",focusGraph.KeySlope(n,-1));
                    if (hasOut) SetFocusSlider("OutSlope",focusGraph.KeySlope(n,1));
                }
                else
                {
                    C<StackPanel>("FocusInHandles").Visibility = C<StackPanel>("FocusOutHandles").Visibility = Visibility.Collapsed;
                }
                focusGraph.InvalidateVisual();
            }
            finally { writingFocus = false; }
        }

        sealed class FocusPlot : FrameworkElement
        {
            readonly Studio editor;
            static readonly Brush accent = new SolidColorBrush(Color.FromRgb(251,187,120));
            static readonly Brush keyBrush = new SolidColorBrush(Color.FromRgb(119,205,206));
            static readonly Pen curve = new Pen(keyBrush,1.7);
            static readonly Pen grid = new Pen(new SolidColorBrush(Color.FromRgb(55,55,65)),1);
            static readonly Pen cursor = new Pen(accent,1);
            static readonly Pen handlePen = new Pen(new SolidColorBrush(Color.FromRgb(170,150,132)),1);
            int draggedHandle;
            double? draggedKey;
            Job plotJob;
            double trimmedIn, trimmedOut, zoom = 1, left;
            internal bool ShowSpeed;
            bool dragging;
            Point down;
            int Property { get { return Math.Max(0,editor.C<ComboBox>("FocusProperty").SelectedIndex); } }
            double First { get { return left; } }
            double Span { get { return Math.Max(editor.FocusFrame,(editor.LastFocusTime-editor.Active.TrimStart)/zoom); } }
            double Right { get { return First + Span; } }
            double W { get { return Math.Max(1,ActualWidth - 20); } }
            double H { get { return Math.Max(1,ActualHeight - 18); } }
            double Seconds(double x) { return First + (x-10)/W * Span; }
            double Value(double y) { return 1 - (y-9)/H; }
            Point At(double time, double value) { return new Point(10+(time-First)/Span*W,9+(1-value)*H); }
            double KeyValue(FocusKey key) { return ReadFocusValue(key,Property); }
            Point At(FocusKey key) { return At(key.Time,KeyValue(key)); }
            internal double KeySlope(int index, int side)
            {
                var effect = editor.Active.Focus;
                var key = effect.Keys[index];
                var other = effect.Keys[effect.Neighbor(index,side,Property)];
                return effect.Slope(index,side < 0,(KeyValue(other)-KeyValue(key))/(other.Time-key.Time),KeyValue,Property);
            }
            public FocusPlot(Studio owner)
            {
                editor = owner;
                Focusable = true;
                ClipToBounds = true;
                Cursor = Cursors.Cross;
                ToolTip = "Arraste um ponto para mover o keyframe. Ctrl + roda amplia o gráfico. Ctrl + 0 restaura a escala.";
                AutomationProperties.SetName(this,"Gráfico de keyframes de foco");
                AutomationProperties.SetHelpText(this,"Setas movem um quadro. Shift e setas percorrem as marcas. Enter adiciona uma marca. Delete exclui.");
            }

            void Range()
            {
                var job = editor.Active;
                if (plotJob != job || trimmedIn != job.TrimStart || trimmedOut != job.TrimEnd)
                {
                    zoom = 1;
                    left = trimmedIn = job.TrimStart;
                    trimmedOut = job.TrimEnd;
                    plotJob = job;
                }
                left = Within(left,job.TrimStart,Math.Max(job.TrimStart,editor.LastFocusTime - Span));
            }

            bool Handle(FocusKey key, int side, out Point position)
            {
                position = new Point();
                var effect = editor.Active.Focus;
                int i = effect.Keys.IndexOf(key);
                if(i<0 || key.PositionOnly && !IsFocusPosition(Property)) return false;
                int j=effect.Neighbor(i,side,Property);
                if (j < 0 || !HasHandles(key.CurveFor(Property,side<0))) return false;
                var other = effect.Keys[j];
                double dt = other.Time-key.Time;
                if (dt == 0) return false;
                double influence = side < 0 ? key.InHandle : key.OutHandle;
                double slope = KeySlope(i,side);
                position = At(key.Time+influence*dt, KeyValue(key)+dt*influence*slope);
                return true;
            }

            protected override void OnRender(DrawingContext dc)
            {
                base.OnRender(dc);
                dc.DrawRectangle(Brushes.Transparent,IsKeyboardFocused ? cursor : null,new Rect(1,1,Math.Max(0,ActualWidth-2),Math.Max(0,ActualHeight-2)));
                var job = editor.Active;
                if (job == null || job.OriginalInfo == null || W < 2 || H < 2) return;
                Range();
                for(int n=0; n<=4; n++)
                {
                    double x = 10 + W*n/4, y = 9 + H*n/4;
                    dc.DrawLine(grid,new Point(x,9),new Point(x,9+H));
                    dc.DrawLine(grid,new Point(10,y),new Point(10+W,y));
                }
                var effect = job.Focus;
                if (ShowSpeed) { DrawSpeed(dc,effect); return; }
                var geom = new StreamGeometry();
                using (var line = geom.Open())
                {
                    line.BeginFigure(At(First,KeyValue(effect.At(First))),false,false);
                    // Include both sides of every key to draw even one-frame holds accurately.
                    var samples = new SortedSet<double>();
                    int count = Math.Max(40,Math.Min(200,(int)(W/2)));
                    for(int i=1; i<=count; i++) samples.Add(First + Span*i/count);
                    foreach (var k in effect.Keys.Where(k => k.Time > First && k.Time <= Right))
                    { samples.Add(Math.Max(First,k.Time-.000001)); samples.Add(k.Time); }
                    foreach (double t in samples) line.LineTo(At(t,KeyValue(effect.At(t))),true,false);
                }
                geom.Freeze();
                dc.DrawGeometry(null,curve,geom);
                double now = editor.FocusSourceTime();
                var play = At(now,0);
                if (now >= First && now <= Right) dc.DrawLine(cursor,new Point(play.X,3),new Point(play.X,ActualHeight-3));
                var current = editor.KeyAtCursor(editor.SnapFocus(now));
                if (current != null)
                {
                    foreach (int side in new[] { -1,1 })
                    {
                        Point p;
                        if (!Handle(current,side,out p)) continue;
                        dc.DrawLine(handlePen,At(current),p);
                        dc.DrawEllipse(accent,null,p,3,3);
                    }
                }
                foreach (var k in editor.GraphKeys().Where(k => k.Time >= First-.000001 && k.Time <= Right+.000001))
                {
                    Point p = At(k);
                    var brush = k == current ? accent : keyBrush;
                    if (k.CurveFor(Property,false) == FocusCurve.Hold) dc.DrawRectangle(brush,null,new Rect(p.X-3,p.Y-3,6,6));
                    else if (k.CurveFor(Property,true) != FocusCurve.Linear || k.CurveFor(Property,false) != FocusCurve.Linear) dc.DrawEllipse(brush,null,p,4,4);
                    else
                    {
                        dc.PushTransform(new RotateTransform(45,p.X,p.Y));
                        dc.DrawRectangle(brush,null,new Rect(p.X-3,p.Y-3,6,6)); dc.Pop();
                    }
                }
            }

            // A hold changes instantaneously at its next key. Show a cut marker there, rather than inventing a finite speed.
            void DrawSpeed(DrawingContext dc, CameraFocus effect)
            {
                int segments = Math.Max(48,Math.Min(240,(int)W));
                var times = new SortedSet<double>(Enumerable.Range(0,segments+1).Select(i=>First+Span*i/segments));
                var keys=effect.Keys.Where(k=>!k.PositionOnly || IsFocusPosition(Property)).ToList();
                foreach (var k in keys.Where(k=>k.Time>=First && k.Time<=Right))
                { times.Add(k.Time); if(k.Time>First+.00004) times.Add(k.Time-.00004); }
                var samples = new List<Point>(times.Count);
                int next = 0;
                double maximum = .01;
                foreach (double time in times)
                {
                    while (next<keys.Count && keys[next].Time<=time) next++;
                    double speed = 0;
                    if (next>0 && next<keys.Count && keys[next-1].CurveFor(Property,false)!=FocusCurve.Hold)
                    {
                        double step = Math.Min(.00001,(keys[next].Time-time)/2);
                        if (step>1e-10) speed = Math.Abs((KeyValue(effect.At(time+step))-KeyValue(effect.At(time)))/step);
                    }
                    maximum=Math.Max(maximum,speed); samples.Add(new Point(time,speed));
                }
                var path=new StreamGeometry();
                using(var line=path.Open()) {
                    line.BeginFigure(At(samples[0].X,samples[0].Y/maximum),false,false);
                    foreach(var sample in samples.Skip(1)) line.LineTo(At(sample.X,sample.Y/maximum),true,false);
                }
                path.Freeze(); dc.DrawGeometry(null,curve,path);
                double now=editor.FocusSourceTime();
                var activeKey=editor.KeyAtCursor(editor.SnapFocus(now));
                foreach(var k in keys.Where(k=>k.Time>=First && k.Time<=Right))
                {
                    var p=At(k.Time,0);
                    dc.DrawLine(k==activeKey ? cursor : grid,new Point(p.X,9),p);
                    dc.DrawEllipse(k==activeKey ? accent : keyBrush,null,p,3.5,3.5);
                }
                if(now>=First && now<=Right) {
                    double x=At(now,0).X; dc.DrawLine(cursor,new Point(x,3),new Point(x,ActualHeight-3));
                }
                var label=new FormattedText((maximum*100).ToString("0.#",FrameCulture)+" %/s",
                    FrameCulture,FlowDirection.LeftToRight,new Typeface("Segoe UI"),10,Brushes.White,VisualTreeHelper.GetDpi(this).PixelsPerDip);
                dc.DrawText(label,new Point(12,2));
            }

            protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
            {
                base.OnMouseLeftButtonDown(e);
                if (!editor.CanChangeFocus()) return;
                Focus(); editor.FreezeFocusFrame(); Range();
                down = e.GetPosition(this);
                var effect = editor.Active.Focus;
                var current = editor.KeyAtCursor(editor.SnapFocus(editor.FocusSourceTime()));
                draggedHandle = 0; draggedKey = null; dragging = false;
                if (current != null && !ShowSpeed)
                    foreach (int side in new[] { -1,1 }) {
                        Point p;
                        if (Handle(current,side,out p) && (p-down).Length < 7) { draggedKey = current.Time; draggedHandle = side; break; }
                    }
                if (!draggedKey.HasValue)
                {
                    Func<FocusKey,double> hit = k => ShowSpeed ? Math.Abs(At(k).X-down.X) : (At(k)-down).Length;
                    var nearby = editor.GraphKeys().Where(k=>k.Time >= First && k.Time <= Right).OrderBy(hit).FirstOrDefault();
                    if (nearby != null && hit(nearby) <= 9)
                    { draggedKey = nearby.Time; editor.SeekTimelineMonitor(nearby.Time); }
                    else
                    {
                        editor.SeekTimelineMonitor(editor.SnapFocus(Seconds(down.X)));
                        if (e.ClickCount == 2) editor.MarkFocusKey();
                    }
                }
                if (draggedKey.HasValue) CaptureMouse();
                e.Handled = true;
            }

            protected override void OnMouseMove(MouseEventArgs e)
            {
                base.OnMouseMove(e);
                if (!IsMouseCaptured || !draggedKey.HasValue || !editor.CanChangeFocus() || editor.Active != plotJob) return;
                var p = e.GetPosition(this);
                if (!dragging && (p - down).Length < 3) return;
                dragging = true;
                var effect = editor.Active.Focus;
                var key = effect.Keys.FirstOrDefault(k=>Math.Abs(k.Time - draggedKey.Value)<.00001);
                if (key == null) return;
                int i = effect.Keys.IndexOf(key);
                if (draggedHandle == 0)
                {
                    double earliest = i > 0 ? Math.Max(editor.Active.TrimStart,effect.Keys[i-1].Time + editor.FocusFrame) : editor.Active.TrimStart;
                    double latest = i+1 < effect.Keys.Count ? Math.Min(editor.LastFocusTime,effect.Keys[i+1].Time-editor.FocusFrame) : editor.LastFocusTime;
                    if (earliest > latest) return;
                    double t = editor.SnapFocus(Within(Seconds(p.X),earliest,latest));
                    editor.MoveFocusKey(key,t,ShowSpeed ? (double?)null : Value(p.Y),Property);
                    draggedKey = t;
                }
                else
                {
                    int j = effect.Neighbor(i,draggedHandle,Property);
                    if (j < 0 || j >= effect.Keys.Count) return;
                    var other = effect.Keys[j];
                    double dt = other.Time - key.Time;
                    double influence = Within((Seconds(p.X)-key.Time)/dt,.01,.99);
                    double slope = (Value(p.Y)-KeyValue(key))/(dt*influence);
                    editor.UpdateSelectedFocusKey(k => {
                        if (draggedHandle < 0) k.InHandle = influence; else k.OutHandle = influence;
                        k.SetTangent(Property,draggedHandle<0,slope);
                    });
                }
            }

            protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
            { if (IsMouseCaptured) { ReleaseMouseCapture(); e.Handled=true; } base.OnMouseLeftButtonUp(e); }
            protected override void OnLostMouseCapture(MouseEventArgs e)
            { draggedKey=null; draggedHandle=0; dragging=false; base.OnLostMouseCapture(e); }

            protected override void OnPreviewMouseWheel(MouseWheelEventArgs e)
            {
                if (Keyboard.Modifiers != ModifierKeys.Control || !editor.CanChangeFocus()) { base.OnPreviewMouseWheel(e); return; }
                Range();
                double x = Within((e.GetPosition(this).X-10)/W,0,1), anchor = First + Span*x;
                zoom = Within(zoom * Math.Pow(1.25,e.Delta/120.0),1,128);
                left = anchor - Span*x; Range();
                UpdateRangeLabel(); InvalidateVisual(); e.Handled=true;
            }
            internal void UpdateRangeLabel()
            {
                if (editor.Active == null || editor.Active.OriginalInfo == null) return;
                Range();
                editor.L("FocusGraphTimes").Text = Amk.Clip.TimeLabel(First) + "  —  " + Amk.Clip.TimeLabel(Right) + " s";
            }
            protected override void OnPreviewKeyDown(KeyEventArgs e)
            {
                if (!editor.CanChangeFocus()) {base.OnPreviewKeyDown(e); return;}
                switch(e.Key)
                {
                    case Key.Left:
                    case Key.Right:
                        int direction = e.Key==Key.Left ? -1 : 1;
                        if (Keyboard.Modifiers == ModifierKeys.Shift) editor.FindFocusKey(direction);
                        else if (Keyboard.Modifiers == ModifierKeys.None) { editor.UseSourceForEditing(); editor.MovePreview(direction,true); }
                        else return;
                        break;
                    case Key.Enter: editor.MarkFocusKey(); break;
                    case Key.Delete: editor.DeleteFocusKey(); break;
                    case Key.D0:
                    case Key.NumPad0:
                        if (Keyboard.Modifiers != ModifierKeys.Control) return;
                        zoom=1; left=editor.Active.TrimStart; UpdateRangeLabel(); InvalidateVisual(); break;
                    default: base.OnPreviewKeyDown(e); return;
                }
                e.Handled=true;
            }
        }
    }
}
