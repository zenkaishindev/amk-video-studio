using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media.Imaging;
using Microsoft.Win32;

namespace Amk
{
    internal sealed partial class Studio
    {
        string HomeProjectRoot
        {
            get {
                return Media.Home;
            }
        }
        enum StudioPage { Home, Editor, Download, Library, Smart }
        SmartEditView smartEdit;
        bool closingSmart, smartCloseApproved;
        StudioPage currentPage = StudioPage.Home;

        void InitWorkspace(string root)
        {
            B("NavHome").Click += (s, e) => Navigate(StudioPage.Home);
            B("NavBeat").Click += (s, e) => Navigate(StudioPage.Editor);
            B("NavDownload").Click += (s, e) => Navigate(StudioPage.Download);
            B("HomeEdit").Click += (s, e) => Navigate(StudioPage.Editor);
            B("HomeSmart").Click += async delegate {
                EnsureMontageView();
                bool showTutorial = GuideOnHome;
                if (!await smartEdit.NewProjectFromHomeAsync()) return;
                if (showTutorial && GuideOnHome) OpenSmartTutorial();
                else Navigate(StudioPage.Smart);
            };
            B("HomeOpenMontage").Click += async delegate {
                EnsureMontageView();
                if (await smartEdit.OpenProjectFromDialogAsync()) Navigate(StudioPage.Smart);
            };
            B("NavSmart").Click += (s, e) => Navigate(StudioPage.Smart);
            B("WorkspaceSequence").Click += (s, e) => Navigate(StudioPage.Smart);
            B("HomeDownload").Click += (s, e) => Navigate(StudioPage.Download);
            InitHomeWorkspace();
            InitDownloads();
            C<TextBox>("ResearchUrl").TextChanged += (s, e) => { ClearDownload(); ResearchControls(); };
            Window.SizeChanged += (s, e) => FitHeader();
            Navigate(StudioPage.Home);
            ResearchControls();
        }

        void EnsureMontageView()
        {
            if (smartEdit != null) return;
            smartEdit = new SmartEditView { OpenAssistant = OpenEditorAssistant, AllowDirectorMotion = AllowsMotion,
                ExportPreferences = Settings, ExportFeedback = owner => OpenAssistantReport(owner, false),
                ProjectVisited = RememberHomeMontage, ExportPublished = RememberHomeExport };
            C<ContentControl>("SmartHost").Content = smartEdit;
        }

        void Navigate(StudioPage page)
        {
            if (page == StudioPage.Library) throw new InvalidOperationException("Esta área não pertence ao produto do usuário.");
            Diagnostics.Event("interface", "switch", new System.Collections.Generic.Dictionary<string,object> {
                {"page", page == StudioPage.Download ? "downloads" : page.ToString().ToLowerInvariant()} });
            if (currentPage == StudioPage.Editor && page != currentPage)
            {
                DismissEditorHelp();
                CancelMonitor(true);
                StopTracks();
                if (!busy) StopMedia();
            }
            if (currentPage == StudioPage.Smart && currentPage != page) smartEdit.Deactivate();
            if (page == StudioPage.Smart) EnsureMontageView();
            currentPage = page;
            ReportActivity();
            FitHeader();
            C<Grid>("HomePage").Visibility = page == StudioPage.Home ? Visibility.Visible : Visibility.Collapsed;
            C<Grid>("MontageWorkspace").Visibility = page == StudioPage.Editor || page == StudioPage.Smart ? Visibility.Visible : Visibility.Collapsed;
            C<Grid>("EditorPage").Visibility = page == StudioPage.Editor ? Visibility.Visible : Visibility.Collapsed;
            C<Grid>("SmartPage").Visibility = page == StudioPage.Smart ? Visibility.Visible : Visibility.Collapsed;
            C<Grid>("DownloadPage").Visibility = page == StudioPage.Download ? Visibility.Visible : Visibility.Collapsed;
            C<StackPanel>("PrimaryNav").Visibility = page == StudioPage.Home ? Visibility.Collapsed : Visibility.Visible;
            B("Queue").Visibility = page == StudioPage.Editor ? Visibility.Visible : Visibility.Collapsed;
            B("Prefs").Visibility = Visibility.Visible;
            B("TopQueue").Visibility = page == StudioPage.Home ? Visibility.Collapsed : Visibility.Visible;
            if (page == StudioPage.Download)
            {
                var box = C<TextBox>("ResearchUrl");
                C<Grid>("DownloadPage").UpdateLayout();
                FocusManager.SetFocusedElement(Window, box);
                box.Focus();
            }
            if (page == StudioPage.Editor) { RequestMonitor(false); UpdateTracks(); }
            NavigationChanged();
            GuidePageChanged();
        }

        void FitHeader()
        {
            C<StackPanel>("BrandText").Visibility = currentPage == StudioPage.Editor &&
                Window.ActualWidth > 0 && Window.ActualWidth < 1010 ? Visibility.Collapsed : Visibility.Visible;
        }

        static bool WebAddress(string text, out Uri uri)
        {
            return Uri.TryCreate(text, UriKind.Absolute, out uri) &&
                (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps) &&
                !string.IsNullOrEmpty(uri.Host) && uri.UserInfo.Length == 0 &&
                !text.Any(char.IsWhiteSpace) && !text.Contains("\\");
        }

        void ResearchControls()
        {
            ReportActivity();
            string text = C<TextBox>("ResearchUrl").Text.Trim();
            Uri uri;
            bool valid = WebAddress(text, out uri);
            string host = valid ? uri.Host.ToLowerInvariant() : "";
            string origin = host == "music.youtube.com" ? "YouTube Music" :
                host == "youtu.be" || host == "youtube.com" || host.EndsWith(".youtube.com") ? "YouTube" : host;
            L("LinkHint").Text = valid ? "Origem: " + origin : text.Length == 0 ? "YouTube, YouTube Music e outros links de mídia compatíveis." : "Confira o endereço e remova credenciais.";
            B("InspectLink").IsEnabled = downloading == null && valid;
            B("PasteDownload").IsEnabled = downloading == null;
            B("DownloadSave").IsEnabled = downloading == null && downloadSource != null;
        }

    }
}
