using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using Polyline = System.Windows.Shapes.Polyline;
using System.Windows.Threading;

namespace Amk
{
    internal sealed partial class Studio
    {
        HealthWindow healthWindow;
        void ShowHealthWindow()
        {
            if (healthWindow != null) { healthWindow.Activate(); return; }
            healthWindow = new HealthWindow(false, Library.Data, Settings.Folder) { Owner = Window };
            healthWindow.Closed += delegate { healthWindow = null; };
            healthWindow.Show();
        }
    }

    internal sealed class HealthWindow : Window
    {
        readonly string data, export;
        readonly bool safe;
        readonly StackPanel body = new StackPanel { Margin = new Thickness(20,15,20,16) };
        readonly TextBlock results = new TextBlock(), metrics = new TextBlock();
        readonly TextBlock recentIssues = new TextBlock();
        int issueRequest;
        readonly Button run, restore;
        readonly DispatcherTimer refresh = new DispatcherTimer();
        readonly Queue<double?> cpuHistory = new Queue<double?>();
        readonly Canvas chart = new Canvas { Height=34, ClipToBounds=true };
        bool checking, closed;
        internal bool TemporaryRequested { get; private set; }
        internal bool OpenNormally { get; private set; }

        internal HealthWindow(bool emergency, string dataFolder,string exportFolder)
        {
            safe=emergency; data=dataFolder; export=exportFolder;
            NameScope.SetNameScope(this,new NameScope());
            Title=safe ? "AMK · Modo seguro" : "Autodiagnóstico e desempenho";
            Width=Math.Min(590,SystemParameters.WorkArea.Width); Height=Math.Min(670,SystemParameters.WorkArea.Height);
            MinWidth=360; MinHeight=310; Background=ColorBrush(24,24,29); Foreground=ColorBrush(244,243,246);
            FontFamily=new FontFamily("Segoe UI"); FontSize=13;
            WindowStartupLocation=safe ? WindowStartupLocation.CenterScreen : WindowStartupLocation.CenterOwner;
            Content=new ScrollViewer { Content=body, VerticalScrollBarVisibility=ScrollBarVisibility.Auto };
            App.DarkTitle(this);
            Heading(Title, 21);
            if (safe) Paragraph("Verifique o motor e as preferências. Para voltar a editar, você pode usar um perfil temporário ou restaurar uma cópia anterior.");
            var actions=new WrapPanel(); body.Children.Add(actions);
            run=ButtonFor(actions,"HealthRun","Verificar agora",async delegate { await Inspect(); });
            if (safe)
            {
                restore=ButtonFor(actions,"HealthRestore","Restaurar cópia anterior",delegate { Restore(); });
                restore.IsEnabled=HealthInspection.CanRestore(data);
                ButtonFor(actions,"SafeTemporary","Abrir com perfil temporário",delegate { TemporaryRequested=true; Close(); });
                ButtonFor(actions,"SafeNormal","Abrir normalmente",delegate {
                    string profile=Path.Combine(data,"biblioteca.json");
                    if (File.Exists(profile) && !HealthInspection.ValidProfile(profile))
                    { results.Text="As preferências atuais são inválidas. Restaure uma cópia ou abra com perfil temporário."; return; }
                    OpenNormally=true; Close();
                });
            }
            results.Text="A verificação testa os componentes locais, as preferências e o espaço em disco.";
            AddOutput(results,"HealthResults");
            if (!safe)
            {
                Heading("Desempenho",16);
                AddOutput(metrics,"HealthMetrics"); body.Children.Add(chart);
                AutomationProperties.SetName(chart,"Histórico recente de CPU do AMK, em porcentagem");
                Heading("Ocorrências recentes",16);
                recentIssues.Text="Consultando os registros locais…";
                AddOutput(recentIssues,"HealthRecentIssues");
                AutomationProperties.SetName(recentIssues,"Até cinco ocorrências recentes");
                Loaded+=async delegate { await ShowRecentIssues(); };
                Heading("Recuperação",16);
                Paragraph("Com o editor fechado, abra AMK Modo Seguro.cmd na pasta do programa para testar o motor ou recuperar as preferências.");
                refresh.Interval=TimeSpan.FromSeconds(2);
                refresh.Tick+=delegate { DrawMetrics(); };
                Loaded+=delegate { DrawMetrics(); refresh.Start(); };
            }
            var closeLine=new WrapPanel { HorizontalAlignment=HorizontalAlignment.Right }; body.Children.Add(closeLine);
            ButtonFor(closeLine,safe ? "SafeClose":"HealthClose","Fechar",delegate { Close(); });
            KeyDown+=(s,e)=> { if (e.Key==System.Windows.Input.Key.Escape) { e.Handled=true; Close(); } };
            Closed+=delegate { closed=true; refresh.Stop(); };
        }

