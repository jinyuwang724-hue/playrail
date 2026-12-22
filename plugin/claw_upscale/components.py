"""Download and cache OptiScaler, fakenvapi and OptiPatcher from their official
GitHub releases. Every archive is checked against the sha256 digest GitHub
publishes for the asset; extracted files are hashed and recorded so an install
can later prove which bytes it placed. Proxies come from the environment /
system settings (urllib default) and are never changed here."""
import hashlib
import json
import os
import re
import shutil
import subprocess
import time
import urllib.request
from pathlib import Path

from . import data_root

SOURCES = {
    # name: (repo, asset pattern, allow prerelease, tag filter)
    "optiscaler-stable": ("optiscaler/OptiScaler", r"\.7z$", False, None),
    "optiscaler-nightly": ("optiscaler/OptiScaler-nightly", r"\.7z$", True, None),
    "fakenvapi": ("optiscaler/fakenvapi", r"\.(7z|zip)$", False, None),
    "optipatcher": ("optiscaler/OptiPatcher", r"\.asi$", False, r"^v\d"),
}
CHANNELS = {"stable": "optiscaler-stable", "nightly": "optiscaler-nightly"}
API = "https://api.github.com/repos/{repo}/releases?per_page=10"
RELEASE_TTL = 6 * 3600


def _get(url, accept="application/vnd.github+json", timeout=60):
    req = urllib.request.Request(url, headers={"Accept": accept, "User-Agent": "claw-upscale"})
    return urllib.request.urlopen(req, timeout=timeout)


def sha256(path):
    h = hashlib.sha256()
    with open(path, "rb") as f:
        for chunk in iter(lambda: f.read(1 << 20), b""):
            h.update(chunk)
    return h.hexdigest()


def _registry_path():
    return data_root() / "components.json"


def load_registry():
    try:
        return json.loads(_registry_path().read_text(encoding="utf-8"))
    except (OSError, ValueError):
        return {}


def _save_registry(reg):
    path = _registry_path()
    tmp = path.with_suffix(".tmp")
    tmp.write_text(json.dumps(reg, indent=1, ensure_ascii=False), encoding="utf-8")
    os.replace(tmp, path)


def latest_release(name, refresh=False):
    repo, pattern, pre, tag_filter = SOURCES[name]
    cache = data_root() / "cache" / f"releases-{name}.json"
    releases = None
    if not refresh and cache.exists() and time.time() - cache.stat().st_mtime < RELEASE_TTL:
        try:
            releases = json.loads(cache.read_text(encoding="utf-8"))
        except ValueError:
            releases = None
    if releases is None:
        with _get(API.format(repo=repo)) as r:
            releases = json.loads(r.read().decode("utf-8"))
        cache.parent.mkdir(parents=True, exist_ok=True)
        cache.write_text(json.dumps(releases), encoding="utf-8")
    for rel in releases:
        if rel.get("draft") or (rel.get("prerelease") and not pre):
            continue
        if tag_filter and not re.search(tag_filter, rel.get("tag_name", "")):
            continue
        assets = [a for a in rel.get("assets", []) if re.search(pattern, a["name"], re.I)]
        if assets:
            a = assets[0]
            digest = (a.get("digest") or "").removeprefix("sha256:")
            return {"tag": rel["tag_name"], "published": rel.get("published_at"), "asset": a["name"],
                    "url": a["browser_download_url"], "size": a.get("size"), "sha256": digest}
    raise RuntimeError(f"{repo} 没有可用的发布包")


def _extract(archive, dest):
    tmp = dest.with_name(dest.name + ".part")
    shutil.rmtree(tmp, ignore_errors=True)
    tmp.mkdir(parents=True)
    if archive.suffix.lower() in (".7z", ".zip"):
        # Windows' own bsdtar (libarchive) reads 7z and zip; no extra tools needed.
        tar = Path(os.environ.get("SystemRoot", r"C:\Windows")) / "System32" / "tar.exe"
        res = subprocess.run([str(tar), "-xf", str(archive), "-C", str(tmp)],
                             capture_output=True, text=True, creationflags=0x08000000)
        if res.returncode:
            raise RuntimeError(f"解压失败 {archive.name}: {res.stderr.strip()[:300]}")
    else:
        shutil.copy2(archive, tmp / archive.name)
    shutil.rmtree(dest, ignore_errors=True)
    os.replace(tmp, dest)


def ensure(name, refresh=False, offline=False):
    """Make sure the latest release of ``name`` is downloaded, verified and
    extracted. Falls back to what is cached when offline / GitHub unreachable."""
    reg = load_registry()
    have = reg.get(name)
    if offline and have and Path(have["dir"]).is_dir():
        return have
    try:
        rel = latest_release(name, refresh=refresh)
    except Exception as exc:  # network down: use the cache
        if have and Path(have["dir"]).is_dir():
            return {**have, "stale": str(exc)}
        raise
    if have and have.get("tag") == rel["tag"] and have.get("asset") == rel["asset"] and Path(have["dir"]).is_dir():
        return have
    dl = data_root() / "cache" / "dl"
    dl.mkdir(parents=True, exist_ok=True)
    archive = dl / rel["asset"]
    if not archive.exists() or (rel["sha256"] and sha256(archive) != rel["sha256"]):
        part = archive.with_name(archive.name + ".part")
        with _get(rel["url"], accept="application/octet-stream", timeout=300) as r, open(part, "wb") as f:
            shutil.copyfileobj(r, f, 1 << 20)
        os.replace(part, archive)
    digest = sha256(archive)
    if rel["sha256"] and digest != rel["sha256"]:
        archive.unlink(missing_ok=True)
        raise RuntimeError(f"{rel['asset']} 校验失败 (sha256 与 GitHub 公布值不符)")
    safe_tag = re.sub(r"[^\w.\-]", "_", rel["tag"])
    dest = data_root() / "cache" / f"{name}-{safe_tag}"
    _extract(archive, dest)
    files = {}
    for path in sorted(dest.rglob("*")):
        if path.is_file():
            files[path.relative_to(dest).as_posix()] = sha256(path)
    entry = {**rel, "dir": str(dest), "archive_sha256": digest, "verified": bool(rel["sha256"]),
             "files": files, "fetched": int(time.time())}
    reg[name] = entry
    _save_registry(reg)
    return entry


def ensure_all(channel="stable", refresh=False, offline=False):
    out = {"optiscaler": ensure(CHANNELS[channel], refresh, offline)}
    if channel == "stable":
        out["fakenvapi"] = ensure("fakenvapi", refresh, offline)  # v10 has it built in
    try:
        out["optipatcher"] = ensure("optipatcher", refresh, offline)
    except Exception as exc:  # optional
        out["optipatcher_error"] = str(exc)
    return out
