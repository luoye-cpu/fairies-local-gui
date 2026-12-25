# Fairies Local GUI — Agent Usage Guide

> Audience: other agents (Codex / Claude Code / dsh / scripts) that need to run Fairies pre-reviews locally.
> TL;DR: **Prefer `FairiesLocalGui.Avalonia.exe --headless` (v0.1.11+)** — no window, runs the review directly, writes `verdict.json` + `result.json` with semantic exit codes. The GUI window is for humans; direct CLI is a fallback.

---

## 0. TL;DR

- **Run a review**: `FairiesLocalGui.Avalonia.exe --headless --repo <path> --pr <n> --model <provider:model> --out <dir>`.
- **Quality parameters are derived from model capabilities** (`/v1/models`): `max_output_tokens` = model `max_output_tokens`; `max_bundle_bytes` = `min(context_length*2, 4MB)`; `max_patch_bytes` / `max_file_bytes` = bundle/2; `max_header_file_bytes` = file×0.3.
- **Effort is optional**: defaults to the model's highest `reasoning_levels` tier (max > xhigh > high > medium > low > minimal > off > none); `--effort` overrides; empty/unknown levels fall back to `max`.
- **Read `<out>/result.json`** (reliable when WinExe has no console); stdout also emits the same JSON; logs go to stderr.
- **Do not drive the GUI window**; **do not kill the user's GUI process** (it kills the review child-process tree too).

---

## 1. Prerequisites

| Item | Value |
|---|---|
| Workspace | `C:\PLAN\3FUI` |
| FFmpeg worktree (`--repo`) | `C:\PLAN\3FUI\t\fairies-local\review-repo` (healthy, upstream=code.ffmpeg.org) |
| GUI EXE (headless) | `C:\PLAN\3FUI\TEST\fairies-local\gui-avalonia\bin\Release\net11.0\win-x64\FairiesLocalGui.Avalonia.exe` |
| Python venv | `C:\PLAN\3FUI\t\fairies-local\venv\Scripts\python.exe` |
| magpie gateway | `http://127.0.0.1:7777/v1` (key = `lanKey` in `~/.config/magpie/settings.json`) |
| Review outputs | `<out>/` (default `t\fairies-local\reviews\headless-yyyyMMdd-HHmmss-prN`) |

### 1.1 Model List (2026-12-25 snapshot, generated from live /v1/models + usage history)
> **Models change frequently; this table is a snapshot only.** The live source of truth is
> `GET http://127.0.0.1:7777/v1/models`（或 `FairiesLocalGui.Avalonia.exe --list-models`）。
> History column = FairiesLocalGui calls in magpie usage.jsonl (ok = HTTP 200 且有输出)。

| Model ID | context | max_out | effort levels | Fairies history (as of 2026-12-25) |
|---|---|---|---|---|
| `autoclaw-cn/zai_auto` | 500000 | 131072 | low/max/high | 31/33 |
| `trae-cn/deepseek-v4.1-flash-1214-max` | 500000 | 64000 | low/high/xhigh/max | 11/23 |
| `amd-cloud/DeepSeek-V4.1-Flash` | 500000 | 16384 | none/low/high/max | 6/6 |
| `eazydata/deepseek-v4.1-flash-1214` | 128000 | 32768 | low/high/max | 4/6 |
| `api-2/gpt-6.3-astra` | 500000 | 128000 | low/medium/high/xhigh/max | 0/8 |
| `arcabox/gpt-6.1-sol` | 500000 | 128000 | low/medium/high/xhigh/max | 无记录 |
| `arcabox/gpt-6.2-sol` | 500000 | 128000 | low/medium/high/xhigh/max | 无记录 |
| `atomcode/glm5.3-flash` | 500000 | 32768 | low/high | 无记录 |
| `codearts/deepseek-v4.1-flash-1017` | 500000 | 65536 | none/low/medium/high/xhigh/max | 无记录 |
| `eazydata/GPT-6.2 sol` | 500000 | 128000 | low/medium/high/xhigh/max | 无记录 |
| `eazydata/gpt-6.2-sol` | 128000 | 32768 | low/medium/high/xhigh/max | 无记录 |
| `freegg/gpt-6.1-sol` | 500000 | 128000 | low/medium/high/xhigh/max | 0/62 |
| `keyruo/gpt-6.3-astra` | 500000 | 128000 | low/medium/high/xhigh/max | 无记录 |
| `loomy/deepseek-v4.1-flash-1214` | 500000 | 393216 | low/high/max | 无记录 |
| `nvidia/moonshotai/kimi-k3.1-pro` | 500000 | 65536 | low/high/max | 0/156 |
| `nvidia/nvidia/nemotron-3.5-super-vl-120b-a12b` | 500000 | 131072 | none/low/high | 无记录 |
| `nvidia/z-ai/glm-5.3-flash` | 500000 | 131072 | low/high/max | 无记录 |
| `officeace/glm-5.3-flash` | 500000 | 128000 | low/high/max | 无记录 |
| `openrouter/nvidia/nemotron-3.5-lightning:free` | 500000 | 65536 | （空，回退 max） | 无记录 |
| `openrouter/nvidia/nemotron-3.5-super-vl:free` | 500000 | 131072 | （空，回退 max） | 无记录 |
| `openrouter/z-ai/glm-5.3:free` | 500000 | 131072 | low/high/max | 无记录 |
| `sensenova-token-plan/sensenova-6.9-flash` | 500000 | 393216 | none/low/high/max | 无记录 |
| `trae-cn/glm-5.3-flash-max` | 500000 | 64000 | low/high/xhigh/max | 无记录 |
| `wps-lingxi/deepseek-v4.1-flash-1214` | 500000 | 393216 | low/high/max | 无记录 |