        static SolidColorBrush ColorBrush(byte red,byte green,byte blue) { return new SolidColorBrush(Color.FromRgb(red,green,blue)); }
        void Heading(string text,double size) { body.Children.Add(new TextBlock { Text=text,FontSize=size,FontWeight=FontWeights.SemiBold,Margin=new Thickness(0,8,0,6) }); }
        void Paragraph(string text) { body.Children.Add(new TextBlock { Text=text,TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,3,0,8) }); }
        void AddOutput(TextBlock target,string id)
        {
            target.Name=id; AutomationProperties.SetAutomationId(target,id); RegisterName(id,target);
            target.TextWrapping=TextWrapping.Wrap; target.Margin=new Thickness(0,6,0,10); body.Children.Add(target);
        }
        Button ButtonFor(Panel panel,string id,string label,RoutedEventHandler click)
        {
            var button=new Button { Name=id,Content=label,Padding=new Thickness(9,5,9,5),Margin=new Thickness(0,4,6,4) };
            AutomationProperties.SetAutomationId(button,id); RegisterName(id,button);
            button.Click+=click; panel.Children.Add(button); return button;
        }

        async Task Inspect()
        {
            if (checking) return;
            checking=true; run.IsEnabled=false; results.Text="Verificando…";
            try
            {
                var findings=await Task.Run(()=>HealthInspection.Run(Media.Motor,data,export));
                if (!closed)
                {
                    results.Text=string.Join("\n",findings.Select(f=>f.State.ToUpperInvariant()+"   "+f.Text));
                    if (restore!=null) restore.IsEnabled=HealthInspection.CanRestore(data);
                }
            }
            catch(Exception ex) { Diagnostics.Failure("diagnostics","inspect",ex); if (!closed) results.Text="A verificação foi interrompida. Consulte o diagnóstico local."; }
            finally { checking=false; if (!closed) run.IsEnabled=true; }
            if (!safe && !closed) await ShowRecentIssues();
        }

        async Task ShowRecentIssues()
        {
            int request=++issueRequest;
            string text;
            try { text=await Task.Run(()=>DescribeIssues(Diagnostics.Issues())); }
            catch (IOException) { text="Os registros locais estão indisponíveis."; }
            catch (UnauthorizedAccessException) { text="O Windows não permitiu ler os registros locais."; }
            if (!closed && issueRequest==request) recentIssues.Text=text;
        }

        internal static string DescribeIssues(IEnumerable<DiagnosticIssue> issues)
        {
            var rows=new List<string>();
            foreach(var issue in issues.OrderByDescending(i=>i.LastUtc,StringComparer.Ordinal).Take(5))
            {
                DateTimeOffset at;
                string when=DateTimeOffset.TryParse(issue.LastUtc,CultureInfo.InvariantCulture,
                    DateTimeStyles.AssumeUniversal,out at) ? at.ToLocalTime().ToString("dd/MM HH:mm",CultureInfo.InvariantCulture)+"  ·  " : "";
                string repeat=issue.Count>1 ? " ("+issue.Count+" ocorrências)" : "";
                rows.Add(when+IssueTitle(issue)+repeat);
            }
            return rows.Count==0 ? "Nenhuma ocorrência registrada." : string.Join(Environment.NewLine,rows);
        }

        static string IssueTitle(DiagnosticIssue issue)
        {
            switch(issue.Code)
            {
                case "ui_stalled": return "A janela demorou a responder";
                case "ui_recovered": return "A janela voltou a responder";
                case "unexpected_exit": return "O programa foi encerrado inesperadamente";
                case "render_interrupted": return "A preparação do vídeo foi interrompida";
                case "ffmpeg_stalled": return "O motor de mídia pode ter parado de avançar";
                case "memory_pressure": return "Memória física do computador em uso elevado";
                case "memory": return "Memória insuficiente para concluir a operação";
                case "disk_full": return "Espaço insuficiente no disco";
                case "access_denied": return "O Windows negou acesso a um recurso";
                case "not_found": case "dependency_missing": return "Um arquivo ou componente não foi encontrado";
                case "moov_missing": case "truncated": case "invalid_media": case "decoder": return "Falha na leitura da mídia";
                case "unknown_encoder": case "unknown_decoder": case "unsupported": return "Formato de mídia sem suporte";
                case "hardware": return "A aceleração de vídeo ficou indisponível";
                case "user_report": return "Relato registrado pelo usuário";
                case "cancelled": return "Operação cancelada";
            }
            switch(issue.Module)
            {
                case "settings": return "Falha ao usar as preferências";
                case "render": case "export": case "montage": return "Falha ao preparar ou salvar o vídeo";
                case "beat-sync": return "Falha ao sincronizar o vídeo e a música";
                case "downloads": return "Falha no download de mídia";
                case "playback": return "Falha ao reproduzir a mídia";
                case "effects": return "Falha ao analisar o efeito de câmera";
                case "library": return "Falha ao acessar a biblioteca";
                case "dependencies": return "Falha em um componente do programa";
                default: return "Falha registrada no programa";
            }
        }

