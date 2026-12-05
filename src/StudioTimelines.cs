using System;
using System.IO;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;

namespace Amk
{
    internal sealed partial class Studio
    {
        RangeStrip musicStrip, videoStrip;
        bool updatingVideoStrip;
        double? pendingOriginalSeek;
        CancellationTokenSource suggestionOwner;
        Task pendingSuggestion;

        void InitTimelines()
        {
            musicStrip = new RangeStrip(C<Canvas>("Wave"), false);
            videoStrip = new RangeStrip(C<Canvas>("VideoWave"), true);
            musicStrip.Preview += time =>
            {
                if (!CanSeek()) return;
                if (listening) StopAudio();
                L("Range").Text = Interval(musicStrip.Start, musicStrip.End);
            };
            musicStrip.Committed += () => SetMusicSelection(musicStrip.Start, musicStrip.End);
            videoStrip.Preview += time =>
            {
                if (busy || Active == null || Active.OriginalInfo == null) return;
                L("VideoRange").Text = VideoLabel(videoStrip.Start, videoStrip.End, videoStrip.KeyTime);
                InspectOriginal(time);
            };
            videoStrip.Committed += () => SetVideoSelection(videoStrip.Start, videoStrip.End, videoStrip.KeyTime);
            var toggle = C<CheckBox>("KeyToggle");
            toggle.Checked += (s, e) => ToggleKey(true);
            toggle.Unchecked += (s, e) => ToggleKey(false);
            var player = C<MediaElement>("Original");
            player.MediaOpened += (s, e) =>
            {
                if (!pendingOriginalSeek.HasValue || Active == null || player.Source != new Uri(Active.File)) return;
                player.Position = TimeSpan.FromSeconds(pendingOriginalSeek.Value);
                pendingOriginalSeek = null;
            };
            DrawWave();
            UpdateVideoStrip();
        }

        static string Interval(double start, double end)
        {
            return Clip.TimeLabel(start) + " – " + Clip.TimeLabel(end);
        }

        static string VideoLabel(double start, double end, double? key)
        {
            return Interval(start, end) + (key.HasValue ? "   ◆ " + Clip.TimeLabel(key.Value) : "");
        }

        static double Within(double value, double min, double max)
        {
            return Math.Max(min, Math.Min(max, value));
        }

        void MusicBounds(out double lo, out double hi)
        {
            double last = Math.Max(0, Music.Duration - 10);
            bool auto = Track.Selection != "range" && Track.Selection != "manual";
            lo = auto ? 0 : Within(Track.Start, 0, last);
            hi = auto ? last : Track.Selection == "manual" ? lo : Within(Track.EndStart, lo, last);
        }

        double CurrentMusicStart()
        {
            double lo, hi;
            MusicBounds(out lo, out hi);
            return Within(Track.LastPreview, lo, hi);
        }

        void DrawWave()
        {
            if (musicStrip == null) return;
            if (Music == null)
            {
                musicStrip.Set(0, 0, 0);
                musicStrip.SetExcerpt(null, null);
                L("Range").Text = "Escolha a música para marcar o intervalo.";
                return;
            }
            double lo, hi;
            MusicBounds(out lo, out hi);
            musicStrip.Set(Music.Duration, lo, hi + 10, null, Music.Wave);
            var chosen = Active == null ? null : Active.Plan ?? Active.Suggested;
            double? excerpt = chosen != null ? (double?)chosen.Start : Math.Abs(hi - lo) < .00001 ? (double?)lo : null;
            musicStrip.SetExcerpt(excerpt, excerpt + 10);
            L("Range").Text = Interval(lo, hi + 10) + (chosen == null ? "" :
                (Active.Plan == null ? "   •   Sugestão: " : "   •   Na edição: ") + Interval(chosen.Start, chosen.Start + 10));
            L("Range").ToolTip = "O programa escolhe 10 segundos entre Início e Fim. Para fixar o trecho exato, deixe 10 segundos entre as barras.";
        }

        internal void SetMusicSelection(double start, double end)
        {
            if (!CanSeek()) return;
            double lo = Within(start, 0, Music.Duration - 10);
            double hi = Within(end - 10, lo, Music.Duration - 10);
            double oldLo, oldHi;
            MusicBounds(out oldLo, out oldHi);
            if (Math.Abs(lo - oldLo) < .00001 && Math.Abs(hi - oldHi) < .00001) { DrawWave(); return; }
            Invalidate(musicOnly: true);
            Track.Selection = hi - lo < .00001 ? "manual" : "range";
            Track.Start = lo;
            Track.EndStart = hi;
            RangeStart = Track.LastPreview = Within(RangeStart, lo, hi);
            Settings.Save();
            DrawWave();
            Status("Intervalo da música salvo.");
            SuggestSelection();
        }

