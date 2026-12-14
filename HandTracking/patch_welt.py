"""Umbau auf Weltkoordinaten: Tracker filtert im Treiberraum (Kopfbewegung erzeugt keine Scheingeschwindigkeit), Dienst nutzt die Kopfpose des Kamerabilds, Treiber nimmt Welt-Posen (Feed-Version 2)."""
def edit(path, pairs, enc="utf-8"):
    s = open(path, encoding="utf-8-sig", newline="").read().replace("\r\n", "\n")
    for a, b in pairs:
        assert a in s, (path, a[:60]); s = s.replace(a, b, 1)
    open(path, "w", encoding="utf-8", newline="\n").write(s)

# ---- tracker.py
edit("tracker.py", [
 ('    def update(self, found, now):\n        """found[e] = [(Label, Pixel(21,2)), ...] je Auge -> [links, rechts] (dict oder None)"""\n',
  '    def update(self, found, now, R=None, t=None):\n        """found[e] = [(Label, Pixel(21,2)), ...] je Auge; R (3x3), t (3): Kopf->Treiberraum zum Aufnahmezeitpunkt.\n        Alles Weitere (Filter, Spuren, Ausgabe) laeuft im Treiberraum. -> [links, rechts] (dict oder None)"""\n        R = np.eye(3) if R is None else np.asarray(R); t = np.zeros(3) if t is None else np.asarray(t)\n'),
 ("            used[0].add(i); used[1].add(j); paare.append((P, found[0][i][0], found[1][j][0]))",
  "            used[0].add(i); used[1].add(j); paare.append((P @ R.T + t, found[0][i][0], found[1][j][0]))"),
 ("                    P = mono(e, px, self.glatt[s], self.palm[s])\n                    if P is not None and",
  "                    P = mono(e, px, (self.glatt[s] - t) @ R, self.palm[s])\n                    P = None if P is None else P @ R.T + t\n                    if P is not None and"),
])

# ---- dienst.py
edit("dienst.py", [
 ('    mm.seek(0); mm.write(struct.pack("<II", 0x31544850, 1))', '    mm.seek(0); mm.write(struct.pack("<II", 0x31544850, 2))   # Version 2: Posen im Treiberraum (Welt), nicht kopfrelativ'),
 ('"""t = Aufnahmezeit des Kamerabilds in QPC-Sekunden; die Handposen sind relativ zum Kopf zu diesem Zeitpunkt."""', '"""t = Aufnahmezeit des Kamerabilds in QPC-Sekunden; die Handposen liegen im Treiberraum (Raw-Tracking-Raum)."""'),
 ("            out = tr.update(found, tc)                              # Tracker rechnet in Aufnahmezeit",
  "            Rk, tk = kopfpose(vs, hdr)\n            out = tr.update(found, tc, Rk, tk)                      # Tracker rechnet in Aufnahmezeit und Treiberraum"),
 ("def main():", '''def m34(m): return np.array([[m[r][c] for c in range(4)] for r in range(3)])

def kopfpose(vs, hdr):
    """Kopf->Treiberraum (R, t) zum Aufnahmezeitpunkt: Pose aus dem Kamerabild-Kopf (Standing) nach Raw umgerechnet; sonst aktuelle Raw-Pose."""
    cur = vs.getDeviceToAbsoluteTrackingPose(openvr.TrackingUniverseRawAndUncalibrated, 0, 1)[0]
    c = m34(cur.mDeviceToAbsoluteTracking.m) if cur.bPoseIsValid else None
    p = hdr.trackedDevicePose
    if p.bPoseIsValid:
        Z = np.vstack([m34(vs.getRawZeroPoseToStandingAbsoluteTrackingPose().m), [0, 0, 0, 1]])
        raw = (np.linalg.inv(Z) @ np.vstack([m34(p.mDeviceToAbsoluteTracking.m), [0, 0, 0, 1]]))[:3]
        if c is None or np.linalg.norm(raw[:, 3] - c[:, 3]) < 0.3: return raw[:, :3], raw[:, 3]   # sonst Ausreisser (z. B. erstes Bild)
    return (c[:, :3], c[:, 3]) if c is not None else (np.eye(3), np.zeros(3))

def main():'''),
])

# ---- driver.cpp
edit("treiber/psvr2hands/src/driver.cpp", [
 ("    if (s1 == s2) return out.magic == kFeedMagic && out.version == kFeedVersion;", "    if (s1 == s2) return out.magic == kFeedMagic && (out.version == kFeedVersion || out.version == 2);"),
 ("        if (!histAt(tc, th, qh)) {", "        if (feed->version == 2) { th = {0, 0, 0}; qh = {0, 0, 0, 1}; }   // Version 2: Pose liegt schon im Treiberraum\n        else if (!histAt(tc, th, qh)) {"),
 ("        double dist = std::sqrt(lp.x * lp.x + lp.y * lp.y + lp.z * lp.z);\n        if (dist < 1.5 && normalize(ql)) {", "        double dist = feed->version == 2 ? 0.0 : std::sqrt(lp.x * lp.x + lp.y * lp.y + lp.z * lp.z);   // Version 2: Treiberraum, Kopfabstand nicht pruefbar\n        if (dist < 1.5 && std::fabs(lp.x) < 50 && std::fabs(lp.y) < 50 && std::fabs(lp.z) < 50 && normalize(ql)) {"),
])
print("ok")
