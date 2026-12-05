using System;
using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Media3D;
using System.Windows.Threading;

namespace Amk
{
    internal sealed partial class Studio
    {
        // Translation is reserved for the artwork and title inside a tool. Interactive
        // containers keep their WPF layout, focus and hit areas in their original positions.
        sealed class MotionFade
        {
            UIElement target;
            DoubleAnimation running;
            TranslateTransform offset;

            internal void Stop()
            {
                if (target == null) return;
                var previous = target;
                target = null;
                running = null;
                previous.IsVisibleChanged -= AvailabilityChanged;
                previous.IsEnabledChanged -= AvailabilityChanged;
                previous.BeginAnimation(UIElement.OpacityProperty, null, HandoffBehavior.SnapshotAndReplace);
                if (offset != null)
                {
                    offset.BeginAnimation(TranslateTransform.XProperty, null);
                    offset.BeginAnimation(TranslateTransform.YProperty, null);
                    if (ReferenceEquals(previous.RenderTransform,offset)) previous.ClearValue(UIElement.RenderTransformProperty);
                    offset=null;
                }
            }

            void AvailabilityChanged(object sender, DependencyPropertyChangedEventArgs e)
            {
                if (!(bool)e.NewValue) Stop();
            }

            internal void Start(UIElement element, double fraction, int milliseconds, double x=0, double y=0)
            {
                Stop();
                if (HaloTheme.ReducedMotion || element == null || !element.IsVisible || !element.IsEnabled ||
                    DependencyPropertyHelper.GetValueSource(element, UIElement.OpacityProperty).IsAnimated) return;
                double opacity = (double)element.GetAnimationBaseValue(UIElement.OpacityProperty);
                if (opacity <= 0) return;
                var pulse = new DoubleAnimation {
                    From = opacity * fraction,
                    Duration = HaloTheme.MotionDuration(Math.Max(100, Math.Min(180, milliseconds))),
                    FillBehavior = FillBehavior.Stop,
                    EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseOut }
                };
                pulse.Completed += (sender, e) => { if (ReferenceEquals(running, pulse)) Stop(); };
                target = element;
                running = pulse;
                element.IsVisibleChanged += AvailabilityChanged;
                element.IsEnabledChanged += AvailabilityChanged;
                // A template/binding can own the transform, especially in future tools. Only
                // install a temporary transform when WPF still supplies the untouched default.
                var source=DependencyPropertyHelper.GetValueSource(element,UIElement.RenderTransformProperty);
                if ((x!=0 || y!=0) && source.BaseValueSource==BaseValueSource.Default && !source.IsAnimated &&
                    !source.IsExpression && !source.IsCoerced && !source.IsCurrent && element.RenderTransform.Value.IsIdentity)
                {
                    offset=new TranslateTransform();
                    element.RenderTransform=offset;
                    var slide=new DoubleAnimation { To=0,Duration=pulse.Duration,FillBehavior=FillBehavior.Stop,
                        EasingFunction=new CubicEase {EasingMode=EasingMode.EaseOut} };
                    slide.From=x!=0 ? x : y;
                    offset.BeginAnimation(x!=0 ? TranslateTransform.XProperty : TranslateTransform.YProperty,slide);
                }
                element.BeginAnimation(UIElement.OpacityProperty, pulse, HandoffBehavior.SnapshotAndReplace);
            }
        }

        readonly MotionFade buttonMotion = new MotionFade(), panelMotion = new MotionFade();
        readonly MotionFade toolArtMotion = new MotionFade(), titleMotion = new MotionFade();
        readonly MotionFade inspectorSlide = new MotionFade();
        readonly MotionFade editorHeaderMotion = new MotionFade();
        bool motionWired, enteringEditor;
        Button physicalPress;
        UIElement nextMotionPanel;
        DispatcherOperation pendingMotion;
        int lastMotionTab;

        internal static bool MotionAllowed(bool clientArea, bool highContrast, bool appContrast)
        {
            return clientArea && !highContrast && !appContrast;
        }
        bool AllowsMotion()
        {
            return motionWired && !HaloTheme.ReducedMotion && MotionAllowed(SystemParameters.ClientAreaAnimation, SystemParameters.HighContrast, Settings.Contrast);
        }

        void WireMotion()
        {
            if (motionWired) return;
            motionWired = true;
            var tabs = C<TabControl>("EditTabs");
            lastMotionTab=tabs.SelectedIndex;
            var editor = C<Grid>("EditorPage");
            foreach (string id in new[] { "HomePage", "EditorPage", "DownloadPage", "LibraryPage", "SmartPage" })
            {
                var page = C<Grid>(id);
                if (page == null) continue;
                page.IsVisibleChanged += (sender, e) => {
                    if (!(bool)e.NewValue || !Window.IsLoaded) return;
                    enteringEditor = page == editor;
                    RequestPanelMotion(page == editor ? (UIElement)tabs : page);
                };
            }
            tabs.SelectionChanged += (sender, e) => {
                if (e.OriginalSource != tabs || !editor.IsVisible || e.AddedItems.Count == 0) return;
                RequestPanelMotion(tabs);
            };
            Window.AddHandler(Mouse.PreviewMouseDownEvent, new MouseButtonEventHandler((sender, e) => {
                if (e.ChangedButton != MouseButton.Left) return;
                physicalPress = MotionButton(e.OriginalSource as DependencyObject);
                StartButtonMotion(physicalPress);
            }), true);
            Window.AddHandler(Keyboard.PreviewKeyDownEvent, new KeyEventHandler((sender, e) => {
                if (e.IsRepeat || (e.Key != Key.Enter && e.Key != Key.Space) || Keyboard.Modifiers != ModifierKeys.None) return;
                physicalPress = MotionButton(e.OriginalSource as DependencyObject);
                StartButtonMotion(physicalPress);
            }), true);
            // UI Automation and access keys can activate a button without a mouse/key press on it.
            Window.AddHandler(ButtonBase.ClickEvent, new RoutedEventHandler((sender, e) => {
                var button = e.OriginalSource as Button;
                if (physicalPress != button) StartButtonMotion(button);
                physicalPress = null;
            }), true);
            SystemParameters.StaticPropertyChanged += MotionPreferenceChanged;
            HaloTheme.Changed += HaloMotionPreferenceChanged;
            Window.Closed += (sender, e) => {
                motionWired = false;
                SystemParameters.StaticPropertyChanged -= MotionPreferenceChanged;
                HaloTheme.Changed -= HaloMotionPreferenceChanged;
                StopMotion();
            };
        }