        async Task EnsureVideoInfo(Job job, CancellationToken ct)
        {
            if (job.OriginalInfo != null) return;
            var probe = await Task.Run(() => Media.Inspect(job.File, ct), ct);
            if (probe.Vid == null || !(probe.Duration > 0))
                throw new InvalidDataException("O arquivo não tem vídeo com duração identificável.");
            List<CaptionCue> saved;
            try { saved = await Task.Run(() => Captions.Load(job.File), ct); }
            catch (Exception ex) {
                if (ex is OperationCanceledException) throw;
                saved = new System.Collections.Generic.List<CaptionCue>();
                Status("Falha ao ler as legendas salvas: " + ex.Message);
            }
            if (job.OriginalInfo != null) return;
            job.Captions = saved;
            job.OriginalInfo = probe;
            job.TrimStart = 0;
            job.TrimEnd = probe.Duration > 11.5 ? 10 : probe.Duration;
        }

        void EnableTimelines()
        {
            if (videoStrip == null) return;
            C<Canvas>("Wave").IsEnabled = CanSeek();
            bool edit = !busy && Active != null && Active.OriginalInfo != null && Active.OriginalInfo.Duration >= 8.5 - .0001;
            C<Canvas>("VideoWave").IsEnabled = edit;
            C<CheckBox>("KeyToggle").IsEnabled = edit;
        }

        void UpdateVideoStrip()
        {
            if (videoStrip == null) return;
            updatingVideoStrip = true;
            try
            {
                var j = Active;
                var p = j == null ? null : j.OriginalInfo;
                double duration = p == null ? 0 : p.Duration;
                videoStrip.Set(duration, p == null ? 0 : j.TrimStart, p == null ? 0 : j.TrimEnd,
                    p == null ? null : j.KeyTime, null, 8.5, p != null && p.Fps > 0 ? 1 / p.Fps : .04);
                if (p != null) videoStrip.SetCursor(j.Cursor ?? j.TrimStart);
                C<CheckBox>("KeyToggle").IsChecked = j != null && j.KeyTime.HasValue;
                string label = p == null ? "Sem vídeo" : p.Duration < 8.5 - .0001
                    ? "Mínimo de 8,5 s" : VideoLabel(j.TrimStart, j.TrimEnd, j.KeyTime);
                if (p != null && j.Check != null && j.TrimEnd - j.TrimStart > 10)
                    label += "   •   Na edição: " + Interval(j.UsedVideoStart, j.UsedVideoEnd);
                else if (p != null && j.TrimEnd - j.TrimStart > 11.5)
                    label += " · auto 10 s";
                L("VideoRange").Text = label;
                L("VideoRange").ToolTip = label + "\nO momento-chave pertence a este vídeo. Arraste a marca até o quadro que quer destacar.";
                EnableTimelines();
            }
            finally { updatingVideoStrip = false; }
        }

        void RememberPlaybackCursor(MediaElement player)
        {
            var j = Active;
            if (j == null || j.OriginalInfo == null || pendingOriginalSeek.HasValue) return;
            double fps = Math.Max(1, j.OriginalInfo.Fps);
            double last = (Math.Ceiling(j.TrimEnd * fps - 1e-7) - 1) / fps;
            j.Cursor = Within(player.Position.TotalSeconds, j.TrimStart, Math.Max(j.TrimStart, last));
            videoStrip.SetCursor(j.Cursor.Value);
        }

        void InspectOriginal(double time)
        {
            var j = Active;
            if (showResult) ChooseMonitor(false);
            var player = C<MediaElement>("Original");
            double last = Math.Max(0, j.OriginalInfo.Duration - 1 / Math.Max(1, j.OriginalInfo.Fps));
            double position = Within(time, 0, last);
            j.Cursor = position;
            videoStrip.SetCursor(position);
            if (listening) StopAudio();
            if (playingB) { C<MediaElement>("Result").Pause(); SetPlaying(true, false); }
            var uri = new Uri(j.File);
            if (player.Source != uri)
            {
                pendingOriginalSeek = position;
                player.Source = uri;
            }
            if (pendingOriginalSeek.HasValue) pendingOriginalSeek = position;
            player.Visibility = Visibility.Visible;
            player.Pause();
            player.Position = TimeSpan.FromSeconds(position);
            SetPlaying(false, false);
            L("CaptionA").Text = Clip.TimeLabel(position) + "   ·   Original";
            UpdateMonitorTransport();
            RequestMonitor(false);
        }

