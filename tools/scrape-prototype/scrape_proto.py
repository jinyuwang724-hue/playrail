"""Local game scraping workflow prototype (not wired into the library yet).

Fixed six-step flow for games found in a folder such as D:\\gal:
  1 collect   local clues: exe names, exe version info, engine fingerprint, ids already on disk
  2 clean     several candidate names + sequel markers (rules; an AI step adds names when a key is set)
  3 query     the given databases by game type (VNDB, Steam store, SteamGridDB, LaunchBox index)
  4 judge     score every candidate; sequel markers must agree; >= 90 auto, 60-89 needs confirmation
              (an AI step picks among candidates / proposes new names when a key is set; code re-checks)
  5 fetch     fields by id, each field with its own source order (Chinese summary: Steam -> Bangumi)
  6 remember  ids per game into an id table, so a later re-scrape starts at step 5

AI (optional): any OpenAI-compatible chat endpoint, from environment variables
  PLAYRAIL_AI_BASE_URL (e.g. https://api.deepseek.com/v1), PLAYRAIL_AI_KEY, PLAYRAIL_AI_MODEL.
The AI only returns names and ids; it never writes metadata text.

Usage:
  python scrape_proto.py D:\\gal --out results.json [--launchbox <windows.json>] [--cache cache.json] [--no-ai]
"""
import argparse
import ctypes
import json
import os
import re
import sys
import time
import unicodedata
import urllib.error
import urllib.parse
import urllib.request
from ctypes import wintypes
from difflib import SequenceMatcher

UA = "playrail-scrape-proto/0.1"

# ------------------------------------------------------------------ step 1: collect

SKIP_EXE = ("unins", "uninst", "setup", "install", "instlnch", "config", "crash", "update", "redist", "vcredist", "dxsetup",
            "dotnet", "7z", "patch", "register", "settings", "oalinst", "directx", "bhvc", "esufor", "isesufor",
            "pcinformationviewer", "uninstaller", "onlineupdater", "delfile", "bootmenu", "3dconfig", "python", "crashpad", "notification_helper",
            "安装", "注意", "卸载", "设置", "注册表")
ENGINES = [  # (engine, kind, test)
    ("KIRIKIRI", "vn", lambda f: any(x.endswith(".xp3") for x in f)),
    ("CatSystem2", "vn", lambda f: any(x.endswith(".int") for x in f) or "cs2.exe" in f),
    ("BGI", "vn", lambda f: "bgi.exe" in f),
    ("Artemis", "vn", lambda f: any(x.endswith(".pfs") for x in f)),
    ("Siglus", "vn", lambda f: "scene.pck" in f or "gameexe.dat" in f),
    ("YU-RIS", "vn", lambda f: any(x.endswith(".ypf") for x in f)),
    ("NScripter", "vn", lambda f: "nscript.dat" in f or any(re.fullmatch(r"arc\d*\.nsa", x) for x in f)),
    ("AI6WIN", "vn", lambda f: "ai6win.exe" in f or "ai6win_cn.exe" in f),
    ("Ren'Py", "vn", lambda f: any(x.endswith(".rpa") or x.endswith(".rpyc") for x in f)),
    ("RPG Maker", "rpg", lambda f: "system.json" in f or "game.ini" in f or any(x.endswith(".rgss3a") or x.endswith(".rgssad") for x in f)),
    ("Unity", "pc", lambda f: "app.info" in f or "unityplayer.dll" in f),
    ("Unreal", "pc", lambda f: any(x.endswith(".uproject") or x.endswith(".pak") for x in f)),
]
ENGINE_WORDS = re.compile(r"(?i)^todo:|tvp|kirikiri|scripting platform|^\s*cs2\s*$|buriko|ethornell|microsoft|redistributable|openal|directx|unity|unreal|renpy|nw\.js|electron")


