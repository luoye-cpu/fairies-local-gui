# Third-Party Notices

This project is distributed under GPLv2. The following third-party components are included or required:

## Fairies

- Project: Fairies (`michaelni/Fairies`)
- Upstream: https://code.ffmpeg.org/michaelni/Fairies
- License: GNU General Public License version 2 (GPLv2)
- Source included under `_research/Fairies/`; see the upstream `COPYING` file and per-file headers.
- The bundled copy includes a small local Windows `fcntl.py` compatibility shim used only for single-process local review.

## Avalonia

- Project: Avalonia UI
- License: MIT
- https://avaloniaui.net/

## .NET

- Project: .NET / Windows Desktop runtime
- License: MIT
- https://dotnet.microsoft.com/

## Python dependencies

The local review wrapper requires Python 3.12 and the `openai` Python SDK (and its transitive dependencies) when using OpenAI-style providers. These are installed separately into `t/fairies-local/venv` and are not vendored here. See their package metadata for license terms.

## FFmpeg

FFmpeg is not bundled. Users point the GUI at their own local FFmpeg clone for review context.