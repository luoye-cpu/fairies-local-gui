#!/usr/bin/env python3
"""包装 ``pr_review_wrapper.py`` 的本地入口。

职责：
  * 让 wrapper 支持 ``--project-facts-file FILE``（从 argv 中摘除该参数，再调用
    wrapper 的 ``parse_args``，因此 ``--help`` 能正常显示 wrapper 全部参数）；
  * 用本地分支（``master`` / ``origin/master`` / ``fforge/master``）读取
    ``fairy/project_facts.md`` 作为回退，绕过 wrapper 默认经由 remote 的读取——
    Windows 上 ``git ls-remote`` 在本机会崩溃，故不走 remote 探测；
  * 回退全部落空时记 warning 返回空字符串，绝不抛异常。

脚本可放在 ``TEST/fairies-local``，通过 ``__file__`` 推导工作区并定位
``_research/Fairies`` 作为 import 根；也可直接拷到 Fairies 源码目录运行。
"""

from __future__ import annotations

import logging
import sys
from pathlib import Path

logger = logging.getLogger("local_review_entry")

_LOCAL_FACTS_REVISIONS = ("master", "origin/master", "fforge/master")


def locate_fairies_dir() -> Path:
    """定位 Fairies 源码目录（含 ``pr_review_wrapper.py``）。

    优先级：环境变量 ``FAIRIES_SRC`` > 脚本自身所在目录 > 工作区布局
    ``<workspace>/_research/Fairies``（脚本在 ``<workspace>/TEST/fairies-local``）。
    """
    here = Path(__file__).resolve().parent

    env = None
    import os

    env = os.environ.get("FAIRIES_SRC")
    candidates: list[Path] = []
    if env:
        candidates.append(Path(env).expanduser())
    candidates.append(here)
    # here = <ws>/TEST/fairies-local -> parents[1] = <ws>
    if len(here.parents) >= 2:
        candidates.append(here.parents[1] / "_research" / "Fairies")

    for cand in candidates:
        if (cand / "pr_review_wrapper.py").is_file():
            return cand.resolve()
    return here.resolve()


_FAIRIES_DIR = locate_fairies_dir()
if str(_FAIRIES_DIR) not in sys.path:
    sys.path.insert(0, str(_FAIRIES_DIR))

import pr_review_wrapper  # noqa: E402  (需先调整 sys.path)
from git_util import git_show_file  # noqa: E402
from llm_prompt import project_facts_section  # noqa: E402

_PROJECT_FACTS_FILE: str | None = None


def read_project_facts_local(repo_root, relpath, facts_file):
    """project-facts 的本地读取，按以下优先级：

    1. ``facts_file``（``--project-facts-file``）指定的文件；文件不存在时抛
       ``FileNotFoundError``。
    2. ``repo_root/relpath`` 工作区文件（存在则直接读，不依赖 git）。
    3. 本地引用 ``master`` / ``origin/master`` / ``fforge/master`` 上的 ``relpath``。
    4. 都没有则记 warning 返回 ``""``（不抛异常）。

    优先读工作区文件的原因：带 upstream remote 的 FFmpeg 开发树里
    ``fairy/project_facts.md`` 存在于工作区，但本地没有 ``master`` 分支
    （``git cat-file -e master:`` 报 invalid object name），ref 回退必然落空。
    """
    if facts_file:
        path = Path(facts_file).expanduser()
        if not path.is_file():
            raise FileNotFoundError(f"--project-facts-file 指向的文件不存在：{path}")
        return project_facts_section(path.read_text(encoding="utf-8"))

    if repo_root is not None:
        worktree_path = Path(repo_root) / relpath
        if worktree_path.is_file():
            return project_facts_section(worktree_path.read_text(encoding="utf-8"))

    if repo_root is None:
        logger.warning("no repo root; project facts empty")
        return ""

    for revision in _LOCAL_FACTS_REVISIONS:
        text = git_show_file(repo_root, revision, relpath)
        if text is not None:
            return project_facts_section(text)

    logger.warning(
        "no local project facts at %s in any of %s", relpath, _LOCAL_FACTS_REVISIONS
    )
    return ""


def _patched_read_project_facts(repo_root, relpath):
    return read_project_facts_local(repo_root, relpath, _PROJECT_FACTS_FILE)


def install_patch() -> None:
    """用本地实现替换 wrapper 的 ``read_project_facts``。"""
    pr_review_wrapper.read_project_facts = _patched_read_project_facts


def extract_project_facts_file(argv: list[str]) -> tuple[str | None, list[str]]:
    """从 argv 中摘除 ``--project-facts-file FILE`` / ``--project-facts-file=FILE``。

    返回 ``(file, 清理后的 argv)``。缺失值时给出清晰报错。
    """
    facts_file: str | None = None
    cleaned: list[str] = []
    i = 0
    while i < len(argv):
        arg = argv[i]
        if arg == "--project-facts-file":
            if i + 1 >= len(argv):
                raise SystemExit("--project-facts-file 需要一个文件参数")
            facts_file = argv[i + 1]
            i += 2
            continue
        if arg.startswith("--project-facts-file="):
            facts_file = arg.split("=", 1)[1]
            i += 1
            continue
        cleaned.append(arg)
        i += 1
    return facts_file, cleaned


def main_entry(argv: list[str] | None = None) -> int:
    global _PROJECT_FACTS_FILE
    raw = list(sys.argv[1:] if argv is None else argv)
    facts_file, cleaned = extract_project_facts_file(raw)
    _PROJECT_FACTS_FILE = facts_file
    sys.argv = [sys.argv[0], *cleaned]
    install_patch()
    return pr_review_wrapper.main()


if __name__ == "__main__":
    raise SystemExit(main_entry())