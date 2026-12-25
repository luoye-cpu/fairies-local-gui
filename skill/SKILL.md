---
name: fairies-review
description: 用 Fairies 本地预审 GUI 的 headless 模式审查 FFmpeg PR 或本地分支改动（不发帖、只出 verdict）。当用户要求「预审 / 本地审查 / Fairy 审一下 PR / 跑一次 Fairies」时使用。模型由 API 网关 /v1/models 实时拉取，在用户要求选择模型时列出供用户挑选。
---

# Fairies 本地 PR 预审（agent 调用入口）

对 FFmpeg PR（或本地分支 diff）跑 Fairies LLM 预审，产出 verdict JSON。
**绝不发帖**——结果只落本地，是否发帖由用户决定并走完整审查批准流程。

## 关键事实（先读）

- 入口 EXE：`C:\PLAN\3FUI\TEST\fairies-local\gui-avalonia\bin\Release\net11.0\win-x64\FairiesLocalGui.Avalonia.exe`（`--headless`，无窗口，机器可读结果）
- 仓库（`--repo`）：**用 `C:\PLAN\3FUI\t\fairies-local\review-repo`**（健康、带 upstream、含 PR #26446 系列对象）。
  `t\sato-api\ffmpeg` 是坏的（悬空 worktree 指针），禁用。
- 网关：`http://127.0.0.1:7777/v1`，key 在 `~/.config/magpie/settings.json` 的 `lanKey`（绝不打印/落盘到结果文件）。
- 模型列表唯一可信来源：`GET http://127.0.0.1:7777/v1/models`（约 26 个，`provider/model` 形式）。
  **不要**凭记忆写模型 ID——列表动态变化。
- 结果：`<out>/result.json`（status / classification / segments / error）与 `<out>/verdict.json`。
  退出码 0=ok/dry_run，2=partial，3=no_verdict，4=配置错误，5=运行时错误。

## 流程
（EXE 现已支持 `--list-models` / `--check` 子命令，可替代下述手工步骤 1 与故障预检。）

### 0. 确定参数

需要：PR 编号（或本地 base/head）、模型、effort（默认取模型最高档，一般不覆盖）。
仓库默认用上面的健康仓库；`--author` 默认 `luoye-cpu`。

### 1. 拉取模型列表（用户要求选择模型时，必须走这步）

```powershell
$cfg = Get-Content "$env:USERPROFILE\.config\magpie\settings.json" -Raw | ConvertFrom-Json
$models = Invoke-RestMethod "http://127.0.0.1:7777/v1/models" -Headers @{Authorization="Bearer $($cfg.lanKey)"} -TimeoutSec 15
$models.data | ForEach-Object { $_.id }
```

然后用 `question` 工具把模型列给用户挑（5-8 个主要选项 + 自由输入；
每个选项可附 AGENT-GUIDE.md §1.1 的历史成功率作参考）。用户已指定模型时跳过。

### 2. 预检仓库对象（PR 模式强烈建议；跳过则可能 exit 4）

驱动的自动 fetch 走全局代理，对本机网关常失败。先手动直连补对象：

```powershell
$repo = "C:\PLAN\3FUI\t\fairies-local\review-repo"
git -C $repo -c http.proxy= -c https.proxy= fetch --no-tags `
  https://code.ffmpeg.org/FFmpeg/FFmpeg.git +master:refs/fairies/base-<PR号> +refs/pull/<PR号>/head:refs/fairies/pr-<PR号>
```

失败先重试一次（网络抖动）；仍失败再跑（会在错误信息里给出手动命令）。

### 3. 跑审查

```powershell
$exe = "C:\PLAN\3FUI\TEST\fairies-local\gui-avalonia\bin\Release\net11.0\win-x64\FairiesLocalGui.Avalonia.exe"
$cfg = Get-Content "$env:USERPROFILE\.config\magpie\settings.json" -Raw | ConvertFrom-Json
$env:OPENAI_API_KEY = $cfg.lanKey
$out = "C:\PLAN\3FUI\t\fairies-local\reviews\agent-<yyyyMMdd-HHmmss>-pr<PR号>"
& $exe --headless --repo $repo --pr <PR号> --author luoye-cpu `
  --model 'responses:<provider/model>' `
  --api-kind Responses --base-url 'http://127.0.0.1:7777/v1' --api-key-env OPENAI_API_KEY `
  --out $out
"EXIT=$LASTEXITCODE"
Get-Content "$out\result.json" -Raw
```

- 先不确定能否过时可用 `--dry-run` 只生成 request（不花钱）。
- 本地分支模式不用 `--pr`：EXE headless 目前只支持 PR 模式；本地 diff 走
  `TEST\fairies-local\run-local-review.ps1 -Repo <path> -Base master -Head <ref> -DryRun`（见该脚本帮助）。
- 超时兜底：`--timeout-seconds 1800`（可选）。

### 4. 汇报

向用户报告：classification、分段成功数、verdict 摘要、`runDir` 路径。
partial/no_verdict 时给出 `failedSegments` 与 result.json 的 error 原文。

## 常见故障

| 症状 | 处置 |
|---|---|
| exit 4「缺少 base/head 提交，自动 fetch 失败」 | 重做第 2 步（直连 fetch）；master 又前进了，base sha 变了属正常，重 fetch 即可 |
| `gitfile does not point to a valid repository` | `--repo` 用了坏仓库（如 sato-api），换健康仓库 |
| 401「无效的令牌」 | 上游 provider 凭据失效；换模型或让用户更新 magpie provider 凭据，不要重试 |
| 408 / 429 / 空回复 | 换模型（参考 AGENT-GUIDE.md §6），不要死循环重试 |
| verdict 为 `reply_no_verdict` | 分段全失败；查 `seg-XX/stdout.log` |

## 更多细节

完整参数表、模型历史成绩、Direct CLI 兜底路径：`C:\PLAN\3FUI\TEST\fairies-local\AGENT-GUIDE.md`。
