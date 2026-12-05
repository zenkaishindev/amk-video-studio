using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Markup;

namespace Amk
{
    internal sealed class AssistantFeedbackWindow : Window
    {
        // Keep the URI short for Windows mail clients. Longer reports can be pasted in full.
        const int MailLinkLimit = 1800;
        readonly Grid form;
        readonly Func<string> currentContext;
        readonly DateTime when = DateTime.Now;
        readonly string version = Diagnostics.BuildVersion;
        readonly Uri deliveryEndpoint;
        string savedText;
        bool sending;
        internal string SavedPath { get; private set; }
        internal ContextTutorial Tutorial { get; private set; }
        internal void OpenTutorial() { Tutorial.StartWhenLoaded(); }

        internal T Field<T>(string name) where T : FrameworkElement { return (T)form.FindName(name); }

        internal AssistantFeedbackWindow(Window owner,Func<string> context)
        {
            Owner=owner;
            Title="Reclame Aqui";
            ShowInTaskbar=false;
            WindowStartupLocation=WindowStartupLocation.CenterOwner;
            Width=Math.Min(510,SystemParameters.WorkArea.Width);
            Height=Math.Min(456,SystemParameters.WorkArea.Height);
            MinWidth=300;
            MinHeight=270;
            Resources.MergedDictionaries.Add(owner.Resources);
            SetResourceReference(BackgroundProperty,"Surface");
            Foreground=owner.Foreground;
            FontFamily=owner.FontFamily;
            currentContext=context;
            if (Environment.GetEnvironmentVariable("AMK_TESTE_SEM_ENVIO") != "1")
                deliveryEndpoint = AssistantFeedbackDelivery.ReadEndpoint(Media.Home);
            using (var stream=typeof(AssistantFeedbackWindow).Assembly.GetManifestResourceStream("AssistantFeedback.xaml"))
                form=(Grid)XamlReader.Load(stream);
            Content=form;
            App.DarkTitle(this);
            var description=Field<TextBox>("Description");
            var expected=Field<TextBox>("Expected");
            var include=Field<CheckBox>("IncludeContext");
            include.Visibility=String.IsNullOrEmpty(context()) ? Visibility.Collapsed : Visibility.Visible;
            description.MaxLength=AssistantFeedback.DescriptionLimit;
            expected.MaxLength=AssistantFeedback.ExpectedLimit;
            var save = Field<Button>("Save");
            var email = Field<Button>("Email");
            if (deliveryEndpoint != null)
            {
                save.Content = "Salvar e enviar";
                Field<TextBlock>("DeliveryHint").Text = "O texto da prévia será enviado para " + AssistantFeedbackDelivery.Recipient + ".";
                Field<TextBlock>("DeliveryHint").Visibility = Visibility.Visible;
            }
            Tutorial=new ContextTutorial(Field<ContentControl>("TutorialHost"), Field<Button>("TutorialStart"),
                new ContextTutorial.Step(() => SavedPath==null ? description : null, "Descreva em que parte do programa estava e o que aconteceu."),
                new ContextTutorial.Step(() => SavedPath==null ? expected : null, "Se quiser, conte o que você esperava que acontecesse."),
                new ContextTutorial.Step(() => SavedPath==null ? include : null, "Marque esta opção só se quiser incluir a pergunta e a resposta atuais."),
                new ContextTutorial.Step(() => Field<TextBox>("Preview"), "Confira o texto completo antes de salvar ou abrir a mensagem de e-mail."),
                new ContextTutorial.Step(() => save, "Confira o texto da prévia antes de salvar. Abra a pasta para acessar a cópia local."),
                new ContextTutorial.Step(() => email, "Use Enviar por e-mail para revisar e enviar a mensagem. Você também pode copiar o texto."),
                new ContextTutorial.Step(() => Field<Button>("OpenFolder"), "Abra a pasta para encontrar o texto salvo no computador."));
            description.TextChanged+=delegate { RefreshText(); };
            expected.TextChanged+=delegate { RefreshText(); };
            include.Checked+=delegate { RefreshText(); };
            include.Unchecked+=delegate { RefreshText(); };
            Field<Button>("Copy").Click+=delegate { CopyText(Clipboard.SetText); };
            email.Click += delegate
            {
                if (Environment.GetEnvironmentVariable("AMK_TESTE_SEM_ENVIO") != "1")
                    OpenEmail(link => Process.Start(new ProcessStartInfo { FileName = link, UseShellExecute = true }), Clipboard.SetText);
            };
            save.Click += async delegate { await SaveReport(); };
            Field<Button>("RetryDelivery").Click += async delegate { await DeliverSavedReport(); };
            Closing += (sender, args) => { if (sending) args.Cancel = true; };
            Field<Button>("OpenFolder").Click+=delegate {
                if (SavedPath==null) return;
                try { Process.Start(new ProcessStartInfo { FileName=Path.GetDirectoryName(SavedPath), UseShellExecute=true }); }
                catch (Win32Exception ex) { Note("Falha ao abrir a pasta. " + ex.Message); }
            };
            Loaded+=delegate { description.Focus(); };
            RefreshText();
        }

