using System;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;

namespace Amk
{
    internal sealed partial class Studio
    {
        double frameWheelTicks;
        Job frameWheelJob;
        bool frameWheelFine;

        static bool ZoomWheelModifiers(ModifierKeys mods)
        {
            return mods == ModifierKeys.Control || mods == (ModifierKeys.Control | ModifierKeys.Shift);
        }

        static int ZoomDirection(Key key)
        {
            if (key == Key.Add || key == Key.OemPlus) return 1;
            if (key == Key.Subtract || key == Key.OemMinus) return -1;
            return 0;
        }

        void WireEditingShortcuts()
        {
            B("WorkspaceShortcuts").Click += delegate { ShowEditingShortcuts(); };
            Window.PreviewKeyDown += (s, e) => {
                if (e.Handled || e.Key != Key.F1 || Keyboard.Modifiers != ModifierKeys.None) return;
                e.Handled = true;
                if (!e.IsRepeat) ShowEditingShortcuts();
            };
            var viewport = C<Grid>("VideoViewport");
            viewport.Focusable = true;
            AutomationProperties.SetHelpText(viewport, "Ctrl + roda ajusta o enquadramento. Ctrl + Shift + roda faz o ajuste fino. F1 mostra os atalhos.");
            viewport.PreviewMouseLeftButtonDown += delegate { if (CanFrameEdit()) viewport.Focus(); };
            viewport.PreviewMouseWheel += (s, e) => {
                if (EditMonitorWheel(e.Delta, Keyboard.Modifiers)) e.Handled = true;
            };
            viewport.PreviewKeyDown += (s, e) => {
                if (!CanFrameEdit() || e.Handled) return;
                if (EditMonitorZoomKey(e.Key, Keyboard.Modifiers)) e.Handled = true;
                else if (e.OriginalSource == viewport && (e.Key == Key.Left || e.Key == Key.Right) &&
                         (Keyboard.Modifiers == ModifierKeys.None || Keyboard.Modifiers == ModifierKeys.Shift))
                {
                    MovePreview(e.Key == Key.Right ? 1 : -1, Keyboard.Modifiers == ModifierKeys.None);
                    e.Handled = true;
                }
                else if (e.Key == Key.Space && Keyboard.Modifiers == ModifierKeys.None)
                {
                    if (!e.IsRepeat) Play(showResult);
                    e.Handled = true;
                }
            };
            C<Slider>("FrameZoom").PreviewKeyDown += (s, e) => {
                if (EditMonitorZoomKey(e.Key, Keyboard.Modifiers)) e.Handled = true;
            };
        }

        internal bool EditMonitorWheel(int delta, ModifierKeys mods)
        {
            if (!ZoomWheelModifiers(mods) || delta == 0 || !CanFrameEdit() || frameDraft != null || currentPage != StudioPage.Editor) return false;
            bool fine = mods.HasFlag(ModifierKeys.Shift);
            if (frameWheelJob != Active || frameWheelFine != fine)
            {
                frameWheelTicks = 0;
                frameWheelJob = Active;
                frameWheelFine = fine;
            }
            frameWheelTicks += delta / 120d;
            int steps = (int)frameWheelTicks;
            frameWheelTicks -= steps;
            if (steps != 0) ChangeMonitorZoom(steps, fine);
            return true;
        }

        internal bool EditMonitorZoomKey(Key key, ModifierKeys mods)
        {
            if (!CanFrameEdit() || frameDraft != null || currentPage != StudioPage.Editor || mods.HasFlag(ModifierKeys.Alt) || mods.HasFlag(ModifierKeys.Windows)) return false;
            if ((key == Key.D0 || key == Key.NumPad0) && mods == ModifierKeys.None)
            {
                var frame = Active.Framing.Clone();
                frame.Zoom = 1;
                ApplyOutputFraming(frame);
                return true;
            }
            int step = ZoomDirection(key);
            if (step == 0) return false;
            ChangeMonitorZoom(step, mods.HasFlag(ModifierKeys.Control));
            return true;
        }

        void ChangeMonitorZoom(int steps, bool fine)
        {
            var frame = Active.Framing.Clone();
            frame.Zoom = Within(Math.Round(frame.Zoom * 1000 + steps * (fine ? 1 : 10)) / 1000d, 1, 3);
            ApplyOutputFraming(frame);
        }

        void ShowEditingShortcuts()
        {
            StackPanel content;
            var dialog = Dialog("Atalhos de teclado", 550, 530, out content);
            Label(content, "Clique no monitor ou em Camadas para escolher onde usar o teclado.");
            ShortcutSection(content, "Monitor e Camadas");
            ShortcutLine(content, "Ctrl + roda  ou  + / −", "Zoom na área em uso");
            ShortcutLine(content, "Ctrl + Shift + roda  ou  Ctrl + (+ / −)", "Zoom fino na área em uso");
            ShortcutLine(content, "0", "Restaurar o zoom da área");
            ShortcutLine(content, "Espaço", "Reproduzir ou pausar");
            ShortcutLine(content, "← / →", "Voltar ou avançar um quadro no monitor");
            ShortcutLine(content, "Shift + ← / →", "Voltar ou avançar um segundo");
            ShortcutLine(content, "Setas em Enquadrar", "Reposicionar a imagem. Shift aumenta o passo");
            ShortcutSection(content, "Camadas");
            ShortcutLine(content, "← / →", "Voltar ou avançar um quadro");
            ShortcutLine(content, "Home / End", "Ir ao início ou ao fim do trecho");
            ShortcutSection(content, "Programa");
            ShortcutLine(content, "Ctrl + K", "Buscar um comando pelo nome");
            ShortcutLine(content, "Alt + ←", "Voltar à ferramenta anterior");
            ShortcutLine(content, "F11", "Alternar tela cheia");
            ShortcutLine(content, "Ctrl + Shift + D", "Abrir diagnóstico");
            ShortcutLine(content, "Ctrl + B", "Dividir o clipe no cursor em Editar clipes");
            ShortcutLine(content, "Alt + ← / →", "Mover o clipe entre os vizinhos na faixa em foco");
            ShortcutLine(content, "Ctrl + Z / Ctrl + Y", "Desfazer ou refazer a edição de camadas");
            ShortcutLine(content, "F1", "Mostrar os atalhos");
            var close = Action(content, "Fechar", (s, e) => dialog.Close());
            close.HorizontalAlignment = HorizontalAlignment.Right;
            dialog.ShowDialog();
        }

        static void ShortcutSection(Panel content, string title)
        {
            content.Children.Add(new TextBlock { Text = title, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 12, 0, 4) });
        }

        static void ShortcutLine(Panel content, string keys, string action)
        {
            var row = new Grid { Margin = new Thickness(0, 2, 0, 2) };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.15, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition());
            row.Children.Add(new TextBlock { Text = keys, TextWrapping = TextWrapping.Wrap });
            var label = new TextBlock { Text = action, TextWrapping = TextWrapping.Wrap };
            Grid.SetColumn(label, 1);
            row.Children.Add(label);
            content.Children.Add(row);
        }
    }
}
