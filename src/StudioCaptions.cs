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
        Job captionJob;
        List<CaptionCue> displayedCaptions;
        CaptionOverlay captionOverlay;
        internal CaptionCue SelectedCaption { get; private set; }
        bool writingCaptions, newCaption, captionFrameClock, generatingCaptions, captionSetup;
        string captionMessage;

        bool ReadyForCaptions { get { return !busy && !closed && Active != null && Active.OriginalInfo != null; } }
        bool AllCaptions { get { return C<ComboBox>("CaptionScope").SelectedIndex == 1; } }
        bool CaptionTool { get { return C<TabItem>("CaptionsTab").IsSelected; } }

        void InitCaptions()
        {
            var font = C<ComboBox>("CaptionFont");
            foreach (string family in Captions.Fonts)
                font.Items.Add(new ComboBoxItem { Content = family, FontFamily = new FontFamily(family) });
            font.SelectionChanged += delegate {
                var item = font.SelectedItem as ComboBoxItem;
                if (!writingCaptions && item != null) StyleCaptions(AllCaptions, item.Content as string, null, null, null);
            };
            C<Slider>("CaptionSize").ValueChanged += (s,e) => {
                if (!writingCaptions) StyleCaptions(AllCaptions, null, e.NewValue, null, null);
            };
            B("CaptionTop").Click += delegate { StyleCaptions(AllCaptions, null, null, .5, .17); };
            B("CaptionMiddle").Click += delegate { StyleCaptions(AllCaptions, null, null, .5, .5); };
            B("CaptionBottom").Click += delegate { StyleCaptions(AllCaptions, null, null, .5, .83); };
            B("CaptionGenerate").Click += async delegate { await GenerateCaptions(); };
            B("CaptionInstall").Click += async delegate { await RunCaptionTranscription(true); };
            B("CaptionLater").Click += delegate { captionSetup = false; CaptionNote("Você pode gerar legendas depois."); RefreshCaptionEditor(); };
            B("CaptionCancel").Click += delegate {
                if (generatingCaptions && operation != null) { operation.Cancel(); CaptionNote("Cancelando…"); }
            };
            B("CaptionNew").Click += delegate { BeginManualCaption(); };
            B("CaptionSave").Click += delegate { SaveCaptionEntry(); };
            B("CaptionDiscard").Click += delegate { newCaption = false; LoadCaptionEntry(); RefreshCaptionEditor(); };
            B("CaptionRemove").Click += delegate { RemoveCaption(); };
            C<TextBox>("CaptionWords").PreviewKeyDown += (s,e) => {
                if (Keyboard.Modifiers == ModifierKeys.Control && e.Key == Key.Enter)
                { e.Handled = true; SaveCaptionEntry(); }
            };
            var list = C<ComboBox>("CaptionList");
            list.SelectionChanged += delegate {
                var item = list.SelectedItem as ComboBoxItem;
                if (writingCaptions || item == null || !ReadyForCaptions) return;
                SelectCaption(item.Tag as CaptionCue, true);
            };
            captionOverlay = new CaptionOverlay(this);
            C<Border>("CaptionOverlayHost").Child = captionOverlay;
            var tabs = C<TabControl>("EditTabs");
            tabs.SelectionChanged += (s,e) => {
                if (e.OriginalSource == tabs) RefreshCaptionEditor();
            };
            Window.Closed += delegate { SetCaptionClock(false); };
            Window.PreviewKeyDown += (s,e) => {
                if (captionOverlay.IsKeyboardFocused && !e.Handled && captionOverlay.MoveByKey(e.Key, Keyboard.Modifiers))
                    e.Handled = true;
            };
            RefreshCaptionEditor();
        }

        void CaptionNote(string message)
        {
            captionMessage = message;
            L("CaptionStatus").Text = message;
            Status(message);
        }

        void SetCaptionClock(bool run)
        {
            if (run == captionFrameClock) return;
            captionFrameClock = run;
            if (run) CompositionTarget.Rendering += CaptionFrame;
            else CompositionTarget.Rendering -= CaptionFrame;
        }

        void CaptionFrame(object sender, EventArgs args)
        {
            if (closed || !playingA || showResult || Active == null) { SetCaptionClock(false); return; }
            captionOverlay.At(MonitorPosition(Active));
        }

        internal void RefreshCaptionEditor()
        {
            if (captionOverlay == null || closed) return;
            if (captionJob != Active || displayedCaptions != (Active == null ? null : Active.Captions))
            {
                captionJob = Active;
                displayedCaptions = Active == null ? null : Active.Captions;
                captionMessage = null;
                newCaption = captionSetup = false;
                SelectedCaption = Active == null ? null : Active.Captions.OrderBy(c => c.Start).FirstOrDefault();
                RebuildCaptionList();
                LoadCaptionEntry();
                captionOverlay.Reset();
            }
            bool loaded = Active != null && Active.OriginalInfo != null;
            bool editable = loaded && !busy;
            bool hasCues = loaded && Active.Captions.Count != 0;
            bool hasAudio = loaded && !string.IsNullOrEmpty(Active.OriginalInfo.Aud);
            bool manualEntry = newCaption || SelectedCaption != null;
            bool seeing = loaded && !showResult && hasCues;
            var host = C<Border>("CaptionOverlayHost");
            host.IsHitTestVisible = seeing && CaptionTool && editable;
            host.Visibility = VisibleWhen(seeing);
            captionOverlay.Focusable = host.IsHitTestVisible;
            SetCaptionClock(seeing && playingA && !closed);
            if (seeing) captionOverlay.At(MonitorPosition(Active));
            if (!CaptionTool) return;
            B("CaptionAddVideo").Visibility = VisibleWhen(Active == null);
            B("CaptionAddVideo").IsEnabled = !busy;
            C<ComboBox>("CaptionLanguage").IsEnabled = editable;
            B("CaptionNew").IsEnabled = editable;
            B("CaptionGenerate").IsEnabled = editable && hasAudio && !captionSetup;
            B("CaptionCancel").Visibility = VisibleWhen(generatingCaptions);
            var setup = C<StackPanel>("CaptionInstallPanel");
            setup.Visibility = VisibleWhen(captionSetup && editable);
            C<ComboBox>("CaptionList").Visibility = VisibleWhen(hasCues);
            C<ComboBox>("CaptionList").IsEnabled = editable;
            var entry = C<StackPanel>("CaptionEntry");
            entry.Visibility = VisibleWhen(manualEntry);
            entry.IsEnabled = editable;
            B("CaptionRemove").Visibility = VisibleWhen(SelectedCaption != null && !newCaption);
            B("CaptionDiscard").Visibility = VisibleWhen(newCaption);
            B("CaptionSave").Content = newCaption ? "Adicionar legenda" : "Salvar texto e tempo";
            C<Expander>("CaptionAppearance").Visibility = VisibleWhen(hasCues && !newCaption);
            C<Expander>("CaptionAppearance").IsEnabled = editable;
            L("CaptionStatus").Text = captionMessage ?? (!loaded ? "Adicione um vídeo para começar." :
                !hasAudio ? "Este vídeo não tem faixa de áudio. Você pode adicionar uma legenda manual." :
                !hasCues ? "A voz do trecho selecionado será transcrita neste computador." :
                Active.Captions.Count + (Active.Captions.Count == 1 ? " legenda neste vídeo." : " legendas neste vídeo."));
        }

        void RebuildCaptionList()
        {
            var list = C<ComboBox>("CaptionList");
            writingCaptions = true;
            try
            {
                list.Items.Clear();
                if (Active == null) return;
                foreach (var cue in Active.Captions.OrderBy(c => c.Start))
                {
                    string words = cue.Text.Replace("\r", " ").Replace("\n", " ");
                    if (words.Length > 58) words = words.Substring(0,55) + "…";
                    var item = new ComboBoxItem { Content = Clip.TimeLabel(cue.Start) + "   " + words, Tag = cue };
                    list.Items.Add(item);
                    if (cue == SelectedCaption) list.SelectedItem = item;
                }
            }
            finally { writingCaptions = false; }
        }

        void LoadCaptionEntry()
        {
            if (newCaption) return;
            var cue = SelectedCaption;
            C<TextBox>("CaptionWords").Text = cue == null ? "" : cue.Text;
            C<TextBox>("CaptionFrom").Text = cue == null ? "" : CaptionSeconds(cue.Start);
            C<TextBox>("CaptionUntil").Text = cue == null ? "" : CaptionSeconds(cue.End);
            UpdateCaptionStyleControls();
        }

        static string CaptionSeconds(double value) { return value.ToString("0.###", FrameCulture); }

        void UpdateCaptionStyleControls()
        {
            var cue = SelectedCaption;
            if (cue == null) return;
            writingCaptions = true;
            try
            {
                var font = C<ComboBox>("CaptionFont");
                font.SelectedItem = font.Items.Cast<ComboBoxItem>().FirstOrDefault(i => (string)i.Content == cue.Font);
                C<Slider>("CaptionSize").Value = cue.Size;
                L("CaptionSizeValue").Text = cue.Size.ToString("0.#", FrameCulture) + "%";
            }
            finally { writingCaptions = false; }
        }

        void SelectCaption(CaptionCue cue, bool seek)
        {
            if (!ReadyForCaptions || cue == null || !Active.Captions.Contains(cue)) return;
            newCaption = false;
            SelectedCaption = cue;
            var list = C<ComboBox>("CaptionList");
            writingCaptions = true;
            try { list.SelectedItem = list.Items.Cast<ComboBoxItem>().FirstOrDefault(i => i.Tag == cue); }
            finally { writingCaptions = false; }
            LoadCaptionEntry();
            if (seek)
            {
                UseSourceForEditing();
                if (cue.End > Active.TrimStart && cue.Start < Active.TrimEnd)
                    SeekTimelineMonitor(Math.Max(Active.TrimStart, cue.Start));
                else CaptionNote("Esta legenda está fora do trecho selecionado do vídeo.");
            }
            captionOverlay.Reset();
            RefreshCaptionEditor();
        }

        void BeginManualCaption()
        {
            if (!ReadyForCaptions) return;
            UseSourceForEditing();
            newCaption = true;
            double start = Within(MonitorPosition(Active), Active.TrimStart, Math.Max(Active.TrimStart, Active.TrimEnd - MonitorFrameDuration(Active)));
            var words = C<TextBox>("CaptionWords");
            words.Text = "";
            C<TextBox>("CaptionFrom").Text = CaptionSeconds(start);
            C<TextBox>("CaptionUntil").Text = CaptionSeconds(Math.Min(start + 2, Active.TrimEnd));
            RefreshCaptionEditor();
            words.BringIntoView();
            words.Focus();
        }

        internal bool AddCaptionAtCursor(string text)
        {
            if (!ReadyForCaptions || string.IsNullOrWhiteSpace(text) || text.Trim().Length > 400) return false;
            BeginManualCaption();
            C<TextBox>("CaptionWords").Text = text.Trim();
            return SaveCaptionEntry();
        }

        static bool ReadCaptionSeconds(string text, out double value)
        {
            return double.TryParse(text.Trim().Replace(',', '.'), NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out value) &&
                !double.IsNaN(value) && !double.IsInfinity(value);
        }

        bool SaveCaptionEntry()
        {
            if (!ReadyForCaptions || (!newCaption && SelectedCaption == null)) return false;
            string text = C<TextBox>("CaptionWords").Text.Trim();
            double from, until;
            if (text.Length == 0) { CaptionNote("Digite o texto da legenda."); return false; }
            if (!ReadCaptionSeconds(C<TextBox>("CaptionFrom").Text, out from) ||
                !ReadCaptionSeconds(C<TextBox>("CaptionUntil").Text, out until) ||
                from < 0 || until <= from || until > Active.OriginalInfo.Duration + .00051)
            { CaptionNote("Use tempos em segundos dentro do vídeo, com o fim depois do início."); return false; }
            until = Math.Min(until, Active.OriginalInfo.Duration);
            UseSourceForEditing();
            var cue = newCaption ? new CaptionCue() : SelectedCaption;
            if (newCaption) Active.Captions.Add(cue);
            else if (cue.Automatic && (text != cue.Text || Math.Abs(from-cue.Start) > .00051 || Math.Abs(until-cue.End) > .00051))
                cue.ReviewedSpeech = true;
            cue.Text = text;
            cue.Start = from;
            cue.End = until;
            SelectedCaption = cue;
            newCaption = false;
            RebuildCaptionList();
            LoadCaptionEntry();
            CaptionChanged();
            if (from < Active.TrimEnd && until > Active.TrimStart) SeekTimelineMonitor(Math.Max(from, Active.TrimStart));
            CaptionNote("Legenda salva.");
            return true;
        }

        void RemoveCaption()
        {
            if (!ReadyForCaptions || SelectedCaption == null || newCaption) return;
            UseSourceForEditing();
            var remaining = Active.Captions;
            int index = remaining.IndexOf(SelectedCaption);
            if (index < 0) return;
            remaining.RemoveAt(index);
            SelectedCaption = remaining.Count == 0 ? null : remaining[Math.Min(index, remaining.Count-1)];
            RebuildCaptionList();
            LoadCaptionEntry();
            CaptionChanged();
            CaptionNote("Legenda excluída.");
        }

        internal bool StyleCaptions(bool all, string font, double? size, double? x, double? y)
        {
            if (!ReadyForCaptions || Active.Captions.Count == 0 || (!all && SelectedCaption == null)) return false;
            if (font != null && !Captions.Fonts.Contains(font)) return false;
            if ((size.HasValue && !(size >= Captions.MinSize && size <= Captions.MaxSize)) ||
                (x.HasValue && !(x >= 0 && x <= 1)) || (y.HasValue && !(y >= 0 && y <= 1))) return false;
            UseSourceForEditing();
            foreach (var cue in Active.Captions)
            {
                if (!all && cue != SelectedCaption) continue;
                if (font != null) cue.Font = font;
                if (size.HasValue) cue.Size = size.Value;
                if (x.HasValue) cue.X = x.Value;
                if (y.HasValue) cue.Y = y.Value;
            }
            UpdateCaptionStyleControls();
            CaptionChanged();
            return true;
        }

        void CaptionChanged()
        {
            captionOverlay.Reset();
            CaptionEdited(Active);
            UpdateTracks();
            RefreshCaptionEditor();
        }

        internal async Task GenerateCaptions()
        {
            if (!ReadyForCaptions) return;
            C<TabItem>("CaptionsTab").IsSelected = true;
            if (string.IsNullOrEmpty(Active.OriginalInfo.Aud))
            { CaptionNote("Este vídeo não tem uma faixa de áudio para transcrever."); return; }
            if (!CaptionTranscriber.IsInstalled)
            {
                captionSetup = true;
                RefreshCaptionEditor();
                B("CaptionInstall").BringIntoView();
                B("CaptionInstall").Focus();
                return;
            }
            await RunCaptionTranscription(false);
        }

        async Task RunCaptionTranscription(bool install)
        {
            if (!ReadyForCaptions || generatingCaptions) return;
            var job = Active;
            double start = job.TrimStart, end = job.TrimEnd;
            var selectedLanguage = C<ComboBox>("CaptionLanguage").SelectedItem as ComboBoxItem;
            string language = selectedLanguage == null ? "pt" : (string)selectedLanguage.Tag;
            captionSetup = false;
            generatingCaptions = true;
            Begin("Preparando reconhecimento de fala…", "captions");
            var token = operation.Token;
            Action<string> progress = message => Window.Dispatcher.BeginInvoke(new Action(() => {
                if (generatingCaptions && !token.IsCancellationRequested && !closed) CaptionNote(message);
            }));
            try
            {
                var results = await Task.Run(() => {
                    if (install) CaptionTranscriber.Install(token, progress);
                    return CaptionTranscriber.Transcribe(job.File,start,end,language,token,progress);
                }, token);
                token.ThrowIfCancellationRequested();
                if (Active != job || closed) return;
                if (results.Count == 0) { CaptionNote("Nenhuma fala reconhecida neste trecho. As legendas existentes foram conservadas."); return; }
                int inserted = MergeSpeech(job.Captions, results, start, end);
                if (SelectedCaption == null || !job.Captions.Contains(SelectedCaption))
                    SelectedCaption = job.Captions.OrderBy(c => c.Start).FirstOrDefault();
                newCaption = false;
                RebuildCaptionList();
                LoadCaptionEntry();
                CaptionChanged();
                CaptionNote(inserted == 0 ? "As falas deste trecho já têm legendas revisadas." :
                    inserted + (inserted == 1 ? " legenda gerada. Confira o texto e os tempos." : " legendas geradas. Confira o texto e os tempos."));
            }
            catch (OperationCanceledException) { CaptionNote("Transcrição cancelada. As legendas anteriores foram conservadas."); }
            catch (Exception ex)
            {
                Diagnostics.Failure("captions","transcribe",ex);
                CaptionNote("Falha no reconhecimento de fala. " + ex.Message);
            }
            finally
            {
                generatingCaptions = false;
                End();
                RefreshCaptionEditor();
            }
        }

        internal static int MergeSpeech(List<CaptionCue> cues, List<CaptionCue> recognized, double start, double end)
        {
            // Keep authored text, reviewed speech and the portions outside this trim untouched.
            var previous = cues.Where(c => c.Automatic && !c.ReviewedSpeech && c.Start < end && c.End > start).ToList();
            var reviewed = cues.Where(c => c.ReviewedSpeech).ToList();
            foreach (var old in previous) cues.Remove(old);
            foreach (var old in previous)
            {
                if (old.Start < start) cues.Add(CaptionPart(old, old.Start, start));
                if (old.End > end) cues.Add(CaptionPart(old, end, old.End));
            }
            int count = 0;
            foreach (var cue in recognized)
            {
                cue.Start = Math.Max(start, cue.Start);
                cue.End = Math.Min(end, cue.End);
                if (cue.End <= cue.Start || string.IsNullOrWhiteSpace(cue.Text) ||
                    reviewed.Any(c => c.Start < cue.End && c.End > cue.Start)) continue;
                var styled = previous.OrderByDescending(c => Math.Min(c.End,cue.End) - Math.Max(c.Start,cue.Start)).FirstOrDefault();
                if (styled != null && styled.Start < cue.End && styled.End > cue.Start)
                { cue.Font = styled.Font; cue.Size = styled.Size; cue.X = styled.X; cue.Y = styled.Y; }
                cue.Automatic = true;
                cues.Add(cue);
                count++;
            }
            return count;
        }

        static CaptionCue CaptionPart(CaptionCue original, double start, double end)
        {
            return new CaptionCue { Start = start, End = end, Text = original.Text, Font = original.Font,
                X = original.X, Y = original.Y, Size = original.Size, Automatic = true };
        }

        sealed class CaptionOverlay : FrameworkElement
        {
            readonly Studio studio;
            double time, from = double.NaN, until;
            Point dragOffset;
            CaptionCue dragging;

            internal CaptionOverlay(Studio owner)
            {
                studio = owner;
                Cursor = Cursors.SizeAll;
                AutomationProperties.SetName(this, "Posicionar legenda no monitor");
                AutomationProperties.SetHelpText(this, "Arraste o texto ou use as setas. Shift move mais rápido.");
            }
            internal void Reset() { from = double.NaN; InvalidateVisual(); }
            internal void At(double at)
            {
                time = at;
                if (time >= from && time < until) return;
                from = double.NegativeInfinity; until = double.PositiveInfinity;
                if (studio.Active != null) foreach (var cue in studio.Active.Captions)
                {
                    if (cue.Start <= time) from = Math.Max(from,cue.Start); else until = Math.Min(until,cue.Start);
                    if (cue.End <= time) from = Math.Max(from,cue.End); else until = Math.Min(until,cue.End);
                }
                InvalidateVisual();
            }
            protected override void OnRender(DrawingContext dc)
            {
                if (studio.Active == null || studio.showResult || ActualWidth <= 0 || ActualHeight <= 0) return;
                Captions.Draw(dc, studio.Active.Captions, time, ActualWidth, ActualHeight);
                var cue = studio.SelectedCaption;
                if (IsKeyboardFocused && cue != null && cue.Start <= time && time < cue.End)
                    dc.DrawRectangle(null,new Pen(Brushes.White,1) { DashStyle=DashStyles.Dot },Captions.Bounds(cue,ActualWidth,ActualHeight));
            }
            CaptionCue Hit(Point point)
            {
                if (studio.Active == null || !studio.CaptionTool) return null;
                return studio.Active.Captions.LastOrDefault(c => c.Start <= time && time < c.End &&
                    Captions.Bounds(c, ActualWidth, ActualHeight).Contains(point));
            }
            protected override HitTestResult HitTestCore(PointHitTestParameters hit)
            { return Hit(hit.HitPoint) == null ? null : new PointHitTestResult(this, hit.HitPoint); }
            protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
            {
                var p = e.GetPosition(this);
                var cue = Hit(p);
                if (cue == null || !studio.ReadyForCaptions || ActualWidth <= 0 || ActualHeight <= 0) return;
                if (studio.playingA) studio.SeekTimelineMonitor(time);
                studio.SelectCaption(cue, false);
                dragOffset = new Point(cue.X - p.X / ActualWidth, cue.Y - p.Y / ActualHeight);
                dragging = cue;
                Focus();
                CaptureMouse();
                e.Handled = true;
            }
            protected override void OnMouseMove(MouseEventArgs e)
            {
                if (!IsMouseCaptured || dragging == null || studio.SelectedCaption != dragging ||
                    e.LeftButton != MouseButtonState.Pressed || ActualWidth <= 0 || ActualHeight <= 0) return;
                var p = e.GetPosition(this);
                studio.StyleCaptions(studio.AllCaptions,null,null,Within(p.X/ActualWidth + dragOffset.X,0,1),
                    Within(p.Y/ActualHeight + dragOffset.Y,0,1));
                e.Handled = true;
            }
            protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
            { if (IsMouseCaptured) { ReleaseMouseCapture(); e.Handled = true; } }
            protected override void OnLostMouseCapture(MouseEventArgs e) { dragging = null; base.OnLostMouseCapture(e); }
            internal bool MoveByKey(Key key, ModifierKeys mods)
            {
                if (mods != ModifierKeys.None && mods != ModifierKeys.Shift) return false;
                var cue = studio.SelectedCaption;
                if (cue == null || !studio.CaptionTool || time < cue.Start || time >= cue.End) return false;
                double delta = mods == ModifierKeys.Shift ? .05 : .005;
                double x = cue.X, y = cue.Y;
                switch (key)
                {
                    case Key.Left: x -= delta; break;
                    case Key.Right: x += delta; break;
                    case Key.Up: y -= delta; break;
                    case Key.Down: y += delta; break;
                    default: return false;
                }
                return studio.StyleCaptions(studio.AllCaptions,null,null,Within(x,0,1),Within(y,0,1));
            }
            protected override void OnIsKeyboardFocusedChanged(DependencyPropertyChangedEventArgs e)
            { base.OnIsKeyboardFocusedChanged(e); InvalidateVisual(); }
        }
    }
}
