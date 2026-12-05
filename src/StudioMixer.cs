using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Win32;

namespace Amk
{
    internal sealed partial class Studio
    {
        StackPanel mixerRows, addedLayerRows;
        Button mixerAdd, timelineAdd, mixerPreview;
        TextBlock mixerEmpty;
        Job mixerJob;
        string mixerTracks;
        bool mixerImporting, syncingMixer;
        double initialMixerGain = 1;
        bool initialMixerMuted;
        Action refreshMasterGain;
        readonly List<Action> mixerReadback = new List<Action>();

        void InitMixer()
        {
            var popup = C<Popup>("MixerPopup");
            var toggle = C<ToggleButton>("TimelineMixerToggle");
            var master = C<ToggleButton>("TimelineMasterMute");
            refreshMasterGain = WireMixerGain(C<Slider>("TimelineMasterGain"),L("TimelineMasterValue"),
                () => Active == null ? initialMixerGain : Active.Layers.MasterGain,
                gain => {
                    if (busy) return;
                    if (Active == null) initialMixerGain = gain;
                    else if (Active.OriginalInfo != null) EditLayer(seq => { seq.MasterGain = gain; return true; });
                });
            master.Click += delegate {
                if (busy) return;
                bool muted = master.IsChecked == true;
                if (Active == null) { initialMixerMuted = muted; RefreshMixer(); }
                else if (Active.OriginalInfo != null) EditLayer(seq => { seq.MasterMuted = muted; return true; });
            };
            var overlay = C<Border>("MixerOverlay");
            overlay.PreviewKeyDown += (s,e) => {
                if (e.Key != Key.Escape) return;
                e.Handled = true;
                CloseTimelineMixer(true);
            };
            B("MixerClose").Click += delegate { CloseTimelineMixer(true); };
            popup.Opened += delegate {
                overlay.MaxHeight = Math.Max(160,Math.Min(366, C<Grid>("EditorPage").ActualHeight - 86));
                AutomationProperties.SetItemStatus(toggle,"Aberto");
                RefreshMixer();
                Window.Dispatcher.BeginInvoke(DispatcherPriority.Input,new Action(delegate {
                    if (popup.IsOpen && !overlay.IsKeyboardFocusWithin) B("MixerClose").Focus();
                }));
            };
            popup.Closed += delegate { AutomationProperties.SetItemStatus(toggle,"Recolhido"); };
            C<StackPanel>("TimelineAudioBar").IsVisibleChanged += delegate {
                if (!toggle.IsVisible) CloseTimelineMixer(false);
            };

            var panel = C<StackPanel>("MixerChannels");
            mixerEmpty = new TextBlock { Text="Adicione um vídeo para ajustar as faixas. O volume geral já vale para os próximos vídeos da fila.", TextWrapping=TextWrapping.Wrap, Margin=new Thickness(0,0,0,5) };
            mixerEmpty.SetResourceReference(TextBlock.ForegroundProperty,"Halo.Text.Secondary");
            panel.Children.Add(mixerEmpty);
            var actions = new WrapPanel { Margin=new Thickness(0,0,0,6) };
            panel.Children.Add(actions);
            mixerAdd = LayerButton(actions,"＋ Camada","MixerAddLayer",async delegate {
                CloseTimelineMixer(false);
                await PickAdditionalLayer();
                OpenTimelineMixer();
            });
            AutomationProperties.SetName(mixerAdd,"Adicionar camada de vídeo ou áudio");
            mixerPreview = LayerButton(actions,"Gerar prévia","MixerPreview",async delegate {
                CloseTimelineMixer(false);
                await PrepareMixerPreview();
            });
            mixerRows = new StackPanel();
            panel.Children.Add(mixerRows);

            var tools = (StackPanel)B("TrackZoomIn").Parent;
            timelineAdd = LayerButton(tools,"＋ Camada","LayerAdd",async delegate { await PickAdditionalLayer(); });
            AutomationProperties.SetName(timelineAdd,"Adicionar camada de vídeo ou áudio");
            timelineAdd.ToolTip="Adicionar uma camada de vídeo ou de áudio";
            tools.Children.Remove(timelineAdd);
            tools.Children.Insert(1,timelineAdd);
            addedLayerRows = new StackPanel();
            clipEditor.Children.Insert(clipEditor.Children.IndexOf((Grid)laneSurfaces[2].Parent)+1, addedLayerRows);
            RefreshMixer();
        }

