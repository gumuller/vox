# VOX — Self-Contained Local Audio Transcriber (CLI + GUI)

Fast, free, offline-capable audio and live microphone transcriber with both a neon terminal CLI (`transcribe.exe`) and a dark-mode studio GUI (`vox-gui.exe`), powered by `whisper.cpp` (`Whisper.net`), Windows Media Foundation (`NAudio`), WPF, and `Spectre.Console`.

Distributed as standalone single-file Windows executables for **ARM64** and **x64** — **no Python, no .NET runtime, and no `ffmpeg` required**.

## Features

- **CLI (`transcribe.exe`) + Studio GUI (`vox-gui.exe`)**: Share the same core engine and model cache (`%LOCALAPPDATA%\transcriber\models` or portable `models\` folder next to the `.exe`).
- **Audio & Video Files**: Natively decodes `WAV`, `MP3`, `M4A`, `MP4`, `AAC`, `WMA`, `FLAC`, and other Windows Media Foundation formats (supports drag-and-drop, multi-file batching, and wildcards like `*.mp3`).
- **Live Microphone & System Loopback Studio**: Real-time animated equalizer/VU meter, voice activity detection (VAD), streaming transcription, interactive pause/copy/export, and `--loopback` / System Audio capture for meetings, calls, and videos.
- **Fast Local Inference**: Multi-threaded native `whisper.cpp` on ARM64 and x64 (with opt-in `--gpu` Vulkan acceleration on `win-x64` CLI).
- **Export Formats**: Timeline/pretty view, `txt`, `srt`, `vtt`, `json`, `md`, plus one-click clipboard copy and `-q` / redirected stdout for piping.

## Quick Usage

```powershell
# Show banner and help
transcribe

# Transcribe a file (auto-downloads fast ~60 MB base.en-q5 model on first run)
transcribe recording.mp3

# Export subtitles & copy transcript to clipboard
transcribe demo.mp4 -o demo.srt -c

# Live microphone studio
transcribe mic

# Live system audio (meetings / YouTube / calls)
transcribe mic --loopback -o meeting-notes.md

# Manage models & devices
transcribe models
transcribe models download small.en-q5
transcribe devices

# Clean stdout for piping / scripting
transcribe memo.m4a -q > transcript.txt
```

## Distribution

Run `.\build.ps1` to test and build standalone single-file executables:

- `dist\win-arm64\transcribe.exe` & `dist\win-arm64\vox-gui.exe` — Native Windows ARM64
- `dist\win-x64\transcribe.exe` & `dist\win-x64\vox-gui.exe` — Windows x64

Copy either `.exe` to any Windows PC. For completely offline machines, place a `models\` folder containing a `.bin` GGML model next to the `.exe` or select/pass a local `.bin` file.
