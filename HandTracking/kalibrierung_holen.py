"""Liest die vom erweiterten Treiber ins SteamVR-Log geschriebenen Kalibrierwerte und speichert sie als kalibrierung.json."""
import re, json
LOG = r"C:\Program Files (x86)\Steam\logs\vrserver.txt"
cal = {0: {}, 1: {}}
for line in open(LOG, encoding="utf-8", errors="replace"):
    m = re.search(r"Loaded calibration for camera (\d) .*fx=([\d.]+), fy=([\d.]+), cx=([\d.]+), cy=([\d.]+)", line)
    if m:
        c = int(m.group(1)); cal[c].update(fx=float(m.group(2)), fy=float(m.group(3)), cx=float(m.group(4)), cy=float(m.group(5)))
    m = re.search(r"CALIBDUMP cam=(\d) p(0-9|10-19): (.*)$", line)
    if m:
        c = int(m.group(1)); vals = [float(x) for x in m.group(3).split()]
        cal[c].setdefault("p", {})[m.group(2)] = vals
out = {}
for c in (0, 1):
    p = cal[c]["p"]["0-9"] + cal[c]["p"]["10-19"]
    assert len(p) == 20
    out[c] = dict(fx=cal[c]["fx"], fy=cal[c]["fy"], cx=cal[c]["cx"], cy=cal[c]["cy"], p=p)
json.dump(out, open("kalibrierung.json", "w"), indent=1)
print("gespeichert:", {c: (out[c]["fx"], out[c]["cx"], out[c]["cy"]) for c in out})