        void Restore()
        {
            if (MessageBox.Show(this,"Substituir as preferências pela cópia anterior? O arquivo atual será preservado na pasta Dados.",
                Title,MessageBoxButton.YesNo,MessageBoxImage.Question,MessageBoxResult.No)!=MessageBoxResult.Yes) return;
            try
            {
                var saved=HealthInspection.RestoreBackup(data);
                results.Text="Preferências restauradas."+(saved==null ? "" : " Arquivo anterior preservado em "+Path.GetFileName(saved)+".");
            }
            catch (Exception ex) { Diagnostics.Failure("settings","restore",ex); results.Text="Falha ao restaurar a cópia anterior. Você pode abrir com perfil temporário."; }
        }

        static double? Number(IDictionary<string,object> sample,string key)
        {
            object value;
            if (!sample.TryGetValue(key,out value) || value==null) return null;
            return Convert.ToDouble(value,CultureInfo.InvariantCulture);
        }
        static string Measure(IDictionary<string,object> sample,string key,string unit,double divisor=1)
        {
            var n=Number(sample,key);
            return n.HasValue ? (n.Value/divisor).ToString("0.#",CultureInfo.GetCultureInfo("pt-BR"))+unit : "indisponível";
        }
        static string Value(IDictionary<string,object> sample,string key)
        {
            object raw;
            return sample.TryGetValue(key,out raw) && raw!=null ? raw.ToString() : "indisponível";
        }
        static string ProcessState(string value)
        {
            switch (value)
            {
                case "idle": return "em espera";
                case "running": return "em execução";
                case "progressing": return "com progresso";
                case "busy-without-progress": return "ativo, sem novo avanço informado";
                case "suspected-stall": return "possível interrupção do progresso";
                case "completed": return "concluído";
                case "cancelled": return "cancelado";
                case "failed": return "falhou";
                default: return "indisponível";
            }
        }
        void DrawMetrics()
        {
            var sample=StudioMetrics.Snapshot();
            metrics.Text="AMK e processos de mídia  ·  CPU "+Measure(sample,"cpuPct","%")+"  ·  RAM "+Measure(sample,"ramBytes"," MiB",1048576)+
                "\nPicos da sessão  ·  CPU "+Measure(sample,"peakCpuPct","%")+"  ·  RAM "+Measure(sample,"peakRamBytes"," MiB",1048576)+
                "\nMemória física do PC "+Measure(sample,"systemMemoryPct","%")+(Value(sample,"highMemoryPressure")=="True" ? "  ·  Pressão alta (90% ou mais em uso)" : "")+
                "\nGPU "+Measure(sample,"gpuPct","%")+"  ·  VRAM "+Measure(sample,"vramBytes"," MiB",1048576)+
                "\nGPU de vídeo  ·  Codificação "+Measure(sample,"gpuEncodePct","%")+"  ·  Decodificação "+Measure(sample,"gpuDecodePct","%")+
                "\nFila "+Value(sample,"queued")+"  ·  Motor "+ProcessState(Value(sample,"progressState"))+
                "\nCodificador "+Value(sample,"encoder")+"  ·  Tempo "+Measure(sample,"renderSeconds"," s")+"  ·  Velocidade "+Measure(sample,"renderSpeed","×")+
                "\nMonitor de resposta da interface  ·  "+(SessionWatchdog.Available ? "ativo" : "indisponível");
            cpuHistory.Enqueue(Number(sample,"cpuPct")); if(cpuHistory.Count>60) cpuHistory.Dequeue();
            chart.Children.Clear();
            double width=Math.Max(1,chart.ActualWidth),step=width/59d;
            Polyline line=null; int index=60-cpuHistory.Count;
            foreach(var n in cpuHistory)
            {
                if(!n.HasValue) line=null;
                else
                {
                    if(line==null) { line=new Polyline { Stroke=ColorBrush(235,106,132),StrokeThickness=1.5 }; chart.Children.Add(line); }
                    line.Points.Add(new Point(index*step,chart.Height*(1-Math.Max(0,Math.Min(100,n.Value))/100)));
                }
                index++;
            }
        }
    }
}
