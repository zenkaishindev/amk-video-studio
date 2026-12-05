using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace Amk
{
    internal sealed partial class SmartEditView
    {
        sealed class WaveRequest
        {
            internal string Key, Path;
            internal long From, To;
            internal bool Music;
        }

        Brush SequenceAudioBrush { get { return (Brush)layout.FindResource("Halo.Layer.Audio"); } }
        Brush SequenceSilentBrush { get { return (Brush)layout.FindResource("Halo.Background"); } }
        bool HasOriginalSequenceAudio { get { return Project.Clips.Any(c => MediaFor(c).HasAudio); } }
        readonly Dictionary<string,double[]> sequenceWaves = new Dictionary<string,double[]>();
        bool OriginalTrackEnabled { get { return Project.AudioMode == "original" || Project.AudioMode == "mix"; } }
        bool MusicTrackEnabled { get { return Project.AudioMode == "music" || Project.AudioMode == "mix"; } }

        void WireSequenceAudio()
        {
            Button("SequenceOriginalAudio").Click += delegate
            {
                if (Commit()) SetTrackAudio(!OriginalTrackEnabled,MusicTrackEnabled);
            };
            Button("SequenceMusicAudio").Click += delegate
            {
                if (Commit()) SetTrackAudio(OriginalTrackEnabled,!MusicTrackEnabled);
            };
        }

        void SetTrackAudio(bool original, bool music)
        {
            var changed = Project.Clone();
            changed.AudioMode = original ? (music ? "mix" : "original") : (music ? "music" : "mute");
            Publish(changed);
            Status("Som dos vídeos " + (original ? "ativo" : "silenciado") +
                (string.IsNullOrEmpty(Project.MusicPath) ? "." : " · Trilha " + (music ? "ativa." : "silenciada.")));
        }

        void RefreshTrackAudio()
        {
            var original = Button("SequenceOriginalAudio");
            var music = Button("SequenceMusicAudio");
            bool hasVideo = Project.Clips.Count != 0;
            bool hasOriginal = hasVideo && HasOriginalSequenceAudio;
            bool hasMusic = hasVideo && !string.IsNullOrEmpty(Project.MusicPath);
            original.IsEnabled = hasOriginal;
            music.IsEnabled = hasMusic;
            Find<Border>("SequenceVideoTrack").Visibility = Show(hasVideo);
            original.Visibility = Show(hasOriginal);
            music.Visibility = Show(hasMusic);
            // The track surface owns its full content height and scrolls vertically.
            // Requiring every audio row in WorkArea's minimum would push the whole
            // editor outside a 700x610 client area, making even BringIntoView fail.
            Find<Grid>("WorkArea").RowDefinitions[2].MinHeight = hasVideo ? 150 : 120;
            original.Content = OriginalTrackEnabled ? "A1 · Som" : "A1 · Mudo";
            music.Content = MusicTrackEnabled ? "A2 · Trilha" : "A2 · Muda";
            Find<Grid>("SequenceTrackSurface").MinHeight = hasVideo ? 24 + 58 + (hasOriginal ? 32 : 0) + (hasMusic ? 28 : 0) + 11 : 70;
            original.Opacity = OriginalTrackEnabled ? 1 : .56;
            music.Opacity = MusicTrackEnabled ? 1 : .56;
            System.Windows.Automation.AutomationProperties.SetItemStatus(original,OriginalTrackEnabled ? "Ativo" : "Silenciado");
            System.Windows.Automation.AutomationProperties.SetItemStatus(music,MusicTrackEnabled ? "Ativa" : "Silenciada");
        }

        static long VisibleAudioEnd(SmartClip clip,double time)
        {
            return Math.Min(clip.OutTicks,clip.InTicks + (long)Math.Round(time * TimeSpan.TicksPerSecond));
        }

        static string WaveKey(string id,long from,long to) { return id + "/" + from + "/" + to; }

        List<WaveRequest> BuildWaveRequests(Dictionary<string,SmartSpan> spans)
        {
            var requests = new List<WaveRequest>();
            var sources = Project.Media.ToDictionary(m => m.Id);
            for (int i = 0; i < Project.Clips.Count; i++)
            {
                var clip = Project.Clips[i];
                var source = sources[clip.MediaId];
                if (!source.HasAudio) continue;
                SmartSpan span;
                long end = clip.OutTicks;
                if (spans.TryGetValue(clip.Id,out span))
                {
                    long tail = i+1 < Project.Clips.Count ? spans[Project.Clips[i+1].Id].OverlapFrames : 0;
                    end = VisibleAudioEnd(clip,(span.Frames-tail)/(double)Project.Fps);
                }
                requests.Add(new WaveRequest { Key=WaveKey(source.Id,clip.InTicks,end), Path=source.Path, From=clip.InTicks, To=end });
            }
            var music = MusicWaveRequest(SequenceLength);
            if (music != null) requests.Add(music);
            var unique = requests.Where(r => r.To > r.From).GroupBy(r => r.Key).ToDictionary(g => g.Key,g => g.First());
            foreach (var stale in sequenceWaves.Keys.Where(key => !unique.ContainsKey(key)).ToArray()) sequenceWaves.Remove(stale);
            return unique.Values.Where(r => !sequenceWaves.ContainsKey(r.Key)).ToList();
        }

        WaveRequest MusicWaveRequest(double length)
        {
            if (string.IsNullOrEmpty(Project.MusicPath) || length <= 0) return null;
            long from = Project.MusicStartTicks;
            long to = Math.Min(Project.MusicDurationTicks,from + (long)Math.Round(length*TimeSpan.TicksPerSecond));
            return new WaveRequest { Key=WaveKey(Project.MusicHash,from,to), Path=Project.MusicPath, From=from, To=to, Music=true };
        }

        async Task ReadTimelineWavesAsync(List<WaveRequest> requests,CancellationToken ct)
        {
            if (requests.Count == 0) return;
            var fresh = await Task.Run(delegate
            {
                var output = new Dictionary<string,double[]>();
                foreach (var group in requests.GroupBy(r => r.Path,StringComparer.OrdinalIgnoreCase))
                {
                    ct.ThrowIfCancellationRequested();
                    if (!System.IO.File.Exists(group.Key)) continue;
                    try
                    {
                        var probe = Media.Inspect(group.Key,ct);
                        foreach (var request in group)
                        {
                            var audio = request.Music ? new Probe { Duration=probe.Audio, VStart=probe.AStart, Aud=probe.Aud } : probe;
                            double from = Seconds(request.From), to = Math.Min(audio.Duration,Seconds(request.To));
                            if (to > from) output[request.Key] = thumbnailReader.ReadWave(request.Path,audio,from,to,384,ct);
                        }
                    }
                    catch (OperationCanceledException) { throw; }
                    catch (Exception ex) { Diagnostics.Failure("interface","smart-waveform",ex); }
                }
                return output;
            },ct);
            ct.ThrowIfCancellationRequested();
            if (disposed) return;
            foreach (var item in fresh) sequenceWaves[item.Key] = item.Value;
            if (fresh.Count > 0) RefreshRows();
        }

        Geometry WaveFor(SmartMedia media,long from,long to,double width)
        {
            return WaveGeometry(WaveKey(media.Id,from,to),Math.Max(0,width-2),28);
        }

        Geometry WaveGeometry(string key,double width,double height)
        {
            double[] peaks;
            if (width <= 0 || !sequenceWaves.TryGetValue(key,out peaks) || peaks.Length == 0) return null;
            int bars = Math.Max(1,(int)Math.Min(peaks.Length,Math.Ceiling(width / 2.0)));
            double step = width / bars;
            var geometry = new StreamGeometry();
            using (var draw = geometry.Open())
            {
                for (int i = 0; i < bars; i++)
                {
                    int lo = i * peaks.Length / bars;
                    int hi = Math.Max(lo+1,(i+1) * peaks.Length / bars);
                    double peak = 0;
                    for (int j = lo; j < hi; j++) peak = Math.Max(peak,peaks[j]);
                    double y = Math.Max(.5,Math.Sqrt(peak)*(height/2-2));
                    double x = i * step + Math.Min(.5,step/4);
                    double right = (i+1) * step - Math.Min(.5,step/4);
                    draw.BeginFigure(new Point(x,height/2-y),true,true);
                    draw.LineTo(new Point(right,height/2-y),true,false);
                    draw.LineTo(new Point(right,height/2+y),true,false);
                    draw.LineTo(new Point(x,height/2+y),true,false);
                }
            }
            geometry.Freeze();
            return geometry;
        }

        void DrawMusicTrack(Canvas canvas)
        {
            var request = MusicWaveRequest(SequenceLength);
            if (request == null) return;
            double x = RulerX(0);
            double width = Seconds(request.To-request.From) * sequenceScale;
            if (width <= 0 || x + width <= 0) return;
            var row = new Border { Width=width, Height=26, ClipToBounds=true, CornerRadius=new CornerRadius(3),
                IsHitTestVisible=false };
            row.SetResourceReference(Border.BackgroundProperty,"Halo.Layer.Audio");
            var content = new Grid();
            var wave = new System.Windows.Shapes.Path { Data=WaveGeometry(request.Key,width,26),
                Stretch=Stretch.None, HorizontalAlignment=HorizontalAlignment.Left, Opacity=MusicTrackEnabled ? 1 : .35 };
            wave.SetResourceReference(System.Windows.Shapes.Shape.FillProperty,"Halo.Track.Text");
            content.Children.Add(wave);
            var title = new TextBlock { Text=System.IO.Path.GetFileNameWithoutExtension(request.Path), FontSize=10,
                Margin=new Thickness(Math.Max(4,4-x),5,4,0), TextTrimming=TextTrimming.CharacterEllipsis };
            title.SetResourceReference(TextBlock.ForegroundProperty,"Halo.Track.Text");
            content.Children.Add(title);
            row.Child = content;
            Canvas.SetLeft(row,x);
            Canvas.SetTop(row,HasOriginalSequenceAudio ? 91 : 59);
            canvas.Children.Add(row);
        }
    }
}
