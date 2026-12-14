"""Auswertung von poll_welt.py: Zittern der Hand-Geraete in der Welt je Phase. poll_auswerten.py <npz> [Phasen: name:von:bis ...]"""
import sys, numpy as np
R = np.load(sys.argv[1]); t = R[:, 0]
ph = [a.split(":") for a in sys.argv[2:]] or [["ruhig", "0", "12"], ["Kopf", "12", "27"], ["Haende", "27", "40"]]
def mats(c): return R[:, 1 + 12 * c: 13 + 12 * c].reshape(-1, 3, 4)
def hp(a, k):
    sm = np.stack([np.convolve(a[:, d], np.ones(k) / k, "same") for d in range(a.shape[1])], 1); return (a - sm)[k:-k]
H = mats(0)
for name, a, b in ph:
    m = (t >= float(a)) & (t < float(b)); out = [f"{name:7s}"]
    # Kopfdrehung: Winkelgeschwindigkeit aus Rotationsaenderung
    Hm = H[m]; ok = np.isfinite(Hm).all((1, 2))
    if ok.sum() > 30:
        dR = np.einsum("nij,nkj->nik", Hm[1:], Hm[:-1]); ang = np.degrees(np.arccos(np.clip((np.trace(dR, axis1=1, axis2=2) - 1) / 2, -1, 1))); dt = np.diff(t[m])
        out.append(f"Kopf mittel {np.nanmean(ang / dt):.0f}°/s")
    for c, nm in ((1, "links"), (2, "rechts")):
        M = mats(c)[m]; v = np.isfinite(M).all((1, 2))
        if v.sum() < 60: out.append(f"{nm}: zu wenig ({v.sum()}/{len(v)})"); continue
        P = M[v][:, :, 3]; Rm = M[v][:, :, :3]
        pj = np.sqrt((hp(P, 25) ** 2).sum(1).mean()) * 1000
        # Winkelzittern: Abweichung der Rotation vom gleitenden Mittel der Quaternionen
        q = np.array([[Rr[2, 1] - Rr[1, 2], Rr[0, 2] - Rr[2, 0], Rr[1, 0] - Rr[0, 1], 1 + np.trace(Rr)] for Rr in Rm]); q /= np.linalg.norm(q, axis=1, keepdims=True) + 1e-9
        q *= np.sign((q * q[0]).sum(1, keepdims=True)); sm = np.stack([np.convolve(q[:, d], np.ones(25) / 25, "same") for d in range(4)], 1); sm /= np.linalg.norm(sm, axis=1, keepdims=True)
        aj = np.degrees(2 * np.arccos(np.clip(np.abs((q * sm).sum(1)), 0, 1)))[25:-25]
        sp = np.linalg.norm(np.diff(P, axis=0), axis=1)
        out.append(f"{nm}: gueltig {100 * v.mean():.0f}% Pos-Zittern {pj:.1f} mm Winkel-Zittern {np.sqrt((aj ** 2).mean()):.1f}° Sprünge>3cm/Takt {int((sp > 0.03).sum())}")
    print(" | ".join(out))
