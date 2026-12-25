# Instanslator

**Translate any text on your screen. Offline, on your own PC.**

Press a hotkey, drag a box around text in any app, game, video or image, and Instanslator reads it
and translates it. Text recognition and translation both run on your computer: nothing you capture
is sent anywhere.

## Features

- **Works everywhere on screen.** Menus, tooltips, games, videos, images of text, apps with no copy
  button. The screen freezes when you start a snip, so even things that disappear on click can be
  captured.
- **Private by design.** Text recognition (OCR) and translation run locally. The internet is only
  used to download language packs when you ask for one.
- **17 languages.** Pick any two from the list. Pairs without a direct model are translated through
  English automatically.
- **Download only what you need.** Language packs are downloaded on first use and can be removed
  at any time. Keep them on any drive you like.
- **One click to copy.** Click the detected text or the translation to copy it.
- **Right-to-left aware.** Hebrew and Arabic are read and shown in the right direction.

## Languages

| Language | From | Into |
|---|:---:|:---:|
| Arabic | ✓ | ✓ |
| Chinese (Simplified) | ✓ | ✓ |
| Dutch | ✓ | ✓ |
| English | ✓ | ✓ |
| French | ✓ | ✓ |
| German | ✓ | ✓ |
| Greek | ✓ | ✓ |
| Hebrew | ✓ | — |
| Hindi | ✓ | ✓ |
| Italian | ✓ | ✓ |
| Japanese | ✓ | — |
| Polish | ✓ | ✓ |
| Portuguese | ✓ | ✓ |
| Russian | ✓ | ✓ |
| Spanish | ✓ | ✓ |
| Turkish | ✓ | ✓ |
| Ukrainian | ✓ | ✓ |

Any language marked *From* can be translated into any language marked *Into*. When there is no model
for the pair, Instanslator translates into English first and from English into the target
(for example Hebrew → English → Russian). This takes a little longer and can lose some nuance.

Korean is listed in the app but has no language pack yet.

## Getting started

Instanslator runs on **Windows 10 (version 2004) or later** and Windows 11. There is no installer
yet; run it from source:

1. Install the [.NET 10 SDK](https://dotnet.microsoft.com/download).
2. Get the code and start the app:

   ```powershell
   git clone https://github.com/Player1IL/Instanslator.git
   cd Instanslator
   dotnet run --project src/Instanslator.App -c Release
   ```

3. Pick the language of the text on screen and the language you want, then click **Download** if
   the app asks for a language pack.

## How to use it

1. Press **Ctrl+Alt+T**, or click **Snip**.
2. Drag a box around the text. Press **Esc** or right-click to cancel.
3. The window shows the text it found and the translation. Click either one to copy it.

**Choosing languages.** The first list is the language on screen, the second is the language to
translate into. **⇄** swaps them.

**Language packs.** When a pair needs something that isn't installed yet, a **Download** button
shows what it needs and how big it is. Click it to download; click again to cancel.

**Managing packs.** **Packs** lists everything installed and how much space it takes.

- Select one or more packs (Ctrl or Shift + click) and click **Remove** to free space. You can
  download them again later.
- **Change…** moves all packs to another folder or drive. The app checks there is enough space first,
  and nothing is deleted until the move has finished.
- Languages that Windows can already read are listed under *Built into Windows*. They need no
  download.

**Status bar.** The bottom line shows what the app is doing and how long each step took.

## Privacy

Your captures never leave your PC. The only network traffic is downloading language packs from
[Hugging Face](https://huggingface.co/Player1IL/instanslator-packs), and only when you click
**Download**. Packs are checked against their published checksums before they are used.

## Where things are stored

- Language packs: `%LOCALAPPDATA%\Instanslator\models`, or the folder chosen with **Packs → Change…**
- Settings: `%LOCALAPPDATA%\Instanslator\settings.json`

## Credits

- Translation models: [OPUS-MT](https://github.com/Helsinki-NLP/Opus-MT) by Helsinki-NLP,
  [CC BY 4.0](https://creativecommons.org/licenses/by/4.0/). Converted to ONNX and quantized for
  this app; the original model for each pack is listed on the
  [pack repository](https://huggingface.co/Player1IL/instanslator-packs).
- Text recognition: [Tesseract](https://github.com/tesseract-ocr/tesseract) and its
  `tessdata_best` models, Apache 2.0, plus the OCR built into Windows.
- Runs on [ONNX Runtime](https://onnxruntime.ai/) and .NET.

## For developers

Building, testing, the architecture, adding engines, exporting models and publishing packs are
covered in [docs/development.md](docs/development.md).