---|---|---|---|---|
| `atomcode/glm5.3-flash` | 500k | 32,768 | low/high | 51/51 success |
| `autoclaw-cn/zai_auto` | 500k | 131,072 | low/high/max | 74/74 success |
| `doubao-work/deepseek-v4.1-flash` | 256k | 32,768 | low/medium/high/xhigh/max | no record |
| `jarvisai/gpt-6.1-sol` | 256k | 128,000 | low/medium/high/xhigh/max/ultra | no record |
| `jarvisai/gpt-6.3-astra` | 256k | 128,000 | low/medium/high/xhigh/max/ultra | no record |
| `keyruo/claude-opus-5-5` | 500k | 128,000 | low/medium/high/xhigh/max | no record |
| `keyruo/gpt-6.1-sol` | 500k | 128,000 | low/medium/high/xhigh/max/ultra | no record |
| `keyruo/gpt-6.3-astra` | 500k | 128,000 | low/medium/high/xhigh/max/ultra | no record |
| `loomy/GLM-5.3-Flash` | 500k | 131,072 | low/high/max | 0/6 success (408 timeout) |
| `loomy/deepseek-v4.1-flash-1017` | 500k | 384,000 | low/high/max | 4/80 success (408/429) |
| `ommiai/gpt-6.3-astra` | 500k | 128,000 | low/medium/high/xhigh/max/ultra | no record |
| `openrouter/nvidia/nemotron-3.5-lightning:free` | 500k | 65,536 | (empty, falls back to max) | no record |
| `openrouter/nvidia/nemotron-3.5-super-vl:free` | 500k | 131,072 | (empty, falls back to max) | no record |
| `raccoon/sn-deepseek-v4-1-flash-1017` | 500k | 100,000 | off/minimal/low/medium/high/max | 132/230 success; empty-reply records |
| `raccoon/sn-deepseek-v4-1-flash-1214` | 500k | 100,000 | off/minimal/low/medium/high/max | no record |
| `trae-cn/deepseek-v4.1-flash-500K-max` | 500k | 64,000 | low/high/xhigh/max | 79/94 success; empty-reply records |
| `trae-cn/glm-5.3-flash-max` | 500k | 64,000 | low/high/xhigh/max | 31/32 success |
| `xingchiapi/gpt-6.2-sol` | 500k | 128,000 | low/medium/high/xhigh/max/ultra | no record |
| `xingchiapi/gpt-6.3-astra` | 500k | 128,000 | low/medium/high/xhigh/max/ultra | no record |

---

## 2. Agent Path A: `--headless` (recommended, v0.1.11+)

### 2.1 One-liner

