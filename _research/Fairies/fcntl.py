"""Local Windows compatibility shim for the POSIX ``fcntl`` module.

Fairies is a POSIX-first codebase: ``concurrency``, ``workset``,
``podman_host`` and ``filedb`` all bind ``fcntl.flock`` at import time.
This shim exists only for a single-process, local-review deployment on
Windows; it does NOT provide cross-process locking semantics.

Do not use this shim for a multi-process Forgejo Fairy deployment
(agent.py + worker.py).  On Linux/WSL/MSYS2 the real ``fcntl`` module
shadows this file.
"""

LOCK_SH = 1
LOCK_EX = 2
LOCK_NB = 4
LOCK_UN = 8


def flock(fd, operation):  # noqa: ARG001 - signature mirrors fcntl.flock
    """Single-process no-op lock."""
    return None