using System;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Automation;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using System.Collections.Generic;

namespace Amk
{
    internal sealed partial class Studio
    {
        void ApplyTheme()
        {
            HaloTheme.Attach(Window);
            HaloTheme.Refresh(Settings.Contrast);
        }

        Window Dialog(string title, int width, int height, out StackPanel content)
        {
            var d = new Window
            {
                Title = title,
                Width = width,
                Height = Math.Min(height, SystemParameters.WorkArea.Height - 18),
                Owner = Window,
                WindowStartupLocation = WindowStartupLocation.CenterOwner,
                ResizeMode = ResizeMode.CanResizeWithGrip,
                MinWidth = 360,
                MinHeight = 270,
                FontFamily = Window.FontFamily,
                FontSize = 13,
                ShowInTaskbar = false
            };
            HaloTheme.Attach(d);
            App.DarkTitle(d);
            d.KeyDown += (s, e) =>
            {
                if (e.Key == Key.Escape) { e.Handled = true; d.Close(); }
            };
            d.Resources[typeof(Button)] = Window.FindResource(typeof(Button));
            content = new StackPanel
            {
                Margin = new Thickness(20, 16, 20, 14)
            };
            d.Content = new ScrollViewer
            {
                Content = content,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto
            };
            content.Children.Add(new TextBlock { Text = title, FontSize = 21, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 0, 8) });
            return d;
        }

        static void Label(Panel p, string text)
        {
            p.Children.Add(new TextBlock { Text = text, Margin = new Thickness(0, 10, 0, 5), TextWrapping = TextWrapping.Wrap });
        }

        static Button Action(Panel p, string label, RoutedEventHandler click)
        {
            var b = new Button
            {
                Content = label,
                Padding = new Thickness(11, 6, 11, 6),
                Margin = new Thickness(0, 5, 6, 0)
            };
            b.Click += click;
            p.Children.Add(b);
            return b;
        }

        static WrapPanel Row(Panel p)
        {
            var row = new WrapPanel();
            p.Children.Add(row);
            return row;
        }

        static ListBox List(Panel p, int height)
        {
            var list = new ListBox
            {
                Height = height,
                BorderThickness = new Thickness(1)
            };
            list.SetResourceReference(Control.BackgroundProperty, "Halo.Surface");
            list.SetResourceReference(Control.ForegroundProperty, "Halo.Text");
            list.SetResourceReference(Control.BorderBrushProperty, "Halo.Border");
            list.SetValue(ScrollViewer.HorizontalScrollBarVisibilityProperty, ScrollBarVisibility.Disabled);
            p.Children.Add(list);
            return list;
        }

