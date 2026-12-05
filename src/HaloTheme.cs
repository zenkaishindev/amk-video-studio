using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Threading;
using System.Xml;

namespace Amk
{
    // Visual resources only. No window creation, media, model, network or persistence.
    internal static class HaloTheme
    {
        static ResourceDictionary shared;
        static readonly Dictionary<string, Brush> palette = new Dictionary<string, Brush>();
        static readonly List<WeakReference> owners = new List<WeakReference>();
        static bool requestedReducedMotion, requestedContrast, subscribed;
        internal static event EventHandler Changed;
        internal static bool HighContrast { get { return requestedContrast || SystemParameters.HighContrast; } }

        internal static bool ReducedMotion
        {
            get { return requestedReducedMotion || requestedContrast || SystemParameters.HighContrast || !SystemParameters.ClientAreaAnimation; }
        }

        internal static Duration MotionDuration(int milliseconds)
        {
            return new Duration(TimeSpan.FromMilliseconds(ReducedMotion ? 0 : Math.Max(0, milliseconds)));
        }

        internal static void SetReducedMotion(bool enabled)
        {
            requestedReducedMotion = enabled;
            Refresh(requestedContrast);
        }

        // Load ONLY Window.Resources from the already embedded XAML. Loading the
        // full document here would construct the editor before the startup UI.
        internal static ResourceDictionary CreateResources()
        {
            var document = new XmlDocument();
            document.XmlResolver = null;
            using (Stream stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("Main.xaml"))
            {
                if (stream == null) throw new InvalidOperationException("Recursos visuais do HALO CUT não encontrados.");
                using (XmlReader reader = XmlReader.Create(stream, new XmlReaderSettings {
                    DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null
                })) document.Load(reader);
            }
            var namespaces = new XmlNamespaceManager(document.NameTable);
            namespaces.AddNamespace("w", "http://schemas.microsoft.com/winfx/2006/xaml/presentation");
            XmlNode resources = document.SelectSingleNode("/w:Window/w:Window.Resources", namespaces);
            if (resources == null) throw new InvalidOperationException("O tema não contém os recursos esperados.");
            string content = "<ResourceDictionary xmlns=\"http://schemas.microsoft.com/winfx/2006/xaml/presentation\" " +
                "xmlns:x=\"http://schemas.microsoft.com/winfx/2006/xaml\">" + resources.InnerXml + "</ResourceDictionary>";
            var result = (ResourceDictionary)XamlReader.Parse(content);
            if (palette.Count == 0)
            {
                foreach (object key in result.Keys)
                {
                    string name = key as string;
                    var brush = result[key] as Brush;
                    if (name != null && name.StartsWith("Halo.", StringComparison.Ordinal) && brush != null)
                    {
                        if (brush.CanFreeze) brush.Freeze();
                        palette[name] = brush;
                    }
                }
            }
            Track(result);
            return result;
        }

        internal static void Install(Application app)
        {
            if (app == null) throw new ArgumentNullException("app");
            app.Dispatcher.VerifyAccess();
            if (shared == null) shared = CreateResources();
            if (!app.Resources.MergedDictionaries.Contains(shared)) app.Resources.MergedDictionaries.Add(shared);
            Subscribe();
        }

        internal static void Attach(Window window)
        {
            if (window == null) throw new ArgumentNullException("window");
            window.Dispatcher.VerifyAccess();
            if (shared == null) shared = CreateResources();
            if (!window.Resources.MergedDictionaries.Contains(shared)) window.Resources.MergedDictionaries.Add(shared);
            Track(window.Resources);
            window.SetResourceReference(Window.BackgroundProperty, "Halo.Background");
            window.SetResourceReference(Window.ForegroundProperty, "Halo.Text");
            window.SetResourceReference(Window.FontFamilyProperty, "Halo.Font.Interface");
            Subscribe();
        }

        static void Subscribe()
        {
            if (subscribed) return;
            SystemParameters.StaticPropertyChanged += SystemChanged;
            subscribed = true;
        }

        static void SystemChanged(object sender, PropertyChangedEventArgs args)
        {
            if (args.PropertyName != "HighContrast" && args.PropertyName != "ClientAreaAnimation") return;
            var application = Application.Current;
            if (application != null && !application.Dispatcher.CheckAccess())
                application.Dispatcher.BeginInvoke(DispatcherPriority.Normal, new Action(delegate { Refresh(requestedContrast); }));
            else Refresh(requestedContrast);
        }