        void ApplyInitialMixerSettings(Job job)
        {
            job.Layers.MasterGain = initialMixerGain;
            job.Layers.MasterMuted = initialMixerMuted;
        }

        void OpenTimelineMixer()
        {
            var toggle = C<ToggleButton>("TimelineMixerToggle");
            if (toggle.IsVisible) toggle.SetCurrentValue(ToggleButton.IsCheckedProperty,true);
        }

        void CloseTimelineMixer(bool restoreFocus)
        {
            var toggle = C<ToggleButton>("TimelineMixerToggle");
            toggle.SetCurrentValue(ToggleButton.IsCheckedProperty,false);
            if (restoreFocus && toggle.IsVisible) toggle.Focus();
        }

        void RefreshMixer()
        {
            if (mixerRows == null) return;
            var job = Active;
            bool ready = job != null && job.OriginalInfo != null;
            var master = C<ToggleButton>("TimelineMasterMute");
            master.IsEnabled = C<Slider>("TimelineMasterGain").IsEnabled = !busy && (job == null || ready);
            syncingMixer = true;
            try
            {
                refreshMasterGain();
                master.IsChecked = job == null ? initialMixerMuted : job.Layers.MasterMuted;
                UpdateMixerMute(master, master.IsChecked == true ? "Reativar áudio geral" : "Silenciar áudio geral");
            }
            finally { syncingMixer = false; }
            mixerAdd.IsEnabled = timelineAdd.IsEnabled = ready && !busy && !mixerImporting;
            mixerPreview.IsEnabled = ready && !busy;
            mixerRows.IsEnabled = ready && !busy;
            mixerEmpty.Visibility = VisibleWhen(!ready);
            if (!C<Popup>("MixerPopup").IsOpen) { mixerTracks = null; return; }
            bool musicSource=ready && (job.Layers.MusicFile!=null || Music!=null);
            string tracks = ready ? (job.Layers.Detached ? "detached" : "linked") + "|music:" + musicSource + "|" + string.Join("|",job.Layers.Additional.Select(layer=>layer.Id)) : "";
            if (mixerJob == job && mixerTracks == tracks)
            {
                syncingMixer = true;
                try { foreach (var sync in mixerReadback) sync(); }
                finally { syncingMixer = false; }
                return;
            }
            mixerJob = job;
            mixerTracks = tracks;
            mixerRows.Children.Clear();
            mixerReadback.Clear();
            if (!ready) return;

            if (job.Layers.Detached)
                AddMixerStrip("A1 · Som do vídeo separado", "MixerOriginal", seq=>seq.SoundGain, seq=>seq.SoundMuted,
                    (seq,gain)=>seq.SoundGain=gain, (seq,mute)=>seq.SoundMuted=mute);
            else
                AddMixerStrip("V1 · Som do vídeo", "MixerVideo", seq=>seq.PictureGain, seq=>seq.PictureMuted,
                    (seq,gain)=>seq.PictureGain=gain, (seq,mute)=>seq.PictureMuted=mute);
            AddMixerStrip("Música", "MixerMusic", seq=>seq.MusicGain, seq=>seq.MusicMuted,
                (seq,gain)=>seq.MusicGain=gain, (seq,mute)=>seq.MusicMuted=mute, hasSource:musicSource);
            int video = 1, audio = 1;
            foreach (var item in job.Layers.Additional)
            {
                string id = item.Id;
                string label = MixerLayerName(item, ref video, ref audio);
                AddMixerStrip(label, "MixerLayer"+id, seq=>GetMixerLayer(seq,id).Gain, seq=>GetMixerLayer(seq,id).Muted,
                    (seq,gain)=>GetMixerLayer(seq,id).Gain=gain, (seq,mute)=>GetMixerLayer(seq,id).Muted=mute,
                    () => EditLayer(seq=>seq.Additional.RemoveAll(layer=>layer.Id==id)>0));
            }
        }

