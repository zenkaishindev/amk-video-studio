using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Threading;

namespace Amk
{
    internal sealed partial class Studio
    {
        static readonly string[] PresetModes = { "Suave", "Inteligente", "Intenso" };
        static readonly string[] BeatModeDescriptions =
        {
            "Preserva o movimento com pequenos ajustes.",
            "Equilibra o movimento da imagem e a força da batida.",
            "Dá prioridade às batidas fortes e aos cortes marcados."
        };
        static readonly CultureInfo PresetCulture = CultureInfo.GetCultureInfo("pt-BR");
        bool presetViewReady, updatingPresetList, editingPreset, confirmingPresetDelete;
        bool writingPhotoControls;
        readonly DispatcherTimer colorSaveDelay = new DispatcherTimer();
        string originalPresetName;

        void InitPresetView()
        {
            B("TopQueue").Click += delegate { QueueDialog(); };
            InitPhotoControls("GradeControls", "Grade");
            InitPhotoControls("PresetPhotoControls", "PresetGrade");
            B("MontageGrade").Click += delegate
            {
                C<Expander>("SpecificAdjustments").IsExpanded = true;
                var tab = C<TabItem>("AdjustTab");
                tab.IsSelected = true;
                tab.Focus();
            };
            B("GradeToMontage").Click += delegate { C<TabItem>("MontageTab").IsSelected = true; C<TabItem>("MontageTab").Focus(); };
            B("GradeReset").Click += delegate
            {
                WritePhotoControls("Grade", new PhotoAdjustments());
                CommitPhotoControls();
            };
            colorSaveDelay.Interval = TimeSpan.FromMilliseconds(350);
            colorSaveDelay.Tick += delegate
            {
                colorSaveDelay.Stop();
                try { Settings.Save(); }
                catch (Exception ex)
                {
                    if (!(ex is IOException) && !(ex is UnauthorizedAccessException)) throw;
                    Diagnostics.Failure("settings", "change", ex);
                    Announce("GradeMessage", "A edição está atualizada nesta sessão. Falha ao salvar as preferências na pasta Dados.");
                }
            };
            Window.Closed += delegate { colorSaveDelay.Stop(); };
            B("MontageToBeat").Click += delegate { C<TabItem>("BeatTab").IsSelected = true; C<TabItem>("BeatTab").Focus(); };
            B("BeatToMontage").Click += delegate { C<TabItem>("MontageTab").IsSelected = true; C<TabItem>("MontageTab").Focus(); };
            var beatMode = C<ComboBox>("BeatMode");
            beatMode.SelectionChanged += delegate
            {
                if (!presetViewReady || busy || beatMode.SelectedIndex < 0 || Settings.Mode == beatMode.SelectedIndex) return;
                var options = Settings.CurrentEdit();
                options.Mode = beatMode.SelectedIndex;
                try
                {
                    ApplyEditPreset(options);
                    RefreshPresetView();
                    Status("Modo " + PresetModes[options.Mode] + " em uso.");
                }
                catch (Exception ex)
                {
                    beatMode.SelectedIndex = Settings.Mode;
                    Status(ex.Message);
                }
            };
            var list = C<ListBox>("PresetList");
            list.SelectionChanged += delegate
            {
                if (updatingPresetList) return;
                PresetFeedback("");
                ShowPresetState();
            };
            B("PresetNew").Click += delegate { BeginPresetForm(null); };
            B("PresetReset").Click += delegate
            {
                try
                {
                    ApplyEditPreset(new EditPreset());
                    RefreshPresetView();
                    PresetFeedback("Ajustes padrão restaurados para a edição.");
                }
                catch (Exception ex) { PresetFeedback(ex.Message); }
            };
            B("PresetEdit").Click += delegate
            {
                var selected = SelectedPreset();
                if (selected != null) BeginPresetForm(selected);
            };
            B("PresetSave").Click += delegate { SavePresetForm(); };
            B("PresetCancel").Click += delegate
            {
                bool wasNew = originalPresetName == null;
                editingPreset = false;
                originalPresetName = null;
                ShowPresetState();
                PreviewPhotoDraft(CurrentMonitorGrade());
                PresetFeedback("Edição cancelada.");
                B(wasNew ? "PresetNew" : "PresetEdit").Focus();
            };
            C<TextBox>("PresetName").TextChanged += delegate { EnablePresetSave(); };
            foreach (var id in new[] { "PresetVolume", "PresetFadeIn", "PresetFadeOut" })
                C<Slider>(id).ValueChanged += delegate { UpdatePresetReadouts(); };

            B("PresetApply").Click += delegate
            {
                var selected = SelectedPreset();
                if (selected == null) return;
                try
                {
                    ApplyEditPreset(selected);
                    RefreshPresetView();
                    PresetFeedback("“" + selected.Name + "” aplicado à edição.");
                }
                catch (Exception ex) { PresetFeedback(ex.Message); }
            };
            B("PresetDelete").Click += delegate
            {
                if (SelectedPreset() == null) return;
                confirmingPresetDelete = true;
                PresetFeedback("");
                ShowPresetState();
                B("PresetCancelDelete").Focus();
            };
            B("PresetCancelDelete").Click += delegate
            {
                confirmingPresetDelete = false;
                ShowPresetState();
                PresetFeedback("Preset mantido.");
                B("PresetDelete").Focus();
            };
            B("PresetConfirmDelete").Click += delegate
            {
                var selected = SelectedPreset();
                if (selected == null) return;
                try
                {
                    RemoveEditPreset(selected.Name);
                    confirmingPresetDelete = false;
                    RefreshPresetView();
                    PresetFeedback("“" + selected.Name + "” excluído.");
                    list.Focus();
                    if (list.Items.Count == 0) B("PresetNew").Focus();
                }
                catch (Exception ex) { PresetFeedback(ex.Message); }
            };
            presetViewReady = true;
            RefreshPresetView();
        }

