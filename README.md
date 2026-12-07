# Fairies Local GUI (unofficial)

**Version: 0.1.7**

**Unofficial** local PR pre-review GUI for [Fairies](https://code.ffmpeg.org/michaelni/Fairies). Not affiliated with or endorsed by michaelni, Fairies, or FFmpeg.

A Windows Avalonia desktop front-end and Python toolchain for running Fairies' review wrapper against:
- your own Forgejo PRs (`--list-prs` / `--pr N`), or
- a local git diff / worktree.

The GUI only reads PR data and writes local verdict files. It never posts comments, changes labels, or writes back to Forgejo.

## Features

- List your Forgejo PRs and select one or more for review.
- Multi-select with per-PR review status and per-PR output directories.
- Batch review is a sequential queue: each PR has its own request/verdict/log, and one failure does not block later PRs.
- API type selection: `OpenAI` / `Responses` / `Anthropic` / `Gemini` / `System One`.
- API address and API key are manual inputs; no provider or model presets are bundled.
- Model list and capabilities are fetched from the selected API's `GET /models` endpoint. Missing capability fields show `未知` rather than being guessed.
- Dynamic model dropdown that can be refreshed at any time.
- Chinese/English UI switch; the chosen language is saved in settings.
- Automatic local FFmpeg repository detection; missing PR base/head commits are fetched automatically from Forgejo when possible.
- Settings are saved to `%APPDATA%\FairiesLocalGui\settings.json`; if that is not writable, the GUI falls back to `%LOCALAPPDATA%\FairiesLocalGui\settings.json` or `t/fairies-local/settings.json`.
- API key storage is optional DPAPI-encrypted local storage; plaintext keys are never written.
- Per-PR profiles: save a separate API type / address / model / effort / facts file / DryRun / API key for individual PRs. Selecting a PR loads its profile; PRs without one use the global defaults, and batch review applies each PR's own profile.

## Download / run

### Release package

Extract `FairiesLocalGui-v0.1.7-x64.7z`, then run:

```text
TEST\fairies-local\gui-avalonia\bin\Release\net11.0\win-x64\FairiesLocalGui.Avalonia.exe
```

The self-contained EXE includes the .NET runtime. Python 3.12 and the Python `openai` package are still required for the review backend:

```powershell
python -m pip install --upgrade openai python-dotenv
```

### From source

```powershell
pwsh -File TEST\fairies-local\run-gui.ps1
# or build the self-contained EXE
pwsh -File TEST\fairies-local\build-gui-exe.ps1
```

## First run

1. Select your local FFmpeg clone (auto-detection is attempted; you can also use **浏览…**).
2. Enter your Forgejo username.
3. Choose the API type.
4. Enter the API address and API key.
5. Click **刷新模型列表** and select a model.
6. Select one or more PRs, then use **开始审查** or **批量审查所选**.

### Review retry / switch model

- Connection errors, timeouts, 429 and 5xx responses are retried automatically up to 3 attempts with the same model.
- After the retries are exhausted, select another model in the Model dropdown and click **换模型重跑** to rerun the same review with the new model.
- Provider policy errors such as HTTP 403 `client_not_allowed` are not retried; switch to a model/provider that permits SDK access.

### Model/provider note

Some model providers reject direct SDK/script access even through an OpenAI-compatible gateway. For example, a provider may only permit Codex/Claude Code/other coding clients and return:

```text
HTTP 403 client_not_allowed
```

That is a provider policy, not a Fairies bug. Choose a model/provider that explicitly allows API/SDK usage. In a local Magpie setup, a known working example is:

```text
Model: Spark-X2.5 (free) · loomy/spark-x
API type: Responses
API address: http://127.0.0.1:7777/v1
```

## Fairies source

This repository includes a source copy of Fairies under `_research/Fairies` for convenience. It is third-party GPLv2 software; see `COPYING` and per-file headers. If you prefer an external checkout, set `FAIRIES_SRC` or place Fairies at `_research/Fairies`.

## Settings

- Primary path: `%APPDATA%\FairiesLocalGui\settings.json`
- Fallback paths: `%LOCALAPPDATA%\FairiesLocalGui\settings.json` or `t/fairies-local/settings.json`
- Saved fields: API type/address, model ID, repo path, author, PR state, effort, project facts file, DryRun flag, language, and optional DPAPI-protected API key.
- Per-PR profiles live in the same `settings.json` under `PrSettings`, keyed by PR number; each entry stores the same fields (including an optional DPAPI-protected key).
- Delete the active `settings.json` to reset.
- `FAIRIES_GUI_SETTINGS_PATH` can override the path for portable/testing use.

## Output

Each review run writes to:

```text
t/fairies-local/reviews/gui-<timestamp>-pr<number>/
  request.json
  verdict.json
  review.log
```

## License

This project is released under the **GNU General Public License version 2 (GPLv2)**. See `COPYING` / `LICENSE`.

Third-party components are listed in `THIRD_PARTY_NOTICES.md`. Fairies is GPLv2; Avalonia and .NET are MIT.

## Repository layout

```text
TEST/fairies-local/       GUI and local-review scripts
_research/Fairies/        bundled Fairies source (GPLv2)
COPYING / LICENSE         GPLv2
THIRD_PARTY_NOTICES.md
```