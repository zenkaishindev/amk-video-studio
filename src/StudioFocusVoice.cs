using System;
using System.Threading;
using System.Windows.Controls;

namespace Amk
{
    internal sealed partial class Studio
    {
        CancellationTokenSource focusVoiceSession;

        void CancelFocusVoice()
        {
            if (focusVoiceSession != null) focusVoiceSession.Cancel();
        }

        void InitFocusVoice()
        {
            var button = B("FocusSpeak");
            button.ToolTip = "Use o microfone para indicar uma cor e uma posição, como “peça vermelha à direita”.";
            button.Click += async delegate {
                if (focusVoiceSession != null) { CancelFocusVoice(); return; }
                var job = Active;
                if (job == null || busy) return;
                var session = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
                focusVoiceSession = session;
                button.Content = "Parar de ouvir";
                FocusNote("Diga a cor e a posição da peça, como “peça azul no centro”.");
                using (session)
                {
                    session.CancelAfter(TimeSpan.FromSeconds(12));
                    try
                    {
                        string instruction = await FocusVoice.Listen(session.Token);
                        if (closed || session.IsCancellationRequested || Active != job || !button.IsVisible || busy) return;
                        C<TextBox>("FocusInstruction").Text = instruction;
                        FocusNote("Confira o texto e clique em Seguir indicação.");
                    }
                    catch (OperationCanceledException) { if (!closed && Active == job && button.IsVisible) FocusNote("Microfone desligado."); }
                    catch (UnauthorizedAccessException) { if (!closed && Active == job && button.IsVisible) FocusNote("O Windows bloqueou o microfone. Confira a permissão do aplicativo ou escreva a indicação."); }
                    catch (InvalidOperationException e) { if (!closed && Active == job && button.IsVisible) FocusNote(e.Message); }
                    catch (Exception) { if (!closed && Active == job && button.IsVisible) FocusNote("Não foi possível reconhecer a voz. Confira o microfone e o idioma de fala do Windows, ou escreva a indicação."); }
                    finally { focusVoiceSession = null; button.Content = "Falar"; }
                }
            };
            button.IsVisibleChanged += delegate { if (!button.IsVisible) CancelFocusVoice(); };
            button.IsEnabledChanged += delegate { if (!button.IsEnabled) CancelFocusVoice(); };
            Window.Closed += delegate { CancelFocusVoice(); };
        }
    }
}
