using System;
using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace Amk
{
    internal sealed partial class Studio
    {
        // Fractions remain useful after moving the window to another monitor. The actual controls
        // always get fresh bounds from the current client area, including in full screen.
        double? preferredRail, preferredInspector, preferredLayers;
        enum WorkspaceAxis { Rail, Inspector, Layers }
        double inspectorWidth, layerHeight, railWidth;
        bool inspectorVisible = true;
        const double MinMonitorWidth = 286, MinInspectorWidth = 222, InspectorGap = 8;
        readonly DispatcherTimer workspaceSave = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(400) };

        void WireWorkspace()
        {
            InitCaptions();
            var page = C<Grid>("EditorPage");
            var panel = C<Expander>("TracksPanel");
            panel.Loaded += (s, e) =>
            {
                panel.ApplyTemplate();
                var layersHeader = panel.Template == null ? null : panel.Template.FindName("HeaderSite", panel) as ToggleButton;
                if (layersHeader != null) layersHeader.HorizontalAlignment = HorizontalAlignment.Left;
            };
            preferredRail = Settings.WorkspaceRailFraction;
            preferredInspector = Settings.WorkspaceInspectorFraction;
            preferredLayers = Settings.WorkspaceLayerFraction;
            inspectorVisible = Settings.WorkspaceInspectorVisible;
            workspaceSave.Tick += delegate
            {
                // A music import can be publishing the same library from its worker.
                if (busy) return;
                workspaceSave.Stop();
                try { Settings.Save(); }
                catch (IOException) { Status("Painéis ajustados nesta sessão. Não foi possível guardar a preferência."); }
                catch (UnauthorizedAccessException) { Status("Painéis ajustados nesta sessão. A pasta de preferências não permite gravar."); }
            };
            Window.Closed += delegate { workspaceSave.Stop(); };
            page.SizeChanged += delegate { LayoutWorkspace(); };
            panel.Expanded += (s, e) => { if (e.OriginalSource == panel) LayoutWorkspace(); };
            panel.Collapsed += (s, e) => { if (e.OriginalSource == panel) LayoutWorkspace(); };
            WireDivider("RailDivider", WorkspaceAxis.Rail);
            WireDivider("InspectorDivider", WorkspaceAxis.Inspector);
            WireDivider("LayersDivider", WorkspaceAxis.Layers);
            C<Border>("InspectorPane").PreviewMouseWheel += ScrollInspector;
            B("WorkspaceReset").Click += delegate
            {
                preferredRail = preferredInspector = preferredLayers = null;
                inspectorVisible = true;
                userTrackPanel = false;
                automaticTrackPanel = true;
                try { panel.IsExpanded = DefaultLayersOpen(page.ActualWidth, page.ActualHeight); }
                finally { automaticTrackPanel = false; }
                LayoutWorkspace();
                CommitWorkspace();
            };
            B("HaloFocusMode").Click += delegate { SetHaloWorkspace(false); };
            B("HaloPrecisionMode").Click += delegate { SetHaloWorkspace(true); };
            B("HaloToggleInspector").Click += delegate
            {
                inspectorVisible = !inspectorVisible;
                LayoutWorkspace(); CommitWorkspace();
            };
            clipToggle.Click += delegate { LayoutWorkspace(); };
            var tools = C<TabControl>("EditTabs");
            tools.SelectionChanged += (sender, e) =>
            {
                if (e.OriginalSource == tools && tools.IsVisible && Window.IsLoaded)
                    RevealHaloInspector();
            };
            LayoutWorkspace();
        }

        void RevealHaloInspector()
        {
            if (inspectorVisible) return;
            inspectorVisible = true;
            LayoutWorkspace(); CommitWorkspace();
        }

        void SetHaloWorkspace(bool precision)
        {
            // Layout only: leave the edit, cursor, player and document untouched.
            preferredRail = .075;
            preferredInspector = .24;
            preferredLayers = precision ? .28 : .12;
            inspectorVisible = precision;
            C<Expander>("TracksPanel").IsExpanded = true;
            userTrackPanel = true;
            LayoutWorkspace(); CommitWorkspace();
        }

        void ScrollInspector(object sender, MouseWheelEventArgs e)
        {
            if (Keyboard.Modifiers != ModifierKeys.None || e.Delta == 0) return;
            // Let a list under the pointer scroll first. At its end continue in the tool.
            var pane = (Border)sender;
            bool overClosedChoice = false;
            for (var node = e.OriginalSource as Visual; node != null && node != pane; node = VisualTreeHelper.GetParent(node) as Visual)
            {
                var combo = node as ComboBox;
                if (combo != null)
                {
                    if (combo.IsDropDownOpen) return;
                    overClosedChoice = true;
                }
                var scroll = node as ScrollViewer;
                if (scroll != null && ScrollToolOptions(scroll, e)) return;
            }
            string[] viewers = { "MontageInspectorScroll", "BeatInspectorScroll", "PresetInspectorScroll", "AdjustPage", "EffectsInspectorScroll", "AssistantScroll", "CaptionsInspectorScroll" };
            int tool = C<TabControl>("EditTabs").SelectedIndex;
            if (tool >= 0 && tool < viewers.Length) ScrollToolOptions(C<ScrollViewer>(viewers[tool]), e);
            // At the scroll limit, another wheel tick must not silently select and save a different option.
            if (overClosedChoice) e.Handled = true;
        }

        static bool ScrollToolOptions(ScrollViewer scroll, MouseWheelEventArgs e)
        {
            if (scroll == null || !scroll.IsVisible || scroll.ScrollableHeight <= 0) return false;
            int lines = SystemParameters.WheelScrollLines;
            double step = lines < 0 ? scroll.ViewportHeight : lines * (scroll.CanContentScroll ? 1 : 16);
            double next = Math.Max(0, Math.Min(scroll.ScrollableHeight, scroll.VerticalOffset - e.Delta / 120.0 * step));
            if (Math.Abs(next - scroll.VerticalOffset) < .001) return false;
            scroll.ScrollToVerticalOffset(next);
            e.Handled = true;
            return true;
        }

        void WireDivider(string id, WorkspaceAxis axis)
        {
            bool vertical = axis != WorkspaceAxis.Layers;
            var divider = C<Thumb>(id);
            divider.DragStarted += delegate { divider.Focus(); };
            divider.DragDelta += (s, e) =>
            {
                ResizeWorkspace(axis, vertical ? e.HorizontalChange : e.VerticalChange);
                e.Handled = true;
            };
            divider.DragCompleted += delegate { CommitWorkspace(); };
            divider.MouseDoubleClick += (s, e) =>
            {
                ResetDivider(axis);
                CommitWorkspace();
                e.Handled = true;
            };
            divider.PreviewKeyDown += (s, e) =>
            {
                if (e.Key == Key.Home) ResetDivider(axis);
                else
                {
                    double step = (Keyboard.Modifiers & ModifierKeys.Shift) != 0 ? 48 : 12;
                    if (e.Key == (vertical ? Key.Left : Key.Up)) ResizeWorkspace(axis, -step);
                    else if (e.Key == (vertical ? Key.Right : Key.Down)) ResizeWorkspace(axis, step);
                    else return;
                }
                CommitWorkspace();
                e.Handled = true;
            };
        }

        void CommitWorkspace()
        {
            if (Settings.WorkspaceRailFraction == preferredRail && Settings.WorkspaceInspectorFraction == preferredInspector &&
                Settings.WorkspaceLayerFraction == preferredLayers && Settings.WorkspaceInspectorVisible == inspectorVisible) return;
            Settings.WorkspaceRailFraction = preferredRail;
            Settings.WorkspaceInspectorFraction = preferredInspector;
            Settings.WorkspaceLayerFraction = preferredLayers;
            Settings.WorkspaceInspectorVisible = inspectorVisible;
            workspaceSave.Stop();
            workspaceSave.Start();
        }

        void ResetDivider(WorkspaceAxis axis)
        {
            if (axis == WorkspaceAxis.Rail) preferredRail = null;
            else if (axis == WorkspaceAxis.Inspector) preferredInspector = null;
            else preferredLayers = null;
            LayoutWorkspace();
        }

        void ResizeWorkspace(WorkspaceAxis axis, double delta)
        {
            var page = C<Grid>("EditorPage");
            if (page.ActualWidth < 1 || page.ActualHeight < 1 || delta == 0) return;
            if (axis == WorkspaceAxis.Rail)
            {
                double width = page.ActualWidth;
                double next = RailLimit(railWidth + delta, width, inspectorWidth);
                preferredRail = next / width;
            }
            else if (axis == WorkspaceAxis.Inspector)
            {
                preferredInspector = InspectorLimit(inspectorWidth - delta, page.ActualWidth, railWidth) / page.ActualWidth;
            }
            else
            {
                preferredLayers = LayerLimit(layerHeight - delta, page) / page.ActualHeight;
            }
            LayoutWorkspace();
        }

        static bool DefaultLayersOpen(double width, double height)
        {
            return height >= 490;
        }

        static double RailLimit(double value, double width, double inspector)
        {
            return Math.Max(54, Math.Min(value, Math.Min(248, width - inspector - InspectorGap - MinMonitorWidth)));
        }

        static double InspectorLimit(double value, double width, double rail)
        {
            return Math.Max(MinInspectorWidth, Math.Min(value, Math.Min(width * .60, width - rail - InspectorGap - MinMonitorWidth)));
        }

        static double LayerLimit(double value, Grid page)
        {
            // Reserve room above the fold for the rail, video and playback controls.
            return Math.Max(58, Math.Min(value, page.ActualHeight - 390));
        }

        void WorkspaceWidth(string key, double value)
        {
            var length = (GridLength)Window.Resources[key];
            if (length.Value != value) Window.Resources[key] = new GridLength(value);
        }

        void LayoutWorkspace()
        {
            var page = C<Grid>("EditorPage");
            double width = page.ActualWidth, height = page.ActualHeight;
            if (width < 1 || height < 1) return;
            railWidth = Math.Round(RailLimit(preferredRail.HasValue ? preferredRail.Value * width : width < 900 ? 121 : 142,
                width, inspectorVisible ? MinInspectorWidth : 0));
            double target = preferredInspector.HasValue ? preferredInspector.Value * width :
                Math.Max(232, Math.Min(388, width * .27));
            inspectorWidth = inspectorVisible ? Math.Round(InspectorLimit(target, width, railWidth)) : 0;
            WorkspaceWidth("WorkspaceRailWidth", railWidth);
            WorkspaceWidth("WorkspaceInspectorWidth", inspectorWidth);
            WorkspaceWidth("WorkspaceInspectorGap", inspectorVisible ? InspectorGap : 0);
            C<Border>("InspectorPane").Visibility = inspectorVisible ? Visibility.Visible : Visibility.Collapsed;
            C<Thumb>("InspectorDivider").Visibility = inspectorVisible ? Visibility.Visible : Visibility.Collapsed;
            B("HaloToggleInspector").Content = inspectorVisible ? "Recolher inspetor" : "Mostrar inspetor";
            AutomationProperties.SetItemStatus(B("HaloToggleInspector"), inspectorVisible ? "Visível" : "Recolhido");
            bool compact = railWidth < 105;
            var labels = compact ? Visibility.Collapsed : Visibility.Visible;
            if ((Visibility)Window.Resources["EditorToolLabels"] != labels)
            {
                Window.Resources["EditorToolLabels"] = labels;
                Window.Resources["EditorHelpDock"] = compact ? Dock.Bottom : Dock.Right;
            }

            var panel = C<Expander>("TracksPanel");
            double defaultHeight = Math.Max(70, Math.Min(196, height * .32 - 106));
            layerHeight = Math.Round(LayerLimit(preferredLayers.HasValue ? preferredLayers.Value * height : defaultHeight, page));
            C<Border>("WorkspaceTrim").Visibility = layerEditing ? Visibility.Collapsed : Visibility.Visible;
            double lowerHeight = layerHeight + (panel.IsExpanded ? (layerEditing ? 64 : 132) : 72);
            page.RowDefinitions[2].Height = new GridLength(lowerHeight);
            C<Canvas>("TrackSurface").Height = layerHeight;
            AutomationProperties.SetItemStatus(C<Thumb>("RailDivider"), railWidth + " pixels");
            AutomationProperties.SetItemStatus(C<Thumb>("InspectorDivider"), Math.Round(inspectorWidth) + " pixels");
            AutomationProperties.SetItemStatus(C<Thumb>("LayersDivider"), lowerHeight + " pixels" + (panel.IsExpanded ? "" : " · Camadas recolhidas"));
        }
    }
}
