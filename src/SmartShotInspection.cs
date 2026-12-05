using System;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Amk
{
    internal sealed partial class SmartEditView
    {
        sealed class ShotRow
        {
            internal readonly ShotCandidate Shot;
            BitmapSource picture;
            public string Title { get; private set; }
            public string Interval { get; private set; }
            public double ImageWidth { get; private set; }
            public double ImageHeight { get; private set; }
            public BitmapSource Picture
            {
                get
                {
                    if (picture == null && Shot.PreviewRgb != null)
                    {
                        picture = BitmapSource.Create(ShotAnalysis.Width, ShotAnalysis.Height, 96, 96, PixelFormats.Rgb24,
                            null, Shot.PreviewRgb, ShotAnalysis.Width * 3);
                        picture.Freeze();
                    }
                    return picture;
                }
            }

            internal ShotRow(ShotCandidate shot, int index, SmartMedia media)
            {
                Shot = shot;
                Title = String.Format(Pt, "Tomada {0:00} · {1:0.##} s", index + 1, Seconds(shot.OutTicks - shot.InTicks));
                Interval = String.Format(Pt, "{0} – {1}",
                    TimeLabel(Seconds(shot.InTicks)), TimeLabel(Seconds(shot.OutTicks)));
                double aspect = (double)media.Width / Math.Max(1, media.Height);
                ImageWidth = Math.Max(1, Math.Min(58, 34 * aspect));
                ImageHeight = Math.Max(1, Math.Min(34, 58 / aspect));
            }
            public override string ToString() { return Title + ", " + Interval; }
        }

        ShotCandidate SelectedShot
        {
            get
            {
                var row = List("ShotList").SelectedItem as ShotRow;
                return row == null ? null : row.Shot;
            }
        }

        void WireShotInspection()
        {
            var role = Choice("ShotRole");
            role.ItemsSource = RoleNames;
            role.SelectedIndex = 0;
            role.SelectionChanged += delegate { ReviewShot(); };
            List("ShotList").SelectionChanged += delegate {
                var shot = SelectedShot;
                if (shot == null || Project != searchedProject || selectedClip != searchedClip) return;
                role.SelectedIndex = Math.Max(0, Array.IndexOf(RoleValues, Selected.SceneRole));
                ReviewShot();
                var media = MediaFor(Selected);
                SelectMode(false);
                SetMonitor(media.Path, Seconds(shot.InTicks), Seconds(shot.OutTicks), Picture(media, shot.InTicks));
            };
            Button("AnalyzeShots").Click += async delegate { await AnalyzeShotsAsync(); };
            Button("ShotHelp").Click += delegate {
                var help = Label("ShotHelpText");
                help.Visibility = Show(help.Visibility != Visibility.Visible);
            };
        }

        void ClearShotInspection()
        {
            var list = List("ShotList");
            list.ItemsSource = null;
            list.Visibility = Visibility.Collapsed;
            Label("ShotMetrics").Text = "";
        }

        async Task AnalyzeShotsAsync()
        {
            if (Selected == null || IsBusy || !Commit()) return;
            var basis = Project;
            var clip = Selected;
            var media = MediaFor(clip);
            ResetSearch();
            bool ok = await RunAsync("Analisando imagem e áudio do recorte…", async ct => {
                var shots = await Task.Run(() => ShotAnalysis.Analyze(media, clip.InTicks, clip.OutTicks, ct), ct);
                ct.ThrowIfCancellationRequested();
                if (disposed || Project != basis || clip.Id != selectedClip) return;
                if (shots.Count == 0) { Status("O recorte não apresentou quadros para análise."); return; }
                searchedProject = basis;
                searchedClip = clip.Id;
                var list = List("ShotList");
                list.ItemsSource = shots.Select((shot, index) => new ShotRow(shot, index, media)).ToList();
                list.Visibility = Visibility.Visible;
                list.SelectedIndex = 0;
                Status(shots.Count == 1 ? "Uma tomada encontrada no recorte." :
                    shots.Count + " tomadas encontradas. Selecione uma para conferir.");
            });
            if (ok && !disposed && IsVisible && SelectedShot != null) List("ShotList").Focus();
        }

        void ReviewShot()
        {
            var shot = SelectedShot;
            if (shot == null || Project != searchedProject || selectedClip != searchedClip) return;
            var role = RoleValues[Math.Max(0, Choice("ShotRole").SelectedIndex)];
            foundScene = new DirectorScene(role, shot.InTicks, shot.OutTicks,
                "Quadro representativo em " + TimeLabel(Seconds(shot.PosterTicks)) + ".");
            string sound = !shot.HasAudio ? "sem faixa" : (shot.AudioRms <= 0 ? "silêncio" :
                (20 * Math.Log10(shot.AudioRms)).ToString("0.#", Pt) + " dBFS RMS");
            Label("ShotMetrics").Text = String.Format(Pt,
                "Nitidez {0:P0} · Luz média {1:P0}\nMovimento {2:P0} · Estabilidade {3:P0}\nÁudio {4} · {5}",
                shot.Sharpness, shot.Exposure, shot.Motion, shot.Stability, sound,
                shot.Repeated ? "possível repetição" : "sem repetição detectada");
            ShowSceneReview(true);
            List("ShotList").ScrollIntoView(List("ShotList").SelectedItem);
        }

    }
}
