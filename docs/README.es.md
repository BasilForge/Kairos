<p align="center">
  <picture>
    <source media="(prefers-color-scheme: dark)" srcset="media/logo-dark.png">
    <img src="media/logo-light.png" alt="Kairos" width="360">
  </picture>
</p>

<h3 align="center">Repetición instantánea para juegos de Windows.</h3>

<p align="center">
  Pulsa una tecla o di tu frase, y se guardan los últimos cinco minutos.<br>
  Gratis, de código abierto, sin conexión y tan ligero que olvidarás que está activo.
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
  <b>Español</b> ·
  <a href="README.pt-BR.md">Português (Brasil)</a> ·
  <a href="README.de.md">Deutsch</a> ·
  <a href="README.fr.md">Français</a>
</p>

https://github.com/user-attachments/assets/c7afb475-f4a2-4356-acc5-327935e879e2

## ¿Por qué Kairos?

- **No te pierdas el momento.** Kairos guarda los últimos 15 segundos a 20 minutos (5 por defecto) en tu disco o en la RAM. Pulsa `Alt+F8` y se convierte en un clip.
- **Guardado por voz.** Graba una frase propia, en cualquier idioma, y luego solo dila para guardar un clip o hacer una captura. Funciona sin conexión.
- **Ligero.** Graba con el codificador de vídeo de tu tarjeta gráfica y apenas necesita procesador. En nuestro PC de prueba (Core i9-13900K, RTX 4070 Ti), grabar a 1440p60 usó cerca del 12 % de un núcleo del procesador; lo que use en tu PC depende de tu juego y de tu equipo.
- **Edita al momento.** Recorta, cambia la velocidad, añade texto, dibuja, difumina y crea subtítulos automáticos en tu propio PC.
- **Comparte con un clic.** Publica en X, TikTok e Instagram, o en los tres a la vez con un solo texto, o copia el clip y pégalo donde quieras.
- **Privado.** Sin cuenta y sin telemetría. Tus clips se quedan en tu PC hasta que los compartes.

## Capturas

<table>
  <tr>
    <td width="50%"><img src="media/screens/es/status.webp" alt="Repetición instantánea, grabación y capturas de un vistazo"><p align="center"><sub>Repetición instantánea, grabación y capturas de un vistazo</sub></p></td>
    <td width="50%"><img src="media/screens/es/library.webp" alt="Todos tus clips y capturas, por día y por juego"><p align="center"><sub>Todos tus clips y capturas, por día y por juego</sub></p></td>
  </tr>
  <tr>
    <td width="50%"><img src="media/screens/es/editor.webp" alt="El editor, con subtítulos automáticos creados en tu PC"><p align="center"><sub>El editor, con subtítulos automáticos creados en tu PC</sub></p></td>
    <td width="50%"><img src="media/screens/es/share.webp" alt="Publica en X, TikTok e Instagram por ti"><p align="center"><sub>Publica en X, TikTok e Instagram por ti</sub></p></td>
  </tr>
  <tr>
    <td width="50%"><img src="media/screens/es/smart-save.webp" alt="Guardado por voz: di tu frase para guardar"><p align="center"><sub>Guardado por voz: di tu frase para guardar</sub></p></td>
    <td width="50%"><img src="media/screens/es/accounts.webp" alt="Inicia sesión una vez; las sesiones se quedan en tu PC"><p align="center"><sub>Inicia sesión una vez; las sesiones se quedan en tu PC</sub></p></td>
  </tr>
</table>

## Descarga

