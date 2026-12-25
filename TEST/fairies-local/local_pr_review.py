#!/usr/bin/env python3
"""构造 Fairies ``pr_review_wrapper.py`` 所需的 stdin JSON。

三种模式：

* **本地模式**（默认）：从本地 git 分支/工作区构造 request：

      python local_pr_review.py --repo <仓库> [--base master] [--head HEAD]
                                [--worktree] [--output request.json]

* **PR 模式**（``--pr N``）：从 Forgejo 拉取某个 PR 的详情 + patch + 讨论，
  构造与本地模式相同结构的 request（``discussion`` 为列表，供 LLM 读取历史讨论，
  例如 Forgejo_Fairy 的审查评论）：

      python local_pr_review.py --repo <本地 clone> --pr <pr-number>
                                [--author <your-login>] [--output request.json]

  ``--repo`` 仍必填：它只用于驱动侧给 wrapper 的 ``--repo-root`` 提供源码上下文，
  本脚本在 PR 模式下不调用 git。

* **列表模式**（``--list-prs``）：分页列出某作者的 PR（默认只看 open）：

      python local_pr_review.py --list-prs [--author <your-login>]
                                [--state open|all|closed] [--output prs.json]

输出的 JSON 就是直接喂给 ``pr_review_wrapper.py`` 的标准输入；字段布局遵循
wrapper 模块 docstring 里约定的 ``pull_request`` / ``patch`` / ``discussion`` /
``reviewer_username`` 结构。本地模式的 git 调用均为 ``subprocess`` 列表形式，
兼容 Windows（不经过 shell）；PR/列表模式只用标准库 ``urllib.request``，不新增依赖。

可选环境变量 ``FORGE_TOKEN``：设置后作为 ``Authorization: token <token>`` 发送，
用于提高 Forgejo 的匿名限流额度；脚本绝不打印该 token。
"""

from __future__ import annotations

import argparse
import json
import os
import subprocess
import sys
import time
import urllib.error
import urllib.parse
import urllib.request
from concurrent.futures import ThreadPoolExecutor
from datetime import datetime, timezone
from pathlib import Path

DEFAULT_FORGE_URL = "https://code.ffmpeg.org"
DEFAULT_FORGE_REPO = "FFmpeg/FFmpeg"
DEFAULT_AUTHOR = ""
DEFAULT_REVIEWER = "local"
PAGE_SIZE = 50
HTTP_TIMEOUT = 30
HTTP_RETRIES = 2
HTTP_RETRY_DELAYS = (0.5, 1.0)


# --------------------------------------------------------------------------- #
# 本地模式：git
# --------------------------------------------------------------------------- #
def _git_executable() -> str:
    """Allow the GUI to pass a Git build with HTTPS support via GIT_EXE."""
    return os.environ.get("GIT_EXE") or "git"


def _run_git(repo: Path, args: list[str]) -> str:
    """运行 ``git -C <repo> <args...>`` 并返回 stdout；失败时抛出清晰错误。"""
    cmd = [_git_executable(), "-C", str(repo), *args]
    try:
        cp = subprocess.run(
            cmd,
            check=False,
            text=True,
            encoding="utf-8",
            errors="replace",
            capture_output=True,
        )
    except FileNotFoundError as exc:
        raise SystemExit(
            "找不到 git 可执行文件；请把 Git 的 cmd 目录（例如 "
            "'C:\\Program Files\\Git\\cmd'）加入 PATH"
        ) from exc
    if cp.returncode != 0:
        detail = cp.stderr.strip() or cp.stdout.strip()
        raise SystemExit(f"git 命令失败（退出码 {cp.returncode}）：{' '.join(cmd)}\n{detail}")
    return cp.stdout


def _parse_numstat(text: str) -> tuple[int, int, int]:
    """把 ``git diff --numstat`` 的输出汇总成 (additions, deletions, changed_files)。"""
    additions = 0
    deletions = 0
    changed = 0
    for line in text.splitlines():
        if not line.strip():
            continue
        parts = line.split("\t")
        if len(parts) < 3:
            continue
        changed += 1
        add, dele = parts[0], parts[1]
        # 二进制文件在 numstat 里显示为 "-"，不计入行数。
        if add.isdigit():
            additions += int(add)
        if dele.isdigit():
            deletions += int(dele)
    return additions, deletions, changed


