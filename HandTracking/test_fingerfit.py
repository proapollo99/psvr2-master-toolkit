"""Pruefungen zum Headset-Test 2026-12-20: Fingermodell, Pinch, Geisterhand, verschwindende Hand. Ohne Headset."""
import numpy as np, geom, dienst, tracker as T
from abnahme import projiziere                                     # setzt auch die Kameralage
from fingerfit import FingerFit
from handposen import beuge, pinch_pose, rest_lm
from retarget import Retargeter, LM, CHAINS, beugung, fk

ORT = [np.array([-0.13, -0.15, -0.38]), np.array([0.15, -0.15, -0.38])]
DREH = np.array([[1, 0, 0], [0, np.cos(-0.9), -np.sin(-0.9)], [0, np.sin(-0.9), np.cos(-0.9)]])
FAUST = [(0.3, 0.4, 0.3)] + [(1.3, 1.5, 1.0)] * 4
def bild(L, s, rng=None, sig=0.6):
    P = (L - L[0]) @ DREH.T + ORT[s]; return [projiziere(e, P) + (0 if rng is None else rng.normal(0, sig, (21, 2))) for e in (0, 1)]
def gefunden(px, s): return [[(("Left", "Right")[s], p)] for p in px]
def strahlen(px): return [geom.rays(e, p, False)[:2] for e, p in enumerate(px)]

def test_ruhe():
    """Finger zucken im Modell hoechstens halb so stark wie in der Triangulation und stimmen im Mittel."""
    for s, seite in enumerate(("left", "right")):
        rng = np.random.default_rng(s); L = beuge(seite, [(0, 0, 0)] + [(0.5, 0.6, 0.3)] * 4); f = FingerFit(Retargeter(seite), s == 1); A, B = [], []
        for i in range(400):
            px = bild(L, s, rng); P = T.stereo(*px)[0]; Q = f(P, strahlen(px), i / 60)
            if i > 200: A.append([beugung(P, l) for l in LM[1:]]); B.append([beugung(Q, l) for l in LM[1:]])
        za, zb = (np.abs(np.diff(X, axis=0)).mean() for X in (A, B)); soll = np.array([beugung(L, l) for l in LM[1:]])
        assert zb < 0.5 * za, (za, zb); assert np.abs(np.mean(B, 0) - soll).max() < 20, (np.mean(B, 0), soll)

def test_faust_umschalten():
    """Offene Hand, dann Faust ohne Zwischenbild: darf nicht in der gestreckten Loesung haengen bleiben."""
    for s, seite in enumerate(("left", "right")):
        f = FingerFit(Retargeter(seite), s == 1)
        for i in range(60): px = bild(rest_lm(seite) if i < 30 else beuge(seite, FAUST), s); Q = f(T.stereo(*px)[0], strahlen(px), i / 60)
        assert min(beugung(Q, l) for l in LM[1:]) > 150, [beugung(Q, l) for l in LM[1:]]

def test_pinch():
    """Pinch geht an, schliesst sich am Skelett, loest bei offener Hand; die Faust ist kein Pinch."""
    for s, seite in enumerate(("left", "right")):
        tr = T.Tracker(); rng = np.random.default_rng(s); t = 0.0
        for L, soll in ((rest_lm(seite), False), (pinch_pose(seite), True), (rest_lm(seite), False), (beuge(seite, FAUST), False)):
            for _ in range(40): t += 1 / 60; o = tr.update(gefunden(bild(L, s, rng), s), t)[s]
            assert (o["pinch"] > 0.85) == soll, (seite, soll, o["pinch"])
            if soll: P, _ = fk(tr.rts[s].par, tr.rts[s].t, o["bone_quat"]); assert np.linalg.norm(P[CHAINS[0][-1]] - P[CHAINS[1][-1]]) < 0.02

def test_geisterhand():
    """Hand weg, ein Auge 'sieht' danach eine Hand an der Wand: sie darf die verlorene Hand nicht dorthin holen und nicht ewig halten."""
    tr = T.Tracker(); L = rest_lm("right")
    for i in range(60): o = tr.update(gefunden(bild(L, 1), 1), i / 60)
    ort = o[1]["pos"].copy(); geist = bild(L, 1)[0] + np.array([-250.0, -150.0]); weg = None      # im Blickfeld beider Augen, aber nur eines 'sieht' sie
    for i in range(60, 240):
        o = tr.update([[("Right", geist)], []], i / 60)
        assert o[1] is None or np.linalg.norm(o[1]["pos"] - ort) < T.MERK_NAH, i
        if o[1] is None and weg is None: weg = i / 60 - 1
    assert o[1] is None and weg < 1.4, weg
    tr = T.Tracker()
    for i in range(60): tr.update(gefunden(bild(L, 1), 1), i / 60)
    for i in range(60, 100): o = tr.update([[], []], i / 60)
    assert o[1] is None, "leeres Bild: Hand muss nach LEER_AUSGABE weg sein"

def test_absinken():
    """Schnell gesenkte Hand sinkt weiter, ruhig gehaltene in gleicher Hoehe nicht."""
    for tempo, sinkt in ((-1.0, True), (0.0, False)):
        sink = [None, None]; o = lambda y: [None, dict(pos=np.array([0.2, y, -0.35]))]
        for i in range(12): dienst.absinken(o(-0.2 - tempo * (11 - i) / 60), [False, True], np.eye(3), np.zeros(3), i / 60, sink)
        a = dienst.absinken([None, None], [False, False], np.eye(3), np.zeros(3), 1.0, sink)[1]
        assert (a is not None and a["pos"][1] < -0.6) == sinkt, (tempo, a)

if __name__ == "__main__":
    for n, f in list(globals().items()):
        if n.startswith("test_"): f(); print("OK", n)