        void RefreshPresetView()
        {
            if (!presetViewReady) return;
            var list = C<ListBox>("PresetList");
            string selected = list.SelectedItem as string;
            var names = Settings.Presets.Select(p => p.Name).ToArray();
            if (!list.Items.Cast<string>().SequenceEqual(names))
            {
                updatingPresetList = true;
                try
                {
                    list.ItemsSource = names;
                    string retained = names.FirstOrDefault(n => string.Equals(n, selected, StringComparison.OrdinalIgnoreCase));
                    list.SelectedItem = retained ?? names.FirstOrDefault();
                }
                finally { updatingPresetList = false; }
            }
            var current = Settings.CurrentEdit();
            var beatMode = C<ComboBox>("BeatMode");
            if (beatMode.SelectedIndex != current.Mode) beatMode.SelectedIndex = current.Mode;
            beatMode.IsEnabled = !busy;
            L("BeatModeHint").Text = BeatModeDescriptions[current.Mode];
            RefreshGrade(current);
            L("PresetActive").Text = PresetOverview(current);
            ShowPresetState();
        }

        EditPreset SelectedPreset()
        {
            string name = C<ListBox>("PresetList").SelectedItem as string;
            return name == null ? null : Settings.Presets.FirstOrDefault(p => string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase));
        }

        static string FadeLabel(int milliseconds)
        {
            return milliseconds == 0 ? "0 s" : (milliseconds / 1000d).ToString("0.###", PresetCulture) + " s";
        }

        void PresetFeedback(string text) { Announce("PresetMessage", text); }

        void Announce(string id, string text)
        {
            var message = L(id);
            message.Text = text;
            message.Visibility = text.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
            if (message.IsVisible && AutomationPeer.ListenerExists(AutomationEvents.LiveRegionChanged))
            {
                var peer = UIElementAutomationPeer.FromElement(message) ?? UIElementAutomationPeer.CreatePeerForElement(message);
                if (peer != null) peer.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
            }
        }

