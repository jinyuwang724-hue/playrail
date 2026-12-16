"""The community OptiScaler compatibility list (GitHub wiki), cached and parsed
into per-game hints: status, inputs, OptiPatcher support, the proxy DLL name the
notes recommend, ini overrides mentioned in the notes, and online/anti-cheat flags."""
import json
import re
import time
import unicodedata

from . import data_root
from .components import _get

URL = "https://raw.githubusercontent.com/wiki/optiscaler/OptiScaler/Compatibility-List.md"
TTL = 24 * 3600
PROXY_NAMES = ("dxgi.dll", "winmm.dll", "version.dll", "dbghelp.dll", "d3d12.dll", "wininet.dll",
               "winhttp.dll", "optiscaler.asi")


def normalize(name):
    name = unicodedata.normalize("NFKD", name).casefold()
    name = re.sub(r"[™®©:'’\-–—_.,!?()\[\]&+]", " ", name)
    name = re.sub(r"\b(the|edition|remastered|definitive|enhanced|game of the year|goty|director s cut)\b", " ", name)
    return re.sub(r"\s+", " ", name).strip()


def _clean(cell):
    cell = re.sub(r"\[([^\]]*)\]\((?:[^()]|\([^()]*\))*\)", r"\1", cell)  # links -> text
    cell = re.sub(r"<[^>]+>", " ", cell)
    return re.sub(r"\s+", " ", cell.replace("**", "").replace("_", " ")).strip()


def parse(md):
    games = []
    for line in md.splitlines():
        if not line.startswith("| ") or line.startswith("| ----") or line.startswith("| Game "):
            continue
        cells = [c.strip() for c in line.strip().strip("|").split("|")]
        if len(cells) < 4:
            continue
        name = _clean(cells[0])
        if not name:
            continue
        status = cells[1]
        # Two table shapes: the main one has an OptiPatcher column, the mods table doesn't.
        if len(cells) >= 6:
            inputs, patcher, notes = cells[2], cells[3], cells[4]
        else:
            inputs, patcher, notes = cells[2], "", cells[3]
        raw_notes = notes
        notes_text = _clean(notes)
        dlls = []
        for m in re.finditer(r"\b(dxgi|winmm|version|dbghelp|d3d12|wininet|winhttp)\.dll\b|\bOptiScaler\.asi\b", raw_notes, re.I):
            low = m.group(0).lower()
            if low not in dlls:
                dlls.append(low)
        ini = {}
        for m in re.finditer(r"`(\w+)\s*=\s*(true|false|auto|-?\d+(?:\.\d+)?)`", raw_notes, re.I):
            ini[m.group(1)] = m.group(2)
        games.append({
            "name": name, "norm": normalize(name),
            "status": "working" if "✅" in status else "not_working" if "❌" in status else "partial",
            "inputs": [i.strip() for i in _clean(inputs).split(",") if i.strip()],
            "optipatcher": "✨" in patcher,
            "notes": notes_text[:600],
            "dlls": dlls,
            "ini": ini,
            "online": bool(re.search(r"online game|multiplayer|use at your own risk", notes_text, re.I)),
            "anti_cheat": bool(re.search(r"anti-?cheat|\bEAC\b|battleye", notes_text, re.I)),
            "needs_mod": bool(re.search(r"requires .*mod\b|mod as basis", notes_text, re.I)),
        })
    return games


def load(refresh=False):
    root = data_root()
    md_path, js_path = root / "compat.md", root / "compat.json"
    fresh = md_path.exists() and time.time() - md_path.stat().st_mtime < TTL
    if refresh or not fresh:
        try:
            with _get(URL, accept="text/plain") as r:
                md = r.read().decode("utf-8", "replace")
            md_path.write_text(md, encoding="utf-8")
            games = parse(md)
            js_path.write_text(json.dumps(games, ensure_ascii=False), encoding="utf-8")
            return games
        except Exception:
            pass  # offline: whatever is cached
    try:
        return json.loads(js_path.read_text(encoding="utf-8"))
    except (OSError, ValueError):
        if md_path.exists():
            return parse(md_path.read_text(encoding="utf-8"))
        return []


def match(name, entries):
    """Best compat entry for a game name, or None. Exact normalized name first,
    then a unique entry whose normalized name equals ours minus a subtitle."""
    want = normalize(name)
    if not want:
        return None
    exact = [e for e in entries if e["norm"] == want]
    if exact:
        return exact[0]
    words = want.split()
    close = [e for e in entries if e["norm"] and (
        (want.startswith(e["norm"] + " ") and len(e["norm"].split()) >= 2) or
        (e["norm"].startswith(want + " ") and len(words) >= 2))]
    return close[0] if len(close) == 1 else None