def _resolve_head_ref(repo: Path, head: str) -> str:
    if head != "HEAD":
        return head
    name = _run_git(repo, ["rev-parse", "--abbrev-ref", "HEAD"]).strip()
    return name or head


def _resolve_base_sha(repo: Path, base: str, head: str) -> str:
    """三点 diff 的起点：merge-base(base, head)，保证与 ``base...head`` 一致。"""
    try:
        sha = _run_git(repo, ["merge-base", base, head]).strip()
        if sha:
            return sha
    except SystemExit:
        pass
    return _run_git(repo, ["rev-parse", "--verify", base]).strip()


def build_local_request(repo: Path, base: str, head: str, worktree: bool,
                        reviewer_username: str) -> dict:
    # 前置校验：必须是有效工作树。
    inside = _run_git(repo, ["rev-parse", "--is-inside-work-tree"]).strip()
    if inside != "true":
        raise SystemExit(f"不是 git 工作树：{repo}")

    head_sha = _run_git(repo, ["rev-parse", "--verify", head]).strip()
    base_sha = _resolve_base_sha(repo, base, head)
    head_ref = _resolve_head_ref(repo, head)
    base_ref = base

    if worktree:
        patch = _run_git(repo, ["diff", base])
        additions, deletions, changed_files = _parse_numstat(
            _run_git(repo, ["diff", "--numstat", base])
        )
    else:
        rng = f"{base}...{head}"
        patch = _run_git(repo, ["diff", rng])
        additions, deletions, changed_files = _parse_numstat(
            _run_git(repo, ["diff", "--numstat", rng])
        )

    title = _run_git(repo, ["log", "-1", "--format=%s", head]).strip()
    body = _run_git(repo, ["log", "-1", "--format=%b", head]).strip()
    author = _run_git(repo, ["log", "-1", "--format=%an", head]).strip()

    return {
        "pull_request": {
            "number": 0,
            "title": title,
            "body": body,
            "author": author,
            "html_url": "",
            "base_ref": base_ref,
            "head_ref": head_ref,
            "base_sha": base_sha,
            "head_sha": head_sha,
            "additions": additions,
            "deletions": deletions,
            "changed_files": changed_files,
            "submodule_changes": [],
            "auto_merge": False,
        },
        "patch": patch,
        "patch_truncated": False,
        "discussion": "",
        "reviewer_username": reviewer_username,
    }


# --------------------------------------------------------------------------- #
# Forgejo HTTP（只用 urllib）
# --------------------------------------------------------------------------- #
def _forge_base(forge_url: str, forge_repo: str) -> str:
    return f"{forge_url.rstrip('/')}/api/v1/repos/{forge_repo.strip('/')}"


def _http_get(forge_url: str, forge_repo: str, path: str, *, as_json: bool,
              timeout: int = HTTP_TIMEOUT):
    """GET ``<base><path>``；出错时给出清晰 ``SystemExit``（绝不打印 token）。"""
    url = _forge_base(forge_url, forge_repo) + path
    headers = {"User-Agent": "fairies-local-pr-review"}
    headers["Accept"] = "application/json" if as_json else "text/plain, */*"
    token = os.environ.get("FORGE_TOKEN")
    if token:
        headers["Authorization"] = f"token {token}"
    req = urllib.request.Request(url, headers=headers)
    last_exc: BaseException | None = None
    for attempt in range(HTTP_RETRIES + 1):
        try:
            with urllib.request.urlopen(req, timeout=timeout) as resp:
                raw = resp.read()
            break
        except urllib.error.HTTPError as exc:
            # 4xx/5xx 是服务端明确应答，重试无意义。
            raise SystemExit(f"Forgejo 请求失败（HTTP {exc.code} {exc.reason}）：{url}") from exc
        except urllib.error.URLError as exc:
            last_exc = exc
            failure = f"Forgejo 网络错误：{url}\n{exc.reason}"
        except TimeoutError as exc:
            last_exc = exc
            failure = f"Forgejo 请求超时（{timeout}s）：{url}"
        if attempt >= HTTP_RETRIES:
            raise SystemExit(failure) from last_exc
        time.sleep(HTTP_RETRY_DELAYS[attempt])

    text = raw.decode("utf-8", errors="replace")
    if not as_json:
        return text
    try:
        return json.loads(text)
    except json.JSONDecodeError as exc:
        raise SystemExit(f"Forgejo 返回的 JSON 无法解析：{url}\n{exc}") from exc


