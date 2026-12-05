using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using Microsoft.Win32;

namespace Amk
{
    internal sealed partial class Studio
    {
        StackPanel clipEditor;
        ScrollViewer clipScroll;
        Canvas[] laneSurfaces;
        Line[] editNeedles;
        TextBlock clipDescription;
        Button clipToggle, layerAddMusic;
        Slider clipVolume;
        CheckBox clipMute;
        CheckBox mixVoice;
        TextBox musicOffset;
        WrapPanel musicOptions;
        Job layerJob;
        LayerLane selectedLane;
        int selectedBlock;
        double layerCursor, editFrom, editSpan=10;
        bool layerWriting, layerEditing, layerMusical, seekingFromLayer;
        enum LayerPointerMode { Seek, Move, Start, End }
        sealed class LayerGesture
        {
            internal Job Owner;
            internal LayerLane Lane;
            internal int Index;
            internal Point Down;
            internal LayerPointerMode Mode;
            internal LayerSequence Preview;
            internal double Time;
            internal bool Reorder;
            internal int PreviewIndex;
        }
        LayerGesture layerGesture;
        double MinLayerSpan { get { return Math.Max(.15, 4 / LayerFps); } }

        readonly Dictionary<Job,List<LayerSequence>> undoLayers=new Dictionary<Job,List<LayerSequence>>();
        readonly Dictionary<Job,List<LayerSequence>> redoLayers=new Dictionary<Job,List<LayerSequence>>();
        static readonly string[] laneNames={"V1 · Vídeo","A1 · Original","Música"};

