using System;
using System.IO;
using System.Windows;
using System.Windows.Media.Effects;

namespace Amk
{
    internal sealed partial class Studio
    {
        bool deferStartupTutorial, onboardingShown;
        UIElement onboardingBackground;
        Effect previousStartupEffect;
        double previousStartupOpacity;
        bool previousStartupEnabled;

        internal void PrepareStartupOnboarding()
        {
            if (Settings.HideDevelopmentNotice || onboardingBackground != null) return;
            onboardingBackground = (UIElement)Window.Content;
            previousStartupEffect = onboardingBackground.Effect;
            previousStartupOpacity = onboardingBackground.Opacity;
            previousStartupEnabled = onboardingBackground.IsEnabled;
            onboardingBackground.Effect = new BlurEffect { Radius = 13, RenderingBias = RenderingBias.Performance };
            onboardingBackground.Opacity = .49;
            onboardingBackground.IsEnabled = false;
        }

        internal void ShowStartupOnboarding()
        {
            if (onboardingShown || closed || !Window.IsVisible) return;
            onboardingShown = true;
            if (!Settings.HideDevelopmentNotice)
            {
                PrepareStartupOnboarding();
                bool accepted;
                try
                {
                    var notice = new DevelopmentNoticeWindow(Window, SaveStartupNoticePreference,
                        owner => OpenAssistantReport(owner, false));
                    accepted = notice.ShowDialog() == true;
                }
                finally
                {
                    onboardingBackground.Effect = previousStartupEffect;
                    onboardingBackground.Opacity = previousStartupOpacity;
                    onboardingBackground.IsEnabled = previousStartupEnabled;
                    onboardingBackground = null;
                }
                if (!accepted)
                {
                    if (!closed) Window.Close();
                    return;
                }
            }
            if (closed) return;
            deferStartupTutorial = false;
            guideActive = !Settings.HideTutorial;
            GuidePageChanged();
        }

        bool SaveStartupNoticePreference()
        {
            Settings.HideDevelopmentNotice = true;
            try
            {
                Settings.Save();
                return true;
            }
            catch (Exception ex)
            {
                if (!(ex is IOException || ex is UnauthorizedAccessException)) throw;
                Settings.HideDevelopmentNotice = false;
                Diagnostics.Failure("app", "notice-preference", ex);
                return false;
            }
        }
    }
}