def _paginate(forge_url: str, forge_repo: str, path: str, *, timeout: int = HTTP_TIMEOUT) -> list:
    """每页 50 条，循环到某页返回不足 50 条为止。``path`` 可自带 ``?query``。"""
    sep = "&" if "?" in path else "?"
    out: list = []
    page = 1
    while True:
        url_path = f"{path}{sep}limit={PAGE_SIZE}&page={page}"
        data = _http_get(forge_url, forge_repo, url_path, as_json=True, timeout=timeout)
        if not isinstance(data, list):
            raise SystemExit(f"Forgejo 列表接口返回的不是数组：{url_path}")
        out.extend(data)
        if len(data) < PAGE_SIZE:
            break
        page += 1
    return out


# --------------------------------------------------------------------------- #
# 讨论构建（等价于 forge_item.build_llm_discussion，timeline 不拉）
# --------------------------------------------------------------------------- #
def _iso_to_dt(value) -> datetime | None:
    if not isinstance(value, str) or not value.strip():
        return None
    text = value.strip()
    if text.endswith("Z"):
        text = text[:-1] + "+00:00"
    try:
        dt = datetime.fromisoformat(text)
    except ValueError:
        return None
    if dt.tzinfo is None:
        dt = dt.replace(tzinfo=timezone.utc)
    return dt


def _first_dt(item: dict, *keys: str) -> datetime | None:
    for key in keys:
        dt = _iso_to_dt(item.get(key))
        if dt is not None:
            return dt
    return None


def _discussion_time(item: dict) -> datetime:
    return _first_dt(item, "submitted_at", "created_at", "updated_at") \
        or datetime.min.replace(tzinfo=timezone.utc)


def _author_login(user) -> str:
    user = user or {}
    for key in ("login", "username", "full_name"):
        value = user.get(key)
        if isinstance(value, str) and value:
            return value
    return "?"


def _authorship(user) -> dict:
    user = user or {}
    author = _author_login(user)
    full_name = user.get("full_name")
    fields = {"author": author}
    if full_name and full_name != author:
        fields["author_full_name"] = full_name
    return fields


def normalize_review_state(state: str | None) -> str | None:
    if not state:
        return None
    s = state.strip().upper().replace("-", "_").replace(" ", "_")
    mapping = {
        "APPROVE": "APPROVED",
        "APPROVED": "APPROVED",
        "REQUEST_CHANGES": "CHANGES_REQUESTED",
        "REQUESTED_CHANGES": "CHANGES_REQUESTED",
        "CHANGES_REQUESTED": "CHANGES_REQUESTED",
        "REJECTED": "CHANGES_REQUESTED",
        "COMMENT": "COMMENTED",
        "COMMENTED": "COMMENTED",
        "PENDING": "PENDING",
    }
    return mapping.get(s, s)


def _review_of(review_comment: dict):
    return review_comment.get("pull_request_review_id") or review_comment.get("review_id")


def build_discussion(comments: list, reviews: list, review_comments: list) -> list:
    """合并 issue 评论 + reviews + 行级评论，按时间排序，返回列表。

    与 ``forge_item.build_llm_discussion`` 一致地：跳过空 body 的评论/行级评论；
    空 body 的 review 仅在 state 为 APPROVED/CHANGES_REQUESTED 或该 review 有
    行级评论时保留。
    """
    items: list[dict] = []

    for comment in comments:
        body = comment.get("body")
        if not isinstance(body, str):
            body = ""
        if not body.strip():
            continue
        items.append({
            "kind": "comment",
            "id": comment.get("id"),
            **_authorship(comment.get("user")),
            "created_at": comment.get("created_at"),
            "updated_at": comment.get("updated_at"),
            "url": comment.get("html_url"),
            "body": body,
        })

    commented = {_review_of(rc) for rc in review_comments}
    for review in reviews:
        body = review.get("body")
        if not isinstance(body, str):
            body = ""
        if not body.strip():
            state = normalize_review_state(review.get("state"))
            if state not in ("APPROVED", "CHANGES_REQUESTED") and review.get("id") not in commented:
                continue
            body = ""
        items.append({
            "kind": "review",
            "id": review.get("id"),
            **_authorship(review.get("user")),
            "state": review.get("state"),
            "submitted_at": review.get("submitted_at"),
            "updated_at": review.get("updated_at"),
            "commit_id": review.get("commit_id"),
            "body": body,
        })

    for comment in review_comments:
        body = comment.get("body")
        if not isinstance(body, str):
            body = ""
        if not body.strip():
            continue
        items.append({
            "kind": "review_comment",
            "id": comment.get("id"),
            "review_id": _review_of(comment),
            **_authorship(comment.get("user")),
            "created_at": comment.get("created_at"),
            "updated_at": comment.get("updated_at"),
            "path": comment.get("path"),
            "line": comment.get("line") if comment.get("line") is not None else comment.get("position"),
            "old_line": comment.get("old_line") if comment.get("old_line") is not None
            else comment.get("original_position"),
            "side": comment.get("side"),
            "commit_id": comment.get("commit_id"),
            "original_commit_id": comment.get("original_commit_id"),
            "diff_hunk": comment.get("diff_hunk"),
            "body": body,
        })

    items.sort(key=_discussion_time)
    return items


