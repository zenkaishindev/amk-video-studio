using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace Amk
{
    internal sealed partial class Studio
    {
        ContextMenu CreateLayerMenu()
        {
            var menu = CreateDarkEditorMenu();
            menu.Opened += delegate
            {
                menu.Items.Clear();
                AddLayerClipCommands(menu);
                menu.Items.Add(new Separator());
                AddLayerHistoryCommands(menu);
                menu.Items.Add(new Separator());
                AddDarkMenuItem(menu, "Separar som do vídeo", () => EditLayer(seq => seq.Detach()),
                    enabled: Active != null && !Active.Layers.Detached && Active.Layers.Lane(LayerLane.Picture).Count > 0);
                AddLayerMusicCommands(menu);
            };
            return menu;
        }

        void WireLayerMenus(Canvas surface, FrameworkElement header, LayerLane lane)
        {
            var menu = CreateDarkEditorMenu();
            surface.ContextMenu = menu;
            surface.ContextMenuOpening += (sender, args) =>
            {
                if (Active == null || busy) { args.Handled = true; return; }
                int index = -1;
                if (lane != LayerLane.Music || Active.Layers.MusicFile != null || layerMusical)
                {
                    if (args.CursorLeft >= 0) LayerPointerAt(surface, lane, Mouse.GetPosition(surface).X, out index);
                    else if (selectedLane == lane && CurrentBlock() != null) index = selectedBlock;
                }
                menu.Items.Clear();
                if (index < 0)
                {
                    AddDarkMenuItem(menu, "Adicionar camada…", async () => await PickAdditionalLayer());
                    if (lane == LayerLane.Music) AddLayerMusicCommands(menu);
                    AddDarkMenuItem(menu, "Abrir mixer", OpenTimelineMixer);
                    menu.Items.Add(new Separator());
                    AddLayerHistoryCommands(menu);
                    return;
                }

                selectedLane = lane;
                selectedBlock = index;
                DrawLayerRows();
                AddLayerClipCommands(menu);
                if (lane == LayerLane.Picture && !Active.Layers.Detached)
                    AddDarkMenuItem(menu, "Separar som do vídeo", () => EditLayer(seq => seq.Detach()));
                menu.Items.Add(new Separator());
                AddLayerHistoryCommands(menu);
            };

            var trackMenu = CreateDarkEditorMenu();
            header.ContextMenu = trackMenu;
            header.ContextMenuOpening += (sender, args) =>
            {
                if (Active == null || busy) { args.Handled = true; return; }
                var layers = Active.Layers;
                trackMenu.Items.Clear();
                AddDarkMenuItem(trackMenu, "Abrir mixer", OpenTimelineMixer);
                if (lane == LayerLane.Music) AddLayerMusicCommands(trackMenu);
                if (lane == LayerLane.Picture && !layers.Detached)
                    AddDarkMenuItem(trackMenu, "Separar som do vídeo", () => EditLayer(seq => seq.Detach()),
                        enabled: layers.Lane(LayerLane.Picture).Count > 0);
                bool hasTrackSound = lane != LayerLane.Picture || !layers.Detached;
                bool hasMedia = lane != LayerLane.Music || layers.MusicFile != null || layerMusical;
                if (hasTrackSound && hasMedia)
                {
                    bool mute = !LayerTrackMuted(layers, lane);
                    AddDarkMenuItem(trackMenu, mute ? "Silenciar faixa" : "Reativar faixa",
                        () => EditLayer(seq => { SetLayerTrackMute(seq, lane, mute); return true; }));
                }
            };
        }

        void AddLayerClipCommands(ContextMenu menu)
        {
            var layers = Active == null ? null : Active.Layers;
            var clip = CurrentBlock();
            bool hasClip = clip != null && (selectedLane != LayerLane.Music || layers.MusicFile != null || layerMusical);
            bool canCut = hasClip && layers.CanCut(selectedLane, selectedBlock, layerCursor, LayerFps);
            AddDarkMenuItem(menu, "Dividir no cursor", SplitLayer, "Ctrl+B", canCut);
            AddDarkMenuItem(menu, "Aparar até o cursor", () => TrimLayer(true), enabled: canCut);
            AddDarkMenuItem(menu, "Aparar após o cursor", () => TrimLayer(false), enabled: canCut);
            AddDarkMenuItem(menu, "Mover um bloco à esquerda", () => StepLayer(-1), "Alt+←", hasClip && selectedBlock > 0);
            AddDarkMenuItem(menu, "Mover um bloco à direita", () => StepLayer(1), "Alt+→",
                hasClip && selectedBlock + 1 < layers.Lane(selectedLane).Count);
            AddDarkMenuItem(menu, "Remover trecho", DeleteLayer, "Del", hasClip);
        }

        void AddLayerHistoryCommands(ContextMenu menu)
        {
            AddDarkMenuItem(menu, "Desfazer", () => LayerUndo(false), "Ctrl+Z",
                Active != null && undoLayers.ContainsKey(Active) && undoLayers[Active].Count > 0);
            AddDarkMenuItem(menu, "Refazer", () => LayerUndo(true), "Ctrl+Y",
                Active != null && redoLayers.ContainsKey(Active) && redoLayers[Active].Count > 0);
        }

        void AddLayerMusicCommands(ContextMenu menu)
        {
            AddDarkMenuItem(menu, "Escolher arquivo de áudio…", PickLayerMusic, enabled: Active != null && Active.OriginalInfo != null && !busy);
            if (Active == null || Active.Layers.MusicFile == null) return;
            AddDarkMenuItem(menu, "Retirar música importada", () => EditLayer(seq =>
            {
                seq.MusicFile = null;
                seq.MusicStart = 0;
                seq.Lane(LayerLane.Music).Clear();
                seq.Lane(LayerLane.Music).Add(new LayerClip());
                return true;
            }));
        }

        static bool LayerTrackMuted(LayerSequence layers, LayerLane lane)
        {
            if (lane == LayerLane.Picture) return layers.PictureMuted;
            return lane == LayerLane.Sound ? layers.SoundMuted : layers.MusicMuted;
        }

        static void SetLayerTrackMute(LayerSequence layers, LayerLane lane, bool mute)
        {
            if (lane == LayerLane.Picture) layers.PictureMuted = mute;
            else if (lane == LayerLane.Sound) layers.SoundMuted = mute;
            else layers.MusicMuted = mute;
        }
    }
}
