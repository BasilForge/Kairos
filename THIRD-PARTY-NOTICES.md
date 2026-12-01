# Third-party notices

Kairos's own source code is licensed under the GNU General Public License, version 2 or (at your option) any later version. See [LICENSE](LICENSE).

Release builds include the following components, copied unmodified from OBS Studio 32.2.2 (<https://github.com/obsproject/obs-studio>).

| Component | Files | License | Source |
|---|---|---|---|
| libobs and its graphics backends | `obs.dll`, `libobs-d3d11.dll`, `libobs-winrt.dll`, `w32-pthreads.dll`, `data/libobs` | GPL-2.0-or-later | obs-studio repository, tag 32.2.2 |
| OBS plugins | `win-capture`, `win-wasapi`, `obs-nvenc`, `obs-ffmpeg`, `obs-qsv11`, `obs-x264`, `win-dshow` (cameras; OBS's virtual camera files are left out), `obs-filters` (the round camera's mask) | GPL-2.0-or-later | obs-studio repository, tag 32.2.2 |
| OBS helper programs | `obs-ffmpeg-mux.exe`, `obs-nvenc-test.exe`, `obs-amf-test.exe`, `obs-qsv-test.exe` | GPL-2.0-or-later | obs-studio repository, tag 32.2.2 |
| FFmpeg libraries | `avcodec`, `avformat`, `avutil`, `avfilter`, `avdevice`, `swscale`, `swresample` | LGPL-2.1-or-later, GPL in this build | <https://ffmpeg.org> (OBS dependency build) |
| x264 | `libx264-*.dll` | GPL-2.0-or-later | <https://www.videolan.org/developers/x264.html> |
| zlib | `zlib.dll` | zlib License | <https://zlib.net> |
| libcurl | `libcurl.dll` | curl License (MIT-style) | <https://curl.se> |
| SRT, librist | `srt.dll`, `librist.dll` | MPL-2.0, BSD-2-Clause | OBS dependency build |
| NVIDIA Video Codec SDK headers | compiled into `obs-nvenc` | MIT | NVIDIA |
| AMD AMF headers | compiled into `obs-ffmpeg` | MIT | AMD GPUOpen |
| Intel oneVPL / VPL | compiled into `obs-qsv11` | MIT | Intel |

Smart Save (voice-triggered saving) uses these components, unmodified:

| Component | Files | License | Source |
|---|---|---|---|
| ONNX Runtime 1.30.0 | `onnxruntime.dll`, `onnxruntime_providers_shared.dll`, `Microsoft.ML.OnnxRuntime.dll` | MIT | <https://github.com/microsoft/onnxruntime> |
| openWakeWord feature models | `models/melspectrogram.onnx`, `models/embedding_model.onnx` | Apache-2.0; the embedding model is a re-implementation of Google's `speech_embedding` TF Hub module (Apache-2.0) | <https://github.com/dscripka/openWakeWord>, release v0.5.1 |
| Silero VAD | `models/silero_vad.onnx` | MIT | <https://github.com/snakers4/silero-vad> (as packaged in openWakeWord v0.5.1) |

Their license texts ship in the `licenses` folder: `ONNX-Runtime-LICENSE.txt` and `ONNX-Runtime-ThirdPartyNotices.txt` (Copyright (c) Microsoft Corporation), `Apache-2.0.txt` (openWakeWord and Google speech_embedding) and `Silero-VAD-LICENSE.txt` (Copyright (c) 2020-present Silero Team).

Sharing (converting a clip for X, TikTok, Instagram or the clipboard) uses the FFmpeg libraries listed above through:

| Component | Files | License | Source |
|---|---|---|---|
| FFmpeg.AutoGen 8.1.0 | `FFmpeg.AutoGen.dll` | MIT | <https://github.com/Ruslan-B/FFmpeg.AutoGen> |
| Microsoft WebView2 SDK 1.0.4258.31 | `Microsoft.Web.WebView2.Core.dll`, `Microsoft.Web.WebView2.Wpf.dll`, `Microsoft.Web.WebView2.WinForms.dll`, `WebView2Loader.dll` | BSD-3-Clause (Microsoft) | <https://www.nuget.org/packages/Microsoft.Web.WebView2> |

Their license texts ship as `licenses/FFmpeg.AutoGen-LICENSE.txt` (Copyright (c) 2025 Ruslan Balanukhin), `licenses/WebView2-SDK-LICENSE.txt` and `licenses/WebView2-SDK-NOTICE.txt` (Copyright (C) Microsoft Corporation). X, TikTok and Instagram open in Kairos's own window on the Edge WebView2 runtime that comes with Windows (not redistributed). Kairos posts the prepared file and caption through each site's own page when the user presses "Post to …" in Kairos; it uses no service API, and sign-ins stay on the PC (`%LOCALAPPDATA%\Kairos\WebView`) until the user signs out in the share panel.

Auto captions in the editor use:

| Component | Files | License | Source |
|---|---|---|---|
| CrispASR 0.8.55 (built on whisper.cpp) and ggml, its own Windows build with the Vulkan backend | `crispasr.dll`, `ggml.dll`, `ggml-base.dll`, `ggml-cpu.dll`, `ggml-vulkan.dll`, with its `LICENSE` and `THIRD_PARTY_NOTICES.txt` beside them: not in the installer; downloaded on first use with the model, after the user agrees, into `%LOCALAPPDATA%\Kairos\captions\runtime` | MIT | <https://github.com/CrispStrobe/CrispASR>, tag v0.8.55 (its release file `crispasr-windows-x86_64-vulkan.zip`, unmodified; fetched and checked by `tools/get-captions-engine.ps1`) |
| Whisper large-v3-turbo model, quantized (`ggml-large-v3-turbo-q5_0.bin`) | not shipped: downloaded on first use, after the user agrees, into `%LOCALAPPDATA%\Kairos\captions\model` | MIT (OpenAI Whisper) | <https://huggingface.co/ggerganov/whisper.cpp>, revision `5359861c739e955e79d9a303bcbc70fb988958b1` (checked by its SHA-256) |
| Cohere Transcribe Arabic 07-2026 model, quantized (`cohere-transcribe-arabic-q8_0.gguf`) | not shipped: downloaded only when Arabic may be spoken (it is the chosen caption language, or Kairos is in Arabic), after the user agrees, into `%LOCALAPPDATA%\Kairos\captions\model` | Apache-2.0 (Cohere) | <https://huggingface.co/cstr/cohere-transcribe-arabic-07-2026-GGUF>, revision `dfd6d279cd26c4a8862e5af601976e5c552e709e` (checked by its SHA-256), a GGUF conversion of Cohere's model |

The Apache License 2.0 text ships as `licenses/Apache-2.0.txt`. CrispASR's license text ships as `licenses/CrispASR-MIT.txt` (Copyright (c) 2023-2026 The ggml authors; Copyright (c) 2020-present Silero Team). The notices of what CrispASR itself is built on are in its `THIRD_PARTY_NOTICES.txt`, downloaded with it.

The editor's text tool ships these fonts, unmodified, from Google Fonts (<https://github.com/google/fonts>, `ofl` folder, and <https://fonts.google.com> for the static Montserrat, Oswald and Russo One files), in `fonts`:

| Font | File | License | Copyright |
|---|---|---|---|
| Almarai | `Almarai-ExtraBold.ttf` | SIL Open Font License 1.1 | Copyright 2019 The Almarai Project Authors |
| Lalezar | `Lalezar-Regular.ttf` | SIL Open Font License 1.1 | Copyright 2015 The Lalezar Project Authors |
| Rakkas | `Rakkas-Regular.ttf` | SIL Open Font License 1.1 | Copyright 2016 Zeynep Akay |
| Aref Ruqaa | `ArefRuqaa-Bold.ttf` | SIL Open Font License 1.1 | Copyright 2015-2020 The Aref Ruqaa Project Authors |
| Cairo | `Cairo-Bold.ttf` | SIL Open Font License 1.1 | Copyright 2009 The Cairo Project Authors |
| Tajawal | `Tajawal-Bold.ttf` | SIL Open Font License 1.1 | Copyright 2018 Boutros International |
| Changa | `Changa-SemiBold.ttf` | SIL Open Font License 1.1 | Copyright 2018 The Changa Project Authors |
| Reem Kufi | `ReemKufi-Regular.ttf` | SIL Open Font License 1.1 | Copyright 2015-2022 The Reem Kufi Project Authors |
| Lemonada | `Lemonada-SemiBold.ttf` | SIL Open Font License 1.1 | Copyright 2011 The Lemonada Project Authors |
| Montserrat | `Montserrat-ExtraBold.ttf` | SIL Open Font License 1.1 | Copyright 2024 The Montserrat.Git Project Authors |
| Oswald | `Oswald-Bold.ttf` | SIL Open Font License 1.1 | Copyright 2016 The Oswald Project Authors |
| Russo One | `RussoOne-Regular.ttf` | SIL Open Font License 1.1 | Copyright (c) 2011-2012, Jovanny Lemonad (jovanny.ru), with Reserved Font Name "Russo" |
| Geist Mono | `GeistMono-*.ttf` | SIL Open Font License 1.1 | Copyright 2026 The Geist Project Authors |
| Inter | `Inter-*.ttf` | SIL Open Font License 1.1 | Copyright 2016 The Inter Project Authors |
| IBM Plex Sans Arabic | `IBMPlexSansArabic-*.ttf` | SIL Open Font License 1.1 | Copyright 2017 IBM Corp. with Reserved Font Name "Plex" |

Their license texts ship as `licenses/Almarai-OFL.txt`, `licenses/Lalezar-OFL.txt`, `licenses/Rakkas-OFL.txt`, `licenses/ArefRuqaa-OFL.txt`,
`licenses/Cairo-OFL.txt`, `licenses/Tajawal-OFL.txt`, `licenses/Changa-OFL.txt`, `licenses/ReemKufi-OFL.txt`, `licenses/Lemonada-OFL.txt`,
`licenses/Montserrat-OFL.txt`, `licenses/Oswald-OFL.txt`, `licenses/RussoOne-OFL.txt`, `licenses/Geist-OFL.txt`, `licenses/Inter-OFL.txt` and
`licenses/IBMPlexSansArabic-OFL.txt`.

The app's icons are the SVG path data of Phosphor Icons 2.1.1 (<https://github.com/phosphor-icons/core>), unmodified, compiled into the program:

| Component | File | License | Copyright |
|---|---|---|---|
| Phosphor Icons | `Ui/Icons/PhosphorData.g.cs` | MIT | Copyright (c) 2023 Phosphor Icons |

Its license text ships as `licenses/Phosphor-MIT.txt`.

Kairos's own complete source code for each release is published beside it as `Kairos-<version>-source.zip` (made from the exact commit the release was built from). The corresponding source code for every other GPL component is available at the links above, at the version tag listed. The .NET runtime (MIT) is included in the program.

The code shown for sending a clip to a phone is made with **QRCoder 1.6.0** (`QRCoder.dll`), MIT License, Copyright (c) 2013-2018 Raffael Herrmann, <https://github.com/codebude/QRCoder>. Its license text ships as `licenses/QRCoder-MIT.txt`.

The preview draws on the graphics card through **Vortice.Windows 3.8.3** (`Vortice.Direct3D11.dll`, `Vortice.DXGI.dll`, `Vortice.D3DCompiler.dll`, `Vortice.DirectX.dll`, `Vortice.Mathematics.dll`), MIT License, Copyright (c) Amer Koleci and contributors, <https://github.com/amerkoleci/Vortice.Windows>, with **SharpGen.Runtime 2.4.2**
(`SharpGen.Runtime.dll`, `SharpGen.Runtime.COM.dll`), MIT License, (c) 2010-2017 Alexandre Mutel, 2017-2023 Jeremy Koritzinsky, 2023-2024 Amer Koleci,
<https://github.com/SharpGenTools/SharpGenTools>. Their license texts ship as `licenses/Vortice-MIT.txt` and `licenses/SharpGen-MIT.txt`.

Installing and updating use **Velopack 1.2.161** (`Velopack.dll` in the program, and Velopack's `Update.exe` and the
Kairos.exe stub in the install folder), MIT License, Copyright (c) 2021 Caelan Sayler and (c) 2024 Velopack Ltd.,
<https://github.com/velopack/velopack>. Its license text ships as `licenses/Velopack-LICENSE.txt`.

The other icons in the interface come from the Segoe Fluent Icons font that ships with Windows; they are not redistributed.

The X, TikTok and Instagram marks in the share panel are trademarks of their owners and only identify where a clip is posted. The round logo images were supplied by the project owner (TikTok's note filled in white and Instagram's circle trimmed to the image edge, for the dark tiles).

The Gaming page's colour ring (`src/Kairos/Ui/Assets/Gaming`) was supplied by the project owner. The Vibrance picture beside it is cut from VALORANT art (Jett), supplied by the project owner: Kairos was created under Riot Games' "Legal Jibber Jabber" policy using assets owned by Riot Games. Riot Games does not endorse or sponsor this project. The Steam achievements badge is drawn in the page itself. The platinum trophy is the one of the trophy look below.

The trophy notification's look and sounds (`trophy-theme`, from `src/Kairos/Assets/TrophyTheme`: the moving background, the
bronze, silver, gold and platinum trophies and the four sounds) were made and supplied by the project owner; a look the
user set up in Steam Achievement Notifier shows in its place. Its two fonts (`title.ttf`, `text.ttf`) are **Source Sans
Pro** Light and ExtraLight 2.045, © 2010 - 2018 Adobe Systems Incorporated, with Reserved Font Name 'Source', SIL Open
Font License 1.1, <https://github.com/adobe-fonts/source-sans>, unchanged. Its license text ships as
`licenses/SourceSansPro-OFL.txt`.