        void ShowPresetState()
        {
            var selected = SelectedPreset();
            var list = C<ListBox>("PresetList");
            bool browse = !editingPreset && !confirmingPresetDelete;
            list.IsEnabled = B("PresetNew").IsEnabled = browse && !busy;
            B("PresetReset").IsEnabled = browse && !busy;
            C<StackPanel>("PresetBrowser").Visibility = editingPreset ? Visibility.Collapsed : Visibility.Visible;
            C<Expander>("PresetCurrentPanel").Visibility = editingPreset ? Visibility.Collapsed : Visibility.Visible;
            L("PresetEmpty").Visibility = list.Items.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            var heading = L("PresetHeading");
            heading.Text = editingPreset ? (originalPresetName == null ? "Novo preset" : "Editar preset") :
                selected == null ? "" : selected.Name;
            heading.Visibility = editingPreset || selected != null ? Visibility.Visible : Visibility.Collapsed;
            C<StackPanel>("PresetDetails").Visibility = browse && selected != null ? Visibility.Visible : Visibility.Collapsed;
            C<StackPanel>("PresetDetails").IsEnabled = !busy;
            C<StackPanel>("PresetDeletePrompt").Visibility = confirmingPresetDelete ? Visibility.Visible : Visibility.Collapsed;
            C<StackPanel>("PresetDeletePrompt").IsEnabled = !busy;
            C<StackPanel>("PresetForm").Visibility = editingPreset ? Visibility.Visible : Visibility.Collapsed;
            C<StackPanel>("PresetForm").IsEnabled = !busy;
            C<WrapPanel>("PresetFormActions").Visibility = editingPreset ? Visibility.Visible : Visibility.Collapsed;
            C<WrapPanel>("PresetFormActions").IsEnabled = !busy;
            if (selected != null)
            {
                L("PresetSummary").Text = PresetOverview(selected);
                L("PresetDeleteQuestion").Text = "Excluir o preset “" + selected.Name + "”?";
            }
            EnablePresetSave();
        }

        void EnablePresetSave()
        {
            B("PresetSave").IsEnabled = editingPreset && !busy && !string.IsNullOrWhiteSpace(C<TextBox>("PresetName").Text);
        }

        void BeginPresetForm(EditPreset selected)
        {
            var draft = selected ?? Settings.CurrentEdit();
            editingPreset = true;
            originalPresetName = selected == null ? null : selected.Name;
            C<TextBox>("PresetName").Text = draft.Name;
            C<ComboBox>("PresetMode").SelectedIndex = draft.Mode;
            WritePhotoControls("PresetGrade", draft);
            C<Slider>("PresetVolume").Value = draft.Volume;
            C<Slider>("PresetFadeIn").Value = draft.FadeInMs;
            C<Slider>("PresetFadeOut").Value = draft.FadeOutMs;
            UpdatePresetReadouts();
            PresetFeedback("");
            ShowPresetState();
            var name = C<TextBox>("PresetName");
            name.Focus();
            name.SelectAll();
            C<ScrollViewer>("PresetInspectorScroll").ScrollToTop();
            PreviewPhotoDraft(draft);
        }

        void UpdatePresetReadouts()
        {
            L("PresetVolumeValue").Text = (int)Math.Round(C<Slider>("PresetVolume").Value) + "%";
            L("PresetFadeInValue").Text = FadeLabel((int)Math.Round(C<Slider>("PresetFadeIn").Value));
            L("PresetFadeOutValue").Text = FadeLabel((int)Math.Round(C<Slider>("PresetFadeOut").Value));
        }

        void SavePresetForm()
        {
            var draft = new EditPreset
            {
                Name = C<TextBox>("PresetName").Text.Trim(), Mode = C<ComboBox>("PresetMode").SelectedIndex,
                Volume = (int)Math.Round(C<Slider>("PresetVolume").Value),
                FadeInMs = (int)Math.Round(C<Slider>("PresetFadeIn").Value), FadeOutMs = (int)Math.Round(C<Slider>("PresetFadeOut").Value)
            };
            var previous = originalPresetName == null ? null : SelectedPreset();
            if (previous != null) draft.Look = previous.Look;
            ReadPhotoControls("PresetGrade").CopyColorTo(draft);
            try
            {
                StoreEditPreset(originalPresetName, draft);
                editingPreset = false;
                originalPresetName = null;
                RefreshPresetView();
                C<ListBox>("PresetList").SelectedItem = draft.Name;
                ShowPresetState();
                PreviewPhotoDraft(CurrentMonitorGrade());
                PresetFeedback("“" + draft.Name + "” salvo.");
                B("PresetApply").Focus();
            }
            catch (Exception ex) { PresetFeedback(ex.Message); }
        }

