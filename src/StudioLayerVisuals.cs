using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using Path = System.IO.Path;

namespace Amk
{
    internal sealed partial class Studio
    {
        const double LayerHeader = 96;
        const double LayerRowHeight = 44;
        const double LayerHandleWidth = 7;
        static readonly Brush LayerContentInk=Brushes.Black; // 4.735:1 on video; 6.236:1 on audio.
        Brush LayerRulerInk { get { return (Brush)Window.FindResource("Halo.Text.Secondary"); } }
        Brush LayerTickInk { get { return (Brush)Window.FindResource("Halo.Border"); } }
        Brush LayerPlayheadInk { get { return (Brush)Window.FindResource("Halo.Focus"); } }

        Canvas layerRuler;
        ScrollBar layerPan;
        CheckBox layerSnap;
        Line layerRulerNeedle;
        TextBlock layerRulerTime;
        bool updatingLayerPan;

        static FrameworkElement LayerHeading(string text,bool video)
        {
            var panel=new DockPanel { Margin=new Thickness(3,0,3,0), LastChildFill=true };
            var icon=new TextBlock {Text=video?"\uE714":"\uE8D6",FontFamily=new FontFamily("Segoe MDL2 Assets"),
                FontSize=11,Margin=new Thickness(0,0,5,0),VerticalAlignment=VerticalAlignment.Center};
            icon.SetResourceReference(TextBlock.ForegroundProperty,video?"Halo.Layer.Video":"Halo.Layer.Audio");
            DockPanel.SetDock(icon,Dock.Left);panel.Children.Add(icon);
            var title=new TextBlock {Text=text,FontSize=11,FontWeight=FontWeights.SemiBold,TextTrimming=TextTrimming.CharacterEllipsis,
                VerticalAlignment=VerticalAlignment.Center,ToolTip=text};
            title.SetResourceReference(TextBlock.ForegroundProperty,"Halo.Text");
            panel.Children.Add(title);
            AutomationProperties.SetName(panel,text);
            return panel;
        }

