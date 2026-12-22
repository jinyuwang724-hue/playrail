"""python apply.py <app folder>: 小黄鸭 per-game pad key. Adds claw_lossless_game.py and its hook in claw_agent.py. Safe to run again."""
import pathlib, shutil, sys
app = pathlib.Path(sys.argv[1]); root = pathlib.Path(__file__).resolve().parents[2]
agent = app / 'claw_agent.py'; t = agent.read_bytes().decode('utf-8'); nl = '\r\n' if '\r\n' in t else '\n'; t = t.replace('\r\n', '\n')
old = '''    except Exception:
        logging.exception("upscale not installed")
'''
new = old + '''    # 2026-12-22 小黄鸭 per game: pad key -> Lossless Scaling's hotkey (additive, after claw_upscale).
    try:
        import claw_lossless_game
        claw_lossless_game.hook(service_module, METHODS, logging)
    except Exception:
        logging.exception("lossless pad not installed")
'''
if 'claw_lossless_game' not in t:
    assert t.count(old) == 1
    agent.write_bytes(t.replace(old, new).replace('\n', nl).encode('utf-8'))
if (root / 'plugin/claw_lossless_game.py').resolve() != (app / 'claw_lossless_game.py').resolve():
    shutil.copyfile(root / 'plugin/claw_lossless_game.py', app / 'claw_lossless_game.py')
