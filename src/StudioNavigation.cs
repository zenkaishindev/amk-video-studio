using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Media3D;

namespace Amk
{
    internal sealed partial class Studio
    {
        const int NavigationLimit = 32;

        struct NavigationPlace
        {
            internal StudioPage Page;
            internal int Tool;
        }

        readonly List<NavigationPlace> navigationHistory = new List<NavigationPlace>();
        NavigationPlace navigationPlace;
        bool navigationWired, restoringNavigation;

        NavigationPlace CurrentPlace()
        {
            return new NavigationPlace {
                Page = currentPage,
                Tool = currentPage == StudioPage.Editor ? C<TabControl>("EditTabs").SelectedIndex : -1
            };
        }

        void WireNavigationHistory()
        {
            navigationPlace = CurrentPlace();
            navigationWired = true;
            B("NavBack").Click += delegate { NavigateBack(); };
            var tabs = C<TabControl>("EditTabs");
            tabs.SelectionChanged += (sender, e) => {
                if (e.OriginalSource == tabs && currentPage == StudioPage.Editor) NavigationChanged();
            };
            Window.PreviewKeyDown += (sender, e) => {
                Key key = e.Key == Key.System ? e.SystemKey : e.Key;
                if (!e.Handled && !e.IsRepeat && TryBackShortcut(key, Keyboard.Modifiers, e.OriginalSource as DependencyObject))
                    e.Handled = true;
            };
            ShowBackButton();
        }

        // Navigate() calls this after the visible page and its controls have changed.
        void NavigationChanged()
        {
            if (!navigationWired || restoringNavigation) return;
            var next = CurrentPlace();
            if (next.Page == navigationPlace.Page && next.Tool == navigationPlace.Tool) return;
            if (navigationHistory.Count == NavigationLimit) navigationHistory.RemoveAt(0);
            navigationHistory.Add(navigationPlace);
            navigationPlace = next;
            ShowBackButton();
        }

        void ShowBackButton()
        {
            bool canGoBack = navigationHistory.Count != 0;
            var button = B("NavBack");
            button.IsEnabled = canGoBack;
            button.Visibility = canGoBack ? Visibility.Visible : Visibility.Collapsed;
        }

        internal bool TryBackShortcut(Key key, ModifierKeys modifiers, DependencyObject origin)
        {
            if (layerEditing && clipEditor != null && clipEditor.IsKeyboardFocusWithin) return false;
            if (key != Key.Left || modifiers != ModifierKeys.Alt || navigationHistory.Count == 0 ||
                !Window.IsEnabled || origin == null || System.Windows.Window.GetWindow(origin) != Window) return false;
            for (var node = origin; node != null && node != Window; )
            {
                var combo = node as ComboBox;
                if (node is TextBoxBase || node is PasswordBox || node is MenuItem ||
                    (combo != null && (combo.IsEditable || combo.IsDropDownOpen))) return false;
                node = node is Visual || node is Visual3D ? VisualTreeHelper.GetParent(node) : LogicalTreeHelper.GetParent(node);
            }
            NavigateBack();
            return true;
        }

        void NavigateBack()
        {
            if (restoringNavigation || navigationHistory.Count == 0) return;
            var previousPage = currentPage;
            int last = navigationHistory.Count - 1;
            var target = navigationHistory[last];
            var tabs = C<TabControl>("EditTabs");
            restoringNavigation = true;
            try
            {
                if (currentPage != target.Page) Navigate(target.Page);
                if (target.Page == StudioPage.Editor && target.Tool >= 0 && target.Tool < tabs.Items.Count)
                    tabs.SelectedIndex = target.Tool;
                navigationPlace = CurrentPlace();
                navigationHistory.RemoveAt(last);
                ShowBackButton();
            }
            finally { restoringNavigation = false; }

            FrameworkElement focus = null;
            if (CurrentGuideTarget != null && CurrentGuideTarget.IsVisible && CurrentGuideTarget.Focusable) focus = CurrentGuideTarget;
            else if (target.Page == StudioPage.Editor) focus = tabs.SelectedItem as TabItem;
            else if (target.Page == StudioPage.Download) focus = C<TextBox>("ResearchUrl");
            else if (target.Page == StudioPage.Library) focus = C<TextBox>("ResearchFind");
            else if (target.Page == StudioPage.Smart) focus = B("NavSmart");
            else focus = B(previousPage == StudioPage.Download ? "HomeDownload" :
                previousPage == StudioPage.Library ? "HomeLibrary" : previousPage == StudioPage.Smart ? "HomeSmart" : "HomeEdit");
            if (focus != null && focus.IsVisible && focus.IsEnabled) focus.Focus();
        }
    }
}