        static Button MotionButton(DependencyObject node)
        {
            while (node != null)
            {
                var button = node as Button;
                if (button != null) return button;
                if (node is Visual || node is Visual3D) node = VisualTreeHelper.GetParent(node);
                else if (node is FrameworkContentElement) node = ((FrameworkContentElement)node).Parent;
                else break;
            }
            return null;
        }

        void StartButtonMotion(Button button)
        {
            if (button == null || !button.IsVisible || !button.IsEnabled || !AllowsMotion()) return;
            if (C<Grid>("VideoViewport").IsAncestorOf(button)) return;
            button.ApplyTemplate();
            var visual = button.Template == null ? null : (button.Template.FindName("Box", button) ??
                button.Template.FindName("TileBox", button)) as UIElement;
            buttonMotion.Start(visual ?? button, .92, 120);
        }

        void RequestPanelMotion(UIElement panel)
        {
            if (!AllowsMotion()) { StopMotion(); return; }
            nextMotionPanel = panel;
            if (pendingMotion != null) return;
            // Visibility changes propagate to descendants before the render callback. Only the
            // final destination is animated if several pages/tabs change in the same dispatcher turn.
            pendingMotion = Window.Dispatcher.BeginInvoke(DispatcherPriority.Render, new Action(() => {
                pendingMotion = null;
                var selected = nextMotionPanel;
                nextMotionPanel = null;
                var tabs = selected as TabControl;
                if (tabs != null)
                {
                    tabs.ApplyTemplate();
                    selected = C<FrameworkElement>("InspectorPane");
                }
                if (!AllowsMotion()) { StopMotion(); return; }
                toolArtMotion.Stop(); titleMotion.Stop(); inspectorSlide.Stop();
                if (enteringEditor && tabs != null)
                    editorHeaderMotion.Start(C<StackPanel>("TopExport"), .94, 160);
                enteringEditor = false;
                panelMotion.Start(selected, .94, tabs==null ? 140 : 160);
                if (tabs==null || selected==null || !selected.IsVisible) return;
                inspectorSlide.Start(C<Grid>("InspectorToolContent"), .96, 160);
                var item=tabs.SelectedItem as TabItem;
                if (item==null) return;
                item.ApplyTemplate();
                var tabBorder=item.Template==null ? null : item.Template.FindName("TabBorder",item) as Border;
                // The inspector clips its own slide. The monitor and timeline stay still.
                toolArtMotion.Start(tabBorder==null ? null : tabBorder.Child,.94,140,-4,0);
                var title=ToolHeading(item.Content as DependencyObject);
                double direction=tabs.SelectedIndex<lastMotionTab ? -1 : 1;
                lastMotionTab=tabs.SelectedIndex;
                titleMotion.Start(title,.96,140,0,direction*4);
            }));
        }

        static TextBlock ToolHeading(DependencyObject root)
        {
            var part=root as UIElement;
            if (part==null || !part.IsVisible || part is ButtonBase) return null;
            var text=part as TextBlock;
            if (text!=null) return text.FontSize>=15 && text.FontWeight.ToOpenTypeWeight()>=600 ? text : null;
            for (int i=0;i<VisualTreeHelper.GetChildrenCount(root);i++)
            {
                var found=ToolHeading(VisualTreeHelper.GetChild(root,i));
                if (found!=null) return found;
            }
            return null;
        }

        void HaloMotionPreferenceChanged(object sender, EventArgs e)
        {
            MotionPreferenceChanged(sender, new PropertyChangedEventArgs(null));
        }

        void MotionPreferenceChanged(object sender, PropertyChangedEventArgs e)
        {
            if (!string.IsNullOrEmpty(e.PropertyName) && e.PropertyName != "ClientAreaAnimation" && e.PropertyName != "HighContrast") return;
            if (Window.Dispatcher.CheckAccess()) { if (!AllowsMotion()) StopMotion(); }
            else if (!Window.Dispatcher.HasShutdownStarted)
                Window.Dispatcher.BeginInvoke(new Action(() => { if (motionWired && !AllowsMotion()) StopMotion(); }));
        }

        void StopMotion()
        {
            if (pendingMotion != null) pendingMotion.Abort();
            pendingMotion = null;
            nextMotionPanel = null;
            physicalPress = null;
            enteringEditor = false;
            editorHeaderMotion.Stop();
            buttonMotion.Stop();
            panelMotion.Stop();
            toolArtMotion.Stop();
            titleMotion.Stop();
            inspectorSlide.Stop();
        }
    }
}
