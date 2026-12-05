# Recursos e dependências

O arquivo de instalação obtém os motores FFmpeg/FFprobe e yt-dlp diretamente dos fornecedores. Os binários são executados como processos separados. Este pacote de código-fonte não inclui os binários dos motores.

- **FFmpeg e FFprobe 9.1 essentials (GPLv3).** Build Windows x64 de Gyan Doshi. [Distribuição e configuração](https://www.gyan.dev/ffmpeg/builds/). A versão do código FFmpeg indicada pelo fornecedor é [74e4393595](https://github.com/FFmpeg/FFmpeg/commit/74e4393595).
- **yt-dlp 2026.11.23.** Projeto sob Unlicense. O executável agregado do Windows inclui componentes sob GPLv3+ e licenças próprias. [Release oficial com fontes e checksums](https://github.com/yt-dlp/yt-dlp/releases/tag/2026.11.23).
- **whisper.cpp 1.8.7, Whisper small multilíngue q5_1 e Silero VAD 6.2.** Componentes e pesos sob MIT. O setup contém os arquivos para transcrição local. As fontes, os avisos e os hashes estão registrados em `licencas/legendas`.
- **Animação do armazenamento.** Simulação do projeto com textura derivada de *Fire آتش 08.ogv*, de Mostafa Meraji, publicada sob CC0 1.0. [Filmagem e licença](https://commons.wikimedia.org/wiki/File:Fire_%D8%A2%D8%AA%D8%B4_08.ogv).
- **Microsoft Visual C++ x64.** A transcrição pode solicitar o componente, disponível [no site oficial da Microsoft](https://learn.microsoft.com/cpp/windows/latest-supported-vc-redist). Instale-o quando o aplicativo solicitar.
