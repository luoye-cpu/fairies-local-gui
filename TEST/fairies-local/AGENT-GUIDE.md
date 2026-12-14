# Fairies Local GUI — 其他 Agent 使用指南

> 面向对象：需要在本地跑 Fairies 预审的其他 agent（Codex / Claude Code / dsh / 脚本等）。
> 结论先行：**优先用 `FairiesLocalGui.Avalonia.exe --headless`（v0.1.11+）**——不显示窗口、直接跑审查、输出 `verdict.json` + `result.json` + 语义化退出码。GUI 窗口给人用；CLI 直调作为后备。

---

## 0. 最短结论

- **Agent 跑审查**：`FairiesLocalGui.Avalonia.exe --headless --repo <path> --pr <n> --model <provider:model> --out <dir>`。
- **质量参数按模型能力推导**（`/v1/models`）：`max_output_tokens` = 模型 `max_output_tokens`；`max_bundle_bytes` = `min(context_length*2, 4MB)`；`max_patch_bytes` / `max_file_bytes` = bundle/2；`max_header_file_bytes` = file×0.3。
- **effort 可选**：默认模型 `reasoning_levels` 最高档（max>xhigh>high>medium>low>minimal>off>none），`--effort` 可覆盖；空/未知档位回退 `max`。
- **结果读 `<out>/result.json`**（WinExe 无控制台时的可靠输出），stdout 也会输出同一 JSON；日志走 stderr。
- **不操作 GUI 窗口**；**不要杀用户的 GUI 进程**（会一并 kill 审查子进程）。

---

## 1. 前置条件

| 项 | 值 |
|---|---|
| 工作区 | `C:\PLAN\3FUI` |
| FFmpeg 工作树（`--repo`） | `C:\PLAN\3FUI\t\sato-api\ffmpeg`（**必须有 remote**；不要用 `30-lanes/iamf-review-integration-20261205` 等无 remote 的 lane 仓库） |
| GUI EXE（headless） | `C:\PLAN\3FUI\TEST\fairies-local\gui-avalonia\bin\Release\net11.0\win-x64\FairiesLocalGui.Avalonia.exe` |
| Python venv | `C:\PLAN\3FUI\t\fairies-local\venv\Scripts\python.exe` |
| magpie 网关 | `http://127.0.0.1:7777/v1`（Key 在 `~/.config/magpie/settings.json` 的 `lanKey`） |
| 审查产物 | `<out>/`（默认 `t\fairies-local\reviews\headless-yyyyMMdd-HHmmss-prN`） |

### 1.1 模型列表（2026-12-15 快照，共 19 个）

> **模型会上下架/更换，本表只是 2026-12-15 的快照，不构成推荐。** 实际可用模型与能力以 `http://127.0.0.1:7777/v1/models` 实时返回为准。历史 `dumate/*`、`croli/*`、`tabbit/*` 等已不在当前列表；表中"历史记录"仅记录 Fairies 过去调用的成功/失败数，不代表模型当前状态。`--model` 填 `provider/model` 即可（`--api-kind` 会补协议前缀；也可写 `responses:provider/model`）。effort 默认取该模型最高档，`--effort` 可覆盖。