        void InitLayerEditor()
        {
            var expander=C<Expander>("TracksPanel");
            var oldBody=(UIElement)expander.Content;
            expander.Content=null;
            var deck=new Grid(); expander.Content=deck; deck.Children.Add(oldBody);
            clipEditor=new StackPanel();
            clipScroll=new ScrollViewer { Content=clipEditor, VerticalScrollBarVisibility=ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled, Visibility=Visibility.Collapsed };
            clipScroll.Resources.Add(typeof(ScrollBar), LayerScrollbarStyle());
            deck.Children.Add(clipScroll);
            var header=(StackPanel)B("TrackZoomIn").Parent;
            clipToggle=LayerButton(header,"Editar clipes","LayerEditToggle",delegate {
                layerEditing=!layerEditing;
                if(layerEditing) expander.IsExpanded=true;
                oldBody.Visibility=layerEditing?Visibility.Collapsed:Visibility.Visible;
                clipScroll.Visibility=layerEditing?Visibility.Visible:Visibility.Collapsed;
                clipToggle.Content=layerEditing?"Ver miniaturas":"Editar clipes";
                L("TrackTime").Visibility = layerEditing ? Visibility.Collapsed : Visibility.Visible;
                if(layerEditing) { StopTracks(); layerJob=null; RefreshLayerClock(); clipToggle.Focus(); } else UpdateTracks();
            });
            header.Children.Remove(clipToggle); header.Children.Insert(0,clipToggle);
            var tools=new WrapPanel { Margin=new Thickness(1,0,1,3), MinHeight=28 };
            clipEditor.Children.Add(tools);
            var split=LayerButton(tools,"Dividir","LayerSplit",delegate { SplitLayer(); });
            LayerToolbarIcon(split,"\uE8C6","Dividir no cursor (Ctrl+B)");
            var edit=new Button { Content="Editar ▾",Padding=new Thickness(6,2,6,2),Margin=new Thickness(2), ContextMenu=CreateLayerMenu() };
            AutomationProperties.SetAutomationId(edit, "LayerEditMenu");
            LayerToolbarAction(edit);
            tools.Children.Add(edit);
            var groupBreak=new Border { Width=1, Height=17, Margin=new Thickness(5,0,5,0), VerticalAlignment=VerticalAlignment.Center };
            groupBreak.SetResourceReference(Border.BackgroundProperty,"Halo.Separator");
            tools.Children.Add(groupBreak);
            layerAddMusic=LayerButton(tools,"Adicionar música","LayerAddMusic",delegate { PickLayerMusic(); });
            LayerToolbarAction(layerAddMusic);
            layerAddMusic.ToolTip="Escolher uma música para a edição";
            AutomationProperties.SetName(layerAddMusic,"Adicionar música às camadas");
            edit.Click+=delegate { edit.ContextMenu.PlacementTarget=edit;edit.ContextMenu.Placement=PlacementMode.Bottom;edit.ContextMenu.IsOpen=true; };
            layerSnap = new CheckBox { Content="Ímã", IsChecked=true, Margin=new Thickness(7,0,6,0),
                VerticalAlignment=VerticalAlignment.Center,
                ToolTip="Encaixar a agulha e os clipes na borda mais próxima" };
            AutomationProperties.SetName(layerSnap, "Ímã da linha do tempo");
            layerSnap.SetResourceReference(Control.ForegroundProperty,"Halo.Text");
            tools.Children.Add(layerSnap);
            var preview=LayerButton(tools,"Reproduzir prévia","LayerPreview",async delegate {
                if(Active==null || busy) return;
                bool musical=layerMusical && Music!=null;
                if(Active.Preview==null || Active.Manual==musical) await PrepareBatch(musical,Active);
                if(Active!=null && Active.Preview!=null) { ChooseMonitor(true);SeekResult(layerCursor); if(!playingB)Play(true); }
            });
            LayerToolbarIcon(preview,"\uE768","Reproduzir prévia");
            tools.Children.Add(HelpButton("LayerEdit"));
            InitLayerRuler();
            laneSurfaces=new Canvas[3]; editNeedles=new Line[3];
            for(int k=0;k<3;k++)
            {
                var lane=(LayerLane)k;
                var row=new Grid { Height=LayerRowHeight,Margin=new Thickness(1,0,1,1) };
                row.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(LayerHeader)});
                row.ColumnDefinitions.Add(new ColumnDefinition());clipEditor.Children.Add(row);
                var laneHeader=new Border{Child=LayerHeading(laneNames[k],lane==LayerLane.Picture), Background=Brushes.Transparent, Focusable=true};
                AutomationProperties.SetName(laneHeader,"Cabeçalho da faixa " + laneNames[k]);
                row.Children.Add(laneHeader);
                var surface=new Canvas{ClipToBounds=true,Focusable=true};
                surface.SetResourceReference(Panel.BackgroundProperty,"Halo.Surface");
                AutomationProperties.SetName(surface,laneNames[k]); Grid.SetColumn(surface,1);row.Children.Add(surface);
                laneSurfaces[k]=surface;
                surface.SizeChanged+=delegate { DrawLayerRows(); };
                WireLayerPointer(surface,lane);
                WireLayerMenus(surface,laneHeader,lane);
            }
            InitLayerPan();
            var audioRow=new WrapPanel{Margin=new Thickness(0,3,0,1)};
            clipEditor.Children.Add(audioRow);
            audioRow.Children.Add(new TextBlock{Text="Volume",VerticalAlignment=VerticalAlignment.Center,Margin=new Thickness(3,0,5,0)});
            clipVolume=new Slider{Minimum=0,Maximum=100,Width=98,SmallChange=1,LargeChange=10,TickFrequency=1,IsSnapToTickEnabled=true,VerticalAlignment=VerticalAlignment.Center};
            AutomationProperties.SetName(clipVolume,"Volume do trecho selecionado"); audioRow.Children.Add(clipVolume);
            clipMute=new CheckBox{Content="Silenciar",Margin=new Thickness(6,0,6,0),VerticalAlignment=VerticalAlignment.Center};
            clipMute.SetResourceReference(Control.ForegroundProperty,"Halo.Text");
            audioRow.Children.Add(clipMute);
            clipDescription=new TextBlock{FontSize=11,VerticalAlignment=VerticalAlignment.Center};audioRow.Children.Add(clipDescription);
            mixVoice=new CheckBox{Content="Incluir som original no Beat Sync",Margin=new Thickness(4)};
            mixVoice.SetResourceReference(Control.ForegroundProperty,"Halo.Text");
            clipEditor.Children.Add(mixVoice);mixVoice.Click+=delegate { if(!layerWriting)
                EditLayer(seq=>{seq.OriginalInBeat=mixVoice.IsChecked==true;return true;}); };
            musicOptions=new WrapPanel{Margin=new Thickness(4,2,2,0)};clipEditor.Children.Add(musicOptions);
            musicOptions.Children.Add(new TextBlock{Text="Começar a música em (s)",VerticalAlignment=VerticalAlignment.Center});
            musicOffset=new TextBox{Width=63,Padding=new Thickness(4,2,4,2),Margin=new Thickness(5,0,2,0)};
            AutomationProperties.SetName(musicOffset,"Início no arquivo de áudio, em segundos");musicOptions.Children.Add(musicOffset);
            LayerButton(musicOptions,"Usar trecho","LayerSetMusicStart",delegate { SetMusicOffset(); });
            musicOffset.PreviewKeyDown+=(sender,e)=>{if(e.Key==Key.Enter){SetMusicOffset();e.Handled=true;}};
            clipVolume.ValueChanged+=delegate { if(!layerWriting) SetLayerGain(clipVolume.Value/100,false); };
            clipMute.Click+=delegate { if(!layerWriting) SetLayerGain(null,clipMute.IsChecked==true); };
            clipEditor.PreviewKeyDown+=(s,e)=>{
                if(busy || Active==null || e.IsRepeat || e.OriginalSource is TextBox) return;
                if(e.Key==Key.B && Keyboard.Modifiers==ModifierKeys.Control) SplitLayer();
                else if(e.Key==Key.Z && Keyboard.Modifiers==ModifierKeys.Control) LayerUndo(false);
                else if(e.Key==Key.Y && Keyboard.Modifiers==ModifierKeys.Control ||
                    e.Key==Key.Z && Keyboard.Modifiers==(ModifierKeys.Control|ModifierKeys.Shift)) LayerUndo(true);
                else if(e.Key==Key.Delete && Keyboard.Modifiers==ModifierKeys.None) DeleteLayer();
                else return;
                e.Handled=true;
            };
            clipEditor.PreviewMouseWheel += (sender,e) =>
            {
                if (Active == null || busy || e.Delta == 0) return;
                var surface = laneSurfaces.FirstOrDefault(lane => lane.IsMouseOver) ?? (layerRuler.IsMouseOver ? layerRuler : null);
                if (surface == null) return;
                ModifierKeys modifiers = Keyboard.Modifiers;
                if (ZoomWheelModifiers(modifiers))
                    ZoomLayerEdit(e.Delta > 0 ? 1.25 : .8, LayerTimeAt(e.GetPosition(surface).X, surface.ActualWidth));
                else if (modifiers == ModifierKeys.None && editSpan < 10)
                    PanLayerEdit(-e.Delta / 120d * editSpan * .18);
                else return;
                e.Handled = true;
            };
            EventHandler repaint=delegate { if(!closed && layerEditing) DrawLayerRows(); };
            HaloTheme.Changed+=repaint;
            Window.Closed+=delegate { HaloTheme.Changed-=repaint; };
        }
        static void LayerToolbarAction(Button button)
        {
            button.Background=Brushes.Transparent;
            button.BorderBrush=Brushes.Transparent;
            button.MinHeight=26;
            button.FontSize=12;
            button.Padding=new Thickness(7,3,7,3);
        }
        static void LayerToolbarIcon(Button button,string glyph,string name)
        {
            LayerToolbarAction(button);
            button.Width=29;
            button.Padding=new Thickness(3);
            button.Content=new TextBlock {Text=glyph,FontFamily=new FontFamily("Segoe MDL2 Assets"),FontSize=14};
            button.ToolTip=name;
            AutomationProperties.SetName(button,name);
        }
        static Button LayerButton(Panel panel,string text,string id,RoutedEventHandler action)
        {
            var button=new Button{Content=text,Padding=new Thickness(6,2,6,2),Margin=new Thickness(1)};
            AutomationProperties.SetAutomationId(button,id); button.Click+=action;panel.Children.Add(button);return button;
        }
        double LayerFps {get {return Active==null||Active.OriginalInfo==null?30:Active.Framing.Fps>0?Active.Framing.Fps:Math.Max(1,Active.OriginalInfo.Fps);}}
        void RefreshLayerClock()
        {
            if(!layerEditing || clipEditor==null || clipDescription==null) return;
            clipEditor.IsEnabled=Active!=null && Active.OriginalInfo!=null && !busy;
            layerAddMusic.IsEnabled=Active!=null && Active.OriginalInfo!=null && !busy;
            if(layerJob!=Active)
            {
                layerGesture=null;layerJob=Active;selectedLane=LayerLane.Picture;selectedBlock=0;layerCursor=0;editFrom=0;editSpan=10;
                layerMusical=Active!=null && Active.Preview!=null && !Active.Manual;
                DrawLayerRows();
            }
            DrawLayerNavigation();
            if(Active==null || Active.OriginalInfo==null) return;
            bool musicalBefore=layerMusical;
            if(C<TabItem>("BeatTab").IsSelected) layerMusical=true;
            else if(C<TabItem>("MontageTab").IsSelected) layerMusical=false;
            if(musicalBefore!=layerMusical)DrawLayerRows();
            if(showResult) layerCursor=MonitorPosition(Active);
            else if(!seekingFromLayer && (playingA || previousLayerSource!=MonitorPosition(Active))) layerCursor=SequenceAtSource(MonitorPosition(Active));
            previousLayerSource=MonitorPosition(Active);
            DrawLayerNeedles();
        }
        double previousLayerSource=double.NaN;
        double SequenceAtSource(double source)
        {
            var j=Active; double t=source-j.TrimStart;
            var p=j.Plan??j.Suggested;
            if(layerMusical && p!=null && p.Marks!=null)
            {
                t=source-(j.Preview!=null?j.UsedVideoStart:j.TrimStart);
                for(int i=1;i<p.Marks.Count;i++) if(t<=p.Marks[i].Source) {
                    var a=p.Marks[i-1];var b=p.Marks[i];t=a.Target+(t-a.Source)*(b.Target-a.Target)/(b.Source-a.Source);break;
                }
            }
            else { double start,end;LayerSourceBounds(out start,out end);t=10*(source-start)/Math.Max(.001,end-start); }
            foreach(var c in j.Layers.Lane(LayerLane.Picture)) if(t>=c.From && t<c.From+c.Length) return c.At+t-c.From;
            return layerCursor;
        }
        void LayerSourceBounds(out double start,out double end)
        {
            var j=Active;start=j.TrimStart;end=j.TrimEnd;
            if(j.Preview!=null) {start=j.UsedVideoStart;end=j.UsedVideoEnd;return;}
            if(!layerMusical && end-start>10) {
                if(j.KeyTime.HasValue && j.KeyTime.Value>=start+10)start=Math.Min(end-10,j.KeyTime.Value-5);
                end=start+10;
            }
        }
        void WireLayerPointer(Canvas surface, LayerLane lane)
        {
            surface.MouseLeftButtonDown += (sender,e) =>
            {
                if (Active == null || busy) return;
                if (lane == LayerLane.Music && Active.Layers.MusicFile == null && !layerMusical)
                {
                    PickLayerMusic();
                    e.Handled = true;
                    return;
                }
                Point point = e.GetPosition(surface);
                int index;
                var mode = LayerPointerAt(surface, lane, point.X, out index);
                double time = LayerTimeAt(point.X, surface.ActualWidth);
                selectedLane = lane;
                selectedBlock = index;
                if (mode == LayerPointerMode.Start || mode == LayerPointerMode.End)
                    time = mode == LayerPointerMode.Start ? CurrentBlock().At : CurrentBlock().End;
                else if (mode == LayerPointerMode.Seek)
                    time = LayerMagnet(time, surface.ActualWidth, LayerEdges(Active.Layers.Lane(lane), -1));
                SeekLayerCursor(time);
                layerGesture = new LayerGesture { Owner = Active, Lane = lane, Index = index, Mode = mode, Down = point };
                surface.Focus();
                surface.CaptureMouse();
                DrawLayerRows();
                e.Handled = true;
            };
            surface.MouseMove += (sender,e) =>
            {
                if (Active == null || busy) return;
                double x = e.GetPosition(surface).X;
                if (layerGesture != null && surface.IsMouseCaptured)
                {
                    UpdateLayerGesture(surface, x);
                    return;
                }
                int index;
                var mode = LayerPointerAt(surface, lane, x, out index);
                surface.Cursor = mode == LayerPointerMode.Start || mode == LayerPointerMode.End ? Cursors.SizeWE :
                    mode == LayerPointerMode.Move ? Cursors.SizeAll : Cursors.Cross;
                string tooltip = index < 0 ? null : TrackTimeText(Active.Layers.Lane(lane)[index].At) + " – " +
                    TrackTimeText(Active.Layers.Lane(lane)[index].End);
                if (!Equals(surface.ToolTip, tooltip)) surface.ToolTip = tooltip;
            };
            surface.MouseLeftButtonUp += (sender,e) =>
            {
                if (layerGesture == null || !surface.IsMouseCaptured) return;
                UpdateLayerGesture(surface, e.GetPosition(surface).X);
                var gesture = layerGesture;
                layerGesture = null;
                surface.ReleaseMouseCapture();
                if (gesture.Owner == Active && gesture.Preview != null && !busy)
                {
                    EditLayer(seq =>
                    {
                        int index;
                        if (!ApplyLayerGesture(seq, gesture, out index)) return false;
                        selectedBlock = index;
                        var clip = CurrentBlock();
                        layerCursor = gesture.Mode == LayerPointerMode.End ? clip.End : clip.At;
                        return true;
                    });
                }
                else DrawLayerRows();
                e.Handled = true;
            };
            surface.LostMouseCapture += delegate
            {
                if (layerGesture == null) return;
                layerGesture = null;
                DrawLayerRows();
            };
            surface.KeyDown += (sender,e) =>
            {
                if (e.Key == Key.Escape && layerGesture != null)
                {
                    surface.ReleaseMouseCapture();
                    e.Handled = true;
                    return;
                }
                LayerLaneKey(e);
            };
        }

        void LayerLaneKey(KeyEventArgs e)
        {
            if (Active == null || busy) return;
            Key key = e.Key == Key.System ? e.SystemKey : e.Key;
            ModifierKeys modifiers = Keyboard.Modifiers;
            int zoom = ZoomDirection(key);
            if (zoom != 0 && (modifiers == ModifierKeys.None || modifiers == ModifierKeys.Control))
                ZoomLayerEdit(zoom > 0 ? 1.25 : .8);
            else if (key == Key.Left || key == Key.Right)
            {
                int sign = key == Key.Left ? -1 : 1;
                if (modifiers == ModifierKeys.Alt) StepLayer(sign);
                else if (modifiers == ModifierKeys.None)
                {
                    SeekLayerCursor(layerCursor + sign / LayerFps);
                    if (layerCursor < editFrom || layerCursor > editFrom + editSpan) PanLayerEdit(sign * editSpan / 2);
                    else DrawLayerNeedles();
                }
                else return;
            }
            else return;
            e.Handled = true;
        }

        double LayerTimeAt(double x, double width)
        {
            return editFrom + Math.Max(0, Math.Min(1, x / Math.Max(1, width))) * editSpan;
        }

        LayerPointerMode LayerPointerAt(Canvas surface, LayerLane lane, double x, out int index)
        {
            var clips = Active.Layers.Lane(lane);
            double time = LayerTimeAt(x, surface.ActualWidth);
            double perPixel = editSpan / Math.Max(1, surface.ActualWidth);
            index = clips.FindIndex(clip => clip.Contains(Math.Min(9.999999, time)));
            if (index < 0)
            {
                if (selectedLane != lane || selectedBlock < 0 || selectedBlock >= clips.Count) return LayerPointerMode.Seek;
                var selected = clips[selectedBlock];
                double tolerance = Math.Min(LayerHandleWidth * perPixel, selected.Length / 3);
                if (Math.Abs(time - selected.At) > tolerance && Math.Abs(time - selected.End) > tolerance)
                    return LayerPointerMode.Seek;
                index = selectedBlock;
                return Math.Abs(time - selected.At) < Math.Abs(time - selected.End) ? LayerPointerMode.Start : LayerPointerMode.End;
            }
            var target = clips[index];
            double handle = Math.Min(LayerHandleWidth * perPixel, target.Length / 3);
            if (time - target.At <= handle) return LayerPointerMode.Start;
            if (target.End - time <= handle) return LayerPointerMode.End;
            return LayerPointerMode.Move;
        }

        static IEnumerable<double> LayerEdges(List<LayerClip> clips, int except)
        {
            return clips.Where((clip,index) => index != except).SelectMany(clip => new[] { clip.At, clip.End });
        }

        double LayerMagnet(double time, double width, IEnumerable<double> positions)
        {
            if (layerSnap == null || layerSnap.IsChecked != true) return time;
            double edge = positions.Concat(new[] { 0d, 10d }).OrderBy(at => Math.Abs(at - time)).First();
            return Math.Abs(edge - time) <= LayerHandleWidth * editSpan / Math.Max(1,width) ? edge : time;
        }

        void UpdateLayerGesture(Canvas surface, double x)
        {
            var gesture = layerGesture;
            if (gesture == null || gesture.Owner != Active || busy) return;
            double time = LayerTimeAt(x, surface.ActualWidth);
            var clips = Active.Layers.Lane(gesture.Lane);
            if (gesture.Mode == LayerPointerMode.Seek)
            {
                SeekLayerCursor(LayerMagnet(time, surface.ActualWidth, LayerEdges(clips, -1)));
                DrawLayerNeedles();
                return;
            }

            bool isMove = gesture.Mode == LayerPointerMode.Move;
            double threshold = isMove ? SystemParameters.MinimumHorizontalDragDistance : 1.5;
            var before = gesture.Preview;
            gesture.Preview = null;
            if (Math.Abs(x - gesture.Down.X) >= threshold && gesture.Index < clips.Count)
            {
                var clip = clips[gesture.Index];
                var edges = LayerEdges(clips, gesture.Index);
                double origin = gesture.Mode == LayerPointerMode.End ? clip.End : clip.At;
                double proposed = origin + time - LayerTimeAt(gesture.Down.X, surface.ActualWidth);
                gesture.Reorder = isMove && clips.Any(other => other != clip && other.Contains(time));
                double start = LayerMagnet(proposed, surface.ActualWidth, edges);
                if (isMove && start == proposed)
                    start = LayerMagnet(proposed + clip.Length, surface.ActualWidth, edges) - clip.Length;
                gesture.Time = gesture.Reorder ? time : start;
                var scratch = Active.Layers.Copy();
                int index;
                if (ApplyLayerGesture(scratch, gesture, out index))
                {
                    gesture.Preview = scratch;
                    gesture.PreviewIndex = index;
                }
            }
            if (before != null || gesture.Preview != null) DrawLayerRows();
        }

        bool ApplyLayerGesture(LayerSequence sequence, LayerGesture gesture, out int newIndex)
        {
            var clips = sequence.Lane(gesture.Lane);
            newIndex = gesture.Index;
            if (newIndex < 0 || newIndex >= clips.Count) return false;
            if (gesture.Mode == LayerPointerMode.Start || gesture.Mode == LayerPointerMode.End)
                return sequence.Resize(gesture.Lane, newIndex, gesture.Time, gesture.Mode == LayerPointerMode.Start, LayerFps);
            if (!gesture.Reorder) return sequence.Slide(gesture.Lane, newIndex, gesture.Time, LayerFps);
            var moving = clips[newIndex];
            if (!sequence.Move(gesture.Lane, newIndex, gesture.Time, LayerFps)) return false;
            newIndex = clips.IndexOf(moving);
            return true;
        }
        void SeekLayerCursor(double t)
        {
            layerCursor=LayerSequence.Snap(t,LayerFps);
            if(showResult) { SeekResult(Math.Min(10-1/LayerFps,layerCursor)); UpdateMonitorTransport(); }
            else if(Active.OriginalInfo!=null)
            {
                double start,end;LayerSourceBounds(out start,out end);
                var plan=Active.Plan??Active.Suggested;double media=Active.Layers.PictureTime(layerCursor);
                seekingFromLayer=true;
                try { InspectOriginal(start+(layerMusical && plan!=null?plan.SourceAt(media):media*(end-start)/10));previousLayerSource=MonitorPosition(Active); }
                finally {seekingFromLayer=false;}
            }
        }
        void ZoomLayerEdit(double factor, double? anchorTime = null)
        {
            double anchor = anchorTime ?? layerCursor;
            double fraction = Math.Max(0, Math.Min(1, (anchor - editFrom) / editSpan));
            editSpan = Math.Max(MinLayerSpan, Math.Min(10, editSpan / factor));
            editFrom = Math.Max(0, Math.Min(10 - editSpan, anchor - fraction * editSpan));
            DrawLayerRows();
        }

        void PanLayerEdit(double change)
        {
            editFrom = Math.Max(0, Math.Min(10 - editSpan, editFrom + change));
            DrawLayerRows();
        }
        // Presence is a view concern. Missing sources and muted media retain their rows/data.
        bool LayerRowHasMedia(LayerSequence sequence, LayerLane lane)
        {
            if(Active==null || sequence==null || sequence.Lane(lane).Count==0) return false;
            if(lane==LayerLane.Sound) return sequence.Detached;
            if(lane==LayerLane.Music) return sequence.MusicFile!=null || (layerMusical && Music!=null);
            return true;
        }

        internal void DrawLayerRows()
        {
            if(!layerEditing || clipDescription==null || laneSurfaces==null)return;
            layerAddMusic.IsEnabled=Active!=null && Active.OriginalInfo!=null && !busy;
            if(!LayerRowHasMedia(Active==null?null:Active.Layers,selectedLane)) selectedBlock=-1;
            for (int k = 0; k < laneSurfaces.Length; k++)
            {
                var surface = laneSurfaces[k];
                var lane = (LayerLane)k;
                var seq = Active == null ? null : Active.Layers;
                bool projecting = layerGesture != null && layerGesture.Lane == lane && layerGesture.Preview != null;
                if (projecting) seq = layerGesture.Preview;
                int selected = projecting ? layerGesture.PreviewIndex : selectedBlock;
                surface.Children.Clear();
                editNeedles[k]=null;
                var row=(Grid)surface.Parent;
                bool hadFocus=row.IsKeyboardFocusWithin;
                bool visible=LayerRowHasMedia(seq,lane);
                row.Visibility=visible?Visibility.Visible:Visibility.Collapsed;
                if(!visible)
                {
                    if(hadFocus) clipToggle.Focus();
                    continue;
                }
                var clips=seq.Lane(lane);
                var wave=LayerWaveFor(lane,seq);
                for(int i=0;i<clips.Count;i++)
                {
                    var clip=clips[i];
                    if(clip.End<editFrom || clip.At>editFrom+editSpan || surface.ActualWidth<=0) continue;
                    double width=clip.Length*surface.ActualWidth/editSpan;
                    var block=LayerBlock(lane,clip,selectedLane==lane && selected==i,width,wave);
                    Canvas.SetLeft(block,(clip.At-editFrom)*surface.ActualWidth/editSpan);
                    Canvas.SetTop(block,1);
                    surface.Children.Add(block);
                }
                editNeedles[k]=new Line {Y1=0,Y2=LayerRowHeight,Stroke=LayerPlayheadInk,StrokeThickness=1,IsHitTestVisible=false};
                Panel.SetZIndex(editNeedles[k],2);
                surface.Children.Add(editNeedles[k]);
            }
            if(layerGesture==null)
            {
                DrawAdditionalLayers();
                UpdateLayerSelection();
            }
            DrawLayerNavigation();
            DrawLayerRuler();
            DrawLayerNeedles();
        }
        void DrawLayerNeedles()
        {
            if (editNeedles == null) return;
            double time = layerCursor;
            if (layerGesture != null && layerGesture.Preview != null)
            {
                var clip = layerGesture.Preview.Lane(layerGesture.Lane)[layerGesture.PreviewIndex];
                time = layerGesture.Mode == LayerPointerMode.End ? clip.End : clip.At;
            }
            double fraction = (time - editFrom) / editSpan;
            for (int i = 0; i < editNeedles.Length; i++)
                if (editNeedles[i] != null) editNeedles[i].X1 = editNeedles[i].X2 = fraction * laneSurfaces[i].ActualWidth;
            if (layerRulerNeedle != null) layerRulerNeedle.X1 = layerRulerNeedle.X2 = fraction * layerRuler.ActualWidth;
            if (layerRulerTime != null)
            {
                string label = Active == null ? "Tempo" : TrackTimeText(time);
                if (layerRulerTime.Text != label) layerRulerTime.Text = label;
            }
        }
        LayerClip CurrentBlock()
        {
            if(Active==null || !LayerRowHasMedia(Active.Layers,selectedLane))return null;var list=Active.Layers.Lane(selectedLane);
            return selectedBlock>=0 && selectedBlock<list.Count?list[selectedBlock]:null;
        }
        void UpdateLayerSelection()
        {
            layerWriting=true;
            try {
                var c=CurrentBlock();
                bool sound=c!=null && !(selectedLane==LayerLane.Picture && Active.Layers.Detached) &&
                    !(selectedLane==LayerLane.Music && Active.Layers.MusicFile==null && !layerMusical);
                clipVolume.IsEnabled=clipMute.IsEnabled=sound;
                clipVolume.Value=c==null?0:c.Gain*100;clipMute.IsChecked=c!=null && c.Muted;
                if(mixVoice!=null)
                {
                    mixVoice.Visibility=c!=null && layerMusical && selectedLane!=LayerLane.Music && Active!=null?Visibility.Visible:Visibility.Collapsed;
                    mixVoice.IsChecked=Active!=null && Active.Layers.OriginalInBeat;
                }
                if(musicOptions!=null)
                {
                    musicOptions.Visibility=c!=null && selectedLane==LayerLane.Music && Active!=null && Active.Layers.MusicFile!=null?Visibility.Visible:Visibility.Collapsed;
                    if(Active!=null && !musicOffset.IsKeyboardFocusWithin) musicOffset.Text=Active.Layers.MusicStart.ToString("0.###");
                }
                clipDescription.Text=c==null?"Selecione um trecho":laneNames[(int)selectedLane]+"  ·  "+(int)Math.Round(clipVolume.Value)+"%";
            } finally {layerWriting=false;}
        }
        void PickLayerMusic()
        {
            if(Active==null || Active.OriginalInfo==null || busy)return;
            var dialog=new OpenFileDialog{Title="Escolha uma faixa de áudio",Filter="Áudio|*.wav;*.mp3;*.m4a;*.aac;*.ogg;*.flac;*.opus;*.wma|Todos os arquivos|*.*"};
            if(dialog.ShowDialog(Window)!=true)return;
            SetLayerMusic(dialog.FileName);
        }
        internal void SetLayerMusic(string file)
        {
            if(string.IsNullOrEmpty(file))return;
            EditLayer(seq=>{seq.MusicFile=file;seq.MusicStart=0;selectedLane=LayerLane.Music;selectedBlock=0;
                seq.Lane(selectedLane).Clear();seq.Lane(selectedLane).Add(new LayerClip());return true;});
        }
        async void SetMusicOffset()
        {
            var job=Active;
            if(job==null || job.Layers.MusicFile==null || busy)return;
            double value;
            if(!double.TryParse(musicOffset.Text.Trim().Replace(',','.'),NumberStyles.AllowDecimalPoint,CultureInfo.InvariantCulture,out value) || value<0 || double.IsInfinity(value))
            { Status("Informe um tempo em segundos a partir de zero.");return; }
            string file=job.Layers.MusicFile;
            try {
                var info=await System.Threading.Tasks.Task.Run(()=>Media.Inspect(file,lifetime.Token),lifetime.Token);
                if(closed || busy || job!=Active || job.Layers.MusicFile!=file)return;
                if(value>=Math.Max(info.Audio,info.Container)) {Status("Escolha um início dentro da duração do áudio.");return;}
                EditLayer(seq=>{seq.MusicStart=value;return true;});
            } catch(OperationCanceledException) {} catch(Exception ex) { if(!closed)Status("Falha ao ler o áudio da camada: "+ex.Message); }
        }
        List<LayerSequence> LayerHistory(Dictionary<Job,List<LayerSequence>> map)
        {
            List<LayerSequence> list;
            if(!map.TryGetValue(Active,out list))map[Active]=list=new List<LayerSequence>();return list;
        }
        void EditLayer(Func<LayerSequence,bool> edit)
        {
            if(Active==null || busy)return;
            var seq=Active.Layers;var previous=seq.Copy();
            if(!edit(seq)) {Status("Escolha um trecho e posicione o cursor dentro dele para editar.");return;}
            var undo=LayerHistory(undoLayers);undo.Add(previous);if(undo.Count>40)undo.RemoveAt(0);
            LayerHistory(redoLayers).Clear();LayerChanged();
        }
        void LayerChanged()
        {
            if(Active.Preview!=null)Invalidate(Active,keepTiming:true);
            DrawLayerRows(); RefreshMixer(); Status("Camadas atualizadas. Gere a prévia para conferir a edição.");
        }
        void LayerUndo(bool redo)
        {
            if(Active==null || busy)return;
            var source=LayerHistory(redo?redoLayers:undoLayers);if(source.Count==0)return;
            LayerHistory(redo?undoLayers:redoLayers).Add(Active.Layers.Copy());
            Active.Layers.Restore(source.Last());source.RemoveAt(source.Count-1);
            var clips = Active.Layers.Lane(selectedLane);
            int underCursor = clips.FindIndex(clip => clip.Contains(Math.Min(layerCursor, 9.999999)));
            selectedBlock = underCursor >= 0 ? underCursor : Math.Min(Math.Max(0, selectedBlock), clips.Count - 1);
            LayerChanged();
        }
        void SplitLayer() { EditLayer(seq=>seq.Split(selectedLane,selectedBlock,layerCursor,LayerFps)); }
        void TrimLayer(bool start) { EditLayer(seq=>seq.Trim(selectedLane,selectedBlock,layerCursor,start,LayerFps)); }
        void DeleteLayer() { EditLayer(seq=>{ if(CurrentBlock()==null)return false;seq.Lane(selectedLane).RemoveAt(selectedBlock);selectedBlock=-1;return true; }); }
        void MoveLayer(double at)
        {
            EditLayer(seq=>{var block=CurrentBlock();if(!seq.Move(selectedLane,selectedBlock,at,LayerFps))return false;
                selectedBlock=seq.Lane(selectedLane).IndexOf(block);layerCursor=block.At;return true;});
        }
        void StepLayer(int direction)
        {
            if(Active==null)return;var list=Active.Layers.Lane(selectedLane);int i=selectedBlock+direction;
            if(i>=0 && i<list.Count)MoveLayer(list[i].At+list[i].Length/2);
        }
        void SetLayerGain(double? gain,bool mute)
        {
            EditLayer(seq=>{ var c=CurrentBlock();if(c==null)return false;
                if(gain.HasValue)c.Gain=gain.Value;else c.Muted=mute;
                if(selectedLane!=LayerLane.Music && layerMusical)seq.OriginalInBeat=true;return true; });
        }
    }
}