        static Style LayerScrollbarStyle()
        {
            return (Style)System.Windows.Markup.XamlReader.Parse(@"
<Style xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation'
       xmlns:x='http://schemas.microsoft.com/winfx/2006/xaml'
       TargetType='{x:Type ScrollBar}'>
  <Style.Resources>
    <Style x:Key='LayerScrollPage' TargetType='{x:Type RepeatButton}'>
      <Setter Property='Focusable' Value='False'/>
      <Setter Property='Template'>
        <Setter.Value><ControlTemplate TargetType='{x:Type RepeatButton}'><Border Background='Transparent'/></ControlTemplate></Setter.Value>
      </Setter>
    </Style>
    <Style x:Key='LayerScrollThumb' TargetType='{x:Type Thumb}'>
      <Setter Property='Template'>
        <Setter.Value>
          <ControlTemplate TargetType='{x:Type Thumb}'>
            <Border x:Name='ThumbSurface' Background='{DynamicResource Halo.Border}' CornerRadius='3'/>
            <ControlTemplate.Triggers>
              <Trigger Property='IsMouseOver' Value='True'><Setter TargetName='ThumbSurface' Property='Background' Value='{DynamicResource Halo.Hover}'/></Trigger>
              <Trigger Property='IsDragging' Value='True'><Setter TargetName='ThumbSurface' Property='Background' Value='{DynamicResource Halo.Focus}'/></Trigger>
            </ControlTemplate.Triggers>
          </ControlTemplate>
        </Setter.Value>
      </Setter>
    </Style>
  </Style.Resources>
  <Setter Property='Width' Value='11'/>
  <Setter Property='Template'>
    <Setter.Value>
      <ControlTemplate TargetType='{x:Type ScrollBar}'>
        <Border Background='{DynamicResource Halo.Surface}' Padding='2'>
          <Track x:Name='PART_Track' IsDirectionReversed='True' Orientation='{TemplateBinding Orientation}'
                 Minimum='{TemplateBinding Minimum}' Maximum='{TemplateBinding Maximum}' ViewportSize='{TemplateBinding ViewportSize}'
                 Value='{Binding Value, RelativeSource={RelativeSource TemplatedParent}, Mode=TwoWay}'>
            <Track.DecreaseRepeatButton>
              <RepeatButton x:Name='PageBack' Style='{StaticResource LayerScrollPage}' Command='{x:Static ScrollBar.PageUpCommand}'
                            CommandTarget='{Binding RelativeSource={RelativeSource TemplatedParent}}'/>
            </Track.DecreaseRepeatButton>
            <Track.Thumb><Thumb Style='{StaticResource LayerScrollThumb}'/></Track.Thumb>
            <Track.IncreaseRepeatButton>
              <RepeatButton x:Name='PageForward' Style='{StaticResource LayerScrollPage}' Command='{x:Static ScrollBar.PageDownCommand}'
                            CommandTarget='{Binding RelativeSource={RelativeSource TemplatedParent}}'/>
            </Track.IncreaseRepeatButton>
          </Track>
        </Border>
        <ControlTemplate.Triggers>
          <Trigger Property='Orientation' Value='Horizontal'>
            <Setter TargetName='PART_Track' Property='IsDirectionReversed' Value='False'/>
            <Setter TargetName='PageBack' Property='Command' Value='{x:Static ScrollBar.PageLeftCommand}'/>
            <Setter TargetName='PageForward' Property='Command' Value='{x:Static ScrollBar.PageRightCommand}'/>
          </Trigger>
        </ControlTemplate.Triggers>
      </ControlTemplate>
    </Setter.Value>
  </Setter>
  <Style.Triggers>
    <Trigger Property='Orientation' Value='Horizontal'>
      <Setter Property='Width' Value='Auto'/>
      <Setter Property='Height' Value='11'/>
    </Trigger>
  </Style.Triggers>
</Style>");
        }

        Style darkEditorMenuItemStyle;

        ContextMenu CreateDarkEditorMenu()
        {
            var panel = new FrameworkElementFactory(typeof(Border));
            panel.SetResourceReference(Border.BackgroundProperty,"Halo.Surface");
            panel.SetResourceReference(Border.BorderBrushProperty,"Halo.Border");
            panel.SetValue(Border.BorderThicknessProperty, new Thickness(1));
            panel.SetValue(Border.CornerRadiusProperty, new CornerRadius(6));
            panel.SetValue(Border.PaddingProperty, new Thickness(4));
            var items = new FrameworkElementFactory(typeof(ItemsPresenter));
            panel.AppendChild(items);
            var menu = new ContextMenu
            {
                Template = new ControlTemplate(typeof(ContextMenu)) { VisualTree = panel },
                SnapsToDevicePixels = true,
                HasDropShadow = true,
                StaysOpen = false,
                MinWidth = 228
            };
            menu.Resources.MergedDictionaries.Add(Window.Resources);
            menu.PreviewKeyDown += (sender, args) =>
            {
                if (args.Key != Key.Escape) return;
                menu.IsOpen = false;
                args.Handled = true;
            };
            MouseButtonEventHandler dismissOnWindowClick = (sender, args) =>
            {
                var source = args.OriginalSource as Visual;
                if (menu.IsOpen && (source == null || (source != menu && !menu.IsAncestorOf(source)))) menu.IsOpen = false;
            };
            menu.Opened += delegate
            {
                Window.AddHandler(UIElement.PreviewMouseDownEvent, dismissOnWindowClick, true);
                menu.Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Input, new Action(delegate
                {
                    if (!menu.IsOpen || menu.IsKeyboardFocusWithin) return;
                    var first = menu.Items.OfType<MenuItem>().FirstOrDefault(item => item.IsEnabled);
                    if (first != null) first.Focus();
                }));
            };
            menu.Closed += delegate { Window.RemoveHandler(UIElement.PreviewMouseDownEvent, dismissOnWindowClick); };
            return menu;
        }

