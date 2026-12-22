"""OptiScaler integration for the Claw handheld: find out what each installed game
can feed an upscaler with, pick the OptiScaler setup that suits the Arc B390, put
it in place with an exact undo, and check after a launch that it really worked.

Own code. OptiScaler, fakenvapi and OptiPatcher are downloaded from their
official GitHub releases at run time and are never vendored here.

Layout of the state folder (``data_root()``)::

    cache/dl/            downloaded release archives (sha256 checked against GitHub)
    cache/<name>-<ver>/  extracted, read-only component trees
    components.json      what is cached, versions, per-file hashes
    compat.md/.json      community compatibility list (raw + parsed)
    scan.json            per-game detection results
    runtime.json         graphics DLLs each game really loaded
    installs/<key>/      per-game manifest.json + backup/ of replaced files
    state.json           per-game verdicts (verified / incompatible)
"""
import os
from pathlib import Path

__all__ = ["data_root"]


def data_root():
    root = os.environ.get("CLAW_UPSCALE_DATA")
    if root:
        path = Path(root)
    else:
        base = os.environ.get("LOCALAPPDATA") or str(Path.home() / "AppData" / "Local")
        path = Path(base) / "ClawToolbox" / "data" / "optiscaler"
    path.mkdir(parents=True, exist_ok=True)
    return path
