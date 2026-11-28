<p align="center">
  <picture>
    <source media="(prefers-color-scheme: dark)" srcset="media/logo-dark.png">
    <img src="media/logo-light.png" alt="Kairos" width="360">
  </picture>
</p>

<h3 align="center">Replay instantâneo para jogos no Windows.</h3>

<p align="center">
  Aperte uma tecla ou diga sua frase, e os últimos cinco minutos são salvos.<br>
  Grátis, de código aberto, offline e tão leve que você vai esquecer que está ligado.
</p>

<p align="center">
  <a href="https://github.com/BasilForge/Kairos/releases/latest"><img src="https://img.shields.io/badge/Download-Windows%2010%20%7C%2011-F48BA4?style=for-the-badge&logo=windows&logoColor=white" alt="Download for Windows"></a>
  <a href="https://discord.gg/QgqsGEWzaF"><img src="https://img.shields.io/badge/Discord-Join-5865F2?style=for-the-badge&logo=discord&logoColor=white" alt="Discord"></a>
  <img src="https://img.shields.io/badge/license-GPL--2.0-3A3130?style=for-the-badge" alt="License: GPL-2.0">
  <img src="https://img.shields.io/badge/languages-8-3A3130?style=for-the-badge" alt="8 languages">
</p>

<p align="center">
  <a href="../README.md">English</a> ·
  <a href="README.ar.md">العربية</a> ·
  <a href="README.zh-Hans.md">简体中文</a> ·
  <a href="README.ru.md">Русский</a> ·
  <a href="README.es.md">Español</a> ·
  <b>Português (Brasil)</b> ·
  <a href="README.de.md">Deutsch</a> ·
  <a href="README.fr.md">Français</a>
</p>

https://github.com/user-attachments/assets/c7afb475-f4a2-4356-acc5-327935e879e2

## Por que o Kairos

- **Não perca o momento.** O Kairos mantém os últimos 15 segundos a 20 minutos (5 por padrão) no seu disco ou na RAM. Aperte `Alt+F8` e vira um clipe.
- **Salvamento por voz.** Grave uma frase sua, em qualquer idioma, e depois é só dizê-la para salvar um clipe ou capturar a tela. Funciona offline.
- **Leve.** Grava com o codificador de vídeo da sua placa de vídeo e usa pouco o processador. No nosso PC de teste (Core i9-13900K, RTX 4070 Ti), gravar em 1440p60 usou cerca de 12% de um núcleo do processador; no seu PC, depende do jogo e do hardware.
- **Edite na hora.** Corte, mude a velocidade, adicione texto, desenhe, desfoque e crie legendas automáticas no seu próprio PC.
- **Compartilhe com um clique.** Publique no X, no TikTok e no Instagram, ou nos três de uma vez com uma só legenda, ou copie o clipe e cole onde quiser.
- **Privado.** Sem conta e sem telemetria. Seus clipes ficam no seu PC até você compartilhar.

## Capturas de tela

<table>
  <tr>
    <td width="50%"><img src="media/screens/pt-BR/status.webp" alt="Replay instantâneo, gravação e capturas num relance"><p align="center"><sub>Replay instantâneo, gravação e capturas num relance</sub></p></td>
    <td width="50%"><img src="media/screens/pt-BR/library.webp" alt="Todos os seus clipes e capturas, por dia e por jogo"><p align="center"><sub>Todos os seus clipes e capturas, por dia e por jogo</sub></p></td>
  </tr>
  <tr>
    <td width="50%"><img src="media/screens/pt-BR/editor.webp" alt="O editor, com legendas automáticas feitas no seu PC"><p align="center"><sub>O editor, com legendas automáticas feitas no seu PC</sub></p></td>
    <td width="50%"><img src="media/screens/pt-BR/share.webp" alt="Publica no X, TikTok e Instagram por você"><p align="center"><sub>Publica no X, TikTok e Instagram por você</sub></p></td>
  </tr>
  <tr>
    <td width="50%"><img src="media/screens/pt-BR/smart-save.webp" alt="Salvamento por voz: diga sua frase para salvar"><p align="center"><sub>Salvamento por voz: diga sua frase para salvar</sub></p></td>
    <td width="50%"><img src="media/screens/pt-BR/accounts.webp" alt="Entre uma vez; os logins ficam no seu PC"><p align="center"><sub>Entre uma vez; os logins ficam no seu PC</sub></p></td>
  </tr>
