using System;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;

namespace Amk
{
    internal sealed partial class SmartEditView
    {
        void WireMontageContextMenus()
        {
            WireSequenceMenu();
            WireMediaMenu();
            WireMonitorMenu();
            WireTrackMenus();
            WirePanelMenu("MontageClipsHeader", "ToggleClipsPanel", "Painel de clipes");
            WirePanelMenu("MontageInspectorHeader", "ToggleInspectorPanel", "Painel de ajustes");
        }

        ContextMenu AttachMontageMenu(FrameworkElement target, string name)
        {
            var menu = MontageMenu(target);
            AutomationProperties.SetName(menu, name);
            target.ContextMenu = menu;
            target.ContextMenuOpening += (sender, e) =>
            {
                if (IsBusy || disposed) e.Handled = true;
            };
            return menu;
        }

        Separator AddMontageSeparator(ContextMenu menu)
        {
            var separator = new Separator { Style = (Style)layout.Resources["ProjectMenuSeparator"] };
            menu.Items.Add(separator);
            return separator;
        }

        MenuItem AddMontageAction(ContextMenu menu, string title, Action action, string shortcut = null)
        {
            return AddMenu(menu, title, delegate { action(); return Task.FromResult(0); }, shortcut);
        }

        MenuItem AddMontageButtonAction(ContextMenu menu, string title, string buttonName, string shortcut = null)
        {
            var button = Button(buttonName);
            var item = AddMontageAction(menu, title, () => button.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent)), shortcut);
            item.SetBinding(IsEnabledProperty, new Binding("IsEnabled") { Source = button });
            return item;
        }

        static Entry ContextEntry(ListBox list, ContextMenuEventArgs e)
        {
            var row = ItemsControl.ContainerFromElement(list, e.OriginalSource as DependencyObject) as ListBoxItem;
            if (row != null) return row.Content as Entry;
            return e.CursorLeft < 0 ? list.SelectedItem as Entry : null;
        }

        void WireSequenceMenu()
        {
            var sequence = List("Sequence");
            var menu = AttachMontageMenu(sequence, "Ações da linha do tempo");
            var clipActions = new UIElement[] {
                AddMontageButtonAction(menu, "Dividir na agulha", "SequenceSplit", "Ctrl+B"),
                AddMontageAction(menu, "Ajustar clipe", () => SelectMontageTool(MontageTool.ClipSettings)),
                AddMontageAction(menu, "Ajustar transição…", () => OpenTransitionPanel(TransitionPlacement.Default)),
                AddMontageSeparator(menu),
                AddMontageButtonAction(menu, "Mover para antes", "MoveLeft", "Ctrl+←"),
                AddMontageButtonAction(menu, "Mover para depois", "MoveRight", "Ctrl+→"),
                AddMontageButtonAction(menu, "Remover da sequência", "RemoveClip", "Delete")
            };
            var backgroundActions = new UIElement[] {
                AddMenu(menu, "Importar vídeos…", ImportFromDialogAsync),
                AddMenu(menu, "Abrir montagem…", OpenProjectFromDialogAsync)
            };
            AddMontageSeparator(menu);
            AddMontageButtonAction(menu, "Desfazer", "SequenceUndo", "Ctrl+Z");
            AddMontageButtonAction(menu, "Refazer", "SequenceRedo", "Ctrl+Y");
            ApplyMontageMenuStyle(menu);

            // WPF resolves the ContextMenu before raising ContextMenuOpening. Keep the instance
            // attached and prepare its actions so the first click opens the correct context.
            sequence.ContextMenuOpening += (sender, e) =>
            {
                if (e.Handled) return;
                var entry = ContextEntry(sequence, e);
                if (entry != null && selectedClip != entry.Id)
                {
                    sequence.SelectedItem = entry;
                    if (selectedClip != entry.Id) { e.Handled = true; return; }
                }
                bool onClip = entry != null;
                foreach (var action in clipActions) action.Visibility = Show(onClip);
                foreach (var action in backgroundActions) action.Visibility = Show(!onClip);
                AutomationProperties.SetName(menu, onClip ? "Ações do clipe" : "Ações da linha do tempo");
            };
        }

        void WireMediaMenu()
        {
            var library = List("MediaBin");
            var menu = AttachMontageMenu(library, "Ações da biblioteca de clipes");
            var add = AddMontageButtonAction(menu, "Adicionar à sequência", "AddAgain");
            var relink = AddMontageButtonAction(menu, "Localizar original…", "Relink");
            var separator = AddMontageSeparator(menu);
            AddMenu(menu, "Importar vídeos…", ImportFromDialogAsync);
            ApplyMontageMenuStyle(menu);
            library.ContextMenuOpening += (sender, e) =>
            {
                if (e.Handled) return;
                var entry = ContextEntry(library, e);
                if (entry != null && selectedMedia != entry.Id) library.SelectedItem = entry;
                var visibility = Show(entry != null && selectedMedia == entry.Id);
                add.Visibility = relink.Visibility = separator.Visibility = visibility;
            };
        }

        void WireMonitorMenu()
        {
            var monitor = Find<Grid>("MonitorArea");
            var menu = AttachMontageMenu(monitor, "Ações do monitor");
            var play = AddMontageButtonAction(menu, "Reproduzir", "SmartPlay");
            var source = AddMontageAction(menu, "Ver clipe de origem", () => Choice("MonitorMode").SelectedIndex = 0);
            var preview = AddMontageAction(menu, "Ver prévia da montagem", () => Choice("MonitorMode").SelectedIndex = 1);
            AddMontageSeparator(menu);
            var render = AddMenu(menu, "Gerar prévia", RenderPreviewAsync);
            var previewButton = Button("SmartPreview");
            render.SetBinding(IsEnabledProperty, new Binding("IsEnabled") { Source = previewButton });
            render.SetBinding(HeaderedItemsControl.HeaderProperty, new Binding("Content") { Source = previewButton });
            ApplyMontageMenuStyle(menu);
            monitor.ContextMenuOpening += (sender, e) =>
            {
                if (e.Handled) return;
                play.Header = playing ? "Pausar" : "Reproduzir";
                source.IsEnabled = hasResult && (Selected != null || selectedMedia != null);
                preview.IsEnabled = !hasResult && PreviewPath != null;
            };
        }

        void WireTrackMenus()
        {
            var video = Find<Border>("SequenceVideoTrack");
            var menu = AttachMontageMenu(video, "Ações da trilha de vídeo");
            AddMenu(menu, "Importar vídeos…", ImportFromDialogAsync);
            var inspect = AddMontageAction(menu, "Ajustar clipe selecionado", () => SelectMontageTool(MontageTool.ClipSettings));
            var snap = Find<CheckBox>("SequenceSnap");
            var magnet = AddMontageAction(menu, "Desligar ímã", () => snap.IsChecked = snap.IsChecked != true);
            ApplyMontageMenuStyle(menu);
            video.ContextMenuOpening += (sender, e) =>
            {
                inspect.IsEnabled = Selected != null;
                magnet.Header = SequenceSnap ? "Desligar ímã" : "Ligar ímã";
            };
            WireAudioTrackMenu("SequenceOriginalAudio", "som dos vídeos", () => OriginalTrackEnabled);
            WireAudioTrackMenu("SequenceMusicAudio", "trilha contínua", () => MusicTrackEnabled);
        }

        void WireAudioTrackMenu(string buttonName, string trackName, Func<bool> trackEnabled)
        {
            var button = Button(buttonName);
            var menu = AttachMontageMenu(button, "Ações de " + trackName);
            var toggle = AddMontageButtonAction(menu, "Silenciar " + trackName, buttonName);
            AddMontageAction(menu, "Ajustar áudio…", delegate
            {
                SelectMontageTool(MontageTool.Output);
                Find<Expander>("AudioSection").IsExpanded = true;
                Find<Expander>("AudioSection").BringIntoView();
            });
            ApplyMontageMenuStyle(menu);
            button.ContextMenuOpening += (sender, e) => toggle.Header = (trackEnabled() ? "Silenciar " : "Ativar ") + trackName;
        }

        void WirePanelMenu(string name, string toggleName, string title)
        {
            var menu = AttachMontageMenu(Find<FrameworkElement>(name), title);
            AddMontageButtonAction(menu, "Recolher painel", toggleName);
            AddMontageAction(menu, "Restaurar área de trabalho", RestoreMontageWorkspaceLayout);
            ApplyMontageMenuStyle(menu);
        }
    }
}