        void Note(string text) { Field<TextBlock>("ReportStatus").Text=text; }
        string SelectedContext()
        {
            return Field<CheckBox>("IncludeContext").IsChecked==true ? currentContext() : "";
        }
        string RefreshText()
        {
            return RefreshText(SelectedContext());
        }
        string RefreshText(string context)
        {
            string text=null;
            string guidance="Salve uma cópia ou abra uma mensagem para enviar o relato.";
            try
            {
                if (!String.IsNullOrWhiteSpace(Field<TextBox>("Description").Text))
                    text=AssistantFeedback.Format(Field<TextBox>("Description").Text,Field<TextBox>("Expected").Text,context,version,when);
                else guidance="Descreva o que aconteceu para preparar o relato.";
            }
            catch (ArgumentException ex) { guidance=ex.Message; }
            Field<TextBox>("Preview").Text=text ?? "";
            Field<Button>("Save").IsEnabled=Field<Button>("Copy").IsEnabled=Field<Button>("Email").IsEnabled=text!=null;
            Note(guidance);
            return text;
        }
        bool ReviewCurrentText(string context)
        {
            string shown=Field<TextBox>("Preview").Text;
            string current=RefreshText(context);
            if (current==null) return false;
            if (shown==current) return true;
            Note("A consulta mudou. Confira o texto atualizado antes de continuar.");
            return false;
        }
        internal void CopyText(Action<string> write)
        {
            if (SavedPath==null && !ReviewCurrentText(SelectedContext())) return;
            try { write(Field<TextBox>("Preview").Text); Note("Texto copiado."); }
            catch (ExternalException) { Note("A área de transferência está ocupada. Tente copiar novamente."); }
        }
        internal void OpenEmail(Action<string> open, Action<string> copy)
        {
            if (sending || (SavedPath == null && !ReviewCurrentText(SelectedContext()))) return;
            string report = SavedPath == null ? Field<TextBox>("Preview").Text : savedText;
            string message = report.Replace("\r\n", "\n").Replace('\r', '\n').Replace("\n", "\r\n");
            string address = "mailto:" + AssistantFeedbackDelivery.Recipient +
                "?subject=" + Uri.EscapeDataString("Reclame Aqui · HALO CUT");
            string draft = address + "&body=" + Uri.EscapeDataString(message);
            bool paste = draft.Length > MailLinkLimit;
            var copied = false;
            if (paste)
            {
                try { copy(report); copied = true; }
                catch (ExternalException) { }
            }
            try
            {
                open(paste ? address : draft);
                Note(!paste ? "Revise a mensagem no seu e-mail e clique em Enviar." : copied
                    ? "Cole o relato na mensagem com Ctrl+V e clique em Enviar."
                    : "Use Copiar texto para colar o relato na mensagem de e-mail.");
            }
            catch (Exception error)
            {
                if (!(error is Win32Exception) && !(error is InvalidOperationException)) throw;
                Note("Abra seu e-mail, use Copiar texto e envie para " + AssistantFeedbackDelivery.Recipient + ".");
            }
        }

        async Task SaveReport()
        {
            string context=SelectedContext();
            if (SavedPath!=null || !ReviewCurrentText(context)) return;
            var description=Field<TextBox>("Description");
            var expected=Field<TextBox>("Expected");
            try
            {
                SavedPath=AssistantFeedback.Save(AssistantFeedback.DefaultFolder,description.Text,expected.Text,context,version,when);
                savedText = Field<TextBox>("Preview").Text;
                description.IsReadOnly=true;
                expected.IsReadOnly=true;
                Field<CheckBox>("IncludeContext").IsEnabled=false;
                Field<Button>("Save").Visibility=Visibility.Collapsed;
                Field<Button>("OpenFolder").Visibility=Visibility.Visible;
                Tutorial.Refresh();
                Field<Button>("OpenFolder").Focus();
                Note("Relato salvo. Use Enviar por e-mail para compartilhar." + Environment.NewLine + SavedPath);
            }
            catch (IOException ex) { Note("Falha ao salvar o relato. " + ex.Message); }
            catch (UnauthorizedAccessException) { Note("A pasta de relatos está sem permissão de gravação. Você também pode usar Copiar texto."); }
            if (SavedPath != null && deliveryEndpoint != null) await DeliverSavedReport();
        }

        async Task DeliverSavedReport()
        {
            if (sending || SavedPath == null || deliveryEndpoint == null) return;
            var retry = Field<Button>("RetryDelivery");
            var close = Field<Button>("Close");
            string path = SavedPath, text = savedText;
            sending = true;
            close.IsEnabled = Field<Button>("Email").IsEnabled = false;
            retry.Visibility = Visibility.Collapsed;
            Note("Relato salvo. Enviando por e-mail…");
            try
            {
                bool confirmed = await Task.Run(() => AssistantFeedbackDelivery.Send(deliveryEndpoint, path, text));
                if (confirmed)
                    Note("Envio confirmado pelo serviço." + Environment.NewLine + path);
                else
                {
                    retry.Visibility = Visibility.Visible;
                    Note("Relato salvo. Não foi possível confirmar o envio. Tente novamente ou use Enviar por e-mail." + Environment.NewLine + path);
                }
            }
            finally
            {
                sending = false;
                close.IsEnabled = Field<Button>("Email").IsEnabled = true;
            }
        }
    }
}
