using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Windows.Foundation;
using Windows.Media.SpeechRecognition;

namespace Amk
{
    internal static class FocusVoice
    {
        // A list constraint uses the Windows grammar recognizer installed for this language.
        // Free dictation has different service requirements and is not used for this command.
        internal static IEnumerable<string> Commands()
        {
            string[] positions = { "à esquerda", "à direita", "no centro", "em cima", "embaixo" };
            foreach (string position in positions)
            {
                yield return position;
                yield return "peça " + position;
            }
            foreach (string color in new[] { "vermelha", "azul", "verde", "amarela", "laranja", "roxa", "rosa", "branca", "preta", "cinza", "prata" })
            {
                yield return color;
                yield return "peça " + color;
                foreach (string position in positions) yield return "peça " + color + " " + position;
            }
        }

        internal static SpeechRecognizer Create()
        {
            var options = SpeechRecognizer.SupportedGrammarLanguages;
            var language = options.FirstOrDefault(l => string.Equals(l.LanguageTag,"pt-BR",StringComparison.OrdinalIgnoreCase))
                ?? options.FirstOrDefault(l => l.LanguageTag.StartsWith("pt-",StringComparison.OrdinalIgnoreCase));
            if (language == null) throw new InvalidOperationException("O reconhecimento de voz em português não está disponível neste Windows. Escreva a indicação ou aponte o objeto.");
            var recognizer = new SpeechRecognizer(language);
            try
            {
                recognizer.Constraints.Add(new SpeechRecognitionListConstraint(Commands(), "alvo"));
                recognizer.Timeouts.InitialSilenceTimeout = TimeSpan.FromSeconds(6);
                recognizer.Timeouts.BabbleTimeout = TimeSpan.FromSeconds(5);
                return recognizer;
            }
            catch { recognizer.Dispose(); throw; }
        }

        // The .NET Framework compiler uses the Windows system WinMD projections, supplied on desktop Windows.
        static async Task<T> Complete<T>(IAsyncOperation<T> operation, CancellationToken token)
        {
            var done = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
            try
            {
                operation.Completed = (finished, status) => {
                    if (status == AsyncStatus.Canceled) { done.TrySetCanceled(); return; }
                    try { done.TrySetResult(finished.GetResults()); }
                    catch (Exception ex) { done.TrySetException(ex); }
                };
                using (token.Register(() => {
                    try { operation.Cancel(); }
                    catch (Exception) { done.TrySetCanceled(); }
                }))
                    return await done.Task.ConfigureAwait(false);
            }
            finally { operation.Close(); }
        }

        internal static async Task Prepare(SpeechRecognizer recognizer, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            var result = await Complete(recognizer.CompileConstraintsAsync(),token);
            if (result.Status != SpeechRecognitionResultStatus.Success)
                throw new InvalidOperationException("O Windows não conseguiu preparar os comandos de voz. Confira o idioma de fala em português.");
        }

        internal static async Task<string> Listen(CancellationToken token)
        {
            using (var recognizer = Create())
            {
                await Prepare(recognizer,token);
                token.ThrowIfCancellationRequested();
                var result = await Complete(recognizer.RecognizeAsync(),token);
                token.ThrowIfCancellationRequested();
                if (result.Status != SpeechRecognitionResultStatus.Success || result.Confidence == SpeechRecognitionConfidence.Rejected ||
                    result.Confidence == SpeechRecognitionConfidence.Low || string.IsNullOrWhiteSpace(result.Text))
                    throw new InvalidOperationException("Não entendi o alvo. Tente “peça azul no centro” ou escreva a indicação.");
                return result.Text.Trim();
            }
        }
    }
}
