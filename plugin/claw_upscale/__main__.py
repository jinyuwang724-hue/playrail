"""CLI: python -m claw_upscale <command> [game]

  scan [--refresh]            detect every installed game, print a table
  plan <game> [opts]          show what apply would do
  apply <game> [opts]         install OptiScaler for the game (backup + manifest)
  rollback <game>             undo exactly
  check <game>                pre-launch check (repairs after game updates)
  verify <game>               parse OptiScaler.log of the last run
  watch                       run the process watcher in the foreground
  components [--channel]      download / verify components
  compat <name>               show the compatibility-list entry for a name

opts: --channel stable|nightly  --profile xess|fsr4  --fg auto|off|xefg  --ratio 1.5  --force  --json
<game> = Steam appid, key (steam-1091500 / local-123) or part of the name."""
import argparse
import json
import sys

from . import core, games, components, compat, runtime


def _out(value, as_json):
    if as_json:
        print(json.dumps(value, indent=1, ensure_ascii=False, default=str))
        return
    if isinstance(value, list) and value and isinstance(value[0], dict):
        cols = list(value[0].keys())
        widths = {c: min(max(len(str(c)), *(len(str(r.get(c, ""))) for r in value)), 48) for c in cols}
        print("  ".join(str(c).ljust(widths[c]) for c in cols))
        for r in value:
            print("  ".join(str(r.get(c, ""))[:48].ljust(widths[c]) for c in cols))
    else:
        print(json.dumps(value, indent=1, ensure_ascii=False, default=str))


def main(argv=None):
    try:
        sys.stdout.reconfigure(encoding="utf-8")
    except AttributeError:
        pass
    ap = argparse.ArgumentParser(prog="claw_upscale", description=__doc__,
                                 formatter_class=argparse.RawDescriptionHelpFormatter)
    ap.add_argument("command")
    ap.add_argument("game", nargs="?")
    ap.add_argument("--channel", choices=("stable", "nightly"))
    ap.add_argument("--profile", choices=("xess", "fsr4"))
    ap.add_argument("--fg", choices=("auto", "off", "xefg"))
    ap.add_argument("--ratio", type=float, help="force render scale, e.g. 1.5 or 2")
    ap.add_argument("--force", action="store_true")
    ap.add_argument("--refresh", action="store_true")
    ap.add_argument("--json", action="store_true")
    a = ap.parse_args(argv)
    opts = {"channel": a.channel, "profile": a.profile, "fg": a.fg, "ratio": a.ratio}

    def key():
        if not a.game:
            ap.error("需要指定游戏")
        return games.find(a.game)["key"]

    if a.command == "scan":
        results = core.scan(refresh=a.refresh)
        plans = {}
        for k in results:
            try:
                plans[k] = core.make_plan(k, scan_entry=results[k])
            except Exception as exc:  # keep the table going
                plans[k] = {"status": "error", "reasons": [str(exc)]}
        rows = core.table(results, plans)
        rows.sort(key=lambda r: ({"ready": 0, "needs_mod": 1, "blocked": 2, "unsupported": 3}.get(r["status"], 4),
                                 r["game"].casefold()))
        _out(rows, a.json)
    elif a.command == "plan":
        _out(core.make_plan(key(), force=a.force, **opts), True)
    elif a.command == "apply":
        res = core.apply(key(), force=a.force, **opts)
        man = res["manifest"]
        _out({"changed": res["changed"], "proxy": res["plan"]["proxy"], "exe_dir": man["exe_dir"],
              "placed": [p["rel"] + (" (备份了原文件)" if p.get("backup") else "") for p in man["placed"]],
              "notes": res["plan"]["notes"]}, True)
    elif a.command == "rollback":
        _out(core.rollback(key()), True)
    elif a.command == "check":
        _out(core.pre_launch(key()), True)
    elif a.command == "verify":
        _out(runtime.verify_log(key()), True)
    elif a.command == "watch":
        runtime.Watcher(log=print).run_forever()
    elif a.command == "components":
        _out(components.ensure_all(a.channel or "stable", refresh=a.refresh), a.json or True)
    elif a.command == "compat":
        entry = compat.match(a.game or "", compat.load(refresh=a.refresh))
        _out(entry, True)
    else:
        ap.error(f"未知命令 {a.command}")


if __name__ == "__main__":
    main()