| 模型 ID | context | max_out | effort 档位 | Fairies 历史（截至 2026-12-14） |
|---|---|---|---|---|
| `atomcode/glm5.3-flash` | 500k | 32,768 | low/high | 51/51 成功 |
| `autoclaw-cn/zai_auto` | 500k | 131,072 | low/high/max | 74/74 成功 |
| `doubao-work/deepseek-v4.1-flash` | 256k | 32,768 | low/medium/high/xhigh/max | 无记录 |
| `jarvisai/gpt-6.1-sol` | 256k | 128,000 | low/medium/high/xhigh/max/ultra | 无记录 |
| `jarvisai/gpt-6.3-astra` | 256k | 128,000 | low/medium/high/xhigh/max/ultra | 无记录 |
| `keyruo/claude-opus-5-5` | 500k | 128,000 | low/medium/high/xhigh/max | 无记录 |
| `keyruo/gpt-6.1-sol` | 500k | 128,000 | low/medium/high/xhigh/max/ultra | 无记录 |
| `keyruo/gpt-6.3-astra` | 500k | 128,000 | low/medium/high/xhigh/max/ultra | 无记录 |
| `loomy/GLM-5.3-Flash` | 500k | 131,072 | low/high/max | 0/6 成功（408 超时） |
| `loomy/deepseek-v4.1-flash-1017` | 500k | 384,000 | low/high/max | 4/80 成功（408/429） |
| `ommiai/gpt-6.3-astra` | 500k | 128,000 | low/medium/high/xhigh/max/ultra | 无记录 |
| `openrouter/nvidia/nemotron-3.5-lightning:free` | 500k | 65,536 | （空，回退 max） | 无记录 |
| `openrouter/nvidia/nemotron-3.5-super-vl:free` | 500k | 131,072 | （空，回退 max） | 无记录 |
| `raccoon/sn-deepseek-v4-1-flash-1017` | 500k | 100,000 | off/minimal/low/medium/high/max | 132/230 成功；空回复记录 |
| `raccoon/sn-deepseek-v4-1-flash-1214` | 500k | 100,000 | off/minimal/low/medium/high/max | 无记录 |
| `trae-cn/deepseek-v4.1-flash-500K-max` | 500k | 64,000 | low/high/xhigh/max | 79/94 成功；空回复记录 |
| `trae-cn/glm-5.3-flash-max` | 500k | 64,000 | low/high/xhigh/max | 31/32 成功 |
| `xingchiapi/gpt-6.2-sol` | 500k | 128,000 | low/medium/high/xhigh/max/ultra | 无记录 |
| `xingchiapi/gpt-6.3-astra` | 500k | 128,000 | low/medium/high/xhigh/max/ultra | 无记录 |

---

## 2. Agent 路径 A：`--headless`（推荐，v0.1.11+）

### 2.1 一条命令

```powershell
$ws  = 'C:\PLAN\3FUI'
$exe = "$ws\TEST\fairies-local\gui-avalonia\bin\Release\net11.0\win-x64\FairiesLocalGui.Avalonia.exe"
$cfg = Get-Content "$env:USERPROFILE\.config\magpie\settings.json" -Raw | ConvertFrom-Json
$env:OPENAI_API_KEY = $cfg.lanKey
$outDir = "$ws\t\fairies-local\reviews\agent-pr26516"

& $exe --headless --repo "$ws\t\sato-api\ffmpeg" --pr 26516 --author luoye-cpu `
  --model 'responses:raccoon/sn-deepseek-v4-1-flash-1017' `
  --api-kind Responses --base-url 'http://127.0.0.1:7777/v1' --api-key-env OPENAI_API_KEY `
  --out $outDir
Write-Output "EXIT=$LASTEXITCODE"
Get-Content "$outDir\result.json" -Raw
```

### 2.2 参数

| 参数 | 说明 |
|---|---|
| `--headless` | 必须；不创建窗口 |
| `--repo <path>` | 必填；FFmpeg 工作树 |
| `--pr <n>` | 必填；PR 编号 |
| `--author <name>` | 默认 `luoye-cpu` |
| `--forge-repo <owner/repo>` | 默认 `FFmpeg/FFmpeg` |
| `--model <provider:model>` | 必填，如 `responses:raccoon/sn-deepseek-v4-1-flash-1017`；可带 `@effort` |
| `--effort <level>` | 可选；覆盖默认最高档 |
| `--api-kind <Responses\|Anthropic\|Gemini\|OpenAI\|SystemOne>` | 默认 `Responses` |
| `--base-url <url>` | 默认 `http://127.0.0.1:7777/v1` |
| `--api-key-env <NAME>` | 默认按 api-kind（Responses/OpenAI→`OPENAI_API_KEY`，Anthropic→`ANTHROPIC_API_KEY`，Gemini→`GEMINI_API_KEY`） |
| `--api-key <KEY>` | 可选（不推荐，优先用环境变量） |
| `--out <dir>` | 可选；默认 `ReviewsDir/headless-yyyyMMdd-HHmmss-prN` |
| `--segment` / `--no-segment` | 默认开启分段；`--no-segment` 关闭 |
| `--segment-bytes <n>` | 默认 120000 |
| `--segment-files <n>` | 默认 10 |
| `--force-review` / `--no-force-review` | 默认 true（跳过 triage） |
| `--service-tier <tier>` | 默认 `default` |
| `--stream` / `--no-stream` | 默认 true |
| `--dry-run` | 只生成 `request.json`，不调用模型 |
| `--timeout-seconds <n>` | 可选；透传 `--openai-timeout-seconds` |
| `--help` / `-h` | 打印帮助并退出 0 |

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

### 2.4 退出码