        sealed class PhotoField
        {
            internal readonly string Id, Label, Help;
            internal readonly int Minimum;
            internal readonly Func<PhotoAdjustments, int> Read;
            internal readonly Action<PhotoAdjustments, int> Write;

            internal PhotoField(string id, string label, string help, Func<PhotoAdjustments, int> read, Action<PhotoAdjustments, int> write, int minimum = -100)
            {
                Id = id; Label = label; Help = help; Read = read; Write = write; Minimum = minimum;
            }
        }

        static readonly PhotoField[] PhotoFields =
        {
            new PhotoField("Brightness", "Brilho", "Escurecer ou clarear a imagem.", p => p.Brightness, (p, v) => p.Brightness = v),
            new PhotoField("Contrast", "Contraste", "Reduzir ou aumentar a diferença entre tons claros e escuros.", p => p.ContrastAmount, (p, v) => p.ContrastAmount = v),
            new PhotoField("Blacks", "Pretos", "Ajustar as regiões mais escuras.", p => p.Blacks, (p, v) => p.Blacks = v),
            new PhotoField("Whites", "Brancos", "Ajustar as regiões mais claras.", p => p.Whites, (p, v) => p.Whites = v),
            new PhotoField("Temperature", "Temperatura", "Valores negativos deixam a imagem mais fria e positivos, mais quente.", p => p.Temperature, (p, v) => p.Temperature = v),
            new PhotoField("Sharpness", "Nitidez", "Aumentar a definição dos detalhes.", p => p.Sharpness, (p, v) => p.Sharpness = v, 0),
            new PhotoField("Saturation", "Saturação", "Reduzir ou intensificar as cores.", p => p.Saturation, (p, v) => p.Saturation = v)
        };

        static string ColorLabel(PhotoAdjustments p)
        {
            return PhotoFields.Any(f => f.Read(p) != 0) ? "Luz e cor personalizadas" : "Luz e cor neutras";
        }

        static string PresetOverview(EditPreset preset)
        {
            var summary = PresetModes[preset.Mode] + " · " + ColorLabel(preset) + "\nVolume " + preset.Volume + "%";
            if (preset.FadeInMs > 0 || preset.FadeOutMs > 0)
                summary += "\nEntrada " + FadeLabel(preset.FadeInMs) + " · Saída " + FadeLabel(preset.FadeOutMs);
            return summary;
        }