# --------------------------------------------------------------------------- #
# PR 模式
# --------------------------------------------------------------------------- #
def _fetch_label_names(pr: dict) -> list[str]:
    return [x.get("name") for x in pr.get("labels") or [] if isinstance(x, dict) and x.get("name")]


def _fetch_pr_discussion(forge_url: str, forge_repo: str, number: int) -> list:
    comments = _paginate(forge_url, forge_repo, f"/issues/{number}/comments")
    reviews = _paginate(forge_url, forge_repo, f"/pulls/{number}/reviews")

    review_comments: list = []
    for review in reviews:
        review_id = review.get("id")
        try:
            rcs = _paginate(forge_url, forge_repo, f"/pulls/{number}/reviews/{review_id}/comments")
        except SystemExit:
            # 单个 review 的行级评论拉取失败可跳过，不阻塞整体审查。
            rcs = []
        for rc in rcs:
            if not _review_of(rc):
                rc["pull_request_review_id"] = review_id
        review_comments.extend(rcs)

    return build_discussion(comments, reviews, review_comments)


def ensure_pr_commits(repo: Path, request: dict, forge_url: str, forge_repo: str,
                      pr_number: int) -> None:
    """Fetch missing PR base/head objects from Forgejo when possible.

    Local FFmpeg trees are often incomplete.  Instead of failing inside
    Fairies with ``fatal: bad object <base>``, try a direct fetch without
    requiring a configured remote; if it still fails, raise one actionable
    message rather than a Python traceback.
    """
    pr = request.get("pull_request") or {}
    base_sha = str(pr.get("base_sha") or "")
    head_sha = str(pr.get("head_sha") or "")
    if not base_sha or not head_sha:
        return

    git = _git_executable()

    def has_object(sha: str) -> bool:
        cp = subprocess.run(
            [git, "-C", str(repo), "cat-file", "-e", sha],
            check=False,
            capture_output=True,
        )
        return cp.returncode == 0

    if all(has_object(sha) for sha in (base_sha, head_sha)):
        return

    base_ref = str(pr.get("base_ref") or "master")
    url = f"{forge_url.rstrip('/')}/{forge_repo}.git"
    refspecs = [
        f"+{base_ref}:refs/fairies/base-{pr_number}",
        f"+refs/pull/{pr_number}/head:refs/fairies/pr-{pr_number}",
    ]

    def fetch_once(extra: list[str] | None = None, *, no_proxy: bool = False,
                   remote: str | None = None) -> tuple[bool, str]:
        cmd = [
            git, "-C", str(repo),
            # core.fsmonitor=false: the checkout carries worktree-specific
            # fsmonitor daemons whose IPC socket can be stale; every git
            # command then prints fsmonitor_ipc__send_query errors.
            "-c", "core.fsmonitor=false",
        ]
        if no_proxy:
            # The global git config routes through 127.0.0.1:10808; when the
            # proxy cannot reach Forgejo, retry without it (direct access
            # works on this host).
            cmd += ["-c", "http.proxy=", "-c", "https.proxy="]
        target = [remote] if remote else [url]
        # --no-write-fetch-head: do not touch <gitdir>/FETCH_HEAD.  Reviews
        # run while the user may be committing/reviewing in the same
        # worktree; writing FETCH_HEAD then fails with "Permission denied"
        # on Windows, even though the refs themselves update fine.
        cmd += ["fetch", "--no-tags", "--no-write-fetch-head",
                *target, *(extra or refspecs)]
        cp = subprocess.run(
            cmd, check=False, text=True, encoding="utf-8",
            errors="replace", capture_output=True,
        )
        return cp.returncode == 0, (cp.stderr or cp.stdout or "").strip()

    def fetch(extra: list[str] | None = None, *,
              remote: str | None = None) -> tuple[bool, str]:
        """Fetch via proxy, then direct, retrying transient lock failures.

        The direct fallback runs after ANY failure (not only text-matched
        proxy errors): the proxy drops TLS connections ("unexpected eof")
        as well, and both paths can transiently fail while another git
        process holds a lock in the same repo.
        """
        detail = ""
        for attempt in range(3):
            for no_proxy in (False, True):
                ok, detail = fetch_once(extra, no_proxy=no_proxy, remote=remote)
                if ok:
                    return True, detail
            if attempt < 2:
                time.sleep(1.5 * (attempt + 1))
        return False, detail

    def configured_forge_remote() -> str | None:
        """A configured remote whose URL is exactly the forge repo URL."""
        target = url.rstrip("/").lower()
        cp = subprocess.run(
            [git, "-C", str(repo), "remote", "-v"],
            check=False, text=True, encoding="utf-8", errors="replace",
            capture_output=True,
        )
        for line in (cp.stdout or "").splitlines():
            parts = line.split()
            if len(parts) >= 2 and "(fetch)" in line:
                if parts[1].rstrip("/").lower() == target:
                    return parts[0]
        return None

    head_refspec = [f"+refs/pull/{pr_number}/head:refs/fairies/pr-{pr_number}"]
    base_refspec = [f"+{base_ref}:refs/fairies/base-{pr_number}"]
    detail = ""

    # The PR head is a small fetch; request it first so a slow direct
    # connection is not asked to download a whole branch in one go.
    if not has_object(head_sha):
        ok, detail = fetch(head_refspec)

    # The base ref may carry a large history: prefer a configured remote
    # (incremental fetch), fall back to the full URL.  Dead local-path
    # remotes (e.g. an old clone path) are skipped by the host check.
    if not has_object(base_sha):
        remote = configured_forge_remote()
        ok, detail = (False, "")
        if remote:
            ok, detail = fetch(base_refspec, remote=remote)
        if not ok:
            ok, detail = fetch(base_refspec)

    if not all(has_object(sha) for sha in (base_sha, head_sha)):
        shallow = subprocess.run(
            [git, "-C", str(repo), "rev-parse", "--is-shallow-repository"],
            check=False, text=True, capture_output=True,
        ).stdout.strip().lower() == "true"
        if shallow:
            ok, detail = fetch(["--unshallow", base_ref])
        if not ok or not all(has_object(sha) for sha in (base_sha, head_sha)):
            raise SystemExit(
                f"本地仓库缺少 PR #{pr_number} 的 base/head 提交，自动 fetch 失败。\n"
                f"仓库：{repo}\nbase：{base_sha}\nhead：{head_sha}\n"
                f"请确认仓库可访问 {url}，或手动执行：\n"
                f"  git -C \"{repo}\" fetch --no-tags {url} "
                f"+{base_ref}:refs/fairies/base-{pr_number} +refs/pull/{pr_number}/head:refs/fairies/pr-{pr_number}\n"
                f"错误：{detail}"
            )


