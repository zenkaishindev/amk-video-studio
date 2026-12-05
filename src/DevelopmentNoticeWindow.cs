using System;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Markup;

namespace Amk
{
    internal sealed class DevelopmentNoticeWindow : Window
    {
        readonly Border form;
        readonly Func<bool> savePreference;
        bool closed;
        StartupEvidence evidence;

        internal DevelopmentNoticeWindow(Window owner, Func<bool> savePreference, Action<Window> openFeedback)
        {
            Owner = owner;
            this.savePreference = savePreference;
            Title = "Aviso de Versão em Desenvolvimento";
            ShowInTaskbar = false;
            WindowStartupLocation = WindowStartupLocation.CenterOwner;
            ResizeMode = ResizeMode.NoResize;
            WindowStyle = WindowStyle.None;
            Width = Math.Min(660, Math.Max(320, owner.ActualWidth - 32));
            Height = Math.Min(626, Math.Max(360, owner.ActualHeight - 32));
            Width = Math.Min(Width, SystemParameters.WorkArea.Width);
            Height = Math.Min(Height, SystemParameters.WorkArea.Height);
            FontFamily = owner.FontFamily;
            FontSize = owner.FontSize;
            Foreground = owner.Foreground;
            Resources.MergedDictionaries.Add(owner.Resources);
            SetResourceReference(BackgroundProperty, "Surface");
            using (var stream = typeof(DevelopmentNoticeWindow).Assembly.GetManifestResourceStream("DevelopmentNotice.xaml"))
                form = (Border)XamlReader.Load(stream);
            Content = form;

            var accept = Field<CheckBox>("AcceptTerms");
            var confirm = Field<Button>("Continue");
            accept.Checked += delegate { confirm.IsEnabled = true; };
            accept.Unchecked += delegate { confirm.IsEnabled = false; };
            Field<CheckBox>("HideNotice").Unchecked += delegate { Field<TextBlock>("PreferenceError").Visibility = Visibility.Collapsed; };
            confirm.Click += delegate { Confirm(accept); };
            Field<Button>("Feedback").Click += delegate { openFeedback(this); };
            Field<Button>("CopyEvidence").Click += delegate
            {
                if (evidence == null) return;
                try
                {
                    Clipboard.SetText(evidence.IntegrityReport());
                    SetNoticeStatus("Verificação copiada.");
                }
                catch (ExternalException) { SetNoticeStatus("A área de transferência está ocupada. Tente novamente."); }
            };
            Closed += delegate { closed = true; };
            Loaded += async delegate
            {
                accept.Focus();
                await ReadEvidenceAsync();
            };
        }

        internal T Field<T>(string name) where T : FrameworkElement { return (T)form.FindName(name); }

        void Confirm(CheckBox accept)
        {
            if (accept.IsChecked != true) return;
            if (Field<CheckBox>("HideNotice").IsChecked == true && !savePreference())
            {
                var error = Field<TextBlock>("PreferenceError");
                error.Text = "Não foi possível gravar a preferência. Desmarque a opção para continuar.";
                error.Visibility = Visibility.Visible;
                return;
            }
            DialogResult = true;
        }

        void SetNoticeStatus(string text)
        {
            var status = Field<TextBlock>("NoticeStatus");
            status.Text = text;
            status.Visibility = Visibility.Visible;
        }

        async Task ReadEvidenceAsync()
        {
            var result = await Task.Run(() => StartupEvidence.Read());
            if (closed) return;
            evidence = result;
            Field<TextBlock>("TrustEvidence").Text = "Versão " + result.Version + "   ·   PID " +
                result.ProcessId.ToString(CultureInfo.InvariantCulture) + Environment.NewLine +
                "SHA-256 " + (result.Sha256 ?? "indisponível");
            if (!string.IsNullOrEmpty(result.DefenderResult))
            {
                var scan = Field<TextBlock>("TrustScan");
                scan.Text = result.DefenderResult;
                scan.Visibility = Visibility.Visible;
            }
            Field<Button>("CopyEvidence").IsEnabled = true;
        }
    }
}