        static void Track(ResourceDictionary resources)
        {
            for (int i = owners.Count - 1; i >= 0; i--)
            {
                if (!owners[i].IsAlive) owners.RemoveAt(i);
                else if (ReferenceEquals(owners[i].Target, resources)) { ApplyPalette(resources); return; }
            }
            owners.Add(new WeakReference(resources));
            ApplyPalette(resources);
        }

        // The app preference supplements Windows High Contrast; it never turns
        // off the user's system setting. No system preference is modified.
        internal static void Refresh(bool forceHighContrast)
        {
            requestedContrast = forceHighContrast;
            for (int i = owners.Count - 1; i >= 0; i--)
            {
                var resources = owners[i].Target as ResourceDictionary;
                if (resources == null) owners.RemoveAt(i);
                else ApplyPalette(resources);
            }
            var changed = Changed;
            if (changed != null) changed(null, EventArgs.Empty);
        }

        static void ApplyPalette(ResourceDictionary r)
        {
            bool contrast = requestedContrast || SystemParameters.HighContrast;
            Set(r, "Halo.Background", contrast ? SystemColors.WindowBrush : palette["Halo.Background"]);
            Set(r, "Halo.Opening.Background", contrast ? SystemColors.WindowBrush : palette["Halo.Opening.Background"]);
            Set(r, "Halo.Brand.Foreground", contrast ? SystemColors.WindowTextBrush : palette["Halo.Brand.Foreground"]);
            Set(r, "Halo.Layer.Video.Background", contrast ? SystemColors.WindowBrush : palette["Halo.Layer.Video.Background"]);
            Set(r, "Halo.Layer.Audio.Background", contrast ? SystemColors.WindowBrush : palette["Halo.Layer.Audio.Background"]);
            r["Halo.Decoration.Visibility"] = contrast ? Visibility.Collapsed : Visibility.Visible;
            Set(r, "Halo.Surface", contrast ? SystemColors.WindowBrush : palette["Halo.Surface"]);
            Set(r, "Halo.Control", contrast ? SystemColors.ControlBrush : palette["Halo.Control"]);
            Set(r, "Halo.Separator", contrast ? SystemColors.WindowTextBrush : palette["Halo.Separator"]);
            Set(r, "Halo.Border", contrast ? SystemColors.WindowTextBrush : palette["Halo.Border"]);
            Set(r, "Halo.Text", contrast ? SystemColors.WindowTextBrush : palette["Halo.Text"]);
            Set(r, "Halo.Text.Secondary", contrast ? SystemColors.WindowTextBrush : palette["Halo.Text.Secondary"]);
            Set(r, "Halo.Text.Disabled", contrast ? SystemColors.GrayTextBrush : palette["Halo.Text.Disabled"]);
            Set(r, "Halo.Accent", contrast ? SystemColors.HighlightBrush : palette["Halo.Accent"]);
            Set(r, "Halo.Secondary", contrast ? SystemColors.WindowTextBrush : palette["Halo.Secondary"]);
            Set(r, "Halo.Primary", contrast ? SystemColors.HighlightBrush : palette["Halo.Primary"]);
            Set(r, "Halo.Primary.Border", contrast ? SystemColors.HighlightBrush : palette["Halo.Primary.Border"]);
            Set(r, "Halo.Primary.Text", contrast ? SystemColors.HighlightTextBrush : palette["Halo.Primary.Text"]);
            Set(r, "Halo.Focus", contrast ? SystemColors.WindowTextBrush : palette["Halo.Focus"]);
            Set(r, "Halo.Hover", contrast ? SystemColors.ControlBrush : palette["Halo.Hover"]);
            Set(r, "Halo.Selection", contrast ? SystemColors.ControlBrush : palette["Halo.Selection"]);
            Set(r, "Halo.Attention", contrast ? SystemColors.WindowTextBrush : palette["Halo.Attention"]);
            Set(r, "Halo.Error", contrast ? SystemColors.WindowTextBrush : palette["Halo.Error"]);
            Set(r, "Halo.Success", contrast ? SystemColors.WindowTextBrush : palette["Halo.Success"]);
            Set(r, "Halo.Rendering", contrast ? SystemColors.WindowTextBrush : palette["Halo.Rendering"]);
            Set(r, "Back", r["Halo.Background"]);
            Set(r, "Surface", r["Halo.Surface"]);
            Set(r, "Edge", r["Halo.Separator"]);
            Set(r, "Muted", r["Halo.Text.Secondary"]);
            r["Halo.Motion.Fast"] = MotionDuration(120);
            r["Halo.Motion.Normal"] = MotionDuration(160);
            r["Halo.Motion.Enabled"] = !ReducedMotion;
        }

        static void Set(ResourceDictionary resources, string key, object value)
        {
            resources[key] = value;
        }
    }
}
