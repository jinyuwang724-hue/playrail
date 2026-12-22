import sys,pathlib
d=pathlib.Path(sys.argv[1])
def rep(f,old,new):
    p=d/f; t=p.read_text(encoding='utf-8'); assert t.count(old)==1,(f,old[:60]); p.write_text(t.replace(old,new),encoding='utf-8',newline='')
rep('claw_power.py',"""        # from capture/hardware so an in-progress LS countdown cannot stall plots.
        if not target or not self.lossless_exe:""","""        # from capture/hardware so an in-progress LS countdown cannot stall plots.
        # 2026-12-22: the OSD shows the game's own frames. LS output (DXGI capture)
        # pins to the refresh rate whenever another window repaints (OSD 2-4 bars),
        # so its present count says nothing about how smooth the game runs.
        return target
        if not target or not self.lossless_exe:""")
rep('claw_power.py',"""            return
        fps_kind = "displayed" if positive(chain.get("displayedFps")) else""","""            return
        # Displayed frames cannot outnumber presented ones; when they do (service or
        # ETW counting panel refreshes, e.g. 120 at a 55 fps game) use presents.
        if positive(chain.get('displayedFps')) and positive(chain.get('presentedFps')) and chain['displayedFps']>chain['presentedFps']*1.1:
            chain={**chain,'displayedFps':None,'displayedFps01':None}
        fps_kind = "displayed" if positive(chain.get("displayedFps")) else""")
rep('claw_presentmon.py',"""            presented, displayed, application = histories
            selected = displayed if len(displayed) >= 2 else presented""","""            presented, displayed, application = histories
            # More displayed than presented frames is a display-side tick (the
            # panel refresh), not game frames: fall back to presents.
            if len(displayed) >= 2 and rate(presented) and rate(displayed) > rate(presented) * 1.1:
                displayed = []
            selected = displayed if len(displayed) >= 2 else presented""")