        void Preferences()
        {
            Diagnostics.Event("settings", "open");
            StackPanel body;
            var d = Dialog("Preferências", 480, 500, out body);
            Label(body, "Modo de sincronização");
            var mode = new ComboBox
            {
                ItemsSource = new[]
                {
                    "Suave",
                    "Inteligente",
                    "Intenso"
                },
                SelectedIndex = Settings.Mode,
                Height = 29
            };
            AutomationProperties.SetName(mode, "Modo de sincronização");
            body.Children.Add(mode);
            var desc = new TextBlock
            {
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 4, 0, 5)
            };
            desc.SetResourceReference(TextBlock.ForegroundProperty, "Halo.Text.Secondary");
            body.Children.Add(desc);
            var hints = new[]
            {
                "Ajustes mínimos para preservar os movimentos de câmera.",
                "Equilíbrio entre os movimentos do vídeo e as batidas fortes.",
                "Mais mudanças de cena nas batidas, com velocidade moderada."
            };
            desc.Text = hints[Settings.Mode];
            mode.SelectionChanged += (s, e) => desc.Text = hints[mode.SelectedIndex];
            Label(body, "Volume do áudio");
            var volume = new Slider
            {
                Minimum = 0,
                Maximum = 100,
                Value = Settings.Volume,
                TickFrequency = 1,
                IsSnapToTickEnabled = true
            };
            volume.SetResourceReference(Control.StyleProperty, "InspectorSlider");
            AutomationProperties.SetName(volume, "Volume do áudio em porcentagem");
            body.Children.Add(volume);
            var val = new TextBlock
            {
                Text = Settings.Volume + "%"
            };
            body.Children.Add(val);
            volume.ValueChanged += (s, e) => val.Text = (int)volume.Value + "%";
            var contrast = new CheckBox
            {
                Content = "Aumentar o contraste",
                IsChecked = Settings.Contrast,
                Margin = new Thickness(0, 14, 0, 6)
            };
            body.Children.Add(contrast);
            var halo = HaloPreferences.Load();
            var haloBody = new StackPanel { Margin = new Thickness(10, 6, 10, 10) };
            var haloGroup = new GroupBox {
                Name = "HaloPreferencesGroup", Header = "HALO CUT — Aparência",
                Content = haloBody, Margin = new Thickness(0, 12, 0, 6)
            };
            haloGroup.SetResourceReference(Control.BorderBrushProperty, "Halo.Border");
            body.Children.Add(haloGroup);
            Label(haloBody, "Mensagens da abertura");
            var personality = new ComboBox {
                Name = "HaloPersonalityChoice", ItemsSource = new[] { "Metal Rage", "Clean", "Professional" },
                SelectedIndex = Math.Max(0, Math.Min(2, halo.Personality)), MinHeight = 29,
                IsEnabled = halo.CanSave
            };
            AutomationProperties.SetName(personality, "Estilo das mensagens da abertura");
            AutomationProperties.SetAutomationId(personality, "HaloPersonalityChoice");
            haloBody.Children.Add(personality);
            var phrases = new CheckBox {
                Name = "HaloShowPhrases", Content = "Mostrar frases na abertura", IsChecked = halo.ShowPhrases,
                Margin = new Thickness(0, 9, 0, 5), MinHeight = 26, IsEnabled = halo.CanSave
            };
            AutomationProperties.SetAutomationId(phrases, "HaloShowPhrases");
            haloBody.Children.Add(phrases);
            var reducedMotion = new CheckBox {
                Name = "HaloReducedMotion", Content = "Reduzir animações", IsChecked = halo.ReducedMotion,
                Margin = new Thickness(0, 3, 0, 5), MinHeight = 26, IsEnabled = halo.CanSave
            };
            AutomationProperties.SetAutomationId(reducedMotion, "HaloReducedMotion");
            haloBody.Children.Add(reducedMotion);
            var sound = new TextBlock { Text = "Som de abertura: desligado.", Margin = new Thickness(0, 4, 0, 0), TextWrapping = TextWrapping.Wrap };
            sound.SetResourceReference(TextBlock.ForegroundProperty, "Halo.Text.Secondary");
            haloBody.Children.Add(sound);
            var haloError = new TextBlock {
                Name = "HaloAppearanceError", TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 8, 0, 0),
                Visibility = halo.CanSave ? Visibility.Collapsed : Visibility.Visible,
                Text = halo.CanSave ? "" : "As preferências de aparência não podem ser salvas. O arquivo original foi preservado. Você pode continuar ajustando as configurações de edição."
            };
            haloError.SetResourceReference(TextBlock.ForegroundProperty, "Halo.Error");
            AutomationProperties.SetLiveSetting(haloError, AutomationLiveSetting.Polite);
            haloBody.Children.Add(haloError);
            Label(body, "Pasta de exportação");
            var folder = new TextBlock
            {
                Text = Settings.Folder ?? "Escolher na primeira exportação",
                TextWrapping = TextWrapping.Wrap
            };
            body.Children.Add(folder);
            Action(body, "Alterar pasta", (s, e) =>
            {
                if (PickFolder())
                    folder.Text = Settings.Folder;
            });
            var row = Row(body);
            Action(row, "Aplicar", (s, e) =>
            {
                if (halo.CanSave)
                {
                    int previousPersonality = halo.Personality;
                    bool previousPhrases = halo.ShowPhrases, previousMotion = halo.ReducedMotion;
                    halo.Personality = personality.SelectedIndex;
                    halo.ShowPhrases = phrases.IsChecked == true;
                    halo.ReducedMotion = reducedMotion.IsChecked == true;
                    try { halo.Save(); }
                    catch (Exception ex)
                    {
                        halo.Personality = previousPersonality;
                        halo.ShowPhrases = previousPhrases;
                        halo.ReducedMotion = previousMotion;
                        haloError.Text = "Não foi possível salvar a aparência. As preferências anteriores foram mantidas. Verifique o acesso à pasta e tente novamente.";
                        haloError.Visibility = Visibility.Visible;
                        Diagnostics.Failure("settings", "halo-appearance", ex);
                        return;
                    }
                    HaloTheme.SetReducedMotion(halo.ReducedMotion);
                }
                var edit = Settings.CurrentEdit();
                edit.Mode = mode.SelectedIndex;
                edit.Volume = (int)volume.Value;
                ApplyEditPreset(edit);
                Settings.Contrast = contrast.IsChecked == true;
                Settings.Save();
                ApplyTheme();
                Refresh();
                Diagnostics.Event("settings", "configure", new Dictionary<string,object> { { "mode", Settings.Mode }, { "volume", Settings.Volume }, { "contrastUI", Settings.Contrast } });
                d.Close();
            });
            Action(row, "Fechar", (s, e) => d.Close());
            d.ShowDialog();
        }

        async System.Threading.Tasks.Task LibraryDialog()
        {
            Diagnostics.Event("library", "open", new Dictionary<string,object> { { "tracks", Settings.Tracks.Count } });
            StackPanel body;
            var d = Dialog("Biblioteca musical", 590, 572, out body);
            Label(body, "Músicas salvas neste computador");
            var list = List(body, 125);
            AutomationProperties.SetName(list, "Músicas salvas");
            var favs = Settings.Tracks.ToList();
            foreach (var t in favs)
                list.Items.Add(t.Name + (t.Id == Settings.Default ? "   ★ Padrão" : ""));
            var primary = Row(body);
            Track requested = null;
            bool import = false;
            Clip chosen = null;
            Func<Track> current = () => list.SelectedIndex < 0 ? null : favs[list.SelectedIndex];
            var use = Action(primary, "Usar música", (s, e) =>
            {
                requested = current();
                d.Close();
            });
            Action(primary, "Adicionar música…", (s, e) =>
            {
                import = true;
                d.Close();
            });
            var makeDefault = Action(primary, "Definir padrão", (s, e) =>
            {
                var t = current();
                if (t == null)
                    return;
                Settings.Default = t.Id;
                Settings.Save();
                Diagnostics.Event("library", "configure", new Dictionary<string,object> { { "enabled", true } });
                int index = list.SelectedIndex;
                for (int i = 0; i < favs.Count; i++)
                    list.Items[i] = favs[i].Name + (favs[i].Id == Settings.Default ? "   ★ Padrão" : "");
                list.SelectedIndex = index;
            });
            var folders = Row(body);
            Action(folders, "Abrir músicas novas", (s, e) => OpenMusicFolder(Library.Inbox));
            Action(folders, "Abrir músicas processadas", (s, e) => OpenMusicFolder(Library.ReadyDir));
            string selectedInput = null;
            var inputs = Directory.GetFiles(Library.Inbox).Where(IsMusicFile)
                .OrderBy(file => Path.GetFileName(file), StringComparer.CurrentCultureIgnoreCase).ToList();
            if (inputs.Count > 0)
            {
                Label(body, "Arquivos na pasta de entrada");
                var incoming = List(body, 78);
                AutomationProperties.SetName(incoming, "Músicas novas");
                incoming.ItemsSource = inputs.Select(file => Path.GetFileName(file)).ToList();
                var chooseInput = Action(body, "Usar faixa da entrada", (s, e) =>
                {
                    selectedInput = inputs[incoming.SelectedIndex];
                    d.Close();
                });
                chooseInput.IsEnabled = false;
                incoming.SelectionChanged += (s, e) => chooseInput.IsEnabled = incoming.SelectedIndex >= 0;
            }
            Label(body, "Trechos favoritos de 10 segundos");
            var clips = List(body, 100);
            AutomationProperties.SetName(clips, "Trechos favoritos");
            var actions = Row(body);
            var useClip = Action(actions, "Usar trecho", (s, e) =>
            {
                requested = current();
                chosen = clips.SelectedItem as Clip;
                d.Close();
            });
            var saveClip = Action(actions, "Salvar trecho em uso", (s, e) =>
            {
                var t = current();
                if (t == null || t != Track)
                    return;
                var item = t.Clips.FirstOrDefault(c => Math.Abs(c.Start - RangeStart) < .001);
                if (item == null)
                {
                    item = new Clip
                    {
                        Name = "Trecho " + (t.Clips.Count + 1),
                        Start = RangeStart
                    };
                    t.Clips.Add(item);
                    Settings.Save();
                    Diagnostics.Event("library", "add", new Dictionary<string,object> { { "start", item.Start }, { "count", t.Clips.Count } });
                }

                clips.ItemsSource = null;
                clips.ItemsSource = t.Clips;
                clips.SelectedItem = item;
            });
            System.Action state = () =>
            {
                var t = current();
                use.IsEnabled = makeDefault.IsEnabled = t != null;
                saveClip.IsEnabled = t != null && t == Track;
                clips.ItemsSource = t == null ? null : t.Clips;
                useClip.IsEnabled = clips.SelectedItem != null;
            };
            list.SelectionChanged += (s, e) => state();
            clips.SelectionChanged += (s, e) => useClip.IsEnabled = clips.SelectedItem != null;
            list.MouseDoubleClick += (s, e) =>
            {
                if (current() != null)
                {
                    requested = current();
                    d.Close();
                }
            };
            list.SelectedIndex = Math.Max(-1, Track == null ? (favs.Count > 0 ? 0 : -1) : favs.IndexOf(Track));
            state();
            Action(body, "Fechar", (s, e) => d.Close());
            d.ShowDialog();
            if (selectedInput != null)
            {
                await UseTrack(null, selectedInput);
                return;
            }
            if (import)
            {
                await PickSong();
                return;
            }

            if (requested != null)
                await ActivateFavorite(requested, chosen);
        }

        static void OpenMusicFolder(string folder)
        {
            Directory.CreateDirectory(folder);
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo { FileName = folder, UseShellExecute = true });
        }

        async System.Threading.Tasks.Task ActivateFavorite(Track track, Clip clip)
        {
            if (Track != track)
                await UseTrack(track, null);
            if (Track == track && clip != null)
            {
                SetManual(clip.Start);
                Settings.Save();
                Status("Trecho favorito selecionado.");
            }
        }

        void QueueDialog()
        {
            Diagnostics.Event("interface", "queue", new Dictionary<string,object> { { "queued", Jobs.Count } });
            StackPanel body;
            var d = Dialog("Fila de vídeos", 640, 450, out body);
            var list = List(body, 185);
            AutomationProperties.SetName(list, "Vídeos da fila de processamento");
            var bars = new List<ProgressBar>();
            var notes = new List<TextBlock>();
            var items = Jobs.ToList();
            foreach (var j in items)
            {
                var box = new StackPanel
                {
                    Width = 470,
                    Margin = new Thickness(5, 4, 5, 5)
                };
                box.Children.Add(new TextBlock { Text = Path.GetFileName(j.File), FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis });
                var note = new TextBlock
                {
                    FontSize = 12,
                    TextTrimming = TextTrimming.CharacterEllipsis
                };
                notes.Add(note);
                box.Children.Add(note);
                var bar = new ProgressBar
                {
                    Maximum = 1,
                    Height = 3,
                    Margin = new Thickness(0, 4, 0, 0)
                };
                bars.Add(bar);
                box.Children.Add(bar);
                list.Items.Add(box);
            }

            var detail = new TextBlock
            {
                TextWrapping = TextWrapping.Wrap,
                MaxHeight = 68,
                Margin = new Thickness(1, 7, 1, 4)
            };
            body.Children.Add(detail);
            var row = Row(body);
            Job pick = null, remove = null;
            var view = Action(row, "Visualizar", (s, e) =>
            {
                if (list.SelectedIndex >= 0)
                {
                    pick = items[list.SelectedIndex];
                    d.Close();
                }
            });
            var del = Action(row, "Retirar da fila", (s, e) =>
            {
                if (list.SelectedIndex >= 0)
                {
                    remove = items[list.SelectedIndex];
                    d.Close();
                }
            });
            var cancel = Action(row, "Cancelar processamento", (s, e) =>
            {
                if (busy)
                    operation.Cancel();
            });
            Action(row, "Fechar", (s, e) => d.Close());
            System.Action update = () =>
            {
                for (int i = 0; i < items.Count; i++)
                {
                    var j = items[i];
                    notes[i].Text = j.State;
                    notes[i].ToolTip = j.State;
                    bars[i].Value = j.Progress;
                }

                view.IsEnabled = del.IsEnabled = !busy && list.SelectedIndex >= 0;
                cancel.IsEnabled = busy;
                var entry = list.SelectedIndex == -1 ? null : items[list.SelectedIndex];
                detail.Text = entry == null ? (items.Count == 0 ? "Adicione um vídeo para iniciar a fila." : "")
                    : entry.Exported ?? (entry.Check == null ? entry.State : entry.Manual ? "Montagem de 10 s com o som do próprio vídeo quando disponível."
                    : "Trecho " + Clip.TimeLabel(entry.Plan.Start) + " – " + Clip.TimeLabel(entry.Plan.Start + 10) + "   ·   " + entry.Check.MeasuredCuts + " encontro(s) com batidas" + (entry.Check.Black > 0 ? "   ·   Há quadros pretos também no original." : "") + (entry.Check.FreezeFrames > 0 ? "   ·   Há um trecho estático também no original." : ""));
            };
            list.SelectedIndex = items.IndexOf(Active);
            list.SelectionChanged += (s, e) => update();
            update();
            var tick = new DispatcherTimer
            {
                Interval = TimeSpan.FromMilliseconds(240)
            };
            tick.Tick += (s, e) => update();
            tick.Start();
            try
            {
                d.ShowDialog();
            }
            finally
            {
                tick.Stop();
            }

            if (remove != null)
            {
                Jobs.Remove(remove);
                Diagnostics.Event("interface", "remove", new Dictionary<string,object> { { "queued", Jobs.Count } });
                if (Active == remove)
                    ActivateJob(Jobs.FirstOrDefault());
                else
                    Refresh();
            }

            if (pick != null)
            {
                C<TabItem>("MontageTab").IsSelected = true;
                ActivateJob(pick);
            }
        }

        async void ActivateJob(Job job)
        {
            await Select(job);
        }
    }
}
