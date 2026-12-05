# HALO CUT

HALO CUT, antes chamado AMK Video Studio, é um editor de vídeo gratuito e de código aberto para Windows x64. É um projeto amador de ZENKAISHIN, desenvolvido com apoio de IA e muito trabalho do desenvolvedor na implementação, nos testes e no refinamento do editor.

## Instalar a beta

Baixe [HALO-CUT-Setup-1.11.1.1-Windows-x64.exe](https://github.com/zenkaishindev/halo-cut/releases/download/v1.11.1.1-beta/HALO-CUT-Setup-1.11.1.1-Windows-x64.exe) na [release 1.11.1.1 Beta](https://github.com/zenkaishindev/halo-cut/releases/tag/v1.11.1.1-beta). Abra o setup e siga as instruções em português. A instalação precisa de internet para baixar os motores de mídia. Ao terminar, abra **HALO CUT** pelo menu Iniciar. O [guia rápido](LEIA-ME.txt) mostra como montar e exportar seu primeiro vídeo.

## O que mudou na 1.11.1.1

- **Instalador Windows** com atalhos, desinstalador e verificação de integridade dos motores de mídia.
- **Primeira abertura revisada** com aviso beta antes do tutorial. O guia acompanha o botão **Novo projeto** e pode ser pulado.
- **Reclame Aqui por e-mail** abre um rascunho para o desenvolvedor. Revise o texto e confirme o envio no seu aplicativo de e-mail.

## O que o editor faz

- **Montagem** com linha do tempo, aparo, divisão na agulha e transições. Confira o resultado no monitor antes de exportar.
- **Beat Sync** analisa a música e tenta alinhar os cortes ao ritmo em edições de 10 segundos.
- **Baixar** lista os formatos que a fonte disponibiliza. Para extrair áudio, use MP3 ou WAV quando oferecidos. Importe o resultado para a edição ou para o Beat Sync e use mídias que você tem autorização para baixar.
- **Legendas locais e REAPER** ajudam a preparar as legendas e a encontrar os controles do editor.

## Compilar e contribuir

No Windows x64 com .NET Framework 4.8 ou superior, abra o PowerShell na raiz e execute `.\build.ps1`. O executável é gerado em `build\AMK Beat Sync.exe`. Para editar e exportar com essa compilação, copie a pasta `motor` da instalação pública para junto do executável. Os motores e os recursos de terceiros têm licenças próprias. Veja [TERCEIROS.md](TERCEIROS.md).

O código do HALO CUT está sob a [licença MIT](LICENSE). Use [Issues](https://github.com/zenkaishindev/halo-cut/issues) para contar o que funcionou, sugerir uma melhoria ou relatar falhas. Para um problema, informe a versão do Windows, a versão do HALO CUT e os passos para reproduzir.

## Apoie o HALO CUT

Se quiser ajudar a manter o projeto, você pode contribuir com qualquer valor pelo Pix. **Chave Pix** `47991010155`.