1. Descarga **Kairos-Setup.exe** desde la [última versión](https://github.com/BasilForge/Kairos/releases/latest).
2. Ejecútalo y sigue los pasos: elige el idioma y la carpeta (sin permisos de administrador), y si quieres un acceso directo en el escritorio y que Kairos se inicie con Windows.
3. Juega y pulsa `Alt+F8` cuando pase algo (puedes cambiar la tecla en la página **Atajos**).

Windows puede avisar de un editor desconocido (el instalador aún no está firmado): elige **Más información** y luego **Ejecutar de todas formas**.
Las actualizaciones llegan desde la propia app y nunca durante una grabación. Al desinstalar se conservan tus clips y tu configuración.

**Requisitos:** Windows 10 (2004 o posterior) o Windows 11, de 64 bits. Se recomienda una tarjeta gráfica con codificador de vídeo (NVIDIA, AMD o Intel).

## Funciones

<details>
<summary>Todo lo que hace Kairos</summary>

- **Captura:** **Pantalla completa** graba tu juego en cualquier pantalla (detectado automáticamente, también estirado y en pantalla completa exclusiva) y, si no, la pantalla que elijas; **Aplicaciones** graba hasta 5 aplicaciones (la que está delante). Hasta 4K de 30 a 240 fps. Activa **Grabar solo mientras juegas** en la página Captura y solo grabará durante el juego.
- **Repetición instantánea:** hasta 20 minutos, en tu disco (SSD o HDD) o en la RAM, un clip rápido al lado y, si quieres, empezar de cero tras cada guardado.
- **Calidad automática:** Kairos elige el codificador, el tamaño, los fotogramas y la calidad con los que mejor graba tu PC, y baja un paso por sí solo si se pierden fotogramas.
- **Codificación:** AV1, HEVC o H.264 en NVIDIA (NVENC), AMD (AMF) o Intel (Quick Sync); si uno no arranca, graba el siguiente, hasta x264.
- **Audio:** un mezclador con una fila por fuente (juego, Discord, música, micrófono, cualquier aplicación o dispositivo), cada una con su volumen y, si quieres, su propia pista.
- **Cámara:** tu webcam o móvil en una esquina (cuadrada o redonda) o arriba de una imagen 9:16, y si quieres guardada aparte.
- **Grabación:** inicia, pausa y detén con atajos; una grabación pausada sigue siendo un solo archivo.
- **Capturas** con su propio atajo, guardadas junto a tus clips.
- **Biblioteca:** clips y capturas por día, filtrados por juego; arrastra un clip directo a Discord; un límite de tamaño para la carpeta; guarda en OneDrive, Dropbox o Google Drive y libera las copias locales.
- **Editor:** cortar y unir, velocidad y sonido por parte (todas las pistas), zoom a una zona, textos con muchas fuentes y estilos, subtítulos automáticos, dibujo, formas, desenfoque, filtros y recorte para capturas.
- **Subtítulos automáticos:** Cada pista de voz se escucha por separado (tú, Discord, el juego), con Whisper y, para el árabe, Cohere Transcribe Arabic, en tu tarjeta gráfica. El motor y los modelos se descargan una vez, después de que aceptes, y se pueden quitar en Configuración.
- **Compartir:** X, TikTok, Instagram o todos a la vez, desde la propia página de cada sitio; Copiar ajustado a los 20, 50 o 500 MB de Discord; recorte sobre una tira de fotogramas y encuadre 9:16; las copias se guardan en la carpeta Shared de tus clips.
- **Ayuda:** «Guardar un informe» en la página Estado deja los registros y ajustes en un zip en tu escritorio, para enviarlo por Discord.
- **Ocho idiomas:** inglés, árabe, chino, ruso, español, portugués, alemán y francés. La primera vez sigue el idioma de Windows.
- **Silencioso:** se inicia con Windows en la bandeja, sin ventanas emergentes ni sonidos salvo que los actives.

</details>

## Privacidad

- Sin telemetría, sin analíticas, sin cuenta de Kairos.
- Kairos solo se conecta para buscar una versión nueva en GitHub una vez al día y descargarla (puedes desactivarlo), para publicar lo que compartes a través de la propia página de cada sitio y para descargar una vez los subtítulos automáticos, después de que aceptes (el motor desde GitHub, el modelo desde Hugging Face). Mientras la página de un sitio está abierta, Microsoft Edge WebView2 puede comprobar sus direcciones con Microsoft Defender SmartScreen, como hace Edge. **Enviar al móvil** ofrece un clip solo en tu propia red, en una dirección con una clave de un solo uso, y se detiene a los 10 minutos.
- Tus clips se quedan en tu carpeta de clips (solo se sincronizan si eliges una carpeta de OneDrive, Dropbox o Google Drive), y tus ajustes y registros en tu PC. El guardado por voz y los subtítulos automáticos escuchan solo en tu PC, y tu frase de guardado por voz se graba solo ahí.
- La repetición instantánea que se guarda en tu disco está cifrada con una clave que solo tu cuenta de Windows puede abrir.
- Las sesiones de los sitios se quedan en la carpeta del navegador propio de Kairos en tu PC (Microsoft Edge WebView2, en los datos locales de tu cuenta de Windows), nunca en los ajustes ni en los registros de Kairos. Después de entrar en un sitio con Google, Apple o Facebook, Kairos conserva solo la sesión de ese sitio.
- **Guardar un informe** incluye los registros y ajustes de Kairos sin tu nombre de usuario de Windows, los títulos de las ventanas ni los nombres de tus dispositivos de sonido y cámara, y nunca sesiones ni clips.
- ¿Encontraste un problema de seguridad? Infórmalo en privado: consulta [SECURITY.md](../SECURITY.md).

## Preguntas frecuentes

**¿Kairos es seguro con los antitrampas?**

Kairos nunca lee ni cambia la memoria del juego. Para capturar un juego a pantalla completa (en todos los modos, para que uno estirado o en pantalla completa exclusiva nunca salga negro) usa el mismo gancho de captura firmado y compatible con antitrampas que OBS Studio, que Riot Vanguard, Easy Anti-Cheat y BattlEye permiten. Si un juego no da imagen con el gancho, Kairos graba la pantalla por sí solo, así que ningún clip sale negro.

**¿Aparece un borde amarillo al grabar?**

En Windows 11, no. En Windows 10, el propio Windows dibuja un borde amarillo alrededor de la aplicación en el modo **Aplicaciones** y no deja que los programas lo oculten; **Pantalla completa** nunca lo muestra.

**Mis clips van a tirones por encima de 60 fps.**

Un clip no puede ser más fluido que tu pantalla o tu juego: grabar a 144 fps en una pantalla de 60 Hz repite fotogramas de forma desigual. Kairos lo avisa bajo la tasa de fotogramas, y **Automático** en Calidad nunca graba por encima de la frecuencia de tu pantalla. 60 va bien para YouTube, X, TikTok e Instagram.

**Algo no funciona. ¿Qué envío?**

Pulsa **Guardar un informe** en la página Estado: en tu escritorio aparece un zip con los registros y ajustes de Kairos. Envíalo en nuestro [Discord](https://discord.gg/QgqsGEWzaF) o en un issue de GitHub.

## Compilar desde el código

<details>
<summary>Para desarrolladores</summary>

Kairos es una app de .NET 10 (WPF y WinForms) que integra **libobs**, el motor de [OBS Studio](https://obsproject.com), solo con los módulos que necesita, y usa FFmpeg para editar y compartir.

```powershell
.\tools\get-captions-engine.ps1         # once: the auto captions engine (CrispASR's own build, a checked download)
.\tools\release.ps1                     # the Setup, update files and source zip in releases\ (needs vpk 1.2.161)
dotnet run --project tests\Kairos.Tests # the tests
```

La compilación copia libobs 32.2.2 desde un OBS Studio instalado.

</details>

## Licencia

Kairos es software libre bajo la [Licencia Pública General de GNU v2.0 o posterior](../LICENSE), la misma licencia que libobs. Cada versión incluye su código fuente completo. Los componentes de terceros y sus licencias están en [THIRD-PARTY-NOTICES.md](../THIRD-PARTY-NOTICES.md).

<sub>*Kairos* (καιρός) significa *el momento oportuno* en griego.</sub>