        static AdditionalLayer GetMixerLayer(LayerSequence sequence,string id) { return sequence.Additional.Find(layer=>layer.Id==id); }

        static string MixerLayerName(AdditionalLayer item,ref int video,ref int audio)
        {
            return (item.Video ? "V" + (++video) : "A" + (++audio)) + " · " + Path.GetFileNameWithoutExtension(item.File);
        }

        void AddMixerStrip(string title,string id,Func<LayerSequence,double> readGain,Func<LayerSequence,bool> readMute,
            Action<LayerSequence,double> setGain,Action<LayerSequence,bool> setMute,Action remove = null,bool hasSource = true)
        {
            var owner = Active;
            var body = new StackPanel { Margin=new Thickness(0,0,0,4) };
            var panel = new Border { Child=body, BorderThickness=new Thickness(0,1,0,0), Padding=new Thickness(2,5,2,3) };
            panel.SetResourceReference(Border.BorderBrushProperty,"Halo.Separator");
            panel.IsEnabled=hasSource;
            if(!hasSource)
            {
                panel.ToolTip="Adicione uma música para ajustar este canal.";
                ToolTipService.SetShowOnDisabled(panel,true);
                AutomationProperties.SetHelpText(panel,"Canal sem fonte de música. Use Adicionar música na linha do tempo.");
            }
            mixerRows.Children.Add(panel);
            var heading = new DockPanel();
            body.Children.Add(heading);
            if (remove != null)
            {
                var delete = MixerIcon("\uE74D","Remover " + title);
                DockPanel.SetDock(delete,Dock.Right);
                heading.Children.Add(delete);
                delete.Click += delegate { if (Active==owner) remove(); };
            }
            var mute = new ToggleButton { Style=(Style)Window.FindResource("MixerMuteButton"), Width=26, Height=25, Padding=new Thickness(2), Margin=new Thickness(4,0,4,0), Cursor=System.Windows.Input.Cursors.Hand };
            string muteName = "Silenciar " + title;
            AutomationProperties.SetName(mute,muteName);
            AutomationProperties.SetAutomationId(mute,id+"Mute");
            ToolTipService.SetToolTip(mute,muteName);
            DockPanel.SetDock(mute,Dock.Right);
            heading.Children.Add(mute);
            Action muteIcon = () => UpdateMixerMute(mute,mute.IsChecked==true?"Reativar " + title:muteName);
            mute.IsChecked = readMute(owner.Layers);
            muteIcon();
            mute.Click += delegate {
                if (Active!=owner || busy) return;
                muteIcon();
                EditLayer(seq=> { setMute(seq,mute.IsChecked==true); return true; });
            };
            heading.Children.Add(new TextBlock{Text=title,ToolTip=title,TextTrimming=TextTrimming.CharacterEllipsis,VerticalAlignment=VerticalAlignment.Center,FontWeight=FontWeights.SemiBold});
            var level = new DockPanel { Margin=new Thickness(1,1,1,0) };
            body.Children.Add(level);
            var value = new TextBlock { Width=41, TextAlignment=TextAlignment.Right, VerticalAlignment=VerticalAlignment.Center };
            value.SetResourceReference(TextBlock.ForegroundProperty,"Halo.Text.Secondary");
            DockPanel.SetDock(value,Dock.Right);
            level.Children.Add(value);
            var slider = new Slider { Minimum=0, Maximum=100, Value=100*readGain(owner.Layers), SmallChange=1, LargeChange=10, TickFrequency=1,
                IsSnapToTickEnabled=true, Style=(Style)Window.FindResource("InspectorSlider"), Margin=new Thickness(0,0,4,0) };
            AutomationProperties.SetName(slider,"Volume de " + title);
            AutomationProperties.SetAutomationId(slider,id+"Gain");
            level.Children.Add(slider);
            var readback = WireMixerGain(slider,value,() => readGain(owner.Layers),gain => {
                if (Active==owner && !busy) EditLayer(seq=> { setGain(seq,gain); return true; });
            });
            mixerReadback.Add(delegate {
                readback();
                bool muted=readMute(owner.Layers);
                if (mute.IsChecked!=muted) { mute.IsChecked=muted; muteIcon(); }
            });
        }