The emoji pictures in the caption picker (`src/Kairos/Ui/Assets/Emoji`) are Microsoft's Fluent Emoji designs as Windows 11 draws them (Segoe UI Emoji), MIT License, Copyright (c) Microsoft Corporation, <https://github.com/microsoft/fluentui-emoji>. Its license text ships as `licenses/FluentEmoji-MIT.txt`.

The editor's stickers (`stickers`, from `src/Kairos/Assets/Stickers`) are pictures of **Noto Emoji** (Google), tag v2.047,
`png/512` folder, <https://github.com/googlefonts/noto-emoji>, Apache License 2.0. Each picture was scaled down to fit a
transparent 160 px square by `tools/fetch-stickers.ps1`; nothing else was changed. Its license text ships as
`licenses/NotoEmoji-Apache-2.0.txt`.

The game filters (`filters\KairosFilters64.dll` and `filters\KairosFilters32.dll`, from `src/Kairos/Assets/GameFilters`) are
built from **ReShade** 6.8.0, Copyright 2014 Patrick Mours, BSD 3-Clause License, <https://github.com/crosire/reshade>,
with Kairos's changes in `tools/game-filters/reshade-kairos.patch` (no overlay, never online, its own file names, the
look read again when Kairos writes it) by `tools/game-filters/build-filters.ps1`. They build in MinHook (BSD 2-Clause),
stb (MIT or public domain), glad (MIT), utfcpp (Boost), SPIRV-Headers (MIT), VulkanMemoryAllocator (MIT), DirectX-Headers
(MIT), simple-lossless-encoder, Dear ImGui (MIT), OpenXR-SDK (Apache 2.0) and fpng (public domain). Their license texts
ship as `licenses/ReShade-LICENSES.txt`. Kairos is not made or endorsed by ReShade's author. The effect file
`filters\Kairos.fx` is Kairos's own.

## Wordmark fonts (in the name images only)

The name in the sidebar (`src/Kairos/Ui/Assets/wordmark-en.png`, `wordmark-ar.png`) is drawn from
**Fraunces** (Undercase Type) and **Aref Ruqaa** (Abdullah Aref), both under the SIL Open Font License 1.1.
The fonts themselves are not shipped.
