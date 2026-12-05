using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;

namespace Amk
{
    internal sealed partial class Studio
    {
        static readonly Dictionary<string, string[]> editorHints = new Dictionary<string, string[]>
        {
            { "Montage", new[] { "Recorte", "Marque o trecho na régua. Ligue Momento-chave no quadro a preservar. O recorte gera 10 segundos com o som original, quando houver." } },
            { "Assistant", new[] { "AMK Intelligence", "Escolha uma pergunta ou escreva em português. A resposta usa as informações disponíveis nesta sessão e indica a fonte." } },
            { "Effects", new[] { "Foco de câmera", "Abra Foco de câmera e ligue Usar foco. Em Manual, ajuste a distância ou indique um ponto. No Assistente IA, descreva ou aponte o alvo." } },
            { "FocusKeys", new[] { "Keyframes de foco", "Marque um quadro e ajuste o próximo. No gráfico de valor, arraste o ponto ou a alça Bézier. Clique em Curva de valor para ver a velocidade da mudança. Em Tempo e interpolação, ajuste entrada e saída. Com o gráfico em foco, as setas percorrem quadros, Enter marca e Delete exclui." } },
            { "Playback", new[] { "Reprodução no editor", "Use as setas para conferir um quadro por vez ou saltar um segundo. O seletor de velocidade controla a prévia. A exportação conserva o tempo definido na montagem." } },
            { "Beat", new[] { "Beat Sync", "Escolha uma música para sincronizar a revelação da peça com uma batida dentro do trecho marcado." } },
            { "Presets", new[] { "Presets", "Guarde seus ajustes de imagem, áudio e sincronização com um nome. Depois, aplique a combinação a outro anúncio." } },
            { "Adjust", new[] { "Imagem", "Arraste os controles ou use as setas para ajustes finos. Confira no monitor. Restaure um valor pelo botão ao lado ou use Zerar ajustes para restaurar todos." } },
            { "Monitor", new[] { "Monitor de vídeo", "Origem mostra a edição. Resultado reproduz a montagem preparada. Ctrl + roda ajusta o enquadramento. Acrescente Shift para mudar o zoom de 0,1 em 0,1 ponto percentual." } },
            { "Trim", new[] { "Trecho do vídeo", "Mova Início e Fim para escolher a parte do original. Use as setas para acertar a marca em um quadro." } },
            { "Key", new[] { "Momento-chave", "Pare no quadro desejado e ligue o interruptor. O Recorte preserva o quadro e o Beat Sync procura uma batida para ele." } },
            { "Music", new[] { "Música e trecho", "Com 10 segundos entre as barras, a passagem fica fixa. Com mais espaço, o editor procura a melhor passagem dentro das marcas." } },
            { "Mode", new[] { "Modo de sincronização", "Suave preserva mais o movimento. Inteligente equilibra movimento e ritmo. Intenso dá prioridade às batidas fortes." } },
            { "Audio", new[] { "Áudio", "Volume regula o som. Entrada e saída definem por quanto tempo o áudio aumenta no início e diminui no final." } },
            { "Export", new[] { "Exportar vídeo", "Clique em Exportar no canto superior direito para escolher resolução, quadros por segundo, formato, nome e pasta. Se precisar, o AMK prepara o vídeo ao confirmar." } },
            { "Framing", new[] { "Enquadramento", "Escolha a proporção da tela. Caber preserva a imagem inteira. Preencher ocupa a tela e pode recortar bordas. Restaurar volta ao enquadramento original." } },
            { "FramePosition", new[] { "Posição da imagem", "Arraste a imagem no monitor ou use as setas. Shift com as setas dá passos maiores. Ajuste o zoom ou a proporção para liberar espaço de movimento." } },
            { "Prepare", new[] { "Gerar prévia", "Gere o resultado de 10 segundos a partir do trecho escolhido. Confira em Resultado e depois exporte." } },
            { "Sync", new[] { "Sincronizar vídeo", "Procura batidas compatíveis com a mudança de cena e prepara um resultado para cada vídeo da fila." } },
            { "Import", new[] { "Abrir vídeos", "Use Abrir para escolher um ou mais vídeos do computador. Cada original entra na fila como uma edição independente." } },
            { "Queue", new[] { "Fila de vídeos", "Veja o progresso de cada anúncio. Selecione um item e clique em Visualizar para abri-lo no monitor." } },
            { "Tracks", new[] { "Trilhas de vídeo e áudio", "V1 mostra os quadros e A1 mostra o som. A roda percorre o tempo. Ctrl + roda muda o zoom e Ctrl + Shift + roda faz o ajuste fino. A tecla 0 mostra o trecho inteiro." } },
            { "PresetSave", new[] { "Salvar preset", "Salva uma cópia dos valores com o nome escolhido. Aplique o preset para usar esses ajustes na edição." } },
            { "Captions", new[] { "Legendas", "Gere legendas pela fala do vídeo ou escreva uma no cursor. Revise o texto, escolha uma ou todas e arraste no monitor para posicionar." } },
            { "LayerEdit", new[] { "Editar clipes", "Selecione um clipe e use Ctrl+B para dividi-lo na agulha. Arraste as bordas para aparar e o meio para mover. O ímã encaixa o clipe nos limites próximos. Ctrl+Z desfaz e Ctrl+Y refaz. Use Reproduzir prévia para conferir." } },
            { "Brightness", new[] { "Brilho", "Move os tons claros e escuros juntos. Aumente para clarear a imagem inteira." } },
            { "Contrast", new[] { "Contraste", "Aumente para separar mais os tons claros dos escuros. Reduza para suavizar a diferença." } },
            { "Blacks", new[] { "Pretos", "Ajusta a parte mais escura da imagem. Aumente para revelar detalhes nas sombras da peça." } },
            { "Whites", new[] { "Brancos", "Ajusta a parte mais clara da imagem. Reduza para suavizar reflexos fortes na pintura ou no metal." } },
            { "Temperature", new[] { "Temperatura", "Mova para a esquerda para uma imagem mais fria ou para a direita para uma imagem mais quente." } },
            { "Sharpness", new[] { "Nitidez", "Realça as bordas e os detalhes visíveis. Zero conserva a nitidez original." } },
            { "Saturation", new[] { "Saturação", "Controla a intensidade das cores. Em −100, a imagem fica em preto e branco." } }
        };