def version_info(path):
    """FileDescription / ProductName / CompanyName from the exe's version resource ({} when none)."""
    ver = ctypes.windll.version
    size = ver.GetFileVersionInfoSizeW(path, None)
    if not size:
        return {}
    buf = ctypes.create_string_buffer(size)
    if not ver.GetFileVersionInfoW(path, 0, size, buf):
        return {}
    ptr, n = ctypes.c_void_p(), wintypes.UINT()
    langs = []
    if ver.VerQueryValueW(buf, r"\VarFileInfo\Translation", ctypes.byref(ptr), ctypes.byref(n)) and n.value:
        arr = ctypes.cast(ptr, ctypes.POINTER(wintypes.WORD * (n.value // 2))).contents
        langs = [(arr[i], arr[i + 1]) for i in range(0, len(arr), 2)]
    langs += [(0x0409, 0x04B0), (0x0411, 0x04B0), (0x0804, 0x04B0), (0x0409, 0x04E4), (0x0411, 0x03A4)]
    out = {}
    for key in ("FileDescription", "ProductName", "CompanyName"):
        for lang, cp in langs:
            q = f"\\StringFileInfo\\{lang:04x}{cp:04x}\\{key}"
            if ver.VerQueryValueW(buf, q, ctypes.byref(ptr), ctypes.byref(n)) and n.value > 1:
                s = ctypes.wstring_at(ptr, n.value).split("\x00")[0].strip()
                if s:
                    out[key] = s
                    break
    return out


def collect(folder):
    """Clues for one game folder, or None when it holds no game program (images, soundtracks)."""
    files, exes = set(), []
    base_depth = folder.rstrip("\\/").count(os.sep)
    for root, dirs, names in os.walk(folder):
        if root.count(os.sep) - base_depth >= 3:
            dirs[:] = []
        for n in names:
            low = n.lower()
            files.add(low)
            if low.endswith(".exe") and not any(s in low for s in SKIP_EXE):
                p = os.path.join(root, n)
                try:
                    exes.append((os.path.getsize(p), p))
                except OSError:
                    pass
            if low == "steam_appid.txt" or low.startswith("goggame-") and low.endswith(".info") or low in ("app.info", "system.json"):
                files.add("@" + os.path.join(root, n))
    if not exes:
        return None
    exes.sort(reverse=True)
    uniq = {}
    for size, p in exes:
        uniq.setdefault(os.path.basename(p).lower(), (size, p))
    exes = list(uniq.values())
    clue = {"folder": os.path.basename(folder), "exes": [os.path.basename(p) for _, p in exes[:6]], "ids": {}, "texts": []}
    for _, p in exes[:4]:
        vi = version_info(p)
        for k in ("FileDescription", "ProductName"):
            v = vi.get(k)
            if v and not ENGINE_WORDS.search(v) and v not in clue["texts"]:
                clue["texts"].append(v)
        if vi.get("CompanyName") and not ENGINE_WORDS.search(vi["CompanyName"]):
            clue.setdefault("company", vi["CompanyName"])
    for f in [x[1:] for x in files if x.startswith("@")]:
        low = os.path.basename(f).lower()
        try:
            text = open(f, encoding="utf-8", errors="replace").read(200000)
        except OSError:
            continue
        if low == "steam_appid.txt" and text.strip().isdigit():
            clue["ids"]["steam"] = text.strip()
        elif low.startswith("goggame-"):
            try:
                g = json.loads(text)
                clue["ids"]["gog"] = str(g.get("gameId", ""))
                g.get("name") and clue["texts"].append(g["name"])
            except ValueError:
                pass
        elif low == "app.info":
            lines = [x.strip() for x in text.splitlines() if x.strip()]
            if len(lines) >= 2:
                clue["texts"].append(lines[1])
                clue.setdefault("company", lines[0])
        elif low == "system.json":
            try:
                t = json.loads(text).get("gameTitle")
                t and clue["texts"].append(t)
            except ValueError:
                pass
    name = clue["folder"]
    if m := re.search(r"\b(RJ|VJ|BJ)\d{6,8}\b", name, re.I):
        clue["ids"]["dlsite"] = m.group(0).upper()
    if m := re.search(r"[(\[（【]v(\d{2,6})[)\]）】]", name):
        clue["ids"]["vndb_hint"] = "v" + m.group(1)     # may be a VNDB vn or release id; checked in step 3
    clue["engine"], clue["kind"] = next(((e, k) for e, k, test in ENGINES if test(files)), (None, "pc"))
    return clue

# ------------------------------------------------------------------ step 2: clean

RELEASE_WORDS = r"汉化版?|中文版?|简体中文|繁体中文|官中|硬盘版?|免安装版?|绿色版?|破解版?|完整版|豪华版|特装版|整合版|中文化|crack(ed)?|chs|cht|chn|_?cn|repack|steam版?|for\s*windows"
EDITION_WORDS = r"\d+\s*周年(纪念)?版?|\d+(th|st|nd|rd)\s*(anniversary)?|perfect\s*edition|pe|完全版|复刻版|重制版|remaster(ed)?|含番外|番外篇?|序章|序曲|体验版|demo|trial"
CN_NUM = {"一": "1", "二": "2", "三": "3", "四": "4", "五": "5", "六": "6", "七": "7", "八": "8", "九": "9"}
ROMAN = {"ii": "2", "iii": "3", "iv": "4", "vi": "6", "vii": "7", "viii": "8"}


def nfkc(s):
    s = unicodedata.normalize("NFKC", s)
    return s.replace("〜", "~").replace("～", "~").replace("・", " ").replace("♥", " ").replace("♡", " ")


def norm(s):
    return "".join(ch for ch in nfkc(s or "").lower() if ch.isalnum() or ch == "+")


def clean(name):
    """One raw name → (cleaned, without edition words)."""
    s = nfkc(name).replace("_", " ")
    s = re.sub(r"[\[【(（][^\]】)）]*[\]】)）]", " ", s)              # tags, groups, (v60562), (JA)
    s = re.sub(r"(?i)\b(v(er)?\.?\s*\d+(\.\d+)+[a-z]?|build\s*\d+)\b", " ", s)
    s = re.sub(rf"(?i)(?<![a-z])({RELEASE_WORDS})(?![a-z])", " ", s)
    s = re.sub(r"\s+", " ", s).strip(" -~")
    bare = re.sub(rf"(?i)(?<![a-z])({EDITION_WORDS})(?![a-z])", " ", s)
    bare = re.sub(r"\s+", " ", bare).strip(" -~")
    return s, bare


def exe_name(stem):
    """Program file names often carry the romaji title: Amakano2s → 'Amakano 2s', onicon+_chs_tw → 'onicon+'."""
    s = re.sub(r"（.*?）|\(.*?\)", "", stem)
    s = re.sub(r"(?i)(?:[_\- ]?(?:chs|cht|cn|tw|jp|en|gpt|crack|lj|pkg))+(?=$|[_\- ])", "", s)
    s = re.sub(r"(?i)[_\- ](?:chs|cht|cn|tw|gpt|crack|lj|pkg)(?=$|[_\- ])", "", s).replace("_", " ")
    s = re.sub(r"(?<=[a-z])(?=[A-Z0-9])|(?<=[0-9])(?=[A-Za-z]{3,})|(?<=[A-Z])(?=[A-Z][a-z])", " ", s)
    return re.sub(r"\s+", " ", s).strip()


def markers(title):
    """Sequel / variant tokens that must agree between a local game and a database title."""
    s = " " + nfkc(title).lower() + " "
    for k, v in CN_NUM.items():
        s = re.sub(rf"(?<=[\u4e00-\u9fff]){k}(?=\s|$|[^\u4e00-\u9fff])", " " + v + " ", s)
    for k, v in ROMAN.items():
        s = re.sub(rf"(?<![a-z]){k}(?![a-z])", " " + v + " ", s)
    s = re.sub(r"(?<![a-z])(plus)(?![a-z])", " + ", s)
    s = re.sub(rf"(?i)(?<![a-z])({EDITION_WORDS})(?![a-z])", " ", s)   # editions do not make another work
    found = set()
    for n in re.findall(r"(?<!\d)(?<!\d\.)(\d{1,2})(?![\d.]?\d)", s):   # vol.2 counts, 1.20 does not
        found.add(str(int(n)))
    if re.search(r"(?<![a-z])(ss|second\s*season)(?![a-z])", s):
        found.add("ss")
    if re.search(r"(?<![a-z])(fd|fan\s*disc)(?![a-z])", s):
        found.add("fd")
    if "+" in s:
        found.add("+")
    if re.search(r"after|アフター|after story", s):
        found.add("after")
    return found


def candidate_names(clue):
    """Ordered (name, why) list; the folder name always first."""
    out = []

    def add(n, why):
        n = (n or "").strip()
        if len(norm(n)) >= 2 and all(norm(n) != norm(x) for x, _ in out):
            out.append((n, why))
    full, bare = clean(clue["folder"])
    add(full, "文件夹名")
    add(bare, "文件夹名去版本")
    for t in clue["texts"]:
        add(clean(t)[0], "exe 文件说明")
    for e in clue["exes"][:3]:
        stem = os.path.splitext(e)[0]
        if not re.fullmatch(r"(?i)(cs2|bgi(_chs)?|ai6win(_cn)?|start|launcher|game|play|main|run|siglus.*|tvp.*|krkr.*|nw|python.*)", stem):
            add(exe_name(stem), "exe 文件名")
    return out

# ------------------------------------------------------------------ http + cache


class Net:
    def __init__(self, cache_path):
        self.cache_path = cache_path
        try:
            self.cache = json.load(open(cache_path, encoding="utf-8")) if cache_path and os.path.exists(cache_path) else {}
        except ValueError:
            self.cache = {}
        self.last = {}

    def save(self):
        if self.cache_path:
            json.dump(self.cache, open(self.cache_path, "w", encoding="utf-8"), ensure_ascii=False)

    def json(self, url, data=None, headers=None, host_gap=0.0, timeout=20):
        key = url + ("|" + json.dumps(data, sort_keys=True, ensure_ascii=False) if data is not None else "")
        if key in self.cache:
            return self.cache[key]
        host = urllib.parse.urlsplit(url).netloc
        wait = self.last.get(host, 0) + host_gap - time.time()
        if wait > 0:
            time.sleep(wait)
        body = None
        for attempt in range(3):
            req = urllib.request.Request(url, data=json.dumps(data).encode() if data is not None else None,
                                         headers={"User-Agent": UA, **({"Content-Type": "application/json"} if data is not None else {}), **(headers or {})})
            try:
                with urllib.request.urlopen(req, timeout=timeout) as r:
                    body = json.loads(r.read())
                break
            except urllib.error.HTTPError as e:
                if e.code == 429 and attempt < 2:
                    time.sleep(5)
                    continue
                body = None
                break
            except (OSError, ValueError):
                if attempt == 2:
                    body = None
                time.sleep(1 + attempt)
        self.last[host] = time.time()
        if body is not None:
            self.cache[key] = body
        return body

# ------------------------------------------------------------------ step 3: query


def vndb_search(net, q):
    r = net.json("https://api.vndb.org/kana/vn", {"filters": ["search", "=", q], "results": 8, "sort": "searchrank",
                 "fields": "title,alttitle,aliases,titles.title,titles.latin,titles.lang,released,developers.name"}, host_gap=0.35)
    out = []
    for v in (r or {}).get("results", []):
        titles = [v["title"], v.get("alttitle") or ""] + [t["title"] for t in v.get("titles", [])] + [t.get("latin") or "" for t in v.get("titles", [])] + (v.get("aliases") or [])
        out.append({"source": "vndb", "id": v["id"], "name": v["title"], "titles": [t for t in dict.fromkeys(titles) if t],
                    "year": (v.get("released") or "")[:4], "dev": [d["name"] for d in v.get("developers", [])]})
    return out


def vndb_by_id(net, vid):
    r = net.json("https://api.vndb.org/kana/vn", {"filters": ["id", "=", vid], "fields": "title"}, host_gap=0.35)
    if r and r.get("results"):
        return vid
    r = net.json("https://api.vndb.org/kana/release", {"filters": ["id", "=", "r" + vid[1:]], "fields": "vns.id"}, host_gap=0.35)
    if r and r.get("results") and r["results"][0].get("vns"):
        return r["results"][0]["vns"][0]["id"]
    return None


def steam_search(net, q):
    out = []
    for lang, cc in (("schinese", "CN"), ("english", "US")):
        r = net.json("https://store.steampowered.com/api/storesearch/?" + urllib.parse.urlencode({"term": q, "l": lang, "cc": cc}), timeout=8)
        for i in (r or {}).get("items", [])[:5]:
            if i.get("type", "app") == "app" and not any(o["id"] == str(i["id"]) for o in out):
                out.append({"source": "steam", "id": str(i["id"]), "name": i.get("name", ""), "titles": [i.get("name", "")], "year": "", "dev": []})
    return out


def sgdb_search(net, q):
    r = net.json("https://www.steamgriddb.com/api/public/search/autocomplete?" + urllib.parse.urlencode({"term": q}))
    return [{"source": "sgdb", "id": str(g["id"]), "name": g.get("name", ""), "titles": [g.get("name", "")],
             "year": time.gmtime(g["release_date"]).tm_year if g.get("release_date") else "", "dev": []}
            for g in ((r or {}).get("data") or [])[:6] if g.get("id")]


class LaunchBox:
    def __init__(self, path):
        self.by = {}
        if path and os.path.exists(path):
            for g in json.load(open(path, encoding="utf-8")):
                for n in [g.get("n", "")] + g.get("a", []):
                    if norm(n):
                        self.by.setdefault(norm(n), g)

    def find(self, q):
        g = self.by.get(norm(q))
        return [{"source": "launchbox", "id": g["id"], "name": g["n"], "titles": [g["n"]] + g.get("a", []), "year": (g.get("r") or "")[:4], "dev": [g.get("d") or ""]}] if g else []


def query(net, lb, clue, names):
    """All candidates for the names, from the databases this kind of game is in."""
    cands = []
    seen = set()

    def take(lst):
        for c in lst:
            if (c["source"], c["id"]) not in seen:
                seen.add((c["source"], c["id"]))
                cands.append(c)
    for n, _ in names[:5]:
        if clue["kind"] in ("vn", "rpg") or clue["engine"] is None:
            take(vndb_search(net, n))
        take(steam_search(net, n))
        if not re.search(r"[\u3040-\u30ff\u3400-\u9fff]", n):     # SteamGridDB / LaunchBox only know latin names
            take(sgdb_search(net, n))
            take(lb.find(n))
    return cands

# ------------------------------------------------------------------ step 4: judge


STRENGTH = {"文件夹名": 3, "文件夹名去版本": 2, "exe 文件说明": 2, "exe 文件名": 1}
VOL = re.compile(r"(?i)(?<![a-z])(vol(ume)?|episode|ep|chapter|part)\.?\s*|第|卷|章|篇")


def score(names, cand, company=None):
    """(best score, why, how many names support it, strength of the best name)."""
    best, why, supports, strength = 0, "", 0, (0, 0)
    for n, src in names:
        nm, (_, nb) = markers(n), clean(n)
        weak = src == "exe 文件名"
        mine = 0
        for t in cand["titles"]:
            a, b = norm(n), norm(t)
            if not a or not b:
                continue
            if a == b:
                s = 100
            elif norm(nb) and norm(nb) == norm(clean(t)[1]):
                s = 90
            elif norm(VOL.sub(" ", n)) == norm(VOL.sub(" ", t)):
                s = 90
            elif (a in b or b in a) and min(len(a), len(b)) / max(len(a), len(b)) >= 0.5:
                s = 75
            elif len(a) >= 6 and b.startswith(a):
                s = 62                                              # "limelight" → "LimeLight Lemonade Jam": supports, never decides
            else:
                s = int(SequenceMatcher(None, a, b).ratio() * 80)
            if s >= 60 and markers(t) != nm:
                s = min(s, 40)                                      # hard rule: sequel / variant markers must agree
            if weak and len(a) < 8:
                s = min(s, 70)                                      # short program names ("zombie", "tower") never decide alone
            mine = max(mine, s)
            spec = (len(a), STRENGTH.get(src, 2))                  # a longer, more specific name beats a short generic one
            if s > best or s == best and spec > strength:
                best, why, strength = s, f"{src}「{n}」≈「{t}」", spec
        supports += mine >= 60
    if best and company and any(norm(company) and (norm(company) in norm(d) or norm(d) in norm(company)) for d in cand["dev"] if d):
        best, why = min(100, best + 5), why + " + 开发商一致"
    return best, why, supports, strength


def judge(names, cands, company=None):
    pref = {"steam": 0, "vndb": 1, "sgdb": 2, "launchbox": 3}
    scored = []
    for c in cands:
        s, why, sup, st = score(names, c, company)
        if s > 0:
            scored.append((s, why, c, sup, st))
    scored.sort(key=lambda x: (-x[0], -x[3], -x[4][0], -x[4][1], pref.get(x[2]["source"], 9)))
    if not scored:
        return "none", None, []
    top = scored[0]
    # Two different works equally good → not sure (the same work from two sources is fine: VNDB + Steam etc.)
    rivals = [x for x in scored[1:] if x[:1] + x[3:] == top[:1] + top[3:] and x[2]["source"] == top[2]["source"]]
    state = "auto" if top[0] >= 90 and not rivals else "confirm" if top[0] >= 60 else "none"
    return state, top[:3], [x[:3] for x in scored[:5]]

# ------------------------------------------------------------------ AI (optional)


class Ai:
    def __init__(self):
        self.base = os.environ.get("PLAYRAIL_AI_BASE_URL", "").rstrip("/")
        self.key = os.environ.get("PLAYRAIL_AI_KEY", "")
        self.model = os.environ.get("PLAYRAIL_AI_MODEL", "")
        self.on = bool(self.base and self.key and self.model)
        self.calls = 0

    def ask(self, system, user):
        req = urllib.request.Request(self.base + "/chat/completions", data=json.dumps({
            "model": self.model, "temperature": 0, "response_format": {"type": "json_object"},
            "messages": [{"role": "system", "content": system}, {"role": "user", "content": user}]}).encode(),
            headers={"Content-Type": "application/json", "Authorization": "Bearer " + self.key, "User-Agent": UA})
        self.calls += 1
        try:
            with urllib.request.urlopen(req, timeout=60) as r:
                text = json.loads(r.read())["choices"][0]["message"]["content"]
            return json.loads(re.sub(r"^```(json)?|```$", "", text.strip()))
        except (OSError, ValueError, KeyError, IndexError) as e:
            print(f"  ai: {type(e).__name__}", file=sys.stderr)
            return None

    def names(self, clue):
        """Step 2 helper: the game's titles in each language, from the folder clues."""
        r = self.ask(
            "You identify PC games (often Japanese visual novels with Chinese fan translations) from local folder clues. "
            "Answer JSON {\"zh\":str|null,\"ja\":str|null,\"en\":str|null,\"romaji\":str|null,\"kind\":\"vn\"|\"rpg\"|\"pc\"}. "
            "Give the official titles of the exact work (keep sequel numbers, fan disc and +/SS markers). Use null when unsure.",
            json.dumps({k: clue[k] for k in ("folder", "exes", "texts", "engine") if clue.get(k)}, ensure_ascii=False))
        if not r:
            return [], None
        return [(r[k], "AI·" + k) for k in ("ja", "en", "romaji", "zh") if isinstance(r.get(k), str) and r[k].strip()], r.get("kind")

    def pick(self, clue, cands):
        """Step 4 helper: which candidate is this game (an id from the list), or new search names."""
        lst = [{"key": f'{c["source"]}:{c["id"]}', "titles": c["titles"][:6], "year": c["year"], "dev": c["dev"][:2]} for c in cands[:12]]
        r = self.ask(
            "Pick the database entry that is exactly this local game. Answer JSON {\"key\":str|null,\"search\":[str]}. "
            "key must be one of the given keys, or null if none is the same work (a sequel, fan disc or other volume is NOT the same work). "
            "When null, give up to 3 better search titles (Japanese original, English, romaji).",
            json.dumps({"game": {k: clue[k] for k in ("folder", "exes", "texts", "engine") if clue.get(k)}, "candidates": lst}, ensure_ascii=False))
        if not r:
            return None, []
        key = r.get("key") if any(x["key"] == r.get("key") for x in lst) else None
        return key, [s for s in (r.get("search") or []) if isinstance(s, str)][:3]

# ------------------------------------------------------------------ step 5: fetch


def fetch(net, pick, clue):
    """Fields by id; every field remembers its source. Images are urls only (nothing downloaded)."""
    ids, fields, art = {pick["source"]: pick["id"]}, {}, {}

    def put(d, k, v, src):
        if v and k not in d:
            d[k] = {"v": v, "src": src}
    vn = en_steam = None
    if pick["source"] == "vndb":
        r = net.json("https://api.vndb.org/kana/vn", {"filters": ["id", "=", pick["id"]], "fields":
                     "title,alttitle,titles.title,titles.lang,titles.official,released,developers.name,description,image.url,image.sexual,screenshots.url,screenshots.sexual,extlinks.name,extlinks.id"}, host_gap=0.35)
        vn = (r or {}).get("results", [None])[0]
        if vn:
            for l in vn.get("extlinks") or []:
                if l.get("name") == "steam" and l.get("id"):
                    ids["steam"] = str(l["id"])
    elif pick["source"] == "steam":
        ids["steam"] = pick["id"]
    if clue["ids"].get("steam"):
        ids.setdefault("steam", clue["ids"]["steam"])
    # Steam store, Chinese
    if ids.get("steam"):
        d = None
        for cc in ("CN", "US"):
            r = net.json(f'https://store.steampowered.com/api/appdetails?appids={ids["steam"]}&l=schinese&cc={cc}', timeout=10) or {}
            d = (r.get(ids["steam"]) or {}).get("data") if (r.get(ids["steam"]) or {}).get("success") else None
            if d:
                break
        if d:
            r = net.json(f'https://store.steampowered.com/api/appdetails?appids={ids["steam"]}&l=english&cc=US&filters=basic', timeout=10) or {}
            en_steam = ((r.get(ids["steam"]) or {}).get("data") or {}).get("name")
        if d:
            put(fields, "title_zh", d.get("name"), "Steam")
            put(fields, "description_zh", re.sub(r"<[^>]+>", " ", d.get("short_description") or "").strip(), "Steam")
            put(fields, "developer", "、".join(d.get("developers") or []), "Steam")
            put(fields, "released", (d.get("release_date") or {}).get("date"), "Steam")
            put(art, "p", f'https://shared.cloudflare.steamstatic.com/store_item_assets/steam/apps/{ids["steam"]}/library_600x900_2x.jpg', "Steam")
            put(art, "hero", f'https://shared.cloudflare.steamstatic.com/store_item_assets/steam/apps/{ids["steam"]}/library_hero.jpg', "Steam")
    ja = en = None
    if vn:
        ja = next((t["title"] for t in vn.get("titles", []) if t["lang"] == "ja"), vn.get("alttitle"))
        en = next((t["title"] for t in vn.get("titles", []) if t["lang"] == "en"), None)
        zh = next((t["title"] for t in vn.get("titles", []) if t["lang"].startswith("zh")), None)
        put(fields, "title_zh", zh, "VNDB")
        put(fields, "title_original", ja or vn["title"], "VNDB")
        put(fields, "developer", "、".join(d["name"] for d in vn.get("developers", [])[:2]), "VNDB")
        put(fields, "released", vn.get("released"), "VNDB")
    # Bangumi: Chinese summary, matched by the Japanese title exactly
    if ja and "description_zh" not in fields:
        r = net.json("https://api.bgm.tv/search/subject/" + urllib.parse.quote(ja) + "?type=4&responseGroup=medium&max_results=8", host_gap=0.5)
        hit = next((s for s in (r or {}).get("list") or [] if norm(s.get("name")) == norm(ja)), None)
        if hit:
            ids["bangumi"] = str(hit["id"])
            put(fields, "title_zh", hit.get("name_cn"), "Bangumi")
            summ = (hit.get("summary") or "").strip()
            cjk_zh = len(re.findall(r"[\u4e00-\u9fff]", summ)) > 3 * len(re.findall(r"[\u3040-\u30ff]", summ))
            put(fields, "description_zh" if cjk_zh else "description_ja", summ, "Bangumi")
    if vn and "description_zh" not in fields:
        put(fields, "description_en", re.sub(r"\[/?[a-z]+[^\]]*\]", "", vn.get("description") or "").strip(), "VNDB")
    # SteamGridDB: by an exact latin title
    sg = None
    for q in [x for x in (en, vn and vn["title"], en_steam, pick["name"] if pick["source"] == "sgdb" else None) if x]:
        if pick["source"] == "sgdb":
            sg = pick["id"]
            break
        hit = next((g for g in sgdb_search(net, q) if norm(g["name"]) == norm(q)), None)
        if hit:
            sg = hit["id"]
            break
    if sg:
        ids["sgdb"] = sg
        for kind, asset in (("p", "grid"), ("hero", "hero"), ("logo", "logo")):
            r = net.json("https://www.steamgriddb.com/api/public/search/assets", {"asset_type": asset, "game_id": [int(sg)], "page": 0, "limit": 24})
            items = [i for i in (((r or {}).get("data") or {}).get("assets") or []) if not i.get("nsfw") and not i.get("humor") and not i.get("is_animated")]
            if kind == "p":
                items = [i for i in items if i.get("height", 0) > i.get("width", 0)]
            if items:
                put(art, kind, items[0]["url"], "SteamGridDB")
    if vn:
        img = vn.get("image") or {}
        if img.get("url") and (img.get("sexual") or 0) < 1:
            put(art, "p", img["url"], "VNDB")
        shot = next((s for s in vn.get("screenshots") or [] if (s.get("sexual") or 0) < 1), None)
        if shot:
            put(art, "hero", shot["url"], "VNDB 截图")
    return ids, fields, art

# ------------------------------------------------------------------ run


def run(root, out, lb_path, cache, use_ai, only=None):
    net, lb, ai = Net(cache), LaunchBox(lb_path), Ai() if use_ai else None
    if ai and not ai.on:
        ai = None
    results = []
    for d in sorted(os.listdir(root)):
        path = os.path.join(root, d)
        if not os.path.isdir(path) or only and only not in d:
            continue
        clue = collect(path)
        if clue is None:
            results.append({"folder": d, "state": "skip", "why": "没有游戏程序"})
            continue
        print("·", d, file=sys.stderr)
        names = candidate_names(clue)
        row = {"folder": d, "kind": clue["kind"], "engine": clue["engine"], "clues": {k: clue[k] for k in ("exes", "texts", "ids", "company") if clue.get(k)},
               "names": [{"name": n, "why": w} for n, w in names], "ai": []}
        pick = None
        if clue["ids"].get("steam"):
            pick, state, why = {"source": "steam", "id": clue["ids"]["steam"], "name": ""}, "auto", "文件夹里的 steam_appid.txt"
        elif clue["ids"].get("vndb_hint") and (vid := vndb_by_id(net, clue["ids"]["vndb_hint"])):
            pick, state, why = {"source": "vndb", "id": vid, "name": ""}, "auto", f'文件夹名里的 VNDB 编号 {clue["ids"]["vndb_hint"]}'
        else:
            if ai:
                extra, kind = ai.names(clue)
                names += [x for x in extra if all(norm(x[0]) != norm(n) for n, _ in names)]
                clue["kind"] = kind if kind in ("vn", "rpg", "pc") and clue["engine"] is None else clue["kind"]
                row["ai"].append({"step": "names", "got": [n for n, _ in extra]})
            cands = query(net, lb, clue, names)
            state, top, top5 = judge(names, cands, clue.get("company"))
            if ai and state != "auto" and cands:
                key, more = ai.pick(clue, cands)
                row["ai"].append({"step": "pick", "key": key, "search": more})
                if key is None and more:
                    more_names = [(m, "AI·重搜") for m in more]
                    names += more_names
                    cands += [c for c in query(net, lb, clue, more_names) if all((c["source"], c["id"]) != (x["source"], x["id"]) for x in cands)]
                    state, top, top5 = judge(names, cands, clue.get("company"))
                    if state != "auto":
                        key, _ = ai.pick(clue, cands)
                        row["ai"].append({"step": "pick2", "key": key})
                if key:
                    chosen = next(c for c in cands if f'{c["source"]}:{c["id"]}' == key)
                    # Code re-check: the AI's pick must agree with a real name (folder, exe description or a title the AI
                    # gave), not only with a program file name, and must not break the sequel rule
                    s, w, _, _ = score([x for x in names if x[1] != "exe 文件名"], chosen, clue.get("company"))
                    if s >= 75:
                        top, state = (s, "AI 选定，" + w, chosen), "auto"
                    else:
                        top, state = (s, "AI 选定但复核没过：" + w, chosen), "confirm"
            row["top"] = [{"score": s, "why": w, "source": c["source"], "id": c["id"], "name": c["name"], "year": c["year"]} for s, w, c in top5]
            if top:
                pick, why = top[2], top[1]
            else:
                why = "没有候选"
        row["state"], row["why"] = state, why
        if pick and state == "auto":
            ids, fields, art = fetch(net, pick, clue)
            row.update(ids=ids, fields=fields, art=art)
        elif pick:
            row["pick"] = {"source": pick["source"], "id": pick["id"], "name": pick.get("name")}
        results.append(row)
        net.save()
    table = {r["folder"]: r["ids"] for r in results if r.get("ids")}     # step 6: the id table
    json.dump({"ai": bool(ai), "ai_calls": ai.calls if ai else 0, "results": results, "id_table": table},
              open(out, "w", encoding="utf-8"), ensure_ascii=False, indent=1)
    net.save()
    counts = {}
    for r in results:
        counts[r["state"]] = counts.get(r["state"], 0) + 1
    print(json.dumps(counts, ensure_ascii=False), file=sys.stderr)


if __name__ == "__main__":
    ap = argparse.ArgumentParser()
    ap.add_argument("root")
    ap.add_argument("--out", default="results.json")
    ap.add_argument("--launchbox")
    ap.add_argument("--cache", default="scrape-cache.json")
    ap.add_argument("--no-ai", action="store_true")
    ap.add_argument("--only", help="only folders whose name contains this")
    a = ap.parse_args()
    run(a.root, a.out, a.launchbox, a.cache, not a.no_ai, a.only)