        static Style LayerMenuStyle()
        {
            var surface = new FrameworkElementFactory(typeof(Border), "MenuSurface");
            surface.SetValue(Border.BackgroundProperty, Brushes.Transparent);
            surface.SetValue(Border.BorderBrushProperty, Brushes.Transparent);
            surface.SetValue(Border.BorderThicknessProperty, new Thickness(1));
            surface.SetValue(Border.CornerRadiusProperty, new CornerRadius(4));
            surface.SetValue(Border.PaddingProperty, new Thickness(8, 5, 8, 5));

            var layout = new FrameworkElementFactory(typeof(DockPanel));
            var shortcut = new FrameworkElementFactory(typeof(TextBlock));
            shortcut.SetValue(DockPanel.DockProperty, Dock.Right);
            shortcut.SetValue(TextBlock.TextProperty, new TemplateBindingExtension(MenuItem.InputGestureTextProperty));
            shortcut.SetResourceReference(TextBlock.ForegroundProperty,"Halo.Text.Secondary");
            shortcut.SetValue(FrameworkElement.MarginProperty, new Thickness(20, 0, 0, 0));
            shortcut.SetValue(FrameworkElement.MinWidthProperty, 55d);
            shortcut.SetValue(TextBlock.TextAlignmentProperty, TextAlignment.Right);
            shortcut.SetValue(TextBlock.FontSizeProperty, 11d);
            shortcut.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
            layout.AppendChild(shortcut);
            var title = new FrameworkElementFactory(typeof(ContentPresenter));
            title.SetValue(ContentPresenter.ContentSourceProperty, "Header");
            title.SetValue(ContentPresenter.RecognizesAccessKeyProperty, true);
            layout.AppendChild(title);
            surface.AppendChild(layout);

            var template = new ControlTemplate(typeof(MenuItem)) { VisualTree = surface };
            var highlight = new Trigger { Property = MenuItem.IsHighlightedProperty, Value = true };
            highlight.Setters.Add(new Setter(Border.BackgroundProperty,new DynamicResourceExtension("Halo.Hover"),"MenuSurface"));
            highlight.Setters.Add(new Setter(Border.BorderBrushProperty,new DynamicResourceExtension("Halo.Focus"),"MenuSurface"));
            template.Triggers.Add(highlight);
            var disabled = new Trigger { Property = UIElement.IsEnabledProperty, Value = false };
            disabled.Setters.Add(new Setter(Control.ForegroundProperty,new DynamicResourceExtension("Halo.Text.Disabled")));
            template.Triggers.Add(disabled);
            var style = new Style(typeof(MenuItem));
            style.Setters.Add(new Setter(Control.ForegroundProperty,new DynamicResourceExtension("Halo.Text")));
            style.Setters.Add(new Setter(Control.FontSizeProperty, 12d));
            style.Setters.Add(new Setter(Control.TemplateProperty, template));
            return style;
        }

        MenuItem AddDarkMenuItem(ContextMenu menu, string title, Action action, string shortcut = "", bool enabled = true)
        {
            if (darkEditorMenuItemStyle == null) darkEditorMenuItemStyle = LayerMenuStyle();
            var item = new MenuItem { Header = title, Style = darkEditorMenuItemStyle, InputGestureText = shortcut, IsEnabled = enabled };
            item.Click += delegate { action(); };
            menu.Items.Add(item);
            return item;
        }

