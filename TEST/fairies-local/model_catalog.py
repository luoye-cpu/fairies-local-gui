#!/usr/bin/env python3
"""拉取各 LLM provider 的可用模型列表，输出严格 JSON（仅标准库）。

用法::

    python model_catalog.py --provider openai
    python model_catalog.py --provider anthropic --api-key-env ANTHROPIC_API_KEY
    python model_catalog.py --provider gemini --timeout 20

鉴权 key 只从环境变量读取，绝不出现在 argv/输出里；错误消息会脱敏。
stdout 恒为 JSON：成功为
``{"provider":...,"base_url":...,"models":[{"id","display_name"}],"count":N,"fetched_at":...}``，
失败为 ``{"error":"...","status":<int|null>}`` 并返回退出码 2。
"""
from __future__ import annotations

import argparse
import json
import os
import sys
import urllib.error
import urllib.request
from datetime import datetime, timezone

# 只按 API 协议类型定义；不包含任何供应商预设或内置模型。
# base_url 仅为协议规范端点，实际调用以 --base-url 传入的用户地址为准。
PROVIDERS = {
    "openai": {
        "base_url": "https://api.openai.com/v1",
        "path": "/models",
        "auth": "bearer",
        "key_env": "OPENAI_API_KEY",
        "parser": "openai",
        "rich": True,
    },
    "responses": {
        "base_url": "https://api.openai.com/v1",
        "path": "/models",
        "auth": "bearer",
        "key_env": "OPENAI_API_KEY",
        "parser": "openai",
        "rich": True,
    },
    "anthropic": {
        "base_url": "https://api.anthropic.com/v1",
        "path": "/models?limit=1000",
        "auth": "x-api-key",
        "key_env": "ANTHROPIC_API_KEY",
        "parser": "openai",
        "extra_headers": {"anthropic-version": "2023-06-01"},
    },
    "gemini": {
        "base_url": "https://generativelanguage.googleapis.com/v1beta",
        "path": "/models",
        "auth": "x-goog-api-key",
        "key_env": "GEMINI_API_KEY",
        "parser": "gemini",
    },
    "system-one": {
        "base_url": "",
        "path": "/models",
        "auth": "bearer-optional",
        "key_env": "OPENAI_API_KEY",
        "parser": "openai",
        "rich": True,
        "require_base_url": True,
    },
    "openai-compatible": {
        "base_url": "",
        "path": "/models",
        "auth": "bearer-optional",
        "key_env": "OPENAI_API_KEY",
        "parser": "openai",
        "rich": True,
        "require_base_url": True,
    },
}


def _sanitize(message: str, secret: str) -> str:
    if secret:
        return message.replace(secret, "***")
    return message


def _emit_error(message: str, status: int | None) -> None:
    json.dump({"error": message, "status": status}, sys.stdout, ensure_ascii=False)
    sys.stdout.write("\n")
    sys.stdout.flush()


def _http_get(url: str, headers: dict[str, str], timeout: float) -> tuple[int, str]:
    request = urllib.request.Request(url, headers=headers, method="GET")
    with urllib.request.urlopen(request, timeout=timeout) as response:
        return response.status, response.read().decode("utf-8", "replace")


def _parse_openai_like(payload: dict) -> list[dict[str, str]]:
    items: list[dict[str, str]] = []
    for entry in payload.get("data") or []:
        if not isinstance(entry, dict):
            continue
        model_id = entry.get("id") or entry.get("name")
        if not model_id:
            continue
        display = entry.get("name") or entry.get("display_name") or model_id
        items.append({"id": str(model_id), "display_name": str(display)})
    return items


def _format_modalities(value: object) -> str | None:
    """把 modalities 归一为字符串（如 'text+image->text'）；未知返回 None。"""
    if isinstance(value, dict):
        inputs = value.get("input") or []
        outputs = value.get("output") or []
        left = "+".join(str(x) for x in inputs) if isinstance(inputs, list) else str(inputs)
        right = "+".join(str(x) for x in outputs) if isinstance(outputs, list) else str(outputs)
        return f"{left}->{right}"
    if isinstance(value, list):
        return "+".join(str(x) for x in value)
    if isinstance(value, str) and value:
        return value
    return None


def _parse_openai_like_rich(payload: dict) -> list[dict[str, object]]:
    """OpenAI 兼容富解析：保留 API 实际返回的 owner/上下文/能力等元数据；缺失为 None/空（不猜测）。"""
    items: list[dict[str, object]] = []
    for entry in payload.get("data") or []:
        if not isinstance(entry, dict):
            continue
        model_id = entry.get("id") or entry.get("name")
        if not model_id:
            continue
        display = entry.get("display_name") or entry.get("name") or model_id
        context_length = entry.get("context_length")
        if context_length is None:
            context_length = entry.get("context_window")
        reasoning_levels = entry.get("reasoning_levels")
        supported_parameters = entry.get("supported_parameters")
        items.append(
            {
                "id": str(model_id),
                "display_name": str(display),
                "owned_by": entry.get("owned_by"),
                "context_length": context_length,
                "max_input_tokens": entry.get("max_input_tokens"),
                "max_output_tokens": entry.get("max_output_tokens"),
                "reasoning_levels": reasoning_levels
                if isinstance(reasoning_levels, list)
                else [],
                "supported_parameters": supported_parameters
                if isinstance(supported_parameters, list)
                else [],
                "modalities": _format_modalities(entry.get("modalities")),
                "tool_call": entry.get("tool_call"),
            }
        )
    return items