        void ToggleKey(bool enabled)
        {
            if (updatingVideoStrip || busy || Active == null || Active.OriginalInfo == null) return;
            var j = Active;
            double position = playingA ? C<MediaElement>("Original").Position.TotalSeconds :
                j.Cursor ?? (j.TrimStart + j.TrimEnd) / 2;
            double? key = enabled ? (double?)Within(position, j.TrimStart, j.TrimEnd) : null;
            SetVideoSelection(j.TrimStart, j.TrimEnd, key);
            if (key.HasValue) InspectOriginal(key.Value);
        }

        internal void SetVideoSelection(double start, double end, double? key)
        {
            var j = Active;
            if (busy || j == null || j.OriginalInfo == null || j.OriginalInfo.Duration < 8.5 - .0001) return;
            start = Within(start, 0, Math.Max(0, j.OriginalInfo.Duration - 8.5));
            end = Within(end, Math.Min(j.OriginalInfo.Duration, start + 8.5), j.OriginalInfo.Duration);
            if (key.HasValue)
            {
                double fps = Math.Max(1, j.OriginalInfo.Fps);
                // A marca indica um quadro visível. Fim é o limite exclusivo do corte.
                double firstFrame = Math.Ceiling(start * fps - 1e-7) / fps;
                double lastFrame = (Math.Ceiling(end * fps - 1e-7) - 1) / fps;
                key = Within(Math.Round(key.Value * fps) / fps, firstFrame, lastFrame);
            }
            if (Math.Abs(start - j.TrimStart) > .000001 || Math.Abs(end - j.TrimEnd) > .000001 || key != j.KeyTime)
            {
                Invalidate(j);
                j.TrimStart = start;
                j.TrimEnd = end;
                j.KeyTime = key;
                UpdateTracks();
                DrawWave();
                Status("Seleção deste vídeo atualizada.");
                SuggestSelection();
            }
            UpdateVideoStrip();
        }

        static double? RelativeKey(Job job, Vision v)
        {
            return job.KeyTime.HasValue ? (double?)Within(job.KeyTime.Value - v.SourceStart, 0, v.Info.Duration) : null;
        }

        void CancelSuggestion()
        {
            if (suggestionOwner != null) suggestionOwner.Cancel();
            suggestionOwner = null;
            pendingSuggestion = null;
        }

        void SuggestSelection()
        {
            CancelSuggestion();
            var job = Active;
            if (busy || Music == null || job == null || job.OriginalInfo == null || job.OriginalInfo.Duration < 8.5 - .0001) return;
            double lo, hi;
            MusicBounds(out lo, out hi);
            if (!job.KeyTime.HasValue && hi - lo < .00001) return;
            suggestionOwner = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
            pendingSuggestion = UpdateSuggestion(job, Music, Settings.Mode, lo, hi, suggestionOwner);
        }

        async Task UpdateSuggestion(Job job, Music music, int mode, double lo, double hi, CancellationTokenSource owner)
        {
            var ct = owner.Token;
            try
            {
                await Task.Delay(240, ct);
                Status("Ajustando a música ao trecho escolhido…");
                var vision = await AnalyzeSelection(job, ct);
                var key = RelativeKey(job, vision);
                var plan = await Task.Run(() => Planner.Choose(vision, music, mode, lo, hi, ct, key), ct);
                // A sugestão anterior pode terminar enquanto a pessoa ainda segura uma barra.
                while (musicStrip.IsDragging || videoStrip.IsDragging) await Task.Delay(60, ct);
                ct.ThrowIfCancellationRequested();
                job.Suggested = plan;
                RangeStart = Track.LastPreview = plan.Start;
                Settings.Save();
                DrawWave();
                Status(key.HasValue && plan.KeyBeat == null ? "Sem batida compatível nesse intervalo. Você pode ampliar o trecho da música." :
                    "Trecho ajustado. Use Ouvir trecho ou Sincronizar vídeo.");
            }
            catch (OperationCanceledException) { }
            catch (Exception ex) { if (!ct.IsCancellationRequested && !closed) Status(ex.Message); }
            finally
            {
                if (suggestionOwner == owner) { suggestionOwner = null; pendingSuggestion = null; }
                owner.Dispose();
            }
        }

        async Task<Vision> AnalyzeSelection(Job job, CancellationToken ct)
        {
            await EnsureVideoInfo(job, ct);
            double start = job.TrimStart, end = job.TrimEnd;
            if (end - start > 11.5 + .000001)
            {
                double earliest = start, latest = end - 10;
                start = job.KeyTime.HasValue ? Within(job.KeyTime.Value - 5, earliest, latest) :
                    await Task.Run(() => VideoInterval.FindStart(job.File, earliest, end, ct), ct);
                end = start + 10;
            }
            return await Task.Run(() => Vision.Analyze(job.File, ct, start, end), ct);
        }
    }
}
