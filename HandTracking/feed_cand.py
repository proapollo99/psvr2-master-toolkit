"""Probiert 4 Achsenkonventionen fuer das Handskelett durch (je 6 s). Kandidat k steht in der Handgelenkhoehe: y = -0.10 - 0.05*k."""
import mmap, struct, time, json, sys
ref = json.load(open("treiber/skeleton_referenz.json"))
CANDS = [("rechts<-rechts", False, (0, 0, 0, 1)), ("rechts<-rechts Ry180", False, (0, 1, 0, 0)), ("rechts<-links Ry180", True, (0, 1, 0, 0)), ("rechts<-links", True, (0, 0, 0, 1))]
def blob(side, pos, swap, qR):
    src = ref[{"left": "right", "right": "left"}[side] if swap else side]
    bones = b"".join(struct.pack("<4f", *[x * 100 for x in n["t"]], 1.0) for n in src)
    quats = b"".join(struct.pack("<4f", *(qR if i == 0 else n["q"])) for i, n in enumerate(src))
    return struct.pack("<Iff", 1, 0.0, 0.0) + struct.pack("<f", 0.0) + struct.pack("<3f", *pos) + struct.pack("<4f", 0, 0, 0, 1) + bones + quats
mm = mmap.mmap(-1, 24 + 2 * (16 + 12 + 16 + 31 * 32), tagname="Local\\PSVR2HandTrackingFeed")
t0 = time.perf_counter(); seq = 0
while time.perf_counter() - t0 < 24:
    k = int((time.perf_counter() - t0) // 6); name, swap, qR = CANDS[k]; y = -0.10 - 0.05 * k; seq += 1
    mm.seek(8); mm.write(struct.pack("<I", seq * 2 - 1)); mm.seek(16); mm.write(struct.pack("<d", time.perf_counter()))
    mm.seek(24); mm.write(blob("left", (-0.15, y, -0.40), swap, qR) + blob("right", (0.15, y, -0.40), swap, qR))
    mm.seek(0); mm.write(struct.pack("<II", 0x31544850, 1)); mm.seek(8); mm.write(struct.pack("<I", seq * 2)); time.sleep(1 / 60)