        internal Popup EditorHelpPopup { get; private set; }
        Button helpOrigin;
        TextBlock helpTitle, helpBody;

        Button HelpButton(string key)
        {
            var button = new Button();
            BindHelp(button, key);
            return button;
        }

        void BindHelp(Button button, string key)
        {
            var entry = editorHints[key];
            button.Content = new Border { Width = 14, Height = 14, CornerRadius = new CornerRadius(7),
                BorderBrush = Brush("#87838E"), BorderThickness = new Thickness(1),
                Child = new TextBlock { Text = "?", FontSize = 10, FontWeight = FontWeights.Normal,
                    Foreground = Brush("#C6C3CB"), HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center, TextAlignment = TextAlignment.Center } };
            button.ToolTip = "Ajuda sobre " + entry[0];
            button.FontWeight = FontWeights.Normal;
            button.BorderThickness = new Thickness(0);
            button.Width = button.Height = 24;
            button.Padding = new Thickness(0);
            button.Margin = new Thickness(4, 0, 3, 0);
            button.VerticalAlignment = VerticalAlignment.Center;
            button.Background = Brushes.Transparent;
            AutomationProperties.SetName(button, "Ajuda sobre " + entry[0]);
            button.Click += (s, e) =>
            {
                e.Handled = true;
                if (EditorHelpPopup.IsOpen && helpOrigin == button) { DismissEditorHelp(); return; }
                var inspector = C<FrameworkElement>("InspectorPane");
                helpOrigin = button;
                helpTitle.Text = entry[0];
                helpBody.Text = entry[1];
                EditorHelpPopup.PlacementTarget = inspector;
                EditorHelpPopup.Width = Math.Max(100, Math.Min(274, inspector.ActualWidth - 8));
                EditorHelpPopup.IsOpen = true;
                var peer = UIElementAutomationPeer.CreatePeerForElement(helpBody);
                if (peer != null) peer.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
            };
        }

        void InitEditorHelp()
        {
            foreach (var key in editorHints.Keys)
            {
                var button = C<Button>("Help" + key);
                if (button != null) BindHelp(button, key);
            }
            helpTitle = new TextBlock { FontWeight = FontWeights.SemiBold, FontSize = 14, VerticalAlignment = VerticalAlignment.Center };
            helpBody = new TextBlock { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 5, 0, 0), FontSize = 13 };
            AutomationProperties.SetLiveSetting(helpBody, AutomationLiveSetting.Polite);
            var dismiss = new Button { Content = "×", Padding = new Thickness(0), Width = 23, Height = 23, ToolTip = "Fechar ajuda (Esc)" };
            AutomationProperties.SetName(dismiss, "Fechar ajuda");
            dismiss.Click += (s, e) => { var origin = helpOrigin; DismissEditorHelp(); if (origin != null) origin.Focus(); };
            var header = new DockPanel();
            DockPanel.SetDock(dismiss, Dock.Right);
            header.Children.Add(dismiss);
            header.Children.Add(helpTitle);
            var panel = new StackPanel();
            panel.Children.Add(header);
            panel.Children.Add(helpBody);
            var card = new Border { Child = panel, Padding = new Thickness(10, 8, 10, 10), CornerRadius = new CornerRadius(5),
                Background = Brush("#25252C"), BorderBrush = Brush("#ABA6B1"), BorderThickness = new Thickness(1) };
            card.SetValue(System.Windows.Documents.TextElement.ForegroundProperty, Brushes.White);
            EditorHelpPopup = new Popup { Child = card, Placement = PlacementMode.Relative, HorizontalOffset = 4,
                VerticalOffset = 4, StaysOpen = true, AllowsTransparency = true, Focusable = false };
            card.PreviewKeyDown += (s, e) => { if (e.Key == Key.Escape) { var origin = helpOrigin; DismissEditorHelp(); if (origin != null) origin.Focus(); e.Handled = true; } };
            Window.PreviewMouseDown += (s, e) => { if (helpOrigin != null && !helpOrigin.IsMouseOver) DismissEditorHelp(); };
            Window.Deactivated += (s, e) => DismissEditorHelp();
            Window.SizeChanged += (s, e) => DismissEditorHelp();
        }

        bool DismissEditorHelp()
        {
            if (EditorHelpPopup == null || !EditorHelpPopup.IsOpen) return false;
            EditorHelpPopup.IsOpen = false;
            helpOrigin = null;
            return true;
        }
    }
}
