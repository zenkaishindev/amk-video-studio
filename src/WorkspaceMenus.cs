using System;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace Amk
{
    internal sealed partial class Studio
    {
        Button workspaceMenuButton;
        Border workspaceMenuPanel;
        Button[] workspaceMenuItems;
        Button[] workspacePageButtons;

        void WireWorkspaceMenus()
        {
            workspaceMenuButton = B("WorkspaceMenuButton");
            workspaceMenuPanel = C<Border>("WorkspaceMenuPanel");
            workspaceMenuItems = new[] { "WorkspaceSequence", "NavBeat", "HaloFocusMode", "HaloPrecisionMode", "HaloToggleInspector", "WorkspaceReset", "OpenFolder", "EditorTutorialLink", "EditorDiagnostics",
                "TutorialLink", "HomeDiagnostics", "WorkspaceHealth", "WorkspaceAssistant", "WorkspaceShortcuts" }.Select(B).Where(b => b != null).ToArray();
            workspacePageButtons = new[] { "NavHome", "NavSmart", "NavDownload", "NavResearch" }.Select(B).Where(b => b != null).ToArray();
            workspaceMenuButton.Click += delegate {
                if (WorkspaceMenuOpen) CloseWorkspaceMenu(true);
                else OpenWorkspaceMenu();
            };
            foreach (Button item in workspaceMenuItems)
                item.Click += delegate { CloseWorkspaceMenu(true); };
            foreach (string page in new[] { "HomePage", "EditorPage", "DownloadPage", "LibraryPage", "SmartPage" })
            {
                var pageElement = C<Grid>(page);
                if (pageElement == null) continue;
                pageElement.IsVisibleChanged += delegate {
                    CloseWorkspaceMenu(false);
                    RefreshWorkspaceHeader();
                };
            }
            Window.SizeChanged += delegate {
                RefreshWorkspaceHeader();
                if (WorkspaceMenuOpen) PositionWorkspaceMenu();
            };
            Window.Loaded += delegate { RefreshWorkspaceHeader(); };
            Window.Deactivated += delegate { CloseWorkspaceMenu(false); };
            Window.PreviewMouseDown += (sender, e) =>
            {
                if (WorkspaceMenuOpen && !OnWorkspaceMenu(e.OriginalSource)) CloseWorkspaceMenu(false);
            };
            Window.PreviewGotKeyboardFocus += (sender, e) =>
            {
                if (WorkspaceMenuOpen && !OnWorkspaceMenu(e.NewFocus)) CloseWorkspaceMenu(false);
            };
            Window.PreviewKeyDown += WorkspaceMenuKey;
            C<StackPanel>("PrimaryNav").PreviewKeyDown += (sender, e) =>
            {
                if (Keyboard.Modifiers != ModifierKeys.None || (e.Key != Key.Left && e.Key != Key.Right)) return;
                var visible = workspacePageButtons.Where(b=>b.IsVisible).ToArray();
                int index = Array.IndexOf(visible, Keyboard.FocusedElement as Button);
                if (index < 0) return;
                int count = visible.Length;
                visible[(index + count + (e.Key == Key.Left ? -1 : 1)) % count].Focus();
                e.Handled = true;
            };
            RefreshWorkspaceHeader();
            AutomationProperties.SetItemStatus(workspaceMenuButton, "Recolhido");
            AutomationProperties.SetHelpText(workspaceMenuButton, "Enter abre o menu. Use as setas para percorrer as opções e Esc para fechar.");
        }

        bool WorkspaceMenuOpen { get { return workspaceMenuPanel.Visibility == Visibility.Visible; } }

        void RefreshWorkspaceHeader()
        {
            bool editor = currentPage == StudioPage.Editor;
            bool narrow = Window.ActualWidth > 0 && Window.ActualWidth < 1080;
            C<StackPanel>("EditorMenuActions").Visibility = editor ? Visibility.Visible : Visibility.Collapsed;
            C<StackPanel>("HomeMenuActions").Visibility = editor ? Visibility.Collapsed : Visibility.Visible;
            L("WorkspacePreferencesLabel").Visibility = narrow ? Visibility.Collapsed : Visibility.Visible;
            bool editing = editor || currentPage == StudioPage.Smart;
            L("WorkspaceMenuLabel").Text = editing ? (narrow ? "Menu" : "Área de trabalho") : "Ajuda";
            string name = editing ? "Menu da área de trabalho" : "Menu de ajuda";
            AutomationProperties.SetName(workspaceMenuButton, name);
            workspaceMenuButton.ToolTip = name;
            var selectedPage = B(editor || currentPage == StudioPage.Smart ? "NavSmart" : currentPage == StudioPage.Download ? "NavDownload" :
                currentPage == StudioPage.Library ? "NavResearch" : "NavHome");
            foreach (var button in workspacePageButtons)
            {
                bool selected = button == selectedPage;
                button.Padding = narrow ? new Thickness(5, 4, 5, 4) : new Thickness(9, 4, 9, 4);
                button.Tag = selected ? "Selected" : null;
                AutomationProperties.SetItemStatus(button, selected ? "Página atual" : "");
            }
            SelectMontageMode(B("WorkspaceSequence"), currentPage == StudioPage.Smart);
            SelectMontageMode(B("NavBeat"), editor);
        }

        static void SelectMontageMode(Button button, bool selected)
        {
            button.Tag = selected ? "Selected" : null;
            AutomationProperties.SetItemStatus(button, selected ? "Modo atual" : "");
        }

        bool OnWorkspaceMenu(object source)
        {
            var visual = source as Visual;
            return visual != null && (visual == workspaceMenuPanel || workspaceMenuPanel.IsAncestorOf(visual) ||
                visual == workspaceMenuButton || workspaceMenuButton.IsAncestorOf(visual));
        }

        void PositionWorkspaceMenu()
        {
            var root = (Grid)Window.Content;
            Point corner = workspaceMenuButton.TranslatePoint(new Point(workspaceMenuButton.ActualWidth, workspaceMenuButton.ActualHeight), root);
            workspaceMenuPanel.Margin = new Thickness(0, Math.Max(0, corner.Y + 4), Math.Max(0, root.ActualWidth - corner.X), 0);
        }

        void OpenWorkspaceMenu()
        {
            if (WorkspaceMenuOpen) return;
            PositionWorkspaceMenu();
            workspaceMenuPanel.Visibility = Visibility.Visible;
            workspaceMenuPanel.UpdateLayout();
            AutomationProperties.SetItemStatus(workspaceMenuButton, "Expandido");
            var first = workspaceMenuItems.FirstOrDefault(b => b.IsVisible && b.IsEnabled);
            if (first != null) first.Focus();
        }

        void CloseWorkspaceMenu(bool restoreFocus)
        {
            if (!WorkspaceMenuOpen) return;
            workspaceMenuPanel.Visibility = Visibility.Collapsed;
            AutomationProperties.SetItemStatus(workspaceMenuButton, "Recolhido");
            if (restoreFocus) workspaceMenuButton.Focus();
        }

        void WorkspaceMenuKey(object sender, KeyEventArgs e)
        {
            Key key = e.Key == Key.System ? e.SystemKey : e.Key;
            if (!WorkspaceMenuOpen)
            {
                if (workspaceMenuButton.IsKeyboardFocused && key == Key.Down &&
                    (Keyboard.Modifiers == ModifierKeys.Alt || Keyboard.Modifiers == ModifierKeys.None))
                {
                    OpenWorkspaceMenu();
                    e.Handled = true;
                }
                return;
            }
            if (key == Key.Escape)
            {
                CloseWorkspaceMenu(true);
                e.Handled = true;
                return;
            }
            if (Keyboard.Modifiers != ModifierKeys.None || (key != Key.Down && key != Key.Up && key != Key.Home && key != Key.End)) return;
            var items = workspaceMenuItems.Where(b => b.IsVisible && b.IsEnabled).ToArray();
            if (items.Length == 0) return;
            int index = Array.IndexOf(items, Keyboard.FocusedElement as Button);
            if (key == Key.Home) index = 0;
            else if (key == Key.End) index = items.Length - 1;
            else index = (Math.Max(0, index) + items.Length + (key == Key.Up ? -1 : 1)) % items.Length;
            items[index].Focus();
            e.Handled = true;
        }
    }
}