        static void UpdateMixerMute(ToggleButton button,string action)
        {
            string glyph = button.IsChecked==true ? "\uE74F" : "\uE767";
            var icon = button.Content as TextBlock;
            if (icon == null)
            {
                icon = new TextBlock { FontFamily=new FontFamily("Segoe MDL2 Assets"), FontSize=13 };
                button.Content = icon;
            }
            icon.Text = glyph;
            AutomationProperties.SetName(button,action);
            button.ToolTip = action;
        }

        Action WireMixerGain(Slider slider,TextBlock value,Func<double> read,Action<double> write)
        {
            value.Text = slider.Value.ToString("0") + "%";
            bool dragging = false;
            Action apply = () => {
                double gain = slider.Value / 100;
                if (!syncingMixer && Math.Abs(read()-gain) >= .0001) write(gain);
            };
            slider.AddHandler(Thumb.DragStartedEvent,new DragStartedEventHandler(delegate { dragging=true; }));
            slider.AddHandler(Thumb.DragCompletedEvent,new DragCompletedEventHandler((s,e)=> { dragging=false; if (e.Canceled) RefreshMixer(); else apply(); }));
            slider.ValueChanged += delegate { value.Text=slider.Value.ToString("0")+"%"; if (!dragging) apply(); };
            return delegate { if (!dragging) slider.Value = 100 * read(); };
        }

        static Button MixerIcon(string glyph,string name)
        {
            var button = new Button { Width=25, Height=25, Padding=new Thickness(2), ToolTip=name,
                Content=new TextBlock{Text=glyph,FontFamily=new FontFamily("Segoe MDL2 Assets"),FontSize=13} };
            AutomationProperties.SetName(button,name);
            return button;
        }

        async Task PickAdditionalLayer()
        {
            if (busy || mixerImporting || Active == null || Active.OriginalInfo == null) return;
            var dialog = new OpenFileDialog { Title="Adicionar camada", Filter="Vídeo ou áudio|*.mp4;*.mov;*.mkv;*.avi;*.webm;*.mp3;*.wav;*.m4a;*.aac;*.flac;*.ogg;*.opus;*.wma|Todos os arquivos|*.*" };
            if (dialog.ShowDialog(Window) == true) await AddMixerLayerFile(dialog.FileName);
        }

        internal async Task<bool> AddMixerLayerFile(string file)
        {
            var job = Active;
            if (busy || mixerImporting || job == null || job.OriginalInfo == null) return false;
            double at = layerEditing ? layerCursor : 0;
            mixerImporting = true;
            RefreshMixer();
            try
            {
                var probe = await Task.Run(()=>Media.Inspect(file,lifetime.Token));
                if (closed || busy || Active != job) return false;
                bool video = !string.IsNullOrEmpty(probe.Vid);
                double duration = video ? probe.Duration : probe.Audio;
                if (!video && string.IsNullOrEmpty(probe.Aud) || !(duration > 0))
                { Status("Escolha um arquivo de vídeo ou de áudio válido para a camada."); return false; }
                if (video && 10-at < 1/LayerFps || !video && 10-at < .01) at=0;
                double length = Math.Min(10-at,duration);
                if (video && length < 1/LayerFps) { Status("Esse vídeo é curto demais para ocupar um quadro da camada."); return false; }
                var added = new AdditionalLayer { Id=Guid.NewGuid().ToString("N"), File=Path.GetFullPath(file), Video=video, At=at, From=0, Length=length };
                EditLayer(seq=> { seq.Additional.Add(added); return true; });
                if (!layerEditing) clipToggle.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                Status("Camada adicionada. Ajuste seu volume no Mixer.");
                return true;
            }
            catch (OperationCanceledException) { return false; }
            catch (Exception error) { if (!closed) Status("Não foi possível abrir a camada. " + error.GetBaseException().Message); return false; }
            finally { mixerImporting=false; if (!closed) RefreshMixer(); }
        }