def build_pr_request(forge_url: str, forge_repo: str, number: int, *,
                     author: str, allow_other_author: bool,
                     reviewer_username: str, timeout: int = HTTP_TIMEOUT) -> dict:
    pr = _http_get(forge_url, forge_repo, f"/pulls/{number}", as_json=True, timeout=timeout)
    if not isinstance(pr, dict):
        raise SystemExit(f"Forgejo PR 详情返回的不是对象：/pulls/{number}")

    pr_author = (pr.get("user") or {}).get("login")
    if pr_author != author and not allow_other_author:
        raise SystemExit(
            f"PR #{number} 的作者是 {pr_author!r}，不是 --author={author!r}；"
            "如需审查他人 PR，请加 --allow-other-author。"
        )

    patch = _http_get(forge_url, forge_repo, f"/pulls/{number}.patch",
                      as_json=False, timeout=timeout)
    discussion = _fetch_pr_discussion(forge_url, forge_repo, number)

    pull_request = {
        "number": pr.get("number", number),
        "title": pr.get("title") or "",
        "body": pr.get("body") or "",
        "author": pr_author or "",
        "author_full_name": (pr.get("user") or {}).get("full_name") or "",
        "html_url": pr.get("html_url") or "",
        "base_ref": (pr.get("base") or {}).get("ref") or "",
        "head_ref": (pr.get("head") or {}).get("ref") or "",
        "base_sha": (pr.get("base") or {}).get("sha") or "",
        "head_sha": (pr.get("head") or {}).get("sha") or "",
        "additions": pr.get("additions", 0),
        "deletions": pr.get("deletions", 0),
        "changed_files": pr.get("changed_files", 0),
        "labels": _fetch_label_names(pr),
        "submodule_changes": [],
        "auto_merge": False,
    }
    if "mergeable" in pr:
        pull_request["mergeable"] = pr.get("mergeable")

    return {
        "pull_request": pull_request,
        "patch": patch,
        "patch_truncated": False,
        "discussion": discussion,
        "reviewer_username": reviewer_username,
    }