</table>

## Download

1. Baixe o **Kairos-Setup.exe** na [versão mais recente](https://github.com/BasilForge/Kairos/releases/latest).
2. Execute e siga as etapas: escolha o idioma e a pasta (sem direitos de administrador), e se quer um atalho na área de trabalho e iniciar o Kairos com o Windows.
3. Jogue e aperte `Alt+F8` quando algo acontecer (dá para trocar a tecla na página **Atalhos**).

O Windows pode avisar sobre um editor desconhecido (o instalador ainda não é assinado): escolha **Mais informações** e depois **Executar assim mesmo**.
As atualizações chegam pelo próprio app e nunca durante uma gravação. Ao desinstalar, seus clipes e configurações são mantidos.

**Requisitos:** Windows 10 (2004 ou mais recente) ou Windows 11, 64 bits. Recomenda-se uma placa de vídeo com codificador de vídeo (NVIDIA, AMD ou Intel).

## Recursos

<details>
<summary>Tudo o que o Kairos faz</summary>

- **Captura:** **Tela cheia** grava o seu jogo em qualquer tela (detectado automaticamente, inclusive esticado e em tela cheia exclusiva) ou, sem jogo, a tela escolhida; **Aplicativos** grava até 5 apps (o que estiver na frente). Até 4K, de 30 a 240 fps. Ative **Gravar só enquanto joga** na página Captura para gravar só durante o jogo.
- **Replay instantâneo:** até 20 minutos, no seu disco (SSD ou HDD) ou na RAM, um clipe rápido ao lado e, se quiser, recomeçar após cada clipe salvo.
- **Qualidade automática:** o Kairos escolhe o codificador, o tamanho, os quadros e a qualidade com que seu PC grava melhor, e baixa um nível sozinho se quadros forem perdidos.
- **Codificação:** AV1, HEVC ou H.264 na NVIDIA (NVENC), AMD (AMF) ou Intel (Quick Sync); se um não iniciar, o próximo grava, até o x264.
- **Áudio:** um mixer com uma linha por fonte (jogo, Discord, música, microfone, qualquer app ou dispositivo), cada uma com seu volume e, se quiser, sua própria faixa.
- **Câmera:** sua webcam ou celular num canto (quadrada ou redonda) ou no topo de uma imagem 9:16, e se quiser salva à parte.
- **Gravação:** inicie, pause e pare com atalhos; uma gravação pausada continua sendo um só arquivo.
- **Capturas de tela** com atalho próprio, salvas ao lado dos clipes.
- **Biblioteca:** clipes e capturas por dia, filtrados por jogo; arraste um clipe direto para o Discord; um limite de tamanho para a pasta; salve no OneDrive, Dropbox ou Google Drive e libere as cópias locais.
- **Editor:** cortar e juntar, velocidade e som por parte (todas as faixas), zoom numa área, textos em várias fontes e estilos, legendas automáticas, desenho, formas, desfoque, filtros e recorte para capturas.
- **Legendas automáticas:** Cada faixa de voz é ouvida separadamente (você, o Discord, o jogo), com Whisper e, para o árabe, Cohere Transcribe Arabic, na sua placa de vídeo. O motor e os modelos são baixados uma vez, depois que você concorda, e podem ser removidos nas Configurações.
- **Compartilhar:** X, TikTok, Instagram ou todos juntos, pela página de cada site; Copiar no tamanho de 20, 50 ou 500 MB do Discord; corte numa faixa de quadros e enquadramento 9:16; as cópias ficam na pasta Shared dos seus clipes.
- **Ajuda:** "Salvar um relatório" na página Status coloca os registros e ajustes num zip na Área de Trabalho, para enviar no Discord.
- **Oito idiomas:** inglês, árabe, chinês, russo, espanhol, português, alemão e francês. A primeira execução segue o idioma do Windows.
- **Discreto:** inicia com o Windows na bandeja, sem pop-ups nem sons, a menos que você os ative.

</details>

## Privacidade

- Sem telemetria, sem análises, sem conta do Kairos.
- O Kairos só se conecta para procurar uma versão nova no GitHub uma vez por dia e baixá-la (dá para desativar), para publicar o que você compartilha pela própria página de cada site e para baixar as legendas automáticas uma vez, depois que você concordar (o motor do GitHub, o modelo do Hugging Face). Enquanto a página de um site está aberta, o Microsoft Edge WebView2 pode verificar os endereços dela com o Microsoft Defender SmartScreen, como o Edge faz. **Enviar para o celular** oferece um clipe só na sua própria rede, num endereço com uma chave de uso único, e para depois de 10 minutos.
- Seus clipes ficam na sua pasta de clipes (só são sincronizados se você escolher uma pasta do OneDrive, Dropbox ou Google Drive), e seus ajustes e registros no seu PC. O salvamento por voz e as legendas automáticas escutam só no seu PC, e a sua frase do salvamento por voz é gravada só nele.
- O replay instantâneo guardado no seu disco é criptografado com uma chave que só a sua conta do Windows consegue abrir.
- Os logins nos sites ficam na pasta do navegador próprio do Kairos no seu PC (Microsoft Edge WebView2, nos dados locais da sua conta do Windows), nunca nos ajustes ou registros do Kairos. Depois que você entra num site com Google, Apple ou Facebook, o Kairos guarda só o login desse site.
- **Salvar um relatório** traz os registros e ajustes do Kairos sem o seu nome de usuário do Windows, títulos de janelas ou os nomes dos seus dispositivos de som e câmera, e nunca logins ou clipes.
- Achou um problema de segurança? Informe em particular: veja [SECURITY.md](../SECURITY.md).

## Perguntas frequentes

**O Kairos é seguro com anti-cheats?**

O Kairos nunca lê nem altera a memória do jogo. Para capturar um jogo em tela cheia (em todos os modos, para que um jogo esticado ou em tela cheia exclusiva nunca fique preto) ele usa o mesmo gancho de captura assinado e compatível com antitrapaça do OBS Studio, que o Riot Vanguard, o Easy Anti-Cheat e o BattlEye permitem. Se um jogo não der imagem pelo gancho, o Kairos grava a tela sozinho, então nenhum clipe fica preto.

**Aparece uma borda amarela durante a gravação?**

No Windows 11, não. No Windows 10, o próprio Windows desenha uma borda amarela em volta do app no modo **Aplicativos** e não deixa os programas escondê-la; **Tela cheia** nunca mostra borda.

**Meus clipes travam acima de 60 fps.**

Um clipe não fica mais suave que sua tela ou seu jogo: gravar a 144 fps numa tela de 60 Hz repete quadros de forma irregular. O Kairos avisa isso abaixo da taxa de quadros, e o **Automático** em Qualidade nunca grava acima da taxa da sua tela. 60 serve para YouTube, X, TikTok e Instagram.

**Algo não funciona. O que eu envio?**

Clique em **Salvar um relatório** na página Status: um zip com os registros e ajustes do Kairos vai para a sua Área de Trabalho. Envie no nosso [Discord](https://discord.gg/QgqsGEWzaF) ou numa issue no GitHub.

## Compilar a partir do código

<details>
<summary>Para desenvolvedores</summary>

O Kairos é um app .NET 10 (WPF e WinForms) que usa a **libobs**, o motor do [OBS Studio](https://obsproject.com), só com os módulos de que precisa, e o FFmpeg para editar e compartilhar.

```powershell
.\tools\get-captions-engine.ps1         # once: the auto captions engine (CrispASR's own build, a checked download)
.\tools\release.ps1                     # the Setup, update files and source zip in releases\ (needs vpk 1.2.161)
dotnet run --project tests\Kairos.Tests # the tests
```

A compilação copia a libobs 32.2.2 de um OBS Studio instalado.

</details>

## Licença

O Kairos é software livre sob a [Licença Pública Geral GNU v2.0 ou posterior](../LICENSE), a mesma licença da libobs. Cada versão inclui seu código-fonte completo. Os componentes de terceiros e suas licenças estão em [THIRD-PARTY-NOTICES.md](../THIRD-PARTY-NOTICES.md).

<sub>*Kairos* (καιρός) significa *o momento certo* em grego.</sub>