        void InitLayerRuler()
        {
            var row = new Grid { Height = 23, Margin = new Thickness(1, 3, 1, 0) };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(LayerHeader) });
            row.ColumnDefinitions.Add(new ColumnDefinition());
            layerRulerTime = new TextBlock { FontSize = 10, Foreground = LayerRulerInk, VerticalAlignment = VerticalAlignment.Center };
            AutomationProperties.SetName(layerRulerTime, "Tempo da agulha");
            row.Children.Add(layerRulerTime);
            layerRuler = new Canvas { ClipToBounds = true, Cursor = Cursors.Cross, Focusable = true };
            layerRuler.SetResourceReference(Panel.BackgroundProperty,"Halo.Surface");
            layerRulerTime.SetResourceReference(TextBlock.ForegroundProperty,"Halo.Text.Secondary");
            AutomationProperties.SetName(layerRuler, "Régua da linha do tempo");
            Grid.SetColumn(layerRuler, 1);
            row.Children.Add(layerRuler);
            clipEditor.Children.Add(row);
            layerRuler.SizeChanged += delegate { DrawLayerRuler(); DrawLayerNeedles(); };
            layerRuler.MouseLeftButtonDown += (sender, e) =>
            {
                if (Active == null || busy) return;
                layerRuler.Focus();
                SeekLayerRuler(e.GetPosition(layerRuler).X);
                layerRuler.CaptureMouse();
                e.Handled = true;
            };
            layerRuler.MouseMove += (sender, e) =>
            {
                if (layerRuler.IsMouseCaptured && e.LeftButton == MouseButtonState.Pressed && Active != null && !busy)
                    SeekLayerRuler(e.GetPosition(layerRuler).X);
            };
            layerRuler.MouseLeftButtonUp += delegate { if (layerRuler.IsMouseCaptured) layerRuler.ReleaseMouseCapture(); };
            layerRuler.KeyDown += (sender, e) => LayerLaneKey(e);
        }

        void InitLayerPan()
        {
            layerPan = new ScrollBar { Height = 11, Minimum = 0, Orientation = Orientation.Horizontal,
                Margin = new Thickness(LayerHeader + 1, 1, 1, 1), Visibility = Visibility.Collapsed, Style = (Style)clipScroll.Resources[typeof(ScrollBar)] };
            AutomationProperties.SetName(layerPan, "Percorrer a linha do tempo de clipes");
            layerPan.ValueChanged += (sender, e) =>
            {
                if (updatingLayerPan) return;
                editFrom = e.NewValue;
                DrawLayerRows();
            };
            clipEditor.Children.Add(layerPan);
        }

        void DrawLayerRuler()
        {
            if (layerRuler == null || !layerEditing) return;
            layerRuler.Children.Clear();
            double width = layerRuler.ActualWidth;
            if (width <= 1) return;
            double target = editSpan * 75 / width;
            double magnitude = Math.Pow(10, Math.Floor(Math.Log10(target)));
            double ratio = target / magnitude;
            double stride = target < .12 ? Math.Ceiling(target * LayerFps) / LayerFps :
                (ratio <= 1 ? 1 : ratio <= 2 ? 2 : ratio <= 5 ? 5 : 10) * magnitude;
            double end = editFrom + editSpan;
            for (double t = Math.Ceiling((editFrom - 1e-8) / stride) * stride; t < end + 1e-8; t += stride)
            {
                double x = (t - editFrom) * width / editSpan;
                layerRuler.Children.Add(new Line { X1 = x, X2 = x, Y1 = 17, Y2 = 23, Stroke = LayerTickInk, StrokeThickness = 1, IsHitTestVisible = false });
                if (x + 45 > width) continue;
                string text = TrackTimeText(t);
                var label = new TextBlock { Text = stride >= 1 ? text.Substring(0, text.Length - 4) : text,
                    FontSize = 10, Foreground = LayerRulerInk, IsHitTestVisible = false };
                Canvas.SetLeft(label, x + 3); Canvas.SetTop(label, 1);
                layerRuler.Children.Add(label);
            }
            layerRulerNeedle = new Line { Y1 = 10, Y2 = 23, Stroke = LayerPlayheadInk, StrokeThickness = 2, IsHitTestVisible = false };
            layerRuler.Children.Add(layerRulerNeedle);
        }

        void DrawLayerNavigation()
        {
            if (layerPan == null) return;
            updatingLayerPan = true;
            try
            {
                bool enabled = Active != null && Active.OriginalInfo != null && !busy;
                layerPan.Maximum = Math.Max(0, 10 - editSpan);
                layerPan.ViewportSize = editSpan;
                layerPan.SmallChange = editSpan / 10;
                layerPan.LargeChange = editSpan * .8;
                layerPan.Value = editFrom;
                layerPan.Visibility = enabled && editSpan < 10 - 1e-7 ? Visibility.Visible : Visibility.Collapsed;
                B("TrackZoomIn").IsEnabled = enabled && editSpan > MinLayerSpan + 1e-7;
                B("TrackZoomOut").IsEnabled = enabled && editSpan < 10 - 1e-7;
            }
            finally { updatingLayerPan = false; }
        }

        void SeekLayerRuler(double x)
        {
            double time = LayerTimeAt(x, layerRuler.ActualWidth);
            var edges = Active.Layers.Lane(LayerLane.Picture).SelectMany(clip => new[] { clip.At, clip.End });
            SeekLayerCursor(LayerMagnet(time, layerRuler.ActualWidth, edges));
            DrawLayerNeedles();
        }

        Border LayerBlock(LayerLane lane, LayerClip clip, bool selected, double width, Func<double, double> wave)
        {
            bool video = lane == LayerLane.Picture;
            string title = lane == LayerLane.Music ? Path.GetFileName(Active.Layers.MusicFile ?? (Music == null ? null : Music.File)) :
                video ? Path.GetFileName(Active.File) : "Som original";
            if (string.IsNullOrEmpty(title)) title = "Trilha de música";
            string interval = TrackTimeText(clip.At) + " – " + TrackTimeText(clip.End);
            var layout = new Grid { ClipToBounds = true };
            layout.RowDefinitions.Add(new RowDefinition { Height = new GridLength(19) });
            layout.RowDefinitions.Add(new RowDefinition());
            var name = new TextBlock { Text = title, FontSize = 12, FontWeight = FontWeights.SemiBold,
                Margin = new Thickness(2, 0, 2, 0), TextTrimming = TextTrimming.CharacterEllipsis };
            name.Foreground=LayerContentInk;
            var times = new TextBlock { Text = clip.Length.ToString("0.##", CultureInfo.CurrentCulture) + " s",
                FontSize = 11, Margin = new Thickness(3, 0, 2, 0), VerticalAlignment = VerticalAlignment.Center };
            var ends = new TextBlock { Text = interval, FontSize = 11,
                Margin = new Thickness(3, 0, 2, 0), TextTrimming = TextTrimming.CharacterEllipsis };
            times.Foreground=LayerContentInk;
            ends.Foreground=LayerContentInk;
            Grid.SetRow(ends, 1);
            var content = new DockPanel { Margin = new Thickness(6, 1, 6, 0) };
            DockPanel.SetDock(times, Dock.Right);
            if (width >= 94) content.Children.Add(times);
            content.Children.Add(name);
            layout.Children.Add(content);
            if (wave != null && !clip.Muted)
            {
                var envelope = new LayerWaveDisplay(wave, clip.From, clip.Length, clip.Gain,
                    (editFrom - clip.At) / clip.Length, (editFrom + editSpan - clip.At) / clip.Length)
                    { Margin = new Thickness(6, 0, 6, 1) };
                Grid.SetRow(envelope, 1);
                layout.Children.Add(envelope);
            }
            else if (width > 128)
            {
                ends.Text = clip.Muted ? "Silenciado" : interval;
                ends.Margin = new Thickness(8, 0, 6, 0);
                layout.Children.Add(ends);
            }

            var block = new Border
            {
                Width = Math.Max(1, width - 1), Height = LayerRowHeight - 3, CornerRadius = new CornerRadius(4),
                BorderThickness = new Thickness(selected?2:1),
                Child = layout, ClipToBounds = true, IsHitTestVisible = false
            };
            block.SetResourceReference(Border.BackgroundProperty,video?"Halo.Layer.Video":"Halo.Layer.Audio");
            block.SetResourceReference(Border.BorderBrushProperty,selected?"Halo.Focus":video?"Halo.Layer.Video":"Halo.Layer.Audio");
            AutomationProperties.SetName(block, title + " · " + interval);
            if (selected && width > LayerHandleWidth * 2)
            {
                Panel.SetZIndex(block, 1);
                foreach (var side in new[] { HorizontalAlignment.Left, HorizontalAlignment.Right })
                {
                    var handle = new Border { Width = 3, Margin = new Thickness(1, 3, 1, 3),
                        CornerRadius = new CornerRadius(1), HorizontalAlignment = side };
                    handle.SetResourceReference(Border.BackgroundProperty,"Halo.Focus");
                    Grid.SetRowSpan(handle, 2);
                    layout.Children.Add(handle);
                }
            }
            return block;
        }

        sealed class LayerWaveDisplay : FrameworkElement
        {
            readonly Func<double, double> sample;
            readonly double sourceStart, seconds, gain, visibleStart, visibleEnd;
            static readonly DependencyProperty WaveInkProperty=DependencyProperty.Register("WaveInk",typeof(Brush),typeof(LayerWaveDisplay),
                new FrameworkPropertyMetadata(Brushes.Black,FrameworkPropertyMetadataOptions.AffectsRender));
            static readonly DependencyProperty BaseInkProperty=DependencyProperty.Register("BaseInk",typeof(Brush),typeof(LayerWaveDisplay),
                new FrameworkPropertyMetadata(Brushes.Black,FrameworkPropertyMetadataOptions.AffectsRender));
            internal LayerWaveDisplay(Func<double, double> sample, double sourceStart, double seconds, double gain,
                double visibleStart = 0, double visibleEnd = 1)
            {
                SetValue(WaveInkProperty,LayerContentInk);
                SetValue(BaseInkProperty,LayerContentInk);
                this.sample = sample;
                this.sourceStart = sourceStart;
                this.seconds = seconds;
                this.gain = gain;
                this.visibleStart = Math.Max(0, visibleStart);
                this.visibleEnd = Math.Min(1, visibleEnd);
            }
            protected override void OnRender(DrawingContext drawing)
            {
                if (ActualWidth < 2 || ActualHeight < 2) return;
                var waveform=new Pen((Brush)GetValue(WaveInkProperty),1);
                var baseline=new Pen((Brush)GetValue(BaseInkProperty),1);
                double y = ActualHeight / 2;
                drawing.DrawLine(baseline, new Point(0, y), new Point(ActualWidth, y));
                double visible = visibleEnd - visibleStart;
                int count = Math.Max(1, Math.Min(600, (int)(ActualWidth * visible / 2)));
                for (int i = 0; i < count; i++)
                {
                    double fraction = visibleStart + (i + .5) / count * visible;
                    double x = fraction * ActualWidth;
                    double amplitude = Math.Min(1, sample(sourceStart + seconds * fraction) * gain) * (y - .5);
                    if (amplitude > .25) drawing.DrawLine(waveform, new Point(x, y - amplitude), new Point(x, y + amplitude));
                }
            }
        }

        readonly TimelineFrames layerWaveReader = new TimelineFrames();
        readonly Dictionary<string, Func<double, double>> layerWaveCache = new Dictionary<string, Func<double, double>>();

        Func<double, double> ReadLayerWave(string file, Probe probe, double from, double to, bool audioClock)
        {
            if (string.IsNullOrEmpty(file) || !(to > from)) return null;
            string key = file + "|" + Media.F(from) + "|" + Media.F(to) + "|" + audioClock;
            Func<double, double> sample;
            if (layerWaveCache.TryGetValue(key, out sample)) return sample;
            if (layerWaveCache.Count >= 24) layerWaveCache.Remove(layerWaveCache.Keys.First());
            layerWaveCache.Add(key, null);
            FetchLayerWave(key, file, probe, from, to, audioClock);
            return null;
        }

        async void FetchLayerWave(string key, string file, Probe probe, double from, double to, bool audioClock)
        {
            var ct = lifetime.Token;
            try
            {
                var sample = await Task.Run(() =>
                {
                    var info = probe ?? Media.Inspect(file, ct);
                    if (string.IsNullOrEmpty(info.Aud)) return null;
                    if (audioClock) info = new Probe { Aud = info.Aud, Duration = info.Audio, VStart = info.AStart };
                    double end = Math.Min(to, info.Duration);
                    if (end <= from) return null;
                    var peaks = layerWaveReader.ReadWave(file, info, from, end, 768, ct);
                    return new Func<double, double>(t =>
                    {
                        if (t < from || t >= end) return 0;
                        int bin = Math.Min(peaks.Length - 1, (int)((t - from) * peaks.Length / (end - from)));
                        return peaks[bin];
                    });
                }, ct);
                if (closed || !layerWaveCache.ContainsKey(key)) return;
                layerWaveCache[key] = sample;
                if (layerEditing && clipScroll.IsVisible) DrawLayerRows();
            }
            catch (OperationCanceledException) { }
            catch (Exception) { /* The waveform is optional when a source is unavailable. */ }
        }

        Func<double, double> LayerWaveFor(LayerLane lane, LayerSequence sequence)
        {
            if (Active == null || sequence == null || Active.OriginalInfo == null) return null;
            var plan = Active.Plan ?? Active.Suggested;
            if (lane == LayerLane.Music)
            {
                if (sequence.MusicFile == null && (!layerMusical || Music == null)) return null;
                double origin = sequence.MusicFile == null ? (plan == null ? CurrentMusicStart() : plan.Start) : sequence.MusicStart;
                var music = ReadLayerWave(sequence.MusicFile ?? Music.File, null, origin, origin + 10, true);
                return music == null ? null : new Func<double, double>(t => music(origin + t));
            }
            if (lane == LayerLane.Picture && sequence.Detached) return null;
            double start, end;
            LayerSourceBounds(out start, out end);
            var wave = ReadLayerWave(Active.File, Active.OriginalInfo, start, end, false);
            bool timedToBeat = layerMusical && plan != null;
            return wave == null ? null : new Func<double, double>(t =>
                wave(start + (timedToBeat ? plan.SourceAt(t) : t * (end - start) / 10)));
        }
    }
}
