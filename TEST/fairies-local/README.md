# Fairies 本地预审工具（Windows）

> 版本：0.1.11

- 仓库路径支持启动时自动检测：环境变量 `FAIRIES_FFMPEG_REPO` / `FFMPEG_REPO`、当前目录/工作区、用户目录常见位置、各盘符下的 `ffmpeg*` 目录；也可点「自动检测」或「浏览…」。检测条件是含 `.git` 和 `libavcodec` 的本地 FFmpeg clone。

本目录把 [Fairies](https://code.ffmpeg.org/michaelni/Fairies) 的 PR 审查能力
落到 Windows 本地：不依赖 gcli/forge/podman，也能对**本地 git 分支或工作区**的
diff 做一次 LLM 预审，产出一个 verdict JSON。它适合在正式推送/发帖前先自查。

## 目录内容

| 文件 | 作用 |
|---|---|
| `local_pr_review.py` | 构造 `pr_review_wrapper.py` 需要的 stdin JSON（`pull_request` / `patch` / `discussion` / `reviewer_username`），统计用 `git diff --numstat`。 |
| `local_review_entry.py` | 包装入口：让 wrapper 支持 `--project-facts-file`，并在本地读取 `project_facts.md`（绕过远程读取）。 |
| `model_catalog.py` | 按 API 协议类型（openai/responses/anthropic/gemini/system-one/openai-compatible）拉取模型列表（仅标准库 urllib），供 GUI「刷新模型列表」使用。 |
| `run-local-review.ps1` | pwsh7 一键驱动：准备 venv、生成 request、调用审查、落盘 verdict/日志。 |
| `run-gui.ps1` | GUI 启动器：默认启动正式版 Avalonia GUI；`-Wpf` 启动旧版 WPF GUI；`-Smoke` 冒烟。 |
| `gui-avalonia/` | **正式 GUI（Avalonia，MIT）**：PR 列表、API 类型/模型/effort、API key、运行与 verdict 展示。 |
| `gui/` | 旧版 WPF GUI（.NET 11，保留作对照/回退）。 |
| `AGENT-GUIDE.md` | **其他 agent 使用指南**：`--headless` 参数、模型列表、产物与错误处理。 |
| `README.md` | 本文件。 |

源码副本在 `../../_research/Fairies`（含本地 `fcntl.py` 兼容 shim）。本目录只放驱动脚本，
不改上游源码。

## 快速开始

```powershell
# 仅生成 request JSON，不调用模型
./run-local-review.ps1 -Repo <path-to-ffmpeg> -Base master -Head feature -DryRun

# 带工作区未提交改动
./run-local-review.ps1 -Repo C:\path\to\repo -Base master -Worktree -DryRun

# 真正调用（需先设置相应的 API key 环境变量）
$env:OPENAI_API_KEY = '...'
./run-local-review.ps1 -Repo C:\path\to\repo -Base master -Head feature -Model openai:<model-id>
```

单独使用两个 Python 脚本：

```powershell
python local_pr_review.py --repo C:\repo --base master --head feature --output request.json
Get-Content request.json -Raw | python local_review_entry.py --repo-root C:\repo --model openai:<model-id>
```

运行 `local_review_entry.py --help` 会显示 `pr_review_wrapper.py` 的全部参数
（`--project-facts-file` 已在入口内部摘除，不会触发未知参数错误）。

## 审查自己的 PR

除本地分支/工作区外，也可直接审查自己在 Forgejo 上的 PR。脚本会从
`code.ffmpeg.org` 拉取该 PR 的详情、完整 patch **和已有讨论**（含 Forgejo_Fairy
的审查评论），构造与本地模式相同的 request JSON；**只读取，不会向 PR 发帖或评审**。

列出自己的 PR（默认只看 open；`-State` 可取 `open`/`all`/`closed`，不需要 `-Repo`）：

```powershell
./run-local-review.ps1 -ListPrs -Author <your-login> -State open
./run-local-review.ps1 -ListPrs -Author <your-login> -State all
```

直接调用 Python（输出 JSON 数组，可 `--output` 落盘）：

```powershell
python local_pr_review.py --list-prs --author <your-login> --state open --output prs.json
```

审查自己的某个 PR（`-Repo` 是**本地 FFmpeg clone**，只用作源码上下文，源码解析由
`local_review_entry.py --repo-root` 使用；建议用包含该 PR 分支的 clone）：

```powershell
# 只生成 request（不调模型），例如 PR <pr-number>
./run-local-review.ps1 -Pr <pr-number> -Repo <path-to-ffmpeg> -DryRun

# 真正审查
$env:OPENAI_API_KEY = '...'
./run-local-review.ps1 -Pr <pr-number> -Repo <path-to-ffmpeg> -Model openai:<model-id>
```

等价的直接调用：

```powershell
python local_pr_review.py --repo <path-to-ffmpeg> --pr <pr-number> --author <your-login> --output request-<pr-number>.json
```

说明：

- `--pr` 默认只允许 `--author`（默认 `<your-login>`）自己的 PR；审查他人 PR 需加
  `--allow-other-author`。
- `--repo` 在 `--pr` 模式下仍必填（供 wrapper 构建源码上下文）；只有 `--list-prs` 可省略。
- Forgejo 基地址/仓库可用 `--forge-url`、`--forge-repo` 覆盖；设置环境变量
  `FORGE_TOKEN` 可提高匿名限流额度（脚本绝不打印该 token）。
- 列表模式用服务端 `created_by` 过滤拿候选（本仓库约 77 条、2 页），避免翻遍全仓
  5000+ PR；`/issues` 不含 head/base 信息，故再并发请求 `/pulls/{n}` 详情补齐
  `head_sha/head_ref/base_ref/mergeable`（单条约 0.8s，并发后整体仍 <30s）。

## 三档部署

**A. 最小静态审查（本工具）**
只做静态 diff 审查：把 patch + 变更文件内容交给 LLM，不编译、不跑测试。
依赖：Git、Python 3.12（venv 与 openai wheel 已就绪）。无需 podman、无需 Forgejo。

**B. 加 podman shell（模型可编译/跑测试）**
在 A 基础上增加 WSL2 + podman，并配置 Fairies 的 `provision_remote`
（`podman_host.py` / `podman_repos.py` 负责容器与仓库准备），让模型能在容器里执行
`make`、FATE 等命令。这一步需要 Linux 侧环境，Windows 原生跑不起来。

**C. 完整 Forgejo Fairy 服务（持续审查 + 自动发帖）**
部署 gcli + agent + worker（`fairy.py` / `agent.py` / `worker.py`），由 Forgejo 事件
驱动、自动在 PR 上发帖。这是上游完整形态，POSIX 优先，需要真实 `fcntl`（多进程锁），
**不能**用本目录的 Windows `fcntl` shim。

## 前置条件

- **Git**：需在 PATH 中（本机默认在 `C:\Program Files\Git\cmd`，驱动脚本会自动加入 PATH）。
- **Python**：3.12（`run-local-review.ps1` 会在 `t\fairies-local\venv` 自建 venv，
  并开启 `include-system-site-packages`；从 `_scratch\fairies-wheels` 离线安装
  openai/distro/jiter/sniffio）。
- 运行真正审查时所需的 **API key 环境变量**（按所用 API 类型设置其一，或在 GUI 中手动填写）：
  - `OPENAI_API_KEY`（OpenAI / Responses；System One 拉取模型也用它）
  - `ANTHROPIC_API_KEY`
  - `GEMINI_API_KEY`

## 已知限制

- **`fcntl` shim 仅单进程**：`_research/Fairies/fcntl.py` 是 no-op 锁，只适用于本机
  单进程预审；多进程 Fairy 服务（agent + worker）必须用真实 `fcntl`（Linux/WSL）。
- **Windows Git 的 `git ls-remote` 在本机崩溃**：因此 `local_review_entry.py` 用
  `read_project_facts_local` 绕过 wrapper 默认的 remote 读取，改为按优先级：
  `--project-facts-file` → 工作区 `fairy/project_facts.md` → 本地 refs
  `master` / `origin/master` / `fforge/master` → 空串（warning）。
- **无 podman 时只是静态审查**：模型看不到编译/测试结果，结论仅基于 patch 与源码文本。
- **不自动发帖**：本工具只在本地产出 verdict JSON，不会向 Forgejo 提交任何评论或评审。
## 桌面 GUI（Avalonia 正式版）

`gui-avalonia/` 是正式 GUI（Avalonia 12 / .NET 11，MIT）；`gui/` 为旧版 WPF（.NET 11，保留作对照/回退）。
两者功能对齐，均由 `run-gui.ps1` 启动：

```powershell
./run-gui.ps1            # 正式版 Avalonia
./run-gui.ps1 -Smoke     # 冒烟：加载后约 1.5 秒自动关闭
./run-gui.ps1 -Wpf       # 旧版 WPF
```

### 直接运行 EXE

不需要每次经过 `dotnet run`：先构建一次 Release EXE，之后双击或直接运行：

```powershell
pwsh -File TEST\fairies-local\build-gui-exe.ps1
# 输出：TEST\fairies-local\gui-avalonia\bin\Release\net11.0\win-x64\FairiesLocalGui.Avalonia.exe
```

- 默认是**自包含文件夹**版本（同目录依赖完整，目标机器无需安装 .NET 11，双击 EXE 即可启动）；
- `-FrameworkDependent` 可构建框架依赖版本（体积小，但目标机器需装 .NET 11）；
- `-SingleFile` 生成单文件（约 105MB，需可写的 `DOTNET_BUNDLE_EXTRACT_BASE_DIR`；本机该变量指向的目录可能不可写，失败时改用默认文件夹版）。

功能点：

- 顶部：仓库路径（默认 `<path-to-ffmpeg>`）、作者（默认 `<your-login>`）、状态
  （open/all/closed）、`刷新我的 PR`。
- 左侧：PR 列表（编号/标题/状态/head SHA 前 10/更新时间），选中显示详情（标题/编号/head/base/
  变更行数/更新时间/URL）；启动自动刷新一次，失败只提示不崩溃。
- 右侧：API 类型分段（OpenAI/Responses/Anthropic/Gemini/System One）+ 手动输入 API 地址/Key；
  Model 为**动态下拉（ComboBox）**，候选完全来自「刷新模型列表」拉取的 API `/models`（不支持手输模型）；
  Effort（默认/low/medium/high/xhigh，spec=`apiKind:model[@effort]`）、API key（仅内存、注入子进程，不落盘）、
  项目事实文件、`DryRun`（默认勾选）、生成请求/开始审查/取消/打开输出目录。
- 结果区：classification 着色徽章（approve/minor_issues_approve/moderate_issues/major_issues）
  + message 只读可滚动、实时日志、状态栏（空闲/运行中/成功/失败 + 退出码）。
- 运行机制：优先 `t/fairies-local/venv/Scripts/python.exe`；从可执行目录向上定位含
  `TEST/fairies-local` 的工作区根；输出 `t/fairies-local/reviews/gui-<yyyyMMdd-HHmmss>/`
  下的 `request.json` / `verdict.json` / `review.log`；异步读 stdout/stderr；取消即 Kill 进程树；
  API key 按 provider 注入子进程环境，并补 Git PATH 与 `PYTHONUTF8`。

### API 类型（仅 5 种，无供应商预设）

审查设置区只有 5 个 **API 类型** 分段，**不列出任何供应商快捷项，也不内置任何模型名**：

| 类型 | 说明 | Fairies spec | 模型拉取协议 |
|---|---|---|---|
| OpenAI | OpenAI Chat Completions（OpenAI 风格网关通用） | `openai:` | `openai` |
| Responses | OpenAI 较新的 API：推理、内置工具项、加密推理。Fairies 审查器使用它。 | `openai:` | `responses` |
| Anthropic | Anthropic Messages API | `anthropic:` | `anthropic` |
| Gemini | Google Gemini generateContent API | `gemini:` | `gemini` |
| System One | System One API（当前 Fairies 审查器暂不支持审查） | —（禁用审查） | `system-one` |

- **地址/Key 手动输入**：`API 地址`、`API Key` 均自行填写（无默认供应商地址）；**不内置任何模型 ID/预设**。
- **Model 为动态下拉（ComboBox）**：候选**完全来自**「刷新模型列表」拉取的 API `/models`；点击即可随时刷新，
  不支持文本手输模型。未拉取/未选择时「开始审查」会提示先刷新并选择。
- **刷新模型列表与能力**：点「刷新模型列表」→ `model_catalog.py` 按当前 API 类型 + 你填的 `API 地址` 请求
  `GET {base}/models`，解析返回的 `id` 与 capabilities（`owned_by / context_length / max_input_tokens /
  max_output_tokens / modalities / tool_call / reasoning_levels / supported_parameters` 等）。下拉项显示
  「DisplayName · id」；选中模型时下方显示能力摘要，**API 未返回的字段显示「未知」，不猜测、不填默认值**。
- **地址注入**：OpenAI/Responses 审查时注入 `OPENAI_BASE_URL=<API 地址>` 与 `OPENAI_API_KEY`；
  Anthropic/Gemini 仅注入各自 Key（`ANTHROPIC_API_KEY` / `GEMINI_API_KEY`），Fairies 后端固定端点。
- **System One**：当前 Fairies 审查器不支持审查，「开始审查」禁用并提示；可手动填地址/Key，模型列表可尝试拉取（不保证）。
- **任意 OpenAI 兼容网关**：选 `Responses`，API 地址填该网关的 `/v1` 地址，Key 手动粘贴；点「刷新模型列表」即可。不内置任何网关/模型预设。
- key 仅经子进程环境注入，不出现在命令行/日志，不落盘；`model_catalog.py` 错误消息脱敏，绝不打印 key。

> 刷新失败时来源提示显示「刷新失败：…（保留上次列表）」，日志记录原因，不崩溃；下拉保留上一次成功拉取的候选。

## 用户设定保存

GUI 会在关闭窗口及关键操作（切换 API 类型、应用 Key、选择模型、改 Effort/DryRun、地址失焦等）后自动保存设置：

- 路径：优先 `%APPDATA%\FairiesLocalGui\settings.json`；无写权限时自动回退到 `%LOCALAPPDATA%\FairiesLocalGui\settings.json` 或工作区 `t\fairies-local\settings.json`（UTF-8 JSON，原子写入：唯一临时文件再替换）。
  可选设置环境变量 `FAIRIES_GUI_SETTINGS_PATH` 覆盖该路径（便于测试/便携部署；默认仍是上述 Roaming 路径）。
- 保存字段：`ApiKind`（OpenAI/Responses/Anthropic/Gemini/SystemOne）、`ApiBaseUrl`、`ModelId`、`RepoPath`、
  `Author`、`State`、`Effort`、`ProjectFactsFile`、`DryRun`、`SaveApiKey`、`ApiKeyProtected`。
- **API Key 可选加密保存**：勾选「保存 API Key（DPAPI 加密，仅当前用户）」时，用 **Windows DPAPI（CurrentUser，
  crypt32 的 `CryptProtectData`/`CryptUnprotectData`）** 加密后以 Base64 存入 `ApiKeyProtected`；**绝不保存明文、不写日志**。
  取消勾选或 Key 留空则不保存（Key 仅在本次会话内存中使用，并按 provider 注入子进程环境）。
- 重置：删除当前实际使用的 settings.json（优先 `%APPDATA%`，受限时在工作区 `t\fairies-local`）即恢复默认。
- 限制：DPAPI 密文绑定「当前 Windows 用户 + 本机」，换用户/换机器无法解密（回退为无 Key，需重填）。

## 语言切换 / Language\n\n- 顶部 `语言 / Language` 可选择 `中文` / `English`；默认中文，选择结果保存到 `settings.json` 的 `Language` 字段。\n- 覆盖主界面静态文案、按钮、占位符、DataGrid 列头、API 类型说明、状态栏等；后端 stderr 日志保持原文。\n\n## 每个 PR 的独立配置

- 选择 PR 后，右侧设置区会加载该 PR 的独立配置（如果已保存）。
- 修改 API 类型、API 地址、Model、Effort、项目事实文件、DryRun 后，点「保存为当前 PR」。
- 「清除 PR 配置」恢复全局默认。
- 批量审查时每个 PR 使用自己的配置；未配置的 PR 使用全局默认。
- PR 配置保存在 settings.json 的 `PrSettings` 字典中；API Key 仍按 DPAPI 密文保存。

## 审查阶段状态与 PR 详情

### 审查阶段状态

审查期间，PR 列表的「审查状态」列按后端 `workset` 文件实时显示阶段，而不是只有「审查中 / 完成」两个值。

| 阶段 | 显示 | 说明 |
|---|---|---|
| Idle | 空闲 | 尚未开始 |
| Queued | 已排队 | 等待调度 |
| Preparing | 准备中 | 正在生成 request |
| Triaging | 预筛 | 后台分诊中 |
| Reviewing | 审查中 | 正在执行审查，附带进度 `x/y` |
| Combining | 综合 | 合并多路结果 |
| Vetting | 复核 | 人工复核中 |
| Done | 完成 | 审查结束 |
| Failed | 失败 | 审查失败 |
| Cancelled | 已取消 | 用户取消 |

- 阶段来源：`WorksetWatcher` 每 500ms 读取 `workset.json`；文件缺失、损坏或不可解析时保留上次阶段，不回落为 Idle。
- 阶段映射：`triage` → 预筛、`review` → 审查中、`combine` → 综合、`vet` → 复核，其余归入准备中。
- 进度明细：`reviewer_progress` 输出 `(已完成 + 运行中) / 总数`，显示为「审查中 (2/3)」。
- 状态列以 `ReviewStateBrushConverter` 按阶段着色，随语言切换中英文文案。

### 双击查看 PR 详情

- 在 PR 列表双击任意行，打开独立 `PrDetailWindow`，展示标题、编号、作者、base/head、变更文件数、标签与正文。
- 详情窗口左侧为文件树（按目录分组），右侧上方为只读正文，下方为所选文件的 unified diff。
- 单击文件树切换 `DiffViewer` 显示对应文件的 diff；`Ctrl+C` 复制当前文件路径。
- 详情数据优先读取本地缓存的 `request.json`；未命中时按需生成，不调用模型。
- 双击未审查的 PR 仅生成 request，不触发 LLM 调用。

## 发布与许可证

- GUI 自身（`gui-avalonia/` 与旧版 `gui/`）按 **MIT** 发布；**Unofficial GUI, not affiliated with
  michaelni/FFmpeg**。
- GUI 以**独立进程**调用 Fairies（`local_pr_review.py` / `local_review_entry.py` 及
  `_research/Fairies` 源码）。Fairies 采用 **GPLv2**，与 GUI 分属不同进程、仅通过命令行与标准流
  交互（聚合而非衍生），因此 GUI 可独立按 MIT 分发。
- **不得把 Fairies 源码或二进制直接打包进 GUI 发布包**。若确需随包分发 Fairies，则整个发布包须按
  **GPLv2** 合规：附 `COPYING`（GPLv2 全文）与相应源码，并提供获取源码的途径。
- 本工具**只读** PR，不会向 Forgejo 提交任何评论或评审。