        void InitPhotoControls(string hostName, string prefix)
        {
            var host = C<UniformGrid>(hostName);
            var sliderStyle = (Style)Window.FindResource("InspectorSlider");
            var resetStyle = (Style)Window.FindResource("InspectorReset");
            foreach (var field in PhotoFields)
            {
                var row = new Grid { MinHeight = 26 };
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(2, GridUnitType.Star), MinWidth = 76, MaxWidth = 94 });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(3, GridUnitType.Star) });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                row.Children.Add(new TextBlock
                {
                    Text = field.Label, ToolTip = field.Label, FontSize = 12, VerticalAlignment = VerticalAlignment.Center,
                    Margin = new Thickness(0, 0, 3, 0), TextTrimming = TextTrimming.CharacterEllipsis
                });
                var slider = new Slider
                {
                    Name = prefix + field.Id, Minimum = field.Minimum, Maximum = 100, SmallChange = 1,
                    LargeChange = 10, TickFrequency = 1, IsSnapToTickEnabled = true, ToolTip = field.Help,
                    Style = sliderStyle, VerticalAlignment = VerticalAlignment.Center
                };
                AutomationProperties.SetAutomationId(slider, slider.Name);
                AutomationProperties.SetName(slider, field.Label + (prefix == "Grade" ? " da edição" : " do preset"));
                AutomationProperties.SetHelpText(slider, field.Help + " Zero é neutro. Use as setas para ajustar de um em um.");
                Window.RegisterName(slider.Name, slider);
                Grid.SetColumn(slider, 1);
                row.Children.Add(slider);

                string resetLabel = "Zerar " + field.Label.ToLower(PresetCulture);
                var reset = new Button
                {
                    Name = prefix + field.Id + "Reset", Content = "0", ToolTip = resetLabel, Style = resetStyle,
                    Width = 38, Margin = new Thickness(4, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center
                };
                AutomationProperties.SetAutomationId(reset, reset.Name);
                AutomationProperties.SetName(reset, resetLabel);
                AutomationProperties.SetItemStatus(reset, "0");
                Window.RegisterName(reset.Name, reset);
                reset.Click += delegate { slider.Value = 0; };
                Grid.SetColumn(reset, 2);
                row.Children.Add(reset);

                var help = HelpButton(field.Id);
                AutomationProperties.SetAutomationId(help, "Help" + prefix + field.Id);
                Grid.SetColumn(help, 3);
                row.Children.Add(help);
                slider.ValueChanged += delegate
                {
                    int value = (int)Math.Round(slider.Value);
                    var number = value > 0 ? "+" + value : value.ToString(PresetCulture);
                    var description = field.Id == "Temperature" && value != 0 ? number + (value < 0 ? " fria" : " quente") : number;
                    reset.Content = number;
                    AutomationProperties.SetItemStatus(reset, description);
                    AutomationProperties.SetItemStatus(slider, description);
                    if (writingPhotoControls || !presetViewReady) return;
                    if (prefix == "Grade") CommitPhotoControls();
                    else PreviewPhotoDraft(ReadPhotoControls(prefix));
                };
                host.Children.Add(row);
            }
        }

        PhotoAdjustments ReadPhotoControls(string prefix)
        {
            var values = new PhotoAdjustments();
            foreach (var field in PhotoFields)
                field.Write(values, (int)Math.Round(C<Slider>(prefix + field.Id).Value));
            return values;
        }

        void WritePhotoControls(string prefix, PhotoAdjustments source)
        {
            writingPhotoControls = true;
            try
            {
                foreach (var field in PhotoFields) C<Slider>(prefix + field.Id).Value = field.Read(source);
            }
            finally { writingPhotoControls = false; }
        }

        void CommitPhotoControls()
        {
            var color = ReadPhotoControls("Grade");
            if (busy || color.SameColor(Settings)) return;
            if (Active != null) UseSourceForEditing();
            color.CopyColorTo(Settings);
            Announce("GradeMessage", "");
            // A ready render uses the previous color. Invalidate it once, even during a long drag.
            if (Jobs.Any(j => j.Preview != null)) Invalidate(null, keepTiming: true);
            UpdateGradeButtons();
            PreviewPhotoDraft(color);
            colorSaveDelay.Stop();
            colorSaveDelay.Start();
        }

        void RefreshGrade(EditPreset current)
        {
            if (!ReadPhotoControls("Grade").SameColor(current)) WritePhotoControls("Grade", current);
            C<UniformGrid>("GradeControls").IsEnabled = !busy;
            UpdateGradeButtons();
        }

        void UpdateGradeButtons()
        {
            var draft = ReadPhotoControls("Grade");
            B("GradeReset").IsEnabled = !busy && PhotoFields.Any(f => f.Read(draft) != 0);
        }

        internal PhotoAdjustments CurrentMonitorGrade()
        {
            if (presetViewReady)
            {
                int tab = C<TabControl>("EditTabs").SelectedIndex;
                if (tab == 2 && editingPreset) return ReadPhotoControls("PresetGrade");
            }
            return Settings.CurrentEdit();
        }
    }
}
