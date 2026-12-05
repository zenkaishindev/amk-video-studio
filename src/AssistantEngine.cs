using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace Amk
{
    // Captured for one question. This interface deliberately exposes no editor commands.
    internal sealed class AssistantContext
    {
        public string Tool, Container, ExportFolder;
        public int? SmartClips;
        public double? SmartSeconds;
        public int? QueueCount, Mode, Volume, LibraryItems;
        public bool? Busy;
        public bool HasSelection;
        public double PreviewSpeed = 1;
        public double? KeySeconds;
        public bool? FocusEnabled;
        public int? FocusKeys;
        public int CaptionCount;
        public double? FocusPosition, FocusDistance, FocusStrength;
        public Probe Media;
        public OutputFraming Framing;
        public Check Validation;
        public IDictionary<string,object> Metrics;
        public IList<DiagnosticIssue> Issues;
    }

    internal sealed class AssistantAnswer
    {
        public readonly string Topic, Title, Facts, Hypothesis, Guidance, Source;

        internal AssistantAnswer(string topic, string title, string facts, string guidance, string source, string hypothesis = "")
        {
            Topic = topic;
            Title = title;
            Facts = facts;
            Hypothesis = hypothesis;
            Guidance = guidance;
            Source = source;
        }
    }

    internal static class AssistantEngine
    {
        internal static readonly string[] Suggestions = {
            "A exportação está avançando?", "Qual foi a última falha?", "Meu vídeo está em 60 fps?",
            "Qual codificador foi usado?", "Como faço o efeito de foco seguir a peça?", "Como gerar e posicionar legendas?",
            "Qual é a duração da minha montagem?", "Onde escolho o nome e a pasta do vídeo?"
        };
        static readonly CultureInfo pt = CultureInfo.GetCultureInfo("pt-BR");
        const string guide = "Guia local do AMK · Editar vídeo";
        const string health = "Abra Área de trabalho → Autodiagnóstico e desempenho para acompanhar as medições.";
        const string exportSteps = "Clique em Exportar no canto superior direito. Escolha a resolução, os quadros por segundo, o formato, o nome e a pasta.";

        // Match whole words/phrases in bounded local text. Only static patterns enter the regex engine.
        static string Normalize(string text)
        {
            if (string.IsNullOrWhiteSpace(text)) return "";
            var clean = new StringBuilder();
            foreach (char ch in text.Take(1200))
                clean.Append(char.IsLetterOrDigit(ch) || char.GetUnicodeCategory(ch)==UnicodeCategory.NonSpacingMark ? char.ToLowerInvariant(ch) : ' ');
            string decomposed = clean.ToString().Normalize(NormalizationForm.FormD);
            return Regex.Replace(new string(decomposed.Where(ch => CharUnicodeInfo.GetUnicodeCategory(ch) != UnicodeCategory.NonSpacingMark).ToArray()), " +", " ").Trim();
        }

        static bool Mentions(string text, string pattern)
        {
            return Regex.IsMatch(text, @"\b(?:" + pattern + @")\b", RegexOptions.CultureInvariant);
        }

        static bool EffectQuestion(string q)
        {
            return Mentions(q,"efeitos?|filtros?|transicoes|transicao|foco|focar|foque|desfoc(?:o|ar|ado|ada)|desfoque|bokeh|rack focus|keyframes?|bezier|rastre(?:ar|ie|amento)|siga|seguir (?:a|o|um|uma)") ||
                (Mentions(q,"automatic[ao]|automaticamente|sozinh[ao]|a ia") && Mentions(q,"brilho|nitidez|contraste|saturacao|revelacao"));
        }

        static bool CaptionQuestion(string q)
        {
            return Mentions(q, "legendas?|legend(?:ar|e)|transcri(?:cao|coes)|transcrev(?:er|a)|transcrever|subtitulos?");
        }

        static bool FailureQuestion(string q)
        {
            return Mentions(q,"falh(?:a|as|ou)|erros?|deu errado|nao consegui[u]?|nao funcion(?:a|ou)|interrompida|encerramento inesperado|corrompid[ao]|negou acesso|sem espaco|ultimo problema|deu problema|ocorrencias?|historico de problemas|diagnosticos?|avisos? registrados");
        }

        static bool DiagnosticGuide(string q)
        {
            return Mentions(q,"diagnosticos?") && Mentions(q,"gerar|abrir|salvar|pacote|como usar|onde fica|onde encontro");
        }

        internal static bool NeedsIssues(string question)
        {
            string q=Normalize(question);
            return !ReportQuestion(q) && !CaptionQuestion(q) && !EffectQuestion(q) && !DiagnosticGuide(q) && FailureQuestion(q);
        }

        static bool ReportQuestion(string q)
        {
            return Mentions(q,"(?:isso|a resposta|a sugestao|a orientacao) nao (?:me )?(?:ajudou|resolveu|funcionou)|meu problema continua|continuo com o (?:mesmo )?problema|(?:relatar|registrar|reportar) (?:um |o |esse |este )?(?:problema|erro)|(?:enviar|mandar) (?:um |o )?relato") ||
                q=="nao resolveu" || q=="nao me ajudou";
        }

        internal static AssistantAnswer Answer(string question, AssistantContext context)
        {
            var c = context ?? new AssistantContext();
            string q = Normalize(question);
            if (ReportQuestion(q))
                return new AssistantAnswer("unresolved","Registrar a dificuldade",
                    "Você pode descrever o que aconteceu e qual resultado esperava.",
                    "Abra o Reclame Aqui. Confira o texto, salve o relato e envie o arquivo à pessoa responsável pelo AMK.",
                    "Assistente IA · Relatos locais");
            if (CaptionQuestion(q))
                return new AssistantAnswer("captions", "Legendas do vídeo",
                    c.Media == null ? "Adicione um vídeo para começar." : "O vídeo selecionado tem " + c.CaptionCount + (c.CaptionCount == 1 ? " legenda." : " legendas."),
                    "Peça “Gere legendas automáticas”, “Adicione legenda: Oferta AMK”, “Mova todas as legendas para o topo” ou “Ajuste a legenda para tamanho 6%”. Escolha a legenda no painel para editar uma só. Confira nomes e códigos de peças na transcrição.",
                    "Editor · Legendas e faixa de voz do clipe");
            if (Mentions(q,"camadas?|dividir|desvincular|separar audio|silenciar (?:o |a )?(?:som|trilha)"))
                return new AssistantAnswer("layers","Editar clipes e som","Cada vídeo da fila tem sua própria sequência de dez segundos.",
                    "Em Camadas, abra Editar clipes. Selecione o bloco e use Dividir no cursor, arraste para mover ou ajuste o volume. Prepare a edição para ouvir a mixagem em Resultado.",
                    "Editor · Camadas");
            if (EffectQuestion(q)) return Effects(q,c);
            if (DiagnosticGuide(q))
                return new AssistantAnswer("diagnostics","Consultar ou gerar diagnóstico","O aplicativo registra ocorrências localmente. Você pode conferir o relato e escolher incluir uma captura.",
                    "No Início, abra Ajuda → Gerar diagnóstico. Durante a edição, use Área de trabalho → Gerar diagnóstico. Para acompanhar recursos e testar o motor, use Autodiagnóstico e desempenho.",
                    "Guia local do AMK · Autodiagnóstico e recuperação");
            if (FailureQuestion(q)) return Failure(q,c);
            if (Mentions(q,"montagem|sequencia") && Mentions(q,"duracao|quantos clipes|quantos videos|quanto tempo|quantos segundos"))
            {
                string facts = !c.SmartClips.HasValue ? "Abra uma montagem para consultar os clipes e a duração." :
                    c.SmartClips == 0 ? "A montagem está vazia." :
                    "A montagem tem " + c.SmartClips + (c.SmartClips == 1 ? " clipe." : " clipes.") +
                    (c.SmartSeconds.HasValue ? " A sequência dura " + N(c.SmartSeconds.Value) + " s." :
                    " Confira os recortes e as transições para calcular a duração.");
                return new AssistantAnswer("sequence","Sua montagem",facts,
                    "Em Início → Montar vídeos, confira os clipes na ordem de reprodução.", "Montagem aberta · Sequência de quadros");
            }
            if (Mentions(q,"pasta|destino|nome do arquivo|nome do video|onde (?:vai sair|fica salvo|sai)") &&
                Mentions(q,"exportar|exportacao|arquivo|video|montagem|saida") && !Mentions(q,"download|baixar"))
                return new AssistantAnswer("destination","Nome e pasta do vídeo",
                    string.IsNullOrWhiteSpace(c.ExportFolder) ? "Você pode escolher a pasta ao exportar." : "Pasta memorizada no programa: " + c.ExportFolder,
                    "Clique em Exportar, digite o nome, escolha a pasta e confira o caminho exibido antes de confirmar. Em lote, você pode dar um nome à série.", "Preferências locais · Janela de exportação");
            bool playSpeed=Mentions(q,"velocidade|acelerad[ao]|acelerar|meia velocidade|mais rapido|mais devagar|lentamente|0 5x|1 5x|2x") &&
                Mentions(q,"previa|reproducao|reproduzir|player|monitor|assistir|passar o video|ver o video");
            if (playSpeed)
            {
                string current=Good(c.PreviewSpeed) && c.PreviewSpeed > 0 ? "A velocidade de reprodução selecionada é "+N(c.PreviewSpeed)+"×." : "A velocidade atual da prévia está indisponível.";
                return new AssistantAnswer("preview","Velocidade da prévia",current,
                    "No monitor, escolha 0,5×, 1×, 1,5× ou 2× para conferir o vídeo. Essa escolha vale apenas para a reprodução da prévia.",
                    "Editor · Transporte do monitor e velocidade selecionada");
            }
            bool blackFrames=Mentions(q,"quadros? pretos?|frames? pretos?|ficou pret[ao]|saiu pret[ao]|imagem preta") && !Mentions(q,"preto e branco");
            if (blackFrames || Mentions(q,"imagem congelad[ao]|imagem congelou|quadros repetidos|quadros congelados|video ficou congelado|arquivo ficou congelado"))
                return Quality(c);
            if (Mentions(q,"trav(?:ou|ad[ao]|amento)|congel(?:ou|ad[oa])|par(?:ou|ad[oa])|avanc(?:a|o|ando|ou)|lent[ao]|progresso|andamento|demor(?:a|ando)|ainda esta|trabalhando|nao responde"))
            {
                if (Mentions(q,"download|baixando|baixar|youtube"))
                {
                    bool downloading=string.Equals(Metric(c,"module") as string,"download",StringComparison.Ordinal);
                    return new AssistantAnswer("download-progress","Progresso do download",
                        downloading ? "O monitor registra uma operação de download nesta consulta." : "Esta consulta não tem uma medição de avanço do download solicitado.",
                        "Abra Baixar e confira a etapa e o progresso exibidos ali. Para investigar uma tentativa anterior, pergunte “Qual foi a falha no download?”.",
                        MetricsSource(c)+" · Estado do módulo Baixar");
                }
                if (Mentions(q,"janela|interface|programa|aplicativo") && !Mentions(q,"exportacao|exportar|motor|ffmpeg|render"))
                    return new AssistantAnswer("interface","Resposta da interface","O progresso do codificador e a resposta da janela são observados separadamente.",
                        "Abra Autodiagnóstico e desempenho para conferir o monitor de resposta e as ocorrências de bloqueio ou recuperação.",
                        "Guia local do AMK · Autodiagnóstico e recuperação");
                return Progress(c);
            }
            if (Mentions(q,"gpu|cpu|ram|vram|memoria|hardware|codificad(?:or|ores)|encoder|processador|placa de video|aceleracao|desempenho"))
                return Hardware(q,c);
            if ((Mentions(q,"download|baixar|youtube music|formato(?:s)? disponive(?:l|is)") ||
                 (Mentions(q,"youtube") && Mentions(q,"fps|[0-9]+fps"))) && !Mentions(q,"exportar|exportacao|enquadramento"))
                return new AssistantAnswer("download","Formatos para baixar","O programa consulta as versões oferecidas pelo link.",
                    "Em Baixar, cole o link e confira Formato e qualidade. Uma versão a 60 fps aparece quando a fonte a oferece. Depois escolha Baixar na pasta… e o destino.",
                    "Guia local do AMK · Baixar vídeo ou música");
            if (Mentions(q,"validacao|validado|resultado|qualidade final|quadros pretos|ficou pronto|deu certo|quantos quadros"))
                return Quality(c);
            if (Mentions(q,"origem|original") && !Mentions(q,"saida|exportar|exportacao|converter|enquadramento"))
                return MediaInfo(c);
            if (Mentions(q,"fps|[0-9]+fps|resolucao|1080p?|720p?|4k|formato|quadros por segundo|taxa de quadros|export(?:ar|acao|ado)|sa[ií]da|salvar video|[0-9]+p"))
                return Output(c);
            if (Mentions(q,"preset[s]?|brilho|contraste|temperatura|nitidez|saturacao|pretos|brancos|preto e branco|ajustes de imagem|luz e cor"))
            {
                if (Mentions(q,"presets?"))
                    return new AssistantAnswer("presets","Reutilizar uma edição","Os presets pessoais guardam os ajustes de imagem, o modo musical e os ajustes de áudio.",
                        "Em Presets de edição, use Novo preset para guardar a combinação atual. Selecione um preset salvo quando quiser aplicá-lo.",guide+" · Presets de edição");
                return new AssistantAnswer("adjustments","Ajustes de imagem ao vivo","Brilho, contraste, pretos, brancos, temperatura, nitidez e saturação atualizam a edição ao mover o controle.",
                    "Abra Imagem → Luz e cor. Mova o controle e confira no monitor. Clique no valor para zerar aquele ajuste.",guide+" · Imagem");
            }
            if (Mentions(q,"biblioteca|acervo|catalogo"))
                return new AssistantAnswer("music","Biblioteca musical pessoal", "Suas músicas e trechos favoritos ficam salvos neste computador.",
                    "Abra Corte rápido e escolha a biblioteca de áudios para adicionar ou reutilizar uma música.", "Editor · Biblioteca musical");
            if (Mentions(q,"beat sync|drop|batidas?|revelacao|musica|momento chave|volume|sincroniz(?:ar|acao)|configuracoes|preferencias"))
                return MusicSettings(c);
            if (Mentions(q,"atalhos?|zoom|camadas|timeline|linha do tempo"))
                return new AssistantAnswer("shortcuts","Controles de precisão","A roda com Ctrl aproxima a área sob o ponteiro. Ctrl + Shift + roda usa um passo menor.",
                    "Posicione o ponteiro sobre o monitor para ajustar o enquadramento, ou sobre Camadas para ampliar o tempo. Pressione F1 no editor para consultar os atalhos.",guide+" · Atalhos do editor");
            if (Mentions(q,"midia|codec|arquivo|video|duracao|origem|dimensoes"))
                return MediaInfo(c);
            if (Mentions(q,"fila|modulo[s]?|ferramenta atual|estado|fazendo|status|em uso"))
                return Status(c);
            return new AssistantAnswer("help",q.Length == 0 ? "Como posso ajudar?" : "Escolha um assunto da edição",
                "Posso consultar a edição, o progresso do motor e os diagnósticos locais.",
                "Experimente “A exportação está avançando?”, “Qual foi a última falha?” ou “Meu vídeo está em 60 fps?”. Se precisar de outra orientação, abra o Reclame Aqui.","Ajuda local do AMK Intelligence");
        }

        static string N(double value, string format = "0.##") { return value.ToString(format, pt); }
        static bool Good(double value) { return !double.IsNaN(value) && !double.IsInfinity(value) && value >= 0; }
        static string Join(List<string> lines) { return string.Join("\n", lines); }
        static object Metric(AssistantContext c, string key)
        {
            object value;
            return c.Metrics != null && c.Metrics.TryGetValue(key,out value) ? value : null;
        }
        static double? Measure(AssistantContext c, string key)
        {
            object raw = Metric(c,key);
            if (raw == null || raw is bool) return null;
            double n;
            return double.TryParse(Convert.ToString(raw,CultureInfo.InvariantCulture),NumberStyles.Float,CultureInfo.InvariantCulture,out n) && Good(n) ? n : (double?)null;
        }
        static string LocalTime(string utc)
        {
            DateTimeOffset date;
            return DateTimeOffset.TryParse(utc,CultureInfo.InvariantCulture,DateTimeStyles.AssumeUniversal,out date)
                ? date.ToLocalTime().ToString("dd/MM/yyyy HH:mm:ss",pt) : "";
        }
        static string MetricsSource(AssistantContext c)
        {
            string when=LocalTime(Metric(c,"utc") as string);
            return "Autodiagnóstico e desempenho · Monitor local"+(when.Length == 0 ? "" : " · amostra de "+when);
        }

        static AssistantAnswer Progress(AssistantContext c)
        {
            string state=Metric(c,"progressState") as string;
            bool encoderActive=object.Equals(Metric(c,"encoding"),true);
            bool ffmpegActive=Measure(c,"ffmpeg") > 0;
            var facts = new List<string>();
            string why="", action=health;
            switch(state)
            {
                case "suspected-stall":
                    facts.Add("O monitor marcou uma espera prolongada do motor sem avanço confirmado.");
                    why="O processo pode estar esperando dados ou ter parado de responder. O alerta isolado não determina a causa.";
                    break;
                case "busy-without-progress":
                    facts.Add("O FFmpeg apresentou atividade, mas o tempo da saída ainda não avançou na última observação.");
                    break;
                case "progressing":
                    facts.Add("O monitor detectou avanço do FFmpeg.");
                    break;
                case "running":
                    facts.Add("O FFmpeg está em execução. O monitor ainda aguarda um avanço mensurável.");
                    break;
                case "completed": facts.Add("A última etapa de codificação monitorada terminou."); break;
                case "cancelled": facts.Add("A última etapa de codificação monitorada foi cancelada."); break;
                case "failed": facts.Add("A última etapa de codificação monitorada falhou."); action="Pergunte “Qual foi a última falha?” para consultar o histórico."; break;
                case "idle": facts.Add("O monitor não registra um processo de mídia em execução nesta amostra."); break;
                default: facts.Add("O monitor ainda não tem uma leitura conclusiva do progresso."); break;
            }
            double? output=Measure(c,"outputSeconds"), quiet=Measure(c,"silenceSeconds");
            if (encoderActive && output.HasValue) facts.Add("Tempo de vídeo informado pelo codificador ativo: "+N(output.Value)+" s.");
            if ((state=="suspected-stall" || state=="busy-without-progress") && ffmpegActive && quiet.HasValue)
                facts.Add("Tempo desde o último avanço: "+N(quiet.Value,"0")+" s.");
            if (c.Busy == true) facts.Add("O editor tem uma operação em andamento.");
            return new AssistantAnswer("progress","Progresso da edição",Join(facts),action,MetricsSource(c),why);
        }

        static string EncoderName(string value)
        {
            switch(value)
            {
                case "libx264": return "CPU (libx264)";
                case "h264_qsv": return "Intel Quick Sync (h264_qsv)";
                case "h264_nvenc": return "NVIDIA NVENC (h264_nvenc)";
                case "h264_amf": return "AMD AMF (h264_amf)";
                default: return "";
            }
        }
        static AssistantAnswer Hardware(string q, AssistantContext c)
        {
            var facts=new List<string>();
            string encoder=EncoderName(Metric(c,"encoder") as string);
            if (encoder.Length>0)
                facts.Add((object.Equals(Metric(c,"encoding"),true) ? "Codificador em uso: " : "Último codificador observado na sessão: ")+encoder+".");
            else facts.Add("O monitor ainda não identificou um codificador nesta sessão.");
            string selected=c.Validation==null ? "" : EncoderName(c.Validation.Codec);
            if (selected.Length>0) facts.Add("Codificador do resultado validado do vídeo selecionado: "+selected+".");
            double? cpu=Measure(c,"cpuPct"),gpu=Measure(c,"gpuPct"),ram=Measure(c,"ramBytes");
            if (cpu.HasValue) facts.Add("CPU do AMK e seus processos: "+N(cpu.Value,"0.#")+"%.");
            facts.Add(gpu.HasValue ? "GPU atribuída a esses processos: "+N(gpu.Value,"0.#")+"%." : "A leitura de uso da GPU está indisponível.");
            if (ram.HasValue) facts.Add("Memória desses processos: "+N(ram.Value/1048576d,"0.#")+" MiB.");
            else if (Mentions(q,"ram|memoria")) facts.Add("A leitura de RAM está indisponível.");
            if (Mentions(q,"vram|memoria da gpu|memoria de video"))
            {
                double? vram=Measure(c,"vramBytes");
                facts.Add(vram.HasValue ? "Memória dedicada de vídeo registrada: "+N(vram.Value/1048576d,"0.#")+" MiB." : "O Windows não forneceu a leitura de memória dedicada de vídeo.");
            }
            return new AssistantAnswer("hardware","Codificação e recursos",Join(facts),health,MetricsSource(c)+(selected.Length>0 ? " · Validação do vídeo selecionado" : ""));
        }

        static AssistantAnswer Failure(string q, AssistantContext c)
        {
            string[] modules=null;
            if (Mentions(q,"download|baixar|youtube")) modules=new[]{"downloads"};
            else if (Mentions(q,"exportar|exportacao|renderizar|montagem")) modules=new[]{"render","export","montage","beat-sync"};
            else if (Mentions(q,"biblioteca|catalogo|acervo")) modules=new[]{"library"};
            else if (Mentions(q,"preferencias|configuracoes")) modules=new[]{"settings"};
            var issue=c.Issues==null ? null : c.Issues.Where(i=>i!=null && (modules==null || modules.Contains(i.Module)))
                .OrderByDescending(i=>i.LastUtc,StringComparer.Ordinal).FirstOrDefault();
            if (issue==null)
                return new AssistantAnswer("failure","Histórico de ocorrências",c.Issues==null ? "O histórico está indisponível nesta consulta." :
                    modules==null ? "Nenhuma ocorrência foi encontrada no histórico consultado." : "O histórico consultado não tem uma ocorrência correspondente a essa operação.",
                    "Se o problema se repetir, use Área de trabalho → Gerar diagnóstico e descreva o que ocorreu.","Autodiagnóstico · Histórico de ocorrências");
            string next = "Abra Área de trabalho → Gerar diagnóstico para conferir os detalhes e as ações registradas.";
            string hypothesis = "";
            switch(issue.Code)
            {
                case "disk_full": next="Confira o espaço livre no destino em Autodiagnóstico e desempenho. Em Preferências, você pode escolher outra pasta de exportação."; break;
                case "dependency_missing": next="Em Autodiagnóstico e desempenho, clique em Verificar agora para identificar o componente que falta."; break;
                case "access_denied": next="Confira se seu usuário consegue gravar na pasta escolhida para a operação."; break;
                case "memory_pressure": next="Confira o uso atual em Autodiagnóstico e desempenho antes de repetir a operação."; break;
                case "ffmpeg_stalled": case "ui_stalled":
                    hypothesis="Uma espera por dados ou uma operação demorada pode produzir esse sinal. Consulte o progresso atual para avaliar se ele persiste."; break;
            }
            string id=Regex.IsMatch(issue.Id ?? "",@"\AD-[0-9a-f]{24}\z") ? " · "+issue.Id : "";
            return new AssistantAnswer("failure","Ocorrência mais recente",HealthWindow.DescribeIssues(new[]{issue}),next,"Autodiagnóstico · Histórico local"+id,hypothesis);
        }

        static AssistantAnswer MediaInfo(AssistantContext c)
        {
            var p=c.Media;
            var facts=new List<string>();
            if (p!=null)
            {
                if (p.W>0 && p.H>0) facts.Add("Imagem de origem: "+p.W+" × "+p.H+".");
                if (Good(p.Fps) && p.Fps>0) facts.Add("Taxa medida na origem: "+N(p.Fps,"0.###")+" fps.");
                if (Good(p.Duration) && p.Duration>0) facts.Add("Duração medida: "+N(p.Duration)+" s.");
                if (Regex.IsMatch(p.Vid ?? "",@"\A(?:h26[45]|hevc|vp[89]|av1|mpeg[124]video|mpeg4|mjpeg|prores)\z")) facts.Add("Codec de vídeo: "+p.Vid+".");
            }
            if (facts.Count==0) facts.Add(c.HasSelection ? "Os metadados do vídeo selecionado ainda estão indisponíveis." : "Nenhum vídeo selecionado para esta consulta.");
            return new AssistantAnswer("media","Vídeo de origem",Join(facts),
                p!=null ? "Use Origem para conferir a imagem. Abra Exportar no canto superior direito para comparar essas medidas com as opções de saída." :
                            "Adicione ou selecione um vídeo e consulte a leitura da origem.","Editor · Leitura local do vídeo selecionado (FFprobe)");
        }

        static AssistantAnswer Output(AssistantContext c)
        {
            var facts=new List<string>();
            var p=c.Media; var f=c.Framing;
            if (p!=null && Good(p.Fps) && p.Fps>0) facts.Add("Taxa medida na origem: "+N(p.Fps,"0.###")+" fps.");
            if (f!=null)
            {
                if (f.Fps==0) facts.Add("Quadros por segundo na saída: Da origem.");
                else if (f.Fps==24 || f.Fps==30 || f.Fps==60) facts.Add("Taxa escolhida para a saída: "+f.Fps+" fps.");
                if (p!=null && p.W>0 && p.H>0)
                {
                    try { int w,h; f.Size(p,out w,out h); facts.Add("Tamanho configurado: "+w+" × "+h+"."); }
                    catch (ArgumentException) { facts.Add("O enquadramento precisa ser revisto para determinar as dimensões."); }
                }
            }
            if (Media.SupportedContainer(c.Container)) facts.Add("Formato escolhido: "+c.Container.ToUpperInvariant()+".");
            if (facts.Count==0) facts.Add("A taxa e as dimensões do vídeo ainda estão indisponíveis.");
            return new AssistantAnswer("output","Origem e saída do vídeo",Join(facts),exportSteps,"Editor · Leitura da origem, enquadramento e saída da edição");
        }

        static AssistantAnswer Quality(AssistantContext c)
        {
            var v=c.Validation;
            if (v==null)
                return new AssistantAnswer("quality","Conferir o resultado","O vídeo selecionado ainda não tem uma validação disponível.",
                    "Prepare a montagem. Depois abra Resultado para reproduzir o vídeo e consulte novamente.","Editor · Validação do vídeo selecionado");
            var facts=new List<string>();
            if (v.Frames>0) facts.Add("Quadros verificados: "+v.Frames+".");
            if (Good(v.Video) && v.Video>0) facts.Add("Faixa de vídeo: "+N(v.Video,"0.000")+" s.");
            if (Good(v.Audio) && v.Audio>0) facts.Add("Faixa de áudio: "+N(v.Audio,"0.000")+" s.");
            facts.Add("Quadros pretos detectados no resultado: "+v.Black+". Acrescentados pela montagem: "+v.AddedBlack+".");
            facts.Add("Quadros de congelamento acrescentados: "+v.AddedFreezeFrames+".");
            return new AssistantAnswer("quality","Resultado da montagem",Join(facts),"Abra Resultado e confira o movimento e a revelação da peça no monitor.","Editor · Medições da validação da montagem selecionada");
        }

        static AssistantAnswer MusicSettings(AssistantContext c)
        {
            var lines=new List<string>();
            string[] modes={"Suave","Inteligente","Intenso"};
            if (c.Mode>=0 && c.Mode<modes.Length) lines.Add("Modo de sincronização: "+modes[c.Mode.Value]+".");
            if (c.Volume>=0 && c.Volume<=100) lines.Add("Volume da trilha: "+c.Volume+"%.");
            if (c.KeySeconds.HasValue && Good(c.KeySeconds.Value)) lines.Add("Momento-chave do vídeo: "+N(c.KeySeconds.Value)+" s.");
            if (lines.Count==0) lines.Add("As configurações de sincronização ainda estão indisponíveis.");
            return new AssistantAnswer("settings","Sincronização e áudio",Join(lines),
                "Em Beat Sync, escolha a música e marque seu trecho. Em Montagem, ative Momento-chave e posicione o marcador no quadro da revelação.",
                "Editor · Preferências de sincronização e marcador do vídeo");
        }

        static AssistantAnswer Effects(string question, AssistantContext c)
        {
            var facts = new List<string> { "O efeito Foco de câmera está em Efeitos." };
            if (c.FocusEnabled.HasValue)
                facts.Add(c.FocusEnabled.Value ? "O foco está ativo neste vídeo." : "O foco está desligado neste vídeo.");
            if (c.FocusEnabled == true && c.FocusPosition.HasValue && c.FocusDistance.HasValue && c.FocusStrength.HasValue)
                facts.Add("Na origem, em " + N(c.FocusPosition.Value) + " s, a distância é " +
                    N(c.FocusDistance.Value * 100,"0") + "% e a intensidade é " + N(c.FocusStrength.Value * 100,"0") + "%.");
            if (c.FocusKeys > 0) facts.Add("Keyframes de foco neste vídeo: " + c.FocusKeys + ".");
            string guidance;
            if (Mentions(question,"keyframes?|bezier|curvas?|interpolacao|manual|manualmente"))
                guidance = "Em Efeitos, ajuste a distância no primeiro instante e marque um keyframe. Mova o cursor, ajuste de novo e confira a curva. Use Linear para velocidade constante, Manter para uma troca seca ou Bézier para suavizar a passagem.";
            else if (Mentions(question,"perd(?:eu|ido)|errou|trocou|ocult[oa]|sumiu|saiu|nao seguiu"))
                guidance = "Pause no último quadro em que a peça aparece com clareza. Em Assistente IA, indique a peça no monitor. Você também pode corrigir a posição nesse instante com um keyframe manual.";
            else if (Mentions(question,"distancia|distante|perto|longe|fundo|desfoque"))
                guidance = "Use Distância para transferir a nitidez entre o alvo e o fundo. Ajuste a área e a suavidade da borda. Para animar essa mudança, marque as duas distâncias em instantes diferentes.";
            else
                guidance = "Em Efeitos → Assistente IA, escolha a busca automática ou descreva uma cor e uma posição, como “peça vermelha à direita”. Para seguir um objeto específico, indique-o no monitor. Os pontos da trajetória podem ser corrigidos com keyframes.";
            return new AssistantAnswer("effects","Foco de câmera",Join(facts),guidance,"Editor · Efeito e keyframes do vídeo selecionado");
        }

        static AssistantAnswer Status(AssistantContext c)
        {
            var facts=new List<string>();
            string[] names={"Montagem","Beat Sync","Presets de edição","Ajustes","Efeitos","Legendas","Início","Editor","Editar","Baixar"
            };
            string tool=names.FirstOrDefault(s=>string.Equals(s,c.Tool,StringComparison.OrdinalIgnoreCase));
            if (tool!=null) facts.Add("Área selecionada: "+tool+".");
            if (c.QueueCount>=0) facts.Add("Vídeos na fila: "+c.QueueCount+".");
            if (c.Busy.HasValue) facts.Add(c.Busy.Value ? "O editor indica uma operação em andamento." : "O editor está disponível para uma nova operação.");
            if (facts.Count==0) facts.Add("O estado do editor está indisponível nesta consulta.");
            return new AssistantAnswer("status","Estado do editor",Join(facts),"Use Fila para conferir a situação de cada vídeo.","Editor · Ferramenta, fila e operação atual");
        }
    }
}
