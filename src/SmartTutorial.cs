using System.Windows.Controls;

namespace Amk
{
    internal sealed partial class SmartEditView
    {
        internal ContextTutorial MontageTutorial { get; private set; }

        internal bool SmartTutorialOpen { get { return MontageTutorial != null && MontageTutorial.IsOpen; } }
        internal void OpenTutorial() { if (!disposed) MontageTutorial.StartWhenLoaded(); }
        internal void CloseTutorial() { if (SmartTutorialOpen) MontageTutorial.Close(); }

        void WireMontageTutorial()
        {
            var launch = Button("SmartTutorial");
            var import = Button("AddMedia");
            var scenes = Button("DirectorTab");
            var showClips = Button("ToggleClipsPanel");
            MontageTutorial = new ContextTutorial(Find<ContentControl>("SmartTutorialHost"), launch,
                new ContextTutorial.Step(() => import.IsVisible ? import : showClips, () => import.IsVisible
                    ? "Use Importar vídeos para começar. Para retomar um projeto salvo, escolha Abrir projeto no Início ou Projeto → Abrir montagem… na bancada."
                    : "Use Mostrar clipes para encontrar Importar vídeos. Para retomar um arquivo salvo, use Abrir projeto no Início."),
                new ContextTutorial.Step(() => List("Sequence"), () => Project.Clips.Count == 0
                    ? "Os clipes entram na Linha do tempo, embaixo. Arraste o centro para mudar a ordem ou as bordas para aparar. Ctrl+B divide na agulha."
                    : "Na Linha do tempo, arraste o centro para mover ou as bordas para aparar. Ctrl+B divide na agulha. Clique no + entre clipes para aplicar uma transição."),
                new ContextTutorial.Step(() => scenes.IsVisible ? scenes : showClips, () => scenes.IsVisible
                    ? "Se precisar, escolha Cenas para buscar cenas marcadas ou detectar tomadas. Confira o trecho no painel direito."
                    : "Use Mostrar clipes para encontrar Cenas e conferir trechos no painel direito."),
                new ContextTutorial.Step(() => Button("SmartProjectMenu"), () => Project.Clips.Count == 0
                    ? "Depois de adicionar clipes, abra Projeto e escolha Gerar prévia para conferir a sequência no monitor central."
                    : "Abra Projeto → " + Button("SmartPreview").Content + " para conferir os cortes, o som e as transições. Use Projeto → Salvar para guardar sua montagem."),
                new ContextTutorial.Step(() => Button("SmartExport"),
                    "Use Saída para ajustar vídeo e trilha. Em Exportar, confira a qualidade, dê um nome ao vídeo e escolha a pasta.")
            );
        }
    }
}