```powershell
$ws  = 'C:\PLAN\3FUI'
$exe = "$ws\TEST\fairies-local\gui-avalonia\bin\Release\net11.0\win-x64\FairiesLocalGui.Avalonia.exe"
$cfg = Get-Content "$env:USERPROFILE\.config\magpie\settings.json" -Raw | ConvertFrom-Json
$env:OPENAI_API_KEY = $cfg.lanKey
$outDir = "$ws\t\fairies-local\reviews\agent-pr26516"

& $exe --headless --repo "$ws\t\fairies-local\review-repo" --pr 26516 --author luoye-cpu `
  --model 'responses:raccoon/sn-deepseek-v4-1-flash-1017' `
  --api-kind Responses --base-url 'http://127.0.0.1:7777/v1' --api-key-env OPENAI_API_KEY `
  --out $outDir
Write-Output "EXIT=$LASTEXITCODE"
Get-Content "$outDir\result.json" -Raw
```

### 2.2 Parameters

| Parameter | Description |
|---|---|
| `--headless` | Required; never creates a window |
| `--repo <path>` | Required; FFmpeg worktree |
| `--pr <n>` | Required; PR number |
| `--author <name>` | Default `luoye-cpu` |
| `--forge-repo <owner/repo>` | Default `FFmpeg/FFmpeg` |
| `--model <provider:model>` | Required, e.g. `responses:raccoon/sn-deepseek-v4-1-flash-1017`; may include `@effort` |
| `--effort <level>` | Optional; overrides the default highest tier |
| `--api-kind <Responses\|Anthropic\|Gemini\|OpenAI\|SystemOne>` | Default `Responses` |
| `--base-url <url>` | Default `http://127.0.0.1:7777/v1` |
| `--api-key-env <NAME>` | Default by api-kind (Responses/OpenAI→`OPENAI_API_KEY`, Anthropic→`ANTHROPIC_API_KEY`, Gemini→`GEMINI_API_KEY`) |
| `--api-key <KEY>` | Optional (not recommended; prefer the env var) |
| `--out <dir>` | Optional; default `ReviewsDir/headless-yyyyMMdd-HHmmss-prN` |
| `--segment` / `--no-segment` | Segmentation on by default; `--no-segment` disables it |
| `--segment-bytes <n>` | Default 120000 |
| `--segment-files <n>` | Default 10 |
| `--force-review` / `--no-force-review` | Default true (skip triage) |
| `--service-tier <tier>` | Default `default` |
| `--stream` / `--no-stream` | Default true |
| `--dry-run` | Generate `request.json` only; do not call the model |
| `--timeout-seconds <n>` | Optional; forwarded as `--openai-timeout-seconds` |
| `--help` / `-h` | Print help and exit 0 |

### 2.3 result.json

```json
{
  "status": "ok | partial | no_verdict | dry_run | error",
  "runDir": "C:\\...\\agent-pr26516",
  "verdictPath": "C:\\...\\verdict.json",
  "classification": "major_issues",
  "segments": { "total": 3, "failed": 0 },
  "failedSegments": [],
  "error": null
}
```

### 2.4 Exit codes

| Exit code | Meaning |
|---|---|
| 0 | ok / dry_run |
| 2 | partial (some segments failed) |
| 3 | no_verdict (all failed / model refused) |
| 4 | config error (parameters / model / environment) |
| 5 | runtime error |

### 2.5 dry-run (no model calls)

```powershell
& $exe --headless --dry-run --repo "$ws\t\fairies-local\review-repo" --pr 26516 `
  --model 'responses:raccoon/sn-deepseek-v4-1-flash-1017' --out "$ws\t\fairies-local\reviews\agent-dry"
```

Writes `request.json` + `result.json(status=dry_run)` only; exits 0.

### 2.6 Help

```powershell
& $exe -h          # or --help
```

---

## 3. Agent Path B: Direct CLI (fallback)

Use this when the EXE is an old version without headless, or when full control is needed:

```powershell
$ws='C:\PLAN\3FUI'; $py="$ws\t\fairies-local\venv\Scripts\python.exe"; $repo="$ws\t\fairies-local\review-repo"
$outDir="$ws\t\fairies-local\reviews\agent-$(Get-Date -Format yyyyMMdd-HHmmss)-pr26516"; New-Item -ItemType Directory -Force $outDir | Out-Null
& $py "$ws\TEST\fairies-local\local_pr_review.py" --repo $repo --pr 26516 --author luoye-cpu --output "$outDir\request.json"
$cfg = Get-Content "$env:USERPROFILE\.config\magpie\settings.json" -Raw | ConvertFrom-Json
$env:OPENAI_BASE_URL='http://127.0.0.1:7777/v1'; $env:OPENAI_API_KEY=$cfg.lanKey
Get-Content "$outDir\request.json" -Raw | & $py "$ws\TEST\fairies-local\local_review_entry.py" `
  --repo-root $repo --model 'responses:raccoon/sn-deepseek-v4-1-flash-1017@max' `
  --max-output-tokens 100000 --max-bundle-bytes 1000000 --max-patch-bytes 500000 `
  --max-source-files 50 --max-file-bytes 500000 --max-header-file-bytes 150000 `
  --reasoning-summary detailed --web-search off 2>&1 | Tee-Object "$outDir\stdout.log"