        async Task PrepareMixerPreview()
        {
            var job=Active;
            if (job==null || busy) return;
            bool musical=Music!=null && (layerMusical || (job.Preview!=null && !job.Manual));
            if (job.Preview==null || job.Manual==musical) await PrepareBatch(musical,job);
            if (Active==job && job.Preview!=null) ChooseMonitor(true);
        }

        void DrawAdditionalLayers()
        {
            if (addedLayerRows==null) return;
            addedLayerRows.Children.Clear();
            if (Active==null) return;
            int video=1, audio=1;
            foreach (var item in Active.Layers.Additional)
            {
                var layer=item;
                string label=MixerLayerName(layer,ref video,ref audio);
                var row=new Grid {Height=LayerRowHeight,Margin=new Thickness(1,0,1,1)};
                row.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(LayerHeader)});
                row.ColumnDefinitions.Add(new ColumnDefinition());
                var channel=LayerHeading(label,layer.Video);
                row.Children.Add(channel);
                var surface=new Canvas {ClipToBounds=true,ToolTip=label};
                surface.SetResourceReference(Panel.BackgroundProperty,"Halo.Surface");
                Grid.SetColumn(surface,1);
                row.Children.Add(surface);
                var body = new StackPanel { Margin=new Thickness(5,0,5,1) };
                body.Children.Add(new TextBlock { Text=Path.GetFileName(layer.File), TextTrimming=TextTrimming.CharacterEllipsis,
                    FontSize=12, FontWeight=FontWeights.SemiBold, Foreground=LayerContentInk });
                var wave = ReadLayerWave(layer.File, null, layer.From, layer.From + layer.Length, !layer.Video);
                if (wave != null && !layer.Muted)
                    body.Children.Add(new LayerWaveDisplay(wave, layer.From, layer.Length, layer.Gain) { Height=18 });
                else
                    body.Children.Add(new TextBlock { Text=layer.Muted?"Silenciado":TrackTimeText(layer.At)+" – "+TrackTimeText(layer.At+layer.Length),
                        FontSize=11, Foreground=LayerContentInk, TextTrimming=TextTrimming.CharacterEllipsis });
                var block=new Border { Height=LayerRowHeight-3, CornerRadius=new CornerRadius(4),
                    BorderThickness=new Thickness(1), ClipToBounds=true, Child=body };
                block.SetResourceReference(Border.BackgroundProperty,layer.Video?"Halo.Layer.Video":"Halo.Layer.Audio");
                block.SetResourceReference(Border.BorderBrushProperty,layer.Video?"Halo.Layer.Video":"Halo.Layer.Audio");
                Canvas.SetTop(block,1);
                surface.Children.Add(block);
                surface.SizeChanged += delegate {
                    Canvas.SetLeft(block,(layer.At-editFrom)*surface.ActualWidth/editSpan);
                    block.Width=Math.Max(0,layer.Length*surface.ActualWidth/editSpan-1);
                };
                surface.MouseLeftButtonUp+=delegate { OpenTimelineMixer(); };
                addedLayerRows.Children.Add(row);
            }
        }
    }
}
