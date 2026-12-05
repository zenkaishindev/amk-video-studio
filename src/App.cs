using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows;
using System.Windows.Markup;
using System.Windows.Interop;
using System.Runtime.InteropServices;
using System.Reflection;
using System.Diagnostics;
using System.Windows.Threading;
using System.Threading.Tasks;
using System.ComponentModel;

namespace Amk
{
    internal static class App
    {
        internal static bool TemporaryProfile { get; private set; }
        internal static bool SilentTestPlayback { get { return Environment.GetEnvironmentVariable("AMK_TESTE_SEM_SOM") == "1"; } }
        [DllImport("dwmapi.dll")]
        static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);
        internal static void DarkTitle(Window w)
        {
            w.SourceInitialized += (s, e) =>
            {
                int yes = 1;
                var h = new WindowInteropHelper(w).Handle;
                try
                {
                    if (DwmSetWindowAttribute(h, 20, ref yes, 4) != 0)
                        DwmSetWindowAttribute(h, 19, ref yes, 4);
                }
                catch (DllNotFoundException)
                {
                }
            };
        }

        [STAThread]
        public static int Main(string[] args)
        {
            if (args.Length == 1 && args[0] == "--download-worker") return DownloadProtocol.WorkerMain();
            int helperExit;
            if (SessionWatchdog.TryRunHelper(args,out helperExit)) return helperExit;
            Exception recorded = null;
            try
            {
                bool fresh;
                using (var mutex = new Mutex(true, @"Local\AmkBeatSync-" + Media.Home.ToUpperInvariant().GetHashCode().ToString("X"), out fresh))
                {
                    if (!fresh)
                    {
                        MessageBox.Show("O AMK Beat Sync já está aberto.", "AMK Beat Sync");
                        return 0;
                    }

                    AppDomain.CurrentDomain.UnhandledException += (sender, eventArgs) =>
                        Diagnostics.Failure("app", "unhandled", eventArgs.ExceptionObject as Exception);
                    var app = new Application();
                    app.ShutdownMode = ShutdownMode.OnExplicitShutdown;
                    HaloTheme.Install(app);
                    string profile=Path.Combine(Library.Data,"biblioteca.json");
                    bool invalid=File.Exists(profile) && !HealthInspection.ValidProfile(profile);
                    if (invalid || args.Any(a=>string.Equals(a,"--modo-seguro",StringComparison.OrdinalIgnoreCase)))
                    {
                        var rescue = new HealthWindow(true,Library.Data,null);
                        rescue.ShowDialog();
                        if (!rescue.TemporaryRequested && !rescue.OpenNormally) return 0;
                        if (rescue.TemporaryRequested)
                        {
                            TemporaryProfile=true;
                            Library.Data=Path.Combine(Path.GetTempPath(),"AMK Video Studio","Recuperacao",Guid.NewGuid().ToString("N"));
                        }
                    }
                    Diagnostics.Initialize(Studio.DiagnosticStartupDirectory());
                    SessionWatchdog.Start(app.Dispatcher);
                    StudioMetrics.Start();
                    int collecting=0;
                    using (var notices=new Timer(_=>{
                        if (Interlocked.Exchange(ref collecting,1)!=0) return;
                        try { Diagnostics.ImportWatchNotices(); }
                        catch(Exception ex) { Diagnostics.Failure("diagnostics","inspect",ex); }
                        finally { Interlocked.Exchange(ref collecting,0); }
                    },null,0,5000))
                    {
                        app.DispatcherUnhandledException += (s, e) =>
                        {
                            Diagnostics.Failure("interface", "dispatcher", e.Exception);
                            recorded = e.Exception;
                            // Propagate to WPF's normal termination path after recording the exception.
                        };
                        Studio main = null;
                        int result = StartupWindow.RunCancellableAsync(app, async delegate(CancellationToken token)
                        {
                            Diagnostics.Event("app", "startup");
                            main = await Studio.CreateForStartupAsync(token);
                            token.ThrowIfCancellationRequested();
                            main.PrepareStartupOnboarding();
                            main.Window.ContentRendered += delegate
                            {
                                SessionWatchdog.Ready();
                                main.Window.Dispatcher.BeginInvoke(DispatcherPriority.Input, new Action(main.ShowStartupOnboarding));
                            };
                            return main.Window;
                        });
                        Diagnostics.Event("app", "shutdown");
                        SessionWatchdog.Finish(true);
                        GC.KeepAlive(main);
                        return result;
                    }
                }
            }
            catch (Exception e)
            {
                SessionWatchdog.Finish(false);
                if (!ReferenceEquals(recorded, e)) Diagnostics.Failure("app", "unhandled", e);
                if (!(SilentTestPlayback && Environment.GetEnvironmentVariable("AMK_TESTE_SEM_ENVIO") == "1"))
                    MessageBox.Show("O aplicativo foi encerrado. Reabra-o e consulte os diagnósticos no Início.", HaloIdentity.Name);
                return 1;
            }
            finally { StudioMetrics.Stop(); }
        }

        internal static Window WindowFromResource()
        {
            using (var s = typeof(App).Assembly.GetManifestResourceStream("Main.xaml"))
            {
                var window = (Window)XamlReader.Load(s);
                FinishWindowFromResource(window);
                return window;
            }
        }
        static void FinishWindowFromResource(Window window)
        {
            HaloTheme.Attach(window);
            var brand = window.FindName("BrandMark") as System.Windows.Controls.Border;
            if (brand != null)
            {
                brand.ToolTip = HaloIdentity.Name + " · " + HaloIdentity.Edition;
                brand.Child = HaloIdentity.CreateMark(new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(218,218,227)),
                    new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(255,36,73)));
            }
        }

        internal static async Task<Window> WindowFromResourceAsync(CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            var dispatcher = Application.Current.Dispatcher;
            dispatcher.VerifyAccess();
            var reader = new XamlReader();
            var completion = new TaskCompletionSource<AsyncCompletedEventArgs>();
            Window partial = null;
            bool finished = false, partialClosed = false;
            Action closePartial = delegate
            {
                if (partial == null || partialClosed) return;
                partialClosed = true;
                partial.Close();
            };
            AsyncCompletedEventHandler loaded = delegate(object sender, AsyncCompletedEventArgs e)
            {
                completion.TrySetResult(e);
            };
            reader.LoadCompleted += loaded;
            using (var source = typeof(App).Assembly.GetManifestResourceStream("Main.xaml"))
            using (token.Register(delegate
            {
                Action cancel = delegate
                {
                    if (finished) return;
                    // Let LoadCompleted acknowledge cancellation before the stream
                    // is disposed; queued parser work must not read a closed stream.
                    reader.CancelAsync();
                    closePartial();
                };
                if (dispatcher.CheckAccess()) cancel();
                else if (!dispatcher.HasShutdownStarted) dispatcher.BeginInvoke(DispatcherPriority.Send, cancel);
            }))
            {
                try
                {
                    token.ThrowIfCancellationRequested();
                    if (source == null) throw new InvalidOperationException("Interface principal não encontrada.");
                    partial = (Window)reader.LoadAsync(source);
                    var result = await completion.Task;
                    token.ThrowIfCancellationRequested();
                    if (result.Cancelled) throw new OperationCanceledException(token);
                    if (result.Error != null) throw result.Error;
                    FinishWindowFromResource(partial);
                    token.ThrowIfCancellationRequested();
                    return partial;
                }
                catch
                {
                    closePartial();
                    throw;
                }
                finally
                {
                    finished = true;
                    reader.LoadCompleted -= loaded;
                }
            }
        }
    }
}