def _pr_detail_fields(forge_url: str, forge_repo: str, number, timeout: int) -> tuple:
    """并发补一个 PR 的 head/base/mergeable；失败退回 None（不阻塞整体列表）。"""
    try:
        d = _http_get(forge_url, forge_repo, f"/pulls/{number}", as_json=True, timeout=timeout)
    except SystemExit:
        return number, {}
    if not isinstance(d, dict):
        return number, {}
    return number, {
        "head_sha": (d.get("head") or {}).get("sha"),
        "head_ref": (d.get("head") or {}).get("ref"),
        "base_ref": (d.get("base") or {}).get("ref"),
        "mergeable": d.get("mergeable"),
        "additions": d.get("additions"),
        "deletions": d.get("deletions"),
        "changed_files": d.get("changed_files"),
        "draft": bool(d.get("draft")),
        "user": {"login": (d.get("user") or {}).get("login")},
    }


def list_author_prs(forge_url: str, forge_repo: str, author: str, state: str,
                    timeout: int = HTTP_TIMEOUT, max_workers: int = 4) -> list:
    """列出某作者的全部 PR。

    ``/pulls?state=...`` 没有服务端作者过滤（本仓 5333 个 PR、107 页，全量太慢）；
    改用 ``/issues?created_by=<author>`` 服务端过滤拿候选（本仓 77 条、2 页），
    ``pull_request`` 字段非空的才是 PR。``/issues`` 不带 head/base/mergeable，
    因此再并发请求 ``/pulls/{n}`` 详情补齐这三个字段（单条约 0.8s，并发后可控）。
    """
    quoted = urllib.parse.quote(author, safe="")
    raw = _paginate(forge_url, forge_repo, f"/issues?state={state}&created_by={quoted}",
                    timeout=timeout)

    items = []
    for item in raw:
        if item.get("pull_request") is None:
            continue  # 排除同作者提的普通 issue，只保留 PR
        user = item.get("user") or {}
        if user.get("login") != author:
            continue
        items.append(item)

    details: dict = {}
    if items:
        workers = min(max_workers, len(items))
        with ThreadPoolExecutor(max_workers=workers) as pool:
            for number, fields in pool.map(
                lambda it: _pr_detail_fields(forge_url, forge_repo, it.get("number"), timeout),
                items,
            ):
                details[number] = fields

    result = []
    for item in items:
        user = item.get("user") or {}
        number = item.get("number")
        fields = details.get(number, {})
        result.append({
            "number": number,
            "title": item.get("title"),
            "state": item.get("state"),
            "head_sha": fields.get("head_sha"),
            "head_ref": fields.get("head_ref"),
            "base_ref": fields.get("base_ref"),
            "updated_at": item.get("updated_at"),
            "html_url": item.get("html_url"),
            "mergeable": fields.get("mergeable"),
            "additions": fields.get("additions"),
            "deletions": fields.get("deletions"),
            "changed_files": fields.get("changed_files"),
            "draft": bool(fields.get("draft")),
            "user": {"login": user.get("login")},
            "author": user.get("login"),
        })
    return result


