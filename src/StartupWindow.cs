using System;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace Amk
{
    internal static class StartupWindow
    {
        internal static readonly TimeSpan MinimumDisplayTime = TimeSpan.FromMilliseconds(HaloPreferences.MinimumOpeningMilliseconds);
        static BitmapSource photo, mascot;
        static BitmapSource LoadImage(string resource, int width)
        {
            using (var input = typeof(StartupWindow).Assembly.GetManifestResourceStream(resource))
            {
                if (input == null) return null;
                var image = new BitmapImage(); image.BeginInit(); image.CacheOption = BitmapCacheOption.OnLoad;
                image.DecodePixelWidth = width; image.StreamSource = input; image.EndInit(); image.Freeze();
                return image;
            }
        }
        internal static BitmapSource Photo { get { return photo ?? (photo = LoadImage("HomeCar.jpg", 1050)); } }
        internal static BitmapSource Mascot { get { return mascot ?? (mascot = LoadImage("HaloReaper.png", 650)); } }

        internal static int Run(Application app, Func<Window> createEditor)
        {
            return RunAsync(app, () => Task.FromResult(createEditor()));
        }

        internal static int RunAsync(Application app, Func<Task<Window>> createEditor)
        {
            // Preserve the historical factory/reflection contract. This caller has
            // no cancellation parameter, so closing the cover cannot wait on it.
            return RunCore(app, token => createEditor(), false);
        }

        internal static int RunCancellableAsync(Application app, Func<CancellationToken, Task<Window>> createEditor)
        {
            return RunCore(app, createEditor, true);
        }

        static int RunCore(Application app, Func<CancellationToken, Task<Window>> createEditor, bool cooperativeCancellation)
        {
            var preferences = HaloPreferences.Load();
            HaloTheme.SetReducedMotion(preferences.ReducedMotion);
            HaloTheme.Install(app);
            Window cover;
            using (var input = typeof(StartupWindow).Assembly.GetManifestResourceStream("Startup.xaml"))
                cover = (Window)XamlReader.Load(input);
            HaloTheme.Attach(cover);
            cover.MaxWidth = SystemParameters.WorkArea.Width;
            cover.MaxHeight = SystemParameters.WorkArea.Height;
            double openingScale = Math.Min(1, Math.Min(cover.MaxWidth / 960, cover.MaxHeight / 540));
            cover.Width = 960 * openingScale;
            cover.Height = 540 * openingScale;
            // Choose before showing/closing any window; setting this from Closed
            // is illegal when Application.Shutdown is already in progress.
            app.ShutdownMode = cooperativeCancellation ? ShutdownMode.OnExplicitShutdown : ShutdownMode.OnLastWindowClose;
            var progress = (ProgressBar)cover.FindName("OpeningProgress");
            var presentation = (ProgressBar)cover.FindName("OpeningPresentation");
            var phrase = (TextBlock)cover.FindName("OpeningPhrase");
            var mascot = (FrameworkElement)cover.FindName("OpeningMascot");
            var mascotTransforms = (TransformGroup)mascot.RenderTransform;
            var mascotScale = (ScaleTransform)mascotTransforms.Children[0];
            var mascotShift = (TranslateTransform)mascotTransforms.Children[1];
            var wordmark = (ContentControl)cover.FindName("OpeningBrand");
            var brandTransforms = (TransformGroup)wordmark.RenderTransform;
            var brandScale = (ScaleTransform)brandTransforms.Children[0];
            var brandShift = (TranslateTransform)brandTransforms.Children[1];
            wordmark.Content = HaloIdentity.CreateWordmark(HaloTheme.HighContrast ? (Brush)cover.FindResource("Halo.Text") : null);
            // Start after the first effective paint, rather than consuming the entry
            // glitch while XAML/load work is still preparing an invisible window.
            var reaper = new HaloReaper { Width=174, Height=140, Focusable=true, IdleEnabled=true, OccasionalGlitchEnabled=false, AutoGlitchOnEntrance=false };
            ((ContentControl)cover.FindName("OpeningArt")).Content = reaper;
            ((TextBlock)cover.FindName("OpeningVersion")).Text = Diagnostics.BuildVersion ?? "";
            var random = new Random(Guid.NewGuid().GetHashCode());
            string current = preferences.ChoosePhrase(random);
            phrase.Text = current ?? "";
            phrase.Visibility = current == null ? Visibility.Collapsed : Visibility.Visible;
            progress.IsIndeterminate = false;
            // Presentation time is separate from real initialization. Never show a fake processing percentage.
            presentation.Visibility = HaloTheme.ReducedMotion ? Visibility.Hidden : Visibility.Visible;
            var elapsed = new Stopwatch();
            var timer = new DispatcherTimer(DispatcherPriority.Render, cover.Dispatcher) { Interval = TimeSpan.FromMilliseconds(40) };
            var rotation = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(HaloPreferences.PhraseIntervalMilliseconds) };
            Window editor = null;
            bool started = false, ready = false, handedOff = false, phraseChanging = false, entryGlitchShown = false, accentGlitchShown = false, factoryRunning = false;
            var initialization = new CancellationTokenSource();
            Exception failure = null;
            Action stopOpeningMotion = delegate
            {
                reaper.StopMotion();
                mascotShift.BeginAnimation(TranslateTransform.YProperty,null);
                brandShift.BeginAnimation(TranslateTransform.YProperty,null);
                mascotScale.BeginAnimation(ScaleTransform.ScaleXProperty,null);
                mascotScale.BeginAnimation(ScaleTransform.ScaleYProperty,null);
                brandScale.BeginAnimation(ScaleTransform.ScaleXProperty,null);
                brandScale.BeginAnimation(ScaleTransform.ScaleYProperty,null);
                mascot.BeginAnimation(UIElement.OpacityProperty,null);mascot.Opacity=1;
                wordmark.BeginAnimation(UIElement.OpacityProperty,null);wordmark.Opacity=1;
            };
            // A loaded profile or Windows accessibility change can arrive after the
            // first paint. Stop active clocks immediately without shortening the opening.
            EventHandler motionChanged = delegate
            {
                wordmark.Content = HaloIdentity.CreateWordmark(HaloTheme.HighContrast ? (Brush)cover.FindResource("Halo.Text") : null);
                if (!HaloTheme.ReducedMotion) return;
                stopOpeningMotion();
                presentation.Visibility = Visibility.Hidden;
                phrase.BeginAnimation(UIElement.OpacityProperty, null); phrase.Opacity = 1;
                phraseChanging = false;
                if (handedOff && editor != null)
                {
                    editor.BeginAnimation(UIElement.OpacityProperty, null);
                    editor.Opacity = 1;
                    cover.Close();
                }
            };
            HaloTheme.Changed += motionChanged;
            cover.StateChanged += delegate { if (cover.WindowState==WindowState.Minimized) stopOpeningMotion(); };

            rotation.Tick += delegate
            {
                if (!cover.IsVisible || cover.WindowState==WindowState.Minimized || current == null || phraseChanging) return;
                string next = preferences.ChoosePhrase(random, current);
                if (HaloTheme.ReducedMotion) { current = next; phrase.Text = current ?? ""; return; }
                phraseChanging = true;
                var outgoing = new DoubleAnimation(1, 0, TimeSpan.FromMilliseconds(HaloPreferences.PhraseFadeMilliseconds / 2));
                outgoing.Completed += delegate
                {
                    if (!cover.IsVisible) return;
                    current = next; phrase.Text = current ?? "";
                    var incoming = new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(HaloPreferences.PhraseFadeMilliseconds / 2));
                    incoming.Completed += delegate { phraseChanging = false; phrase.BeginAnimation(UIElement.OpacityProperty, null); };
                    phrase.BeginAnimation(UIElement.OpacityProperty, incoming);
                };
                phrase.BeginAnimation(UIElement.OpacityProperty, outgoing);
            };

            Action handoff = delegate
            {
                if (!ready || editor == null || handedOff || !cover.IsVisible || elapsed.Elapsed < MinimumDisplayTime) return;
                handedOff = true; timer.Stop(); rotation.Stop(); reaper.MotionEnabled=false;
                app.MainWindow = editor;
                app.ShutdownMode = ShutdownMode.OnMainWindowClose;
                if (!HaloTheme.ReducedMotion) editor.Opacity = 0;
                EventHandler rendered = null;
                rendered = delegate
                {
                    editor.ContentRendered -= rendered;
                    Diagnostics.Event("app", "halo_ready", null, elapsed.Elapsed.TotalMilliseconds);
                    if (current != null && preferences.CanSave)
                    {
                        preferences.LastPhrase = current;
                        try { preferences.Save(); }
                        catch (Exception e)
                        {
                            if (!(e is System.IO.IOException || e is UnauthorizedAccessException)) throw;
                            Diagnostics.Failure("settings", "opening_save", e);
                        }
                    }
                    if (HaloTheme.ReducedMotion)
                    {
                        editor.BeginAnimation(UIElement.OpacityProperty, null);
                        editor.Opacity = 1;
                        cover.Close(); return;
                    }
                    var fade = new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(180));
                    fade.Completed += delegate
                    {
                        editor.BeginAnimation(UIElement.OpacityProperty, null);
                        editor.Opacity = 1; cover.Close();
                    };
                    editor.BeginAnimation(UIElement.OpacityProperty, fade);
                    cover.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(1, 0, TimeSpan.FromMilliseconds(180)));
                };
                editor.ContentRendered += rendered;
                editor.Show();
            };

            timer.Tick += delegate
            {
                if (cover.IsVisible && cover.WindowState!=WindowState.Minimized)
                {
                    presentation.Value = Math.Min(1, elapsed.Elapsed.TotalMilliseconds / MinimumDisplayTime.TotalMilliseconds);
                    // Reuse the presentation clock; no second polling timer or delay.
                    // Entry is requested on ContentRendered; retry only inside its
                    // first second. The second short accent belongs around second3.
                    if (!entryGlitchShown && !handedOff && !HaloTheme.ReducedMotion &&
                        elapsed.ElapsedMilliseconds < 1000)
                    {
                        entryGlitchShown = reaper.TryGlitch();
                        if (entryGlitchShown) Diagnostics.Event("app", "halo_opening_glitch_first", null, elapsed.Elapsed.TotalMilliseconds);
                    }
                    if (!accentGlitchShown && !handedOff && !HaloTheme.ReducedMotion &&
                        elapsed.ElapsedMilliseconds >= 2900)
                    {
                        accentGlitchShown = reaper.TryGlitch();
                        if (accentGlitchShown) Diagnostics.Event("app", "halo_opening_glitch_second", null, elapsed.Elapsed.TotalMilliseconds);
                    }
                }
                handoff();
            };
            ((Button)cover.FindName("OpeningCancel")).Click += delegate { cover.Close(); };
            cover.PreviewKeyDown += (sender, e) =>
            {
                if (e.Key == System.Windows.Input.Key.Escape) { e.Handled = true; cover.Close(); }
            };
            cover.Closed += delegate
            {
                timer.Stop(); rotation.Stop(); reaper.MotionEnabled=false;
                phrase.BeginAnimation(UIElement.OpacityProperty, null);
                HaloTheme.Changed -= motionChanged;
                stopOpeningMotion();
                if (!handedOff)
                {
                    // A partially parsed, never-shown Window belongs to the async
                    // reader. Keep pumping until CancelAsync completes and frees it.
                    initialization.Cancel();
                    if (editor != null) editor.Close();
                    if (!cooperativeCancellation || !factoryRunning)
                        app.Shutdown(failure == null ? 0 : 1);
                }
            };
            cover.ContentRendered += delegate
            {
                if (started) return;
                started = true; elapsed.Start(); timer.Start();
                if (current != null) rotation.Start();
                if (!HaloTheme.ReducedMotion)
                {
                    entryGlitchShown = reaper.TryGlitch();
                    if (entryGlitchShown) Diagnostics.Event("app", "halo_opening_glitch_first", null, elapsed.Elapsed.TotalMilliseconds);
                    var entry=TimeSpan.FromMilliseconds(HaloPreferences.EntryMilliseconds);
                    var ease=new CubicEase { EasingMode=EasingMode.EaseOut };
                    mascot.BeginAnimation(UIElement.OpacityProperty,new DoubleAnimation(.2,1,entry) {FillBehavior=FillBehavior.Stop});
                    mascotScale.BeginAnimation(ScaleTransform.ScaleXProperty,new DoubleAnimation(.96,1,entry) {FillBehavior=FillBehavior.Stop,EasingFunction=ease});
                    mascotScale.BeginAnimation(ScaleTransform.ScaleYProperty,new DoubleAnimation(.96,1,entry) {FillBehavior=FillBehavior.Stop,EasingFunction=ease});
                    wordmark.BeginAnimation(UIElement.OpacityProperty,new DoubleAnimation(.2,1,entry) {FillBehavior=FillBehavior.Stop});
                    brandScale.BeginAnimation(ScaleTransform.ScaleXProperty,new DoubleAnimation(.98,1,entry) {FillBehavior=FillBehavior.Stop,EasingFunction=ease});
                    brandScale.BeginAnimation(ScaleTransform.ScaleYProperty,new DoubleAnimation(.98,1,entry) {FillBehavior=FillBehavior.Stop,EasingFunction=ease});
                    brandShift.BeginAnimation(TranslateTransform.YProperty,new DoubleAnimation(5,0,entry) {FillBehavior=FillBehavior.Stop,EasingFunction=ease});
                }
                cover.Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(async delegate
                {
                    if (!cover.IsVisible || cover.Dispatcher.HasShutdownStarted || initialization.IsCancellationRequested) return;
                    factoryRunning = true;
                    try
                    {
                        editor = await createEditor(initialization.Token);
                        if (editor == null) throw new InvalidOperationException("A área de trabalho não foi criada.");
                        if (!cover.IsVisible) { editor.Close(); return; }
                        ready = true;
                        progress.IsIndeterminate = false; progress.Visibility = Visibility.Collapsed;
                        handoff();
                    }
                    catch (Exception e)
                    {
                        if (!initialization.IsCancellationRequested) failure = e;
                        timer.Stop(); rotation.Stop();
                        if (editor != null) editor.Close();
                        if (cover.IsVisible) cover.Close();
                        if (failure != null) app.Shutdown(1);
                    }
                    finally
                    {
                        factoryRunning = false;
                        if (!handedOff && !cover.IsVisible && !cover.Dispatcher.HasShutdownStarted)
                            app.Shutdown(failure == null ? 0 : 1);
                    }
                }));
            };
            try
            {
                int result = app.Run(cover);
                if (failure != null) throw new InvalidOperationException("Não foi possível preparar o HALO CUT.", failure);
                return result;
            }
            finally { initialization.Dispose(); }
        }
    }
}
