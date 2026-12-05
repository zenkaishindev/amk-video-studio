using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Web.Script.Serialization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace Amk
{
    internal sealed partial class SmartEditView
    {
        sealed class MontageWorkspaceState
        {
            public MontageWorkspaceState() { }
            public double Clips = 2.0 / 9.4, Inspector = 2.4 / 9.4, Timeline = 1.55 / 4.55;
            public bool ShowClips = true, ShowInspector = true;
        }

        static readonly object MontageWorkspaceLock = new object();
        MontageWorkspaceState montageWorkspace;

        static string MontageWorkspaceFile { get { return Path.Combine(Library.Data, "montagem-area.json"); } }

        internal void WireMontageWorkspacePreferences()
        {
            var area = Find<Grid>("WorkArea");
            montageWorkspace = ReadMontageWorkspace();
            ApplyMontageWorkspace();
            foreach (var handle in area.Children.OfType<GridSplitter>())
            {
                bool rows = handle.ResizeDirection == GridResizeDirection.Rows;
                handle.DragCompleted += (sender, e) => { if (!e.Canceled) CaptureMontageWorkspace(rows); };
                handle.PreviewKeyUp += (sender, e) => {
                    if (rows ? e.Key == Key.Up || e.Key == Key.Down : e.Key == Key.Left || e.Key == Key.Right)
                        CaptureMontageWorkspace(rows);
                };
            }
            Button("SmartFocusMode").Click += delegate { ApplyMontageWorkspaceMode(true); };
            Button("SmartPrecisionMode").Click += delegate { ApplyMontageWorkspaceMode(false); };
            Button("ToggleClipsPanel").Click += delegate { SaveMontagePanelVisibility(); };
            Button("ToggleInspectorPanel").Click += delegate { SaveMontagePanelVisibility(); };
        }

        void ApplyMontageWorkspaceMode(bool focus)
        {
            if (IsBusy || disposed) return;
            montageWorkspace = new MontageWorkspaceState {
                Clips = .18, Inspector = .25, Timeline = focus ? .20 : .55,
                ShowClips = !focus, ShowInspector = !focus
            };
            ValidateMontageWorkspace(montageWorkspace);
            ApplyMontageWorkspace();
            Status(focus ? "Área Foco: monitor ampliado. Os painéis podem ser reabertos abaixo."
                : "Área Precisão: linha do tempo ampliada e painéis disponíveis.");
            WriteMontageWorkspace();
        }

        internal void RestoreMontageWorkspaceLayout()
        {
            montageWorkspace = new MontageWorkspaceState();
            ApplyMontageWorkspace();
            WriteMontageWorkspace();
        }

        void ApplyMontageWorkspace()
        {
            SetMontagePanelVisible(true, montageWorkspace.ShowClips);
            SetMontagePanelVisible(false, montageWorkspace.ShowInspector);
            ApplyMontageWorkspaceColumns();
            var area = Find<Grid>("WorkArea");
            area.RowDefinitions[0].Height = new GridLength(1 - montageWorkspace.Timeline, GridUnitType.Star);
            area.RowDefinitions[2].Height = new GridLength(montageWorkspace.Timeline, GridUnitType.Star);
            UpdateMontageWorkspaceModeIndicator();
        }

        void ApplyMontageWorkspaceColumns()
        {
            var area = Find<Grid>("WorkArea");
            panelWidths[0] = new GridLength(montageWorkspace.Clips, GridUnitType.Star);
            panelWidths[1] = new GridLength(montageWorkspace.Inspector, GridUnitType.Star);
            area.ColumnDefinitions[0].Width = montageWorkspace.ShowClips ? panelWidths[0] : new GridLength(0);
            area.ColumnDefinitions[2].Width = new GridLength(1 - montageWorkspace.Clips - montageWorkspace.Inspector, GridUnitType.Star);
            area.ColumnDefinitions[4].Width = montageWorkspace.ShowInspector ? panelWidths[1] : new GridLength(0);
        }

        void RecordMontagePanelVisibility()
        {
            montageWorkspace.ShowClips = Find<DockPanel>("ClipsWorkspacePanel").Visibility == Visibility.Visible;
            montageWorkspace.ShowInspector = Find<DockPanel>("InspectorWorkspacePanel").Visibility == Visibility.Visible;
        }

        void SaveMontagePanelVisibility()
        {
            RecordMontagePanelVisibility();
            ApplyMontageWorkspaceColumns();
            UpdateMontageWorkspaceModeIndicator();
            WriteMontageWorkspace();
        }

        void CaptureMontageWorkspace(bool rows)
        {
            var area = Find<Grid>("WorkArea");
            RecordMontagePanelVisibility();
            if (rows)
            {
                double bottom = area.RowDefinitions[2].ActualHeight;
                double total = area.RowDefinitions[0].ActualHeight + bottom;
                if (total <= 0) return;
                montageWorkspace.Timeline = bottom / total;
            }
            else
            {
                double left = area.ColumnDefinitions[0].ActualWidth;
                double right = area.ColumnDefinitions[4].ActualWidth;
                double measured = left + area.ColumnDefinitions[2].ActualWidth + right;
                if (measured <= 0) return;
                // Unseen panes keep their share. Visible widths divide the remaining space.
                double visibleShare = 1 - (montageWorkspace.ShowClips ? 0 : montageWorkspace.Clips)
                    - (montageWorkspace.ShowInspector ? 0 : montageWorkspace.Inspector);
                if (montageWorkspace.ShowClips) montageWorkspace.Clips = left / measured * visibleShare;
                if (montageWorkspace.ShowInspector) montageWorkspace.Inspector = right / measured * visibleShare;
            }
            ValidateMontageWorkspace(montageWorkspace);
            UpdateMontageWorkspaceModeIndicator();
            WriteMontageWorkspace();
        }

        void UpdateMontageWorkspaceModeIndicator()
        {
            bool focus = !montageWorkspace.ShowClips && !montageWorkspace.ShowInspector && Math.Abs(montageWorkspace.Timeline - .20) < .001;
            bool precision = montageWorkspace.ShowClips && montageWorkspace.ShowInspector && Math.Abs(montageWorkspace.Timeline - .55) < .001
                && Math.Abs(montageWorkspace.Clips - .18) < .001 && Math.Abs(montageWorkspace.Inspector - .25) < .001;
            Button("SmartFocusMode").Tag = focus ? "Selected" : null;
            Button("SmartPrecisionMode").Tag = precision ? "Selected" : null;
        }

        static void ValidateMontageWorkspace(MontageWorkspaceState state)
        {
            var defaults = new MontageWorkspaceState();
            state.Clips = SafeMontageFraction(state.Clips, defaults.Clips, .025, .80);
            state.Inspector = SafeMontageFraction(state.Inspector, defaults.Inspector, .025, .80);
            state.Timeline = SafeMontageFraction(state.Timeline, defaults.Timeline, .05, .88);
            double sides = state.Clips + state.Inspector;
            if (sides > .92)
            {
                state.Clips *= .92 / sides;
                state.Inspector *= .92 / sides;
            }
        }

        static double SafeMontageFraction(double value, double fallback, double min, double max)
        {
            return value > 0 && value < 1 ? Math.Max(min, Math.Min(max, value)) : fallback;
        }

        static MontageWorkspaceState ReadMontageWorkspace()
        {
            if (App.TemporaryProfile) return new MontageWorkspaceState();
            try
            {
                lock (MontageWorkspaceLock)
                {
                    var file = new FileInfo(MontageWorkspaceFile);
                    if (file.Exists && file.Length <= 16384)
                    {
                        var state = new JavaScriptSerializer().Deserialize<MontageWorkspaceState>(File.ReadAllText(file.FullName));
                        if (state != null) { ValidateMontageWorkspace(state); return state; }
                    }
                }
            }
            catch (Exception ex)
            {
                if (!(ex is IOException || ex is UnauthorizedAccessException || ex is ArgumentException || ex is InvalidOperationException)) throw;
                Diagnostics.Failure("interface", "montage-layout-read", ex);
            }
            return new MontageWorkspaceState();
        }

        void WriteMontageWorkspace()
        {
            if (App.TemporaryProfile) return;
            try
            {
                lock (MontageWorkspaceLock)
                {
                    string file = MontageWorkspaceFile;
                    string temp = file + "." + Guid.NewGuid().ToString("N") + ".tmp";
                    try
                    {
                        Directory.CreateDirectory(Library.Data);
                        File.WriteAllText(temp, new JavaScriptSerializer().Serialize(montageWorkspace), new UTF8Encoding(false));
                        if (File.Exists(file)) File.Replace(temp, file, null);
                        else File.Move(temp, file);
                    }
                    finally { if (File.Exists(temp)) File.Delete(temp); }
                }
            }
            catch (Exception ex)
            {
                if (!(ex is IOException || ex is UnauthorizedAccessException)) throw;
                Diagnostics.Failure("interface", "montage-layout-write", ex);
                Status("Área ajustada nesta sessão. Não foi possível guardar a preferência.");
            }
        }
    }
}