# --------------------------------------------------------------------------- #
# CLI
# --------------------------------------------------------------------------- #
def main(argv: list[str] | None = None) -> int:
    parser = argparse.ArgumentParser(
        description="构造 pr_review_wrapper.py 的 stdin JSON（本地 git / Forgejo PR）。"
    )
    parser.add_argument("--repo", default=None,
                        help="本地 git 仓库路径。本地模式与 --pr 模式必填；--list-prs 可省略。")
    parser.add_argument("--base", default="master", help="基准分支/引用（本地模式，默认 master）。")
    parser.add_argument("--head", default="HEAD", help="待审查分支/引用（本地模式，默认 HEAD）。")
    parser.add_argument("--worktree", action="store_true",
                        help="本地模式：包含未提交工作区改动（patch 用 git diff <base>）。")

    parser.add_argument("--pr", type=int, default=None,
                        help="从 Forgejo 拉取该编号 PR 的详情/patch/讨论构造 request。")
    parser.add_argument("--list-prs", action="store_true",
                        help="列出 --author 的 PR（JSON 数组），按 --state 过滤。")
    parser.add_argument("--state", choices=("open", "all", "closed"), default="open",
                        help="--list-prs 的 PR 状态过滤（默认 open）。")
    parser.add_argument("--forge-url", default=DEFAULT_FORGE_URL,
                        help=f"Forgejo 基地址（默认 {DEFAULT_FORGE_URL}）。")
    parser.add_argument("--forge-repo", default=DEFAULT_FORGE_REPO,
                        help=f"Forgejo 仓库（默认 {DEFAULT_FORGE_REPO}）。")
    parser.add_argument("--author", default=DEFAULT_AUTHOR,
                        help="--list-prs 过滤 / --pr 校验的作者（必填，你的 Forgejo 用户名）。")
    parser.add_argument("--allow-other-author", action="store_true",
                        help="--pr 模式允许审查非 --author 的 PR（默认不允许）。")
    parser.add_argument("--reviewer-username", default=DEFAULT_REVIEWER,
                        help=f"写入 request 的 reviewer_username（默认 {DEFAULT_REVIEWER}）。")
    parser.add_argument("--no-auto-fetch", action="store_true",
                        help="--pr 模式不自动 fetch 缺失的 base/head 提交。")

    parser.add_argument("--output", default=None, help="输出文件路径；缺省打印到 stdout。")
    parser.add_argument("--timeout", type=int, default=HTTP_TIMEOUT,
                        help=f"Forgejo HTTP 超时秒数（默认 {HTTP_TIMEOUT}）。")
    args = parser.parse_args(argv)

    if args.pr is not None and args.list_prs:
        raise SystemExit("--pr 与 --list-prs 不能同时使用。")

    if args.list_prs and not args.author:
        raise SystemExit("--list-prs 需要 --author 指定你的 Forgejo 用户名。")
    if args.pr is not None and not args.author and not args.allow_other_author:
        raise SystemExit("--pr 需要 --author 指定你的 Forgejo 用户名（或用 --allow-other-author）。")

    # 非列表模式必须有 --repo。
    if not args.list_prs and not args.repo:
        raise SystemExit("--repo 是必填项（本地模式与 --pr 模式都需要本地 clone 作为源码上下文）。")

    # --- 列表模式 ---
    if args.list_prs:
        prs = list_author_prs(args.forge_url, args.forge_repo, args.author,
                              args.state, timeout=args.timeout)
        text = json.dumps(prs, ensure_ascii=False, indent=2) + "\n"
        _emit(text, args.output)
        return 0

    # 本地 clone 路径校验（--pr 模式亦用于 wrapper 的 --repo-root）。
    repo = Path(args.repo).expanduser()
    if not repo.exists():
        raise SystemExit(f"仓库路径不存在：{repo}")

    # --- PR 模式 ---
    if args.pr is not None:
        request = build_pr_request(
            args.forge_url, args.forge_repo, args.pr,
            author=args.author,
            allow_other_author=args.allow_other_author,
            reviewer_username=args.reviewer_username,
            timeout=args.timeout,
        )
        if not args.no_auto_fetch:
            ensure_pr_commits(repo.resolve(), request, args.forge_url, args.forge_repo, args.pr)
    else:
        # --- 本地模式 ---
        request = build_local_request(
            repo.resolve(), args.base, args.head, args.worktree, args.reviewer_username
        )

    text = json.dumps(request, ensure_ascii=False, indent=2) + "\n"
    _emit(text, args.output)
    return 0


def _emit(text: str, output: str | None) -> None:
    if output:
        out = Path(output)
        out.parent.mkdir(parents=True, exist_ok=True)
        out.write_text(text, encoding="utf-8")
    else:
        if hasattr(sys.stdout, "reconfigure"):
            sys.stdout.reconfigure(encoding="utf-8")
        sys.stdout.write(text)


if __name__ == "__main__":
    raise SystemExit(main())