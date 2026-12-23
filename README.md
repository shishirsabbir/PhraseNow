# PhraseNow

PhraseNow is a free, open-source Windows application for English voice dictation. Hold a global keyboard shortcut to dictate into your current app, or use the floating microphone bar for hands-free recording. Speech recognition runs on your PC using OpenAI Whisper models through whisper.cpp, with optional NVIDIA CUDA acceleration.

- Offline dictation after the speech models are installed.
- Global push-to-talk and hands-free shortcuts.
- Three English recognition profiles for different speed and accuracy needs.
- Custom dictionary, expandable snippets and searchable local history.
- Light and dark themes, a floating recording bar and system tray controls.

Current application version is **1.5.0** for Windows 10/11 x64. The application source is available under the [MIT license](LICENSE). [Contributions](CONTRIBUTING.md) are welcome.

This repository contains the application source, installer source, tests and design preview. The speech models, inference runtimes and generated Windows installers are downloaded or built locally using the instructions under [Build from source](#build-from-source).

## Install and start

1. Obtain **PhraseNowSetup.exe** or **PhraseNowSetup-Offline.exe** from GitHub Releases, or [build the installers](#build-the-two-local-installers) and find them in the generated `dist` folder. Double-click the installer you want to use. Install the [Microsoft Visual C++ x64 Redistributable](https://learn.microsoft.com/en-us/cpp/windows/latest-supported-vc-redist) directly from Microsoft if Setup reports that the runtime is missing.
2. Review **This PC** and the recommended speech model. Choose **Install PhraseNow**. If you select NVIDIA acceleration, review and accept the CUDA component license in Setup. Setup times a bundled 11-second recording with the selected engine. Your microphone stays off during this test.
3. Choose **Open PhraseNow**. When **Local engine** says **Ready**, click in a text field in another app and hold **Alt + W** while speaking.

The desktop shortcut and Start menu entry open the installed app. You can also double-click **PhraseNow.exe** in this project to run the development copy with the adjacent `.local` folder. Quit the running copy from the tray before switching copies or installing an update. Only one instance runs at a time.

| Package | Included | Optional downloads during setup |
| --- | --- | --- |
| **Offline** (about 1.52 GB) | All three English models, CPU engine and optional NVIDIA files | None |
| **Standard** (about 62.7 MB) | Lightweight model and CPU engine | Balanced (190 MB) or High accuracy (574 MB), optional NVIDIA support (736 MB) |

Both packages install for your Windows account and use the Microsoft Visual C++ runtime you obtain from Microsoft. The offline package requires this runtime to be present before installation. Setup checks free space, verifies the extracted files, tests recognition, and then creates the shortcuts. Standard setup gets optional models from Hugging Face and the NVIDIA build of whisper.cpp from GitHub. Interrupted downloads can resume. For offline installation from the smaller package with the runtime already installed, choose **Lightweight** and turn off NVIDIA acceleration.

### Compatibility

Use Windows 10 version 1903 or later or Windows 11 on an Intel or AMD x64 PC with .NET Framework 4.8, the Microsoft Visual C++ x64 Redistributable and a microphone. Obtain a supported runtime for your Windows version from Microsoft's download page. **CUDA is optional**. The CPU engine also works on systems with Intel or AMD graphics. Setup looks for an NVIDIA driver with CUDA 12 support, shows the GPU name and memory, and runs a speech test. There is no required CUDA core count. The app can retry on CPU if acceleration fails. Setup uses the following starting recommendations.

| Model | Default recommendation |
| --- | --- |
| High accuracy · Large v3 Turbo | Choose when recognition quality is the priority on a capable GPU |
| Balanced · Small.en | NVIDIA acceleration with at least 1.5 GB of reported video memory, or CPU with at least eight logical processors and about 8 GB of RAM |
| Lightweight · Base.en | PCs with fewer resources, or when you prefer a lower CPU load |

These recommendations are estimates. The speech test measures recognition on this PC with the model loaded. Actual latency also depends on recording length, pauses, other running programs, and the destination editor. Use **Settings → Local engine** to switch profiles or download a missing model once.

## Dictation

| Action | How to use it |
| --- | --- |
| Dictate | Hold **Alt + W**, speak, then release to insert. |
| Go hands-free | Hold **Alt**, tap **W** twice quickly, then let go. You can also click the small bar above the taskbar. |
| Finish hands-free | Press **Alt + W** again or click **✓**. |
| Cancel | Click **×** or press **Esc**. |
| Copy text | Use **Copy latest** on Overview or the tray menu. **Start dictation** on Overview records directly into PhraseNow for copying. |
| Keep PhraseNow running | Close the main window. Click the tray icon or open the executable again to return. |
| Release the GPU | Choose **Quit PhraseNow** in the tray menu or Settings. |

A brief single tap is ignored. Each dictation finishes automatically at two minutes. The waveform responds to microphone input. Right-click the idle bar for the tray menu.

## Settings and troubleshooting

- Under **Settings**, choose a microphone and use **Test input** to check the level. If Windows blocks recording, allow desktop apps to use the microphone in Windows privacy settings.
- If another app uses **Alt + W**, free that shortcut and click **Retry**, or pick a different shortcut. Double-tap the last key of the selected shortcut for hands-free mode.
- Stay in the intended field until transcription completes. PhraseNow rechecks the foreground window and focused Windows control before delivery. Some websites share one control across multiple fields. Elevated apps and some editors can block insertion. Use **Copy latest** if the text does not appear.
- PhraseNow leaves a standard Windows edit field unchanged if it is read-only or the full transcript would exceed its character limit. **Copy latest** also keeps the original transcript if formatting fails.
- **Use fast text insertion** sends the whole phrase directly to standard Windows edit controls or uses one paste. For paste, PhraseNow temporarily places the transcript on the Windows clipboard, requests exclusion from Windows history and sync, and restores supported prior contents unless another copy has taken place. Other clipboard utilities may see the text. Turn this option off for character-by-character input. PhraseNow also uses that fallback for complex or busy clipboards and common terminal windows.
- After dictating, **Settings → Local engine** shows the latest time from stop to send, split into audio, recognition and delivery. The destination app may take additional time to draw the text. Timings stay in memory for the session.
- **Dictionary** replaces words or phrases with preferred spellings. **Snippets** expand a phrase only when you say it on its own.
- **History** supports search, date filtering, copying, optional playback, deletion and exporting the filtered results to a text file.

## Local processing and storage

The x64 Windows app uses C# and WPF on .NET Framework 4.8, WASAPI microphone capture and Win32 shortcuts. It runs English dictation with quantized Whisper models and Silero voice activity detection in a local whisper.cpp worker. The selected model stays loaded between uses. As you speak, the app processes completed segments at pauses. For continuous speech it carries a short overlap between segments and merges repeated boundary words. The result is inserted once when you finish. Audio passes in memory over the local Windows loopback interface. Dictation works offline after setup.

Preferences and the SQLite history database live in `%LOCALAPPDATA%\WhisperDictation`. History includes transcript text, time, duration and the destination app name. **Audio saving is off by default**. Settings let you disable history, enable audio, limit retention to 30 or 90 days or clear existing data. PhraseNow checks for expired entries at startup and every minute while running, even if saving is off. The latest result stays available to copy in memory until it expires, you quit or you clear history. Files use the Windows account’s filesystem permissions.

If PhraseNow detects a damaged settings file or history database at startup, it moves the affected file into a separate `Recovery-*` folder and shows its location. Resetting damaged settings turns off history and audio saving. A recovered database file may still contain transcripts and audio. **Clear history** and automatic expiry only affect the active database.

## Repair, update or remove

Quit the running app from the system tray, then rerun either installer and choose **Update or repair**. PhraseNow 1.5 supports in-place upgrades from the previous native Whisper Dictation installation, including version 1.4.3. Setup stages and tests the new files before replacing the previous version, updates the desktop and Start menu shortcuts and migrates the existing app startup entry. Settings, custom phrases, the English model choice and local history are retained. To uninstall, open **Windows Settings → Apps → Installed apps → PhraseNow → Uninstall**. Uninstall removes the app and its installed models. It keeps your settings and local history. Use **Clear history** in PhraseNow first if you want to remove saved dictations.

PhraseNow uses the original `WhisperDictation` installation identity for compatibility with existing installations. The per-user app folder is `%LOCALAPPDATA%\Programs\WhisperDictation`, with `PhraseNow.exe` as the executable. Setup stores unfinished downloads in `%LOCALAPPDATA%\WhisperDictation\SetupCache`. Component notices are available in Setup and in the installed **Licenses** folder. This release is unsigned and has no update server. Updates use a new installer. The installer build generates `dist/SHA256SUMS.txt` for verifying copies of the installers.

## Build from source

### Prerequisites

- Windows 10 version 1903 or later, or Windows 11, on an x64 PC.
- .NET Framework 4.8, the Microsoft Visual C++ x64 Redistributable and Visual Studio Build Tools with MSBuild and the C# compiler.
- Python 3.14 and Windows `curl.exe` for downloading the pinned engine and models. The desktop executable runs without Python.
- An internet connection and sufficient disk space for the initial downloads. The download on NVIDIA systems is about 1.3 GB.

Clone or download this repository, then open PowerShell in its root directory and run:

```powershell
py -3.14 setup_local.py
powershell.exe -NoProfile -ExecutionPolicy Bypass -File .\native\build.ps1
```

The default download prepares the CPU engine. To enable the optional NVIDIA engine for development, review the [CUDA 12.4 license](native/setup/notices/CUDA.txt) and run `py -3.14 setup_local.py --accept-cuda-license`. If the runtime and models are already present in `.local`, only the build command is needed. Quit any running development copy of PhraseNow before rebuilding. The output is **PhraseNow.exe** at the project root. Double-click it or run **Start PhraseNow.cmd** to launch the development copy.

The build scripts also accept `-CompilerPath` for a .NET Framework Roslyn `csc.exe` from the official [Microsoft.Net.Compilers.Toolset](https://www.nuget.org/packages/Microsoft.Net.Compilers.Toolset/) package. This option uses the Windows .NET Framework MSBuild executable and is useful on a PC without a complete Visual Studio Build Tools installation.

### Run the checks

To run the gesture, formatting, history and UI checks against temporary data, use the command below. Rendered screen previews are saved in `.local\build`.

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File .\native\build.ps1 -Check
powershell.exe -NoProfile -ExecutionPolicy Bypass -File .\native\tests\delivery.ps1
```

The delivery checks run shortcut and edit-control tests on a hidden desktop. Clipboard tests require a new private Windows station with a separate clipboard. If Windows denies station creation, those tests stop before accessing the clipboard.

### Build the two local installers

On a new development PC, fetch the pinned CPU and CUDA releases, the three English models and the VAD model first. Review the [CUDA component license](native/setup/notices/CUDA.txt) before preparing GPU-enabled packages. Pass the acceptance flag when you agree to those terms. The installer build verifies the model SHA-256 digests, includes the application and component licenses, and packages only the speech-engine libraries needed for the selected distribution. End users obtain the Microsoft Visual C++ runtime directly from Microsoft.

```powershell
py -3.14 setup_local.py --release --accept-cuda-license
powershell.exe -NoProfile -ExecutionPolicy Bypass -File .\native\setup\build.ps1 -Check
```

The setup checks use disposable project subfolders, shortcuts and a temporary per-user registry entry. They cover CPU recognition, GPU recognition when supported, interrupted installs, repair, upgrade, profile selection, protection of unrelated files and removal. To exercise actual downloads in a disposable installation, run `native\setup\check.ps1 -Web` separately. It downloads up to 926 MB.

The installer build generates `PhraseNowSetup.exe`, `PhraseNowSetup-Offline.exe` and `SHA256SUMS.txt` in `dist`. Publish those as GitHub Release assets. The build and download directories are excluded from version control.

## Repository structure

| Path | Contents |
| --- | --- |
| [`native/`](native/) | Native C# and WPF desktop application |
| [`native/setup/`](native/setup/) | Windows installer, deployment logic and component notices |
| [`native/tests/`](native/tests/) | Desktop and text delivery checks |
| [`dev/design/`](dev/design/) | Interactive HTML/CSS/JavaScript design preview |
| [`setup_local.py`](setup_local.py) | Verified download of pinned runtime and model files |
| [`app.py`](app.py), [`engine.py`](engine.py), [`windows_input.py`](windows_input.py) | Optional Python dictation and WAV transcription tools |

Open [`dev/design/index.html`](dev/design/index.html) in a browser to simulate dictation with sample text. Right-click its bar to test insertion in a sample editor.

## Optional Python tools

The original Python interface and WAV transcription utility remain available separately. They use the Large v3 Turbo and VAD model files downloaded into the repository's `.local/models` directory by `setup_local.py`.

```powershell
py -3.14 -m venv .venv
.\.venv\Scripts\python.exe -m pip install -r requirements.txt
.\.venv\Scripts\python.exe app.py --transcribe 'C:\path\to\audio.wav'
```

## Third-party components

The MIT license covers PhraseNow's own application and installer code, tests, design preview and project artwork. Third-party files are governed by their respective licenses. See the [third-party notices](THIRD_PARTY_NOTICES.md) for the dependencies, the bundled benchmark audio and the optional proprietary runtime terms. PhraseNow is an independent community project using open-source Whisper models and whisper.cpp.

[Whisper](https://github.com/openai/whisper) · [whisper.cpp](https://github.com/ggml-org/whisper.cpp) · [Silero VAD](https://github.com/snakers4/silero-vad)
