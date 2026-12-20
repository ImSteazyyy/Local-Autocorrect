# Local Autocorrect

Local Autocorrect (Autocorrect Locale in Italian) corrects typos and suggests words in Italian, English, French, and Spanish as you type on Windows. The keyboard engine runs on your PC without an account, telemetry, or a sentence history.

[**Download for Windows x64**](https://github.com/ImSteazyyy/Local-Autocorrect/releases/download/v0.1.0/Local-Autocorrect-0.1.0-win-x64.zip) · [Release notes and SHA-256](https://github.com/ImSteazyyy/Local-Autocorrect/releases/tag/v0.1.0)

The public download is **v0.1.0**. The gallery previews the **v0.1.2 development build** using real Windows captures with sample text.

![Local Autocorrect settings on Windows, showing local engine status, writing language and a typing preview.](docs/images/local-autocorrect-0.1.2.png)

## Get started

1. Use Windows 11 x64 with the [.NET Desktop Runtime 11 x64](https://dotnet.microsoft.com/download/dotnet/11.0).
2. Extract the entire ZIP into one folder, keeping the dictionaries next to the executable.
3. Launch **AutocorrectLocal.exe**. Right-click its icon in the Windows notification area for quick controls or double-click to open settings.
4. Choose **Interface language** for English, Italian, French, Spanish, or the Windows default. Use **Writing language** to select an individual writing language or bilingual Italian and English correction independently.
5. Choose **Exit** from the tray menu to quit. Starting with Windows is optional.

This is a portable public preview. The executable is unsigned. The SHA-256 file on the release page verifies the ZIP's integrity.

## While you type

| Feature | How it works |
| --- | --- |
| Automatic correction | Handles common typing errors, missing accents and apostrophes, doubled letters, and transpositions. Press **Backspace** immediately after a replacement to restore the original. Splitting joined words is optional. |
| Prediction | Suggests completions or the next word. Press **Tab** to accept. When the popup offers alternatives, use the arrow keys to select one. |
| Personal dictionary | Protect names and specialist vocabulary or define replacements. A fresh profile starts with an empty personal dictionary. |
| Pause and exclusions | Pause from the tray or exclude the active application. Protection covers detected password fields and supports exclusions for terminals, code editors, full-screen games, and IME input. |

![Inline completion, the suggestions popup and the menu in the Windows notification area.](docs/images/prediction-and-tray-0.1.2.png)

The v0.1.2 preview uses **Alt + Up/Down** to browse suggestions.

Inline completion and correction animation depend on how the target app exposes the caret. When positioning is uncertain, compatible fields can use the popup for prediction and skip inline animation. Windows can restrict replacements in apps running at a different privilege level.

## Optional local rewriting

Run [Ollama](https://ollama.com/) locally with a model installed, select text, and press **Ctrl+Alt+R**. Review the revision in the side-by-side preview before replacing the selection. Correction and prediction work independently of Ollama.

![Local rewriting shows the original English selection and an example revision side by side.](docs/images/local-rewriting-0.1.2.png)

## Appearance preview

The v0.1.2 development build adds light and dark themes, two configurable accent colors, and controls for the glass finish and opacity.

![Light and dark Appearance settings with controls for glass and two accent colors.](docs/images/appearance-0.1.2.png)

## Data and privacy

- The keyboard engine processes text locally. Recent word pairs used for context stay in memory. Learning stores individual word weights, which can be reset or disabled.
- A rewrite request sends the selected text to the configured loopback Ollama endpoint. The app disables proxies and redirects. If Windows UI Automation cannot read the selection, the app may temporarily use the clipboard and attempt to restore it.
- Optional encrypted sync exports preferences and exclusions. Your personal dictionary, weights, and custom replacements remain in the local profile. A third-party folder provider can sync the encrypted file if you choose such a folder.
- The profile is stored in `%APPDATA%\AutocorrectLocal`.

## Dictionaries and verification

The Italian and English combined lexical indexes contain 3,293,469 and 131,692 forms respectively. The additional Hunspell catalogs contain 476,744 French forms and 695,620 Spanish forms. The Spanish catalog combines the Spain, Mexico, and Argentina variants. Valid forms without measured frequencies help the engine preserve correct spellings. Candidate ranking uses frequency lists, QWERTY edit costs, language, and recent context. French and Spanish also use conservative accent restoration. The built-in word-pair model adapts in RAM and requires no model download.

The release passed 184 automated checks. In a separate Italian and English synthetic corpus, 25 of 26 expected corrections succeeded and all 34 protected or valid tokens were preserved.

## Build and contribute

Use Windows and the .NET 11 SDK.

```powershell
dotnet build src/Autocorrect.App/Autocorrect.App.csproj -c Release
dotnet run -c Release --project tests/Autocorrect.Tests/Autocorrect.Tests.csproj
```

Include your Windows version, the affected application, and a synthetic example when reporting an issue. Keep personal text and configuration out of reports.

The source code is [GPL-3.0-only](LICENSE). Dictionaries retain their respective terms. See [Third-party notices](THIRD-PARTY-NOTICES.md) and [Hunspell sources and regeneration](dictionaries/hunspell/NOTICE.md).
