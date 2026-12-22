import sys,pathlib
p=pathlib.Path(sys.argv[1])/'claw_lossless.py'; t=p.read_bytes().decode('utf-8')
old='pick("FrameGeneration", "帧生成类型", "Off", [("Off", "关闭"), ("LSFG3", "LSFG 3.1"), ("LSFG2", "LSFG 2.3")]),'
new='pick("FrameGeneration", "帧生成版本", "Off", [("Off", "关闭"), ("LSFG4", "LSFG 4.0"), ("LSFG3", "LSFG 3.1"), ("LSFG2", "LSFG 2.3")]),'
assert t.count(old)==1; t=t.replace(old,new)
# LSFG 4.0 shares the 3.x fields (LSFG3Mode1 / Multiplier / Target / FlowScale / Size)
n=t.count('"FrameGeneration": ["LSFG3"'); assert n==5,n
t=t.replace('"FrameGeneration": ["LSFG3"]','"FrameGeneration": ["LSFG4", "LSFG3"]').replace('"FrameGeneration": ["LSFG3", "LSFG2"]','"FrameGeneration": ["LSFG4", "LSFG3", "LSFG2"]')
p.write_text(t,encoding='utf-8',newline='')