```

The verdict JSON is printed to stdout; extract the first balanced `{...}` object. Environment variables are the same as for headless.

---

## 4. GUI (manual)

1. Start: `pwsh -File TEST\fairies-local\run-gui.ps1` (or `-Exe`).
2. Right panel: API kind → Base URL → Key → refresh models → select model (Effort optional, defaults to highest) → RepoPath (GUI 设置里已改为 `t\fairies-local\review-repo`) → Author → state.
3. Tick PRs → Start review / Batch review; `ForceReview` is checked by default; segmentation is on by default.
4. Results: double-click a PR to see verdict / review.log; outputs go to `reviews\gui-*`.

---

## 5. Outputs and Verdicts

```
<out>/
  request.json
  verdict.json          # classification + message
  result.json           # headless run status
  seg-01/ ... seg-NN/
    request.json
    verdict.json
    stdout.log
```

Classifications: `approve` / `minor_issues_approve` / `minor_issues` / `moderate_issues` / `major_issues` / `reply_no_verdict`.

Segment failures: all failed → `reply_no_verdict`; some failed → `partial` + `failedSegments`; only 0 failed segments can approve.

---

## 6. Common Errors

| Error | Cause | Handling |
|---|---|---|
| `429 user_rate_limit_exceeded` (dumate) | provider account-level rate limit | switch provider; wait; do not retry in a tight loop |
| `408 响应超时，请重试` (loomy, 600s) | gateway saw no response for 600s | switch provider / reduce input size |
| `403 banned` / `403 premium only` | croli/tabbit account permissions | switch provider |
| `SchemaError: missing classification` | output does not match schema | retry; switch model if persistent |
| `401 无效的令牌` (e.g. freegg) | upstream provider token invalid; switch model or refresh the provider credential in magpie — do not retry |
| `an empty reply ... spent on reasoning` | reasoning consumed the output budget | use the model's `max_output_tokens` capability; or lower effort temporarily |
| `{"cmd": ...}` tool-call hallucination | model treats the prompt as a tool call | retry; switch model |

---

## 7. GUI Improvement Status

| Item | Status |
|---|---|
| `--headless` review mode | **Implemented (v0.1.11)**: `--repo/--pr/--model/--effort/--api-kind/--base-url/--api-key-env/--out/--no-segment/--dry-run/--timeout-seconds`, writes verdict.json + result.json, exit codes 0/2/3/4/5 |
| `--check` (gateway/repo/venv/model health check) | TODO (P1) |
| `--list-models` (dump /v1/models JSON) | **Implemented** — prints {provider, baseUrl, count, models:[{id, displayName, contextLength, maxOutputTokens, reasoningLevels}]} |
| `--check` (gateway/repo/venv/model health check) | **Implemented** — prints {status, checks:[{name, ok, detail}]}; exit 0 all-ok / 4 otherwise |
| `--json-events` (JSONL progress) | TODO (P2) |

---

## 8. Safety Checklist

- [ ] `--repo` = `C:\PLAN\3FUI\t\fairies-local\review-repo` (with a remote)
- [ ] `/v1/models` reachable and the selected model exists
- [ ] Do not overwrite the user's running Release EXE (ask first if the GUI is open)
- [ ] Do not kill the user's GUI process
- [ ] Run `--dry-run` first to validate request generation, then run a real review
- [ ] Write outputs under `t\fairies-local\reviews\agent-*`, not the workspace root
- [ ] Local reviews are read-only; do not post comments or change labels on Forgejo

---

*Document version: 2026-12-15, for Fairies Local GUI v0.1.11.*