def _parse_gemini(payload: dict) -> list[dict[str, str]]:
    items: list[dict[str, str]] = []
    for entry in payload.get("models") or []:
        if not isinstance(entry, dict):
            continue
        methods = entry.get("supportedGenerationMethods") or []
        if "generateContent" not in methods:
            continue
        name = str(entry.get("name") or "")
        model_id = name[len("models/"):] if name.startswith("models/") else name
        if not model_id:
            continue
        display = entry.get("displayName") or model_id
        items.append({"id": model_id, "display_name": str(display)})
    return items


def _normalize(items: list[dict]) -> list[dict]:
    """按 id 不区分大小写排序并去重（重复 id 保留首个），保留全部字段。"""
    seen: dict[str, dict] = {}
    for item in items:
        model_id = item.get("id")
        if not model_id:
            continue
        key = str(model_id).lower()
        if key in seen:
            continue
        entry = dict(item)
        entry["id"] = model_id
        if not entry.get("display_name"):
            entry["display_name"] = model_id
        seen[key] = entry
    return [seen[key] for key in sorted(seen.keys())]


def main(argv: list[str] | None = None) -> int:
    try:
        sys.stdout.reconfigure(encoding="utf-8")
    except Exception:
        pass

    parser = argparse.ArgumentParser(description="拉取 LLM provider 的模型列表（JSON 输出）。")
    parser.add_argument("--provider", required=True, choices=sorted(PROVIDERS))
    parser.add_argument("--base-url", default=None, help="自定义 base URL（默认按 provider）。")
    parser.add_argument("--timeout", type=float, default=20.0, help="请求超时秒数（默认 20）。")
    parser.add_argument("--api-key-env", default=None, help="API key 环境变量名（默认按 provider）。")
    args = parser.parse_args(argv)

    config = PROVIDERS[args.provider]
    if config.get("require_base_url") and not args.base_url:
        _emit_error(
            f"provider {args.provider} 需要 --base-url（例如 https://host/v1）",
            None,
        )
        return 2
    base_url = (args.base_url or config["base_url"]).rstrip("/")
    key_env = args.api_key_env or config["key_env"]
    api_key = os.environ.get(key_env, "") or ""

    headers: dict[str, str] = {
        "Accept": "application/json",
        "User-Agent": "fairies-model-catalog/1.0",
    }
    auth = config["auth"]
    if auth in ("bearer", "bearer-optional"):
        if api_key:
            headers["Authorization"] = "Bearer " + api_key
    elif auth == "x-api-key":
        if api_key:
            headers["x-api-key"] = api_key
    elif auth == "x-goog-api-key":
        if api_key:
            headers["x-goog-api-key"] = api_key
    for name, value in (config.get("extra_headers") or {}).items():
        headers[name] = value

    url = base_url + config["path"]

    try:
        status, text = _http_get(url, headers, args.timeout)
        payload = json.loads(text)
    except urllib.error.HTTPError as error:  # 4xx/5xx
        _emit_error(_sanitize(f"HTTP {error.code} {error.reason}", api_key), error.code)
        return 2
    except urllib.error.URLError as error:
        _emit_error(_sanitize(f"网络错误：{error.reason}", api_key), None)
        return 2
    except json.JSONDecodeError:
        _emit_error("响应不是合法 JSON", None)
        return 2
    except Exception as error:  # noqa: BLE001
        _emit_error(_sanitize(f"请求失败：{error}", api_key), None)
        return 2

    try:
        if config["parser"] == "gemini":
            items = _parse_gemini(payload)
        elif config.get("rich"):
            items = _parse_openai_like_rich(payload)
        else:
            items = _parse_openai_like(payload)
    except Exception as error:  # noqa: BLE001
        _emit_error(_sanitize(f"解析响应失败：{error}", api_key), None)
        return 2

    models = _normalize(items)
    result = {
        "provider": args.provider,
        "base_url": base_url,
        "models": models,
        "count": len(models),
        "fetched_at": datetime.now(timezone.utc).isoformat(),
    }
    json.dump(result, sys.stdout, ensure_ascii=False)
    sys.stdout.write("\n")
    sys.stdout.flush()
    return 0


if __name__ == "__main__":
    raise SystemExit(main())