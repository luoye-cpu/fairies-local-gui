# Fairies Local GUI (unofficial)

**Version: 0.1.4**

**Unofficial** local PR pre-review GUI for [Fairies](https://code.ffmpeg.org/michaelni/Fairies). Not affiliated with or endorsed by michaelni, Fairies, or FFmpeg.

A Windows Avalonia desktop front-end and small Python/CLI toolchain for running Fairies' review wrapper against:
- your own Forgejo PRs (`--list-prs` / `--pr N`), or
- a local git diff / worktree.

The GUI does not post comments, change labels, or otherwise write to Forgejo. It only reads PR data and produces a local verdict.

## Features

- List your Forgejo PRs and choose one to review.
- API-type selection: `OpenAI` / `Responses` / `Anthropic` / `Gemini` / `System One`.
- API address, API key, and model are manual inputs; no provider or model presets are bundled.
- Model list and capabilities are fetched from the selected API's `GET /models` endpoint; missing capability fields are shown as `未知` (not guessed).
- Dynamic model dropdown that can be refreshed at any time.\n- Chinese/English UI switch; the selected language is persisted in settings.
- Local user settings are persisted to `%APPDATA%\FairiesLocalGui\settings.json`; if that location is not writable, the GUI falls back to `%LOCALAPPDATA%\FairiesLocalGui\settings.json` or `t/fairies-local/settings.json`.
- API key persistence is optional and protected with Windows DPAPI (CurrentUser); plaintext keys are never written.
- PR/review output is saved under `t/fairies-local/reviews/` by default.

## Requirements

- Windows 10/11
- Git
- Python 3.12
- .NET SDK 11 (for building/running from source) or the self-contained EXE built below

## Quick start

```powershell
# 1. Open this repository root in PowerShell 7
# 2. Run the Avalonia GUI
pwsh -File TEST\fairies-local\run-gui.ps1

# Or build a self-contained Windows EXE first
pwsh -File TEST\fairies-local\build-gui-exe.ps1
# -> TEST\fairies-local\gui-avalonia\bin\Release\net11.0\win-x64\FairiesLocalGui.Avalonia.exe
```

On first launch:

1. Enter your local FFmpeg clone path.
2. Enter your Forgejo username (the author of the PRs you want to review).
3. Choose the API type.
4. Enter the API address and API key.
5. Click **刷新模型列表**, then select a model from the dropdown.
6. Select a PR and start the review.

There are **no default paths or usernames**; users set their own. The repository path is also auto-detected on startup from `FAIRIES_FFMPEG_REPO` / `FFMPEG_REPO`, the current/workspace directories, common user locations, and `ffmpeg*` folders; you can also use **自动检测** or **浏览…**.

## Fairies source

This repository includes a source copy of Fairies under `_research/Fairies` for convenience, because the local review entry imports `pr_review_wrapper.py` from that directory. It is third-party GPLv2 software; see `COPYING` and the file headers.

If you prefer to use an external checkout:

```powershell
$env:FAIRIES_SRC = '<path-to-Fairies>'
```

or place Fairies at `_research/Fairies`.

## Settings

- Path: `%APPDATA%\FairiesLocalGui\settings.json`; fallback: `%LOCALAPPDATA%\FairiesLocalGui\settings.json` or `t/fairies-local/settings.json` when the primary is not writable.
- Saved: API type/address, model ID, repo path, author, PR state, effort, project facts file, DryRun flag, and the optional DPAPI-protected API key.
- Delete the file to reset settings.
- `FAIRIES_GUI_SETTINGS_PATH` can override the settings path for portable/testing use.

## License

This project is released under the **GNU General Public License version 2 (GPLv2)**. See `COPYING` / `LICENSE`.

Third-party components are listed in `THIRD_PARTY_NOTICES.md`. Fairies itself is GPLv2; Avalonia and .NET are MIT.

## Repository layout

```text
TEST/fairies-local/       GUI and local-review scripts
_research/Fairies/        bundled Fairies source (GPLv2)
COPYING / LICENSE         GPLv2
THIRD_PARTY_NOTICES.md
```