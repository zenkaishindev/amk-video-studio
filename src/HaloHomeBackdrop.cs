using System;
using System.Diagnostics;
using System.IO;
using System.Threading.Tasks;
using System.Windows.Controls;
using System.Windows.Media.Imaging;

namespace Amk
{
    // One local, immutable copy of the approved background. It owns no clock.
    internal static class HaloHomeBackdrop
    {
        static readonly Lazy<Task<BitmapSource>> shared = new Lazy<Task<BitmapSource>>(
            delegate { return Task.Run(new Func<BitmapSource>(ReadImage)); });

        internal static Task<BitmapSource> LoadAsync()
        {
            return shared.Value;
        }

        static BitmapSource ReadImage()
        {
            using (var stream = typeof(HaloHomeBackdrop).Assembly.GetManifestResourceStream("HomeMenuBackground.png"))
            {
                if (stream == null) return null;
                var image = new BitmapImage();
                image.BeginInit();
                image.CacheOption = BitmapCacheOption.OnLoad;
                image.StreamSource = stream;
                image.EndInit();
                image.Freeze();
                return image;
            }
        }

        internal static async void Attach(Image host)
        {
            if (host == null) return;
            try
            {
                var image = await LoadAsync();
                if (host.Dispatcher.HasShutdownStarted || host.Dispatcher.HasShutdownFinished) return;
                if (host.Dispatcher.CheckAccess()) host.Source = image;
                else await host.Dispatcher.InvokeAsync(new Action(delegate
                {
                    if (!host.Dispatcher.HasShutdownStarted && !host.Dispatcher.HasShutdownFinished)
                        host.Source = image;
                })).Task;
            }
            catch (Exception error)
            {
                // Keep navigation usable when an incomplete candidate lacks its resource.
                Trace.TraceWarning("HALO Home background: " + error.GetType().Name);
            }
        }
    }
}