| 退出码 | 含义 |
|---|---|
| 0 | ok / dry_run |
| 2 | partial（部分段失败） |
| 3 | no_verdict（全部失败/模型拒答） |
| 4 | config error（参数/模型/环境） |
| 5 | runtime error（异常） |

### 2.5 dry-run（不调模型）

```powershell
& $exe --headless --dry-run --repo "$ws\t\sato-api\ffmpeg" --pr 26516 `
  --model 'responses:raccoon/sn-deepseek-v4-1-flash-1017' --out "$ws\t\fairies-local\reviews\agent-dry"
```

只生成 `request.json` + `result.json(status=dry_run)`，退出 0。

### 2.6 帮助

```powershell
& $exe -h          # 或 --help
```

---

## 3. Agent 路径 B：CLI 直调（后备）

当 headless 不可用（旧版 EXE）或需要完全控制时，直接调后端：

```powershell
$ws='C:\PLAN\3FUI'; $py="$ws\t\fairies-local\venv\Scripts\python.exe"; $repo="$ws\t\sato-api\ffmpeg"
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

verdict JSON 在 stdout；用 `{` 起括号配平截取。环境变量同 headless。

---

## 4. GUI（人工）

1. 启动：`pwsh -File TEST\fairies-local\run-gui.ps1`（或 `-Exe`）。
2. 右侧：API 类型 → Base URL → Key → 刷新模型 → 选模型（Effort 可选，默认最高档）→ RepoPath（`t\sato-api\ffmpeg`）→ Author → 状态。
3. 勾选 PR → 开始审查 / 批量审查；`ForceReview` 默认勾选；分段默认开启。
4. 结果：双击 PR 查看 verdict / review.log；产物在 `reviews\gui-*`。

---

## 5. 产物与判定

```
<out>/
  request.json
  verdict.json          # classification + message
  result.json           # headless 运行状态
  seg-01/ ... seg-NN/
    request.json
    verdict.json
    stdout.log
```

classification：`approve` / `minor_issues_approve` / `minor_issues` / `moderate_issues` / `major_issues` / `reply_no_verdict`。

分段失败：全失败→`reply_no_verdict`；部分失败→`partial` + `failedSegments`；仅 0 失败段可 approve。

---

## 6. 常见错误

| 错误 | 原因 | 处理 |
|---|---|---|
| `429 user_rate_limit_exceeded`（dumate） | provider 账号限流 | 换可用 provider；等恢复；别反复重试 |
| `408 响应超时，请重试`（loomy，600s） | 网关对上游 600 秒无响应 | 换 provider / 减小单次输入 |
| `403 banned` / `403 premium only` | croli/tabbit 账号权限 | 换 provider |
| `SchemaError: missing classification` | 输出不合 schema | 重试；持续失败换模型 |
| `an empty reply ... spent on reasoning` | reasoning 吃光输出预算 | 用模型能力上限的 `max_output_tokens`；或临时降 effort |
| `{"cmd": ...}` 工具调用幻觉 | 模型把 prompt 当工具调用 | 重试；换模型 |

---

## 7. GUI 改进状态

| 项 | 状态 |
|---|---|
| `--headless` 审查模式 | **已实现（v0.1.11）**：`--repo/--pr/--model/--effort/--api-kind/--base-url/--api-key-env/--out/--no-segment/--dry-run/--timeout-seconds`，输出 verdict.json + result.json + 退出码 0/2/3/4/5 |
| `--check`（网关/repo/venv/模型健康检查） | 待做（P1） |
| `--list-models`（输出 /v1/models JSON） | 待做（P1）；当前可直接 `Invoke-RestMethod http://127.0.0.1:7777/v1/models` |
| `--json-events`（JSONL 进度） | 待做（P2） |

---

## 8. 安全检查清单

- [ ] `--repo` = `C:\PLAN\3FUI\t\sato-api\ffmpeg`（有 remote）
- [ ] `/v1/models` 可达，所选模型存在
- [ ] 不覆盖用户正在运行的 Release EXE（GUI 开着时先询问）
- [ ] 不杀用户 GUI 进程
- [ ] 先用 `--dry-run` 验证 request 生成，再跑真实审查
- [ ] 产物写在 `t\fairies-local\reviews\agent-*`，不写工作区根
- [ ] 本地审查只读，不向 Forgejo 发评论/改标签

---

*文档版本：2026-12-15，对应 Fairies Local GUI v0.1.11。*