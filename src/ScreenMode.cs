using System;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;

namespace Amk
{
    internal sealed partial class Studio
    {
        [StructLayout(LayoutKind.Sequential)]
        struct ScreenPoint { public int X, Y; }

        [StructLayout(LayoutKind.Sequential)]
        struct ScreenRect { public int Left, Top, Right, Bottom; }

        [StructLayout(LayoutKind.Sequential)]
        struct ScreenPlacement
        {
            public int Length, Flags, ShowCommand;
            public ScreenPoint MinPosition, MaxPosition;
            public ScreenRect NormalPosition;
        }

        [StructLayout(LayoutKind.Sequential)]
        struct ScreenMonitor
        {
            public int Size;
            public ScreenRect Bounds, WorkArea;
            public uint Flags;
        }

        [DllImport("user32.dll", SetLastError = true)]
        static extern bool GetWindowPlacement(IntPtr window, ref ScreenPlacement placement);
        [DllImport("user32.dll", SetLastError = true)]
        static extern bool SetWindowPlacement(IntPtr window, ref ScreenPlacement placement);
        [DllImport("user32.dll")]
        static extern IntPtr MonitorFromWindow(IntPtr window, uint flags);
        [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern bool GetMonitorInfo(IntPtr monitor, ref ScreenMonitor info);
        [DllImport("user32.dll", SetLastError = true)]
        static extern bool GetWindowRect(IntPtr window, out ScreenRect rect);
        [DllImport("user32.dll", SetLastError = true)]
        static extern bool SetWindowPos(IntPtr window, IntPtr insertAfter, int x, int y, int width, int height, uint flags);

        ScreenPlacement previousPlacement;
        WindowStyle previousStyle;
        ResizeMode previousResize;
        double previousMinWidth, previousMinHeight;
        bool screenRefitPending;
        internal bool FullScreen { get; private set; }

        internal void InitScreenMode()
        {
            Window.Loaded += MaximizeOnFirstShow;
            Button button = B("ToggleScreen");
            button.FontFamily = new FontFamily("Segoe MDL2 Assets");
            button.FontSize = 16;
            button.Padding = new Thickness(7, 5, 7, 5);
            button.MaxWidth = 40;
            SetScreenLabel();
            button.Click += (s, e) => ChangeScreenMode();
            Window.PreviewKeyDown += (s, e) =>
            {
                if (e.Key == Key.Escape && DismissEditorHelp()) { e.Handled = true; return; }
                if (Keyboard.Modifiers != ModifierKeys.None || (e.Key != Key.F11 && !(FullScreen && e.Key == Key.Escape)))
                    return;
                e.Handled = true;
                if (!e.IsRepeat) ChangeScreenMode();
            };
            Window.SourceInitialized += (s, e) =>
            {
                var source = (HwndSource)PresentationSource.FromVisual(Window);
                source.AddHook(ScreenMessage);
            };
        }

        void MaximizeOnFirstShow(object sender, RoutedEventArgs e)
        {
            Window.Loaded -= MaximizeOnFirstShow;
            Window.WindowState = WindowState.Maximized;
        }

        void SetScreenLabel()
        {
            Button button = B("ToggleScreen");
            string action = FullScreen ? "Sair da tela cheia" : "Tela cheia";
            button.Content = FullScreen ? "\uE73F" : "\uE740";
            button.ToolTip = action + (FullScreen ? " (Esc ou F11)" : " (F11)");
            AutomationProperties.SetName(button, action);
        }

        static ScreenRect MonitorBounds(IntPtr window)
        {
            const uint nearest = 2;
            var monitor = new ScreenMonitor { Size = Marshal.SizeOf(typeof(ScreenMonitor)) };
            if (!GetMonitorInfo(MonitorFromWindow(window, nearest), ref monitor))
                throw new Win32Exception(Marshal.GetLastWin32Error());
            return monitor.Bounds;
        }

        static void FitScreen(IntPtr window, ScreenRect monitor)
        {
            ScreenRect current;
            if (GetWindowRect(window, out current) && current.Left == monitor.Left && current.Top == monitor.Top &&
                current.Right == monitor.Right && current.Bottom == monitor.Bottom)
                return;
            // Ambas as medidas usam as coordenadas nativas do monitor, inclusive origens negativas.
            const uint noActivate = 0x10, noOwnerZOrder = 0x200, noZOrder = 0x4;
            if (!SetWindowPos(window, IntPtr.Zero, monitor.Left, monitor.Top, monitor.Right - monitor.Left,
                    monitor.Bottom - monitor.Top, noActivate | noOwnerZOrder | noZOrder))
                throw new Win32Exception(Marshal.GetLastWin32Error());
        }

        void ChangeScreenMode()
        {
            IntPtr window = new WindowInteropHelper(Window).Handle;
            if (FullScreen)
            {
                RestoreScreen(window);
                return;
            }
            var monitor = MonitorBounds(window);
            previousPlacement = new ScreenPlacement { Length = Marshal.SizeOf(typeof(ScreenPlacement)) };
            if (!GetWindowPlacement(window, ref previousPlacement))
                throw new Win32Exception(Marshal.GetLastWin32Error());
            previousResize = Window.ResizeMode;
            previousStyle = Window.WindowStyle;
            previousMinWidth = Window.MinWidth;
            previousMinHeight = Window.MinHeight;
            Window.WindowState = WindowState.Normal;
            Window.MinWidth = 0;
            Window.MinHeight = 0;
            Window.ResizeMode = ResizeMode.NoResize;
            Window.WindowStyle = WindowStyle.None;
            FullScreen = true;
            try { FitScreen(window, monitor); }
            catch { RestoreScreen(window); throw; }
            SetScreenLabel();
        }

        void RestoreScreen(IntPtr window)
        {
            FullScreen = false;
            Window.WindowStyle = previousStyle;
            Window.ResizeMode = previousResize;
            Window.MinWidth = previousMinWidth;
            Window.MinHeight = previousMinHeight;
            if (!SetWindowPlacement(window, ref previousPlacement))
                throw new Win32Exception(Marshal.GetLastWin32Error());
            SetScreenLabel();
        }

        IntPtr ScreenMessage(IntPtr window, int message, IntPtr wParam, IntPtr lParam, ref bool handled)
        {
            const int displayChange = 0x7E, dpiChanged = 0x02E0, windowPosChanged = 0x47;
            if (FullScreen && !screenRefitPending &&
                (message == displayChange || message == dpiChanged || message == windowPosChanged))
            {
                screenRefitPending = true;
                Window.Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() =>
                {
                    try
                    {
                        if (FullScreen && Window.IsVisible && Window.WindowState == WindowState.Normal)
                            FitScreen(window, MonitorBounds(window));
                    }
                    finally { screenRefitPending = false; }
                }));
            }
            return IntPtr.Zero;
        }
    }
}
