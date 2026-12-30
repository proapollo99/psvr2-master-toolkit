"""Offline-Tests fuer steuerung.py (Geste, Kalibrierung, Einstellungen). Aufruf: python test_steuerung.py"""
import json, os, tempfile, time, numpy as np, steuerung
from retarget import m2q, q2m

def hand(d_klein, d_zeige=0.08):
    L = np.zeros((21, 3)); L[4] = [0, 0, 0]; L[20] = [d_klein, 0, 0]; L[8] = [0, d_zeige, 0]; return {"lm": L}

def test_geste():
    g = steuerung.Gesten(); t = 0.0; ausl = []
    for _ in range(100): ausl.append(g.update(hand(0.01), t)); t += 0.03          # 3 s halten
    assert sum(ausl) == 1 and abs(ausl.index(True) * 0.03 - 1.5) < 0.05, "einmal nach 1,5 s"
    for _ in range(50): assert not g.update(hand(0.01), t); t += 0.03             # weiter halten: kein zweites Mal
    for _ in range(5): g.update(hand(0.08), t); t += 0.03                          # loslassen
    n = sum(g.update(hand(0.01), t + k * 0.03) for k in range(60)); assert n == 1
    g2 = steuerung.Gesten(); t = 0.0                                                # Pinch (Daumen an Zeigefinger) loest nicht aus
    assert not any(g2.update(hand(0.01, 0.01), t + k * 0.03) for k in range(100))
    g3 = steuerung.Gesten()                                                         # kurz (1 s) loest nicht aus, Aussetzer setzt zurueck
    assert not any(g3.update(hand(0.01), k * 0.03) for k in range(33)); assert not g3.update(None, 1.0)
    assert not any(g3.update(hand(0.01), 1.3 + k * 0.03) for k in range(40))         # 0,34 s Luecke: von vorn
    g4 = steuerung.Gesten()                                                         # einzelne verlorene Bilder (jedes 10.) stoeren nicht
    assert sum(g4.update(None if k % 10 == 5 else hand(0.01), k * 0.03) for k in range(80)) == 1

def test_kalib():
    rng = np.random.default_rng(0); k = steuerung.ControllerKalib()
    Rm = q2m(m2q(np.array([[0.9, -0.3, 0.3], [0.3, 0.95, 0], [-0.3, 0.1, 0.95]]))); pm = np.array([0.01, 0.03, 0.07])
    for i in range(300):
        a = rng.normal(0, 1, 3); Rc = q2m(m2q(np.eye(3) + 0.0 * a)) if i == 0 else q2m(np.r_[rng.normal(0, 0.3, 3), 1] / np.linalg.norm(np.r_[rng.normal(0, 0.3, 3), 1]))
        pc = rng.normal(0, 0.3, 3); Rh = Rc @ Rm; ph = pc + Rc @ pm
        if i % 25 == 7: ph = ph + 0.2                                               # grobe Ausreisser
        k.lerne(Rc, pc, {"pos": ph + rng.normal(0, 0.004, 3), "quat": m2q(Rh)})
    assert k.bereit and np.linalg.norm(k.pm - pm) < 0.003, k.pm
    assert np.degrees(2 * np.arccos(min(1, abs(k.qm @ m2q(Rm))))) < 1.0
    o = steuerung.verknuepfe(np.eye(3), np.zeros(3), k, None)
    assert o is not None and o["pinch"] == 0 and o["grip"] == 0                    # ohne Kamera: Tasten los
    pm2 = pm + np.array([0.0, 0.0, 0.08])                                           # Controller umgeschnallt: 8 cm versetzt
    for i in range(200):
        Rc = q2m(np.r_[rng.normal(0, 0.3, 3), 1] / np.linalg.norm(np.r_[rng.normal(0, 0.3, 3), 1])); pc = rng.normal(0, 0.3, 3)
        k.lerne(Rc, pc, {"pos": pc + Rc @ pm2, "quat": m2q(Rc @ Rm)})
    assert np.linalg.norm(k.pm - pm2) < 0.003, k.pm
    k2 = steuerung.ControllerKalib(); assert steuerung.verknuepfe(np.eye(3), np.zeros(3), k2, None) is None
    k2.lerne(np.eye(3), np.zeros(3), {"pos": np.array([np.nan, 0, 0]), "quat": np.array([0, 0, 0, 1.0])}); assert k2.n == 0

def test_griff():
    """Griffversatz gegen Kameramessung (Mitschnitt 2026-12-14_023644, links, 67 Bilder, Streuung 3,4 cm / 23 Grad) + An/Aus-Verhalten."""
    pm, qm = steuerung.griff_versatz(0); q = np.array([-0.57, -0.04, 0.02, 0.82]); q /= np.linalg.norm(q)
    assert np.linalg.norm(pm - [0.005, 0.075, 0.116]) < 0.03, pm
    assert np.degrees(2 * np.arccos(min(1, abs(qm @ q)))) < 20, qm
    pr, qr = steuerung.griff_versatz(1); assert np.allclose(pr, pm * [-1, 1, 1], atol=2e-3) and abs(np.linalg.det(q2m(qr)) - 1) < 1e-6   # rechts = gespiegelt
    g = steuerung.Griff(0); dt = 1 / 60
    assert not any(g.update(np.array([0, 1, 0.001 * (i % 2)]), False, i * dt) for i in range(300))                       # liegt: keine Hand
    an = [g.update(np.array([0.3 * i * dt, 1, 0]), False, 5 + i * dt) for i in range(60)]; assert an[-1] and not an[0]      # bewegt: Griffhand
    assert not g.update(np.array([0.3, 1, 0]), True, 6.0)                                                                # Kamera sieht die Hand: Kamera gilt
    ab = [g.update(np.array([0.3, 1, 0]), False, 6.0 + i * dt) for i in range(1, 240)]; assert ab[60] and not ab[-1]        # abgelegt: nach 3 s weg
    assert not g.update(None, False, 11.0) and not g.update(np.array([np.nan, 0, 0]), False, 11.1)

def test_einstellungen():
    d = tempfile.mkdtemp(); p = os.path.join(d, "e.json")
    assert steuerung.lade(p) == steuerung.STANDARD                                  # fehlt
    open(p, "w").write("{kaputt"); assert steuerung.lade(p) == steuerung.STANDARD
    open(p, "w").write(json.dumps({"modus": "controller", "aussehen": "x", "geste": "ja", "fremd": 1}))
    assert steuerung.lade(p) == dict(steuerung.STANDARD, modus="controller")
    open(p, "w").write(" " * 5000); assert steuerung.lade(p) == steuerung.STANDARD  # zu gross
    open(p, "w").write("[" * 3000); assert steuerung.lade(p) == steuerung.STANDARD  # tief verschachtelt (RecursionError)
    steuerung.speichere(dict(steuerung.STANDARD, aussehen="dunkel"), p); b = steuerung.Beobachter(p)
    assert b.aktuell()["aussehen"] == "dunkel"
    time.sleep(0.6); steuerung.speichere(dict(steuerung.STANDARD, modus="controller"), p); time.sleep(0.01)
    assert b.aktuell()["modus"] == "controller"
    abgelehnt = False
    try: steuerung.speichere(dict(steuerung.STANDARD, modus="boese"), p)
    except AssertionError: abgelehnt = True
    assert abgelehnt and steuerung.lade(p)["modus"] == "controller"               # ungueltig wird nicht geschrieben

def test_kopplung_robust():
    """Headset-Test 2026-12-12: rechte Kopplung lernte 25-30 cm zu einem nicht gehaltenen Controller und loeste sich nicht."""
    rng = np.random.default_rng(1); I = np.eye(3); q = m2q(I)
    # a) Controller liegt still 12 cm neben ruhiger Hand: koppelt nie (kein gemeinsamer Weg)
    k = steuerung.ControllerKalib(); pc = np.array([0.3, 0.9, -0.4])
    for i in range(200): k.lerne(I, pc, {"pos": pc + [0.12, 0, 0] + rng.normal(0, 0.003, 3), "quat": q}, now=i * 0.03)
    assert not k.bereit, k.n
    # b) Versatz 25 cm (Hand nicht am Controller): wird nie gelernt
    k = steuerung.ControllerKalib()
    for i in range(200): p = np.array([0.3, 0.9, -0.4]) + 0.002 * i; k.lerne(I, p, {"pos": p + [0.25, 0, 0], "quat": q}, now=i * 0.03)
    assert not k.bereit
    # c) Controller in der Hand bewegt: koppelt; danach abgelegt, Hand ausser Sicht -> nach 3 s geloest
    k = steuerung.ControllerKalib(); pm = np.array([0.0, 0.03, 0.07])
    for i in range(60): p = np.array([0.3, 0.9, -0.4]) + [0.004 * i, 0, 0]; k.lerne(I, p, {"pos": p + pm + rng.normal(0, 0.003, 3), "quat": q}, now=i * 0.03)
    assert k.bereit and np.linalg.norm(k.pm - pm) < 0.004, (k.n, k.pm)
    t0 = 60 * 0.03; liegend = np.array([0.5, 0.75, -0.3]); geloest = None
    for i in range(200):
        if k.ruhe_pruefen(liegend + rng.normal(0, 0.001, 3), t0 + i * 0.03): geloest = i * 0.03; break
    assert geloest is not None and 2.9 <= geloest <= 3.3, geloest
    # d) Controller am Handgelenk, Hand ausser Sicht, Controller bewegt sich: Kopplung bleibt
    k = steuerung.ControllerKalib()
    for i in range(60): p = np.array([0.3, 0.9, -0.4]) + [0.004 * i, 0, 0]; k.lerne(I, p, {"pos": p + pm, "quat": q}, now=i * 0.03)
    assert k.bereit
    for i in range(300): assert not k.ruhe_pruefen(np.array([0.3, 0.9, -0.4]) + 0.2 * np.array([np.sin(i * 0.05), 0, np.cos(i * 0.05)]), 2 + i * 0.03)
    # e) Controller liegt still, Kamera bestaetigt die Hand daran (ruhende Hand mit Controller): bleibt
    for i in range(200):
        now = 12 + i * 0.03; pc = np.array([0.6, 0.9, -0.4])
        k.abweichung(I, pc, {"pos": pc + pm}, now); assert not k.ruhe_pruefen(pc, now)
    assert k.bereit

def test_vorrang():
    """Nachtest 2026-12-19: abgelegte, eingeschaltete Controller duerfen den Kamerahaenden die Handrolle nicht wegnehmen."""
    v = steuerung.Vorrang(); hand = np.array([0, 1.2, -0.4]); liegt = np.array([0.5, 0.4, -0.9])
    assert not v.update(None, hand, 0.0)                                     # kein Controller: nichts zu tun
    for i in range(30): an = v.update(hand + [0.05, 0, 0.14], hand, i * 0.03)
    assert not an                                                            # in der Hand gehalten: Controller behaelt die Rolle
    for i in range(30, 60): an = v.update(liegt, hand, i * 0.03)
    assert an                                                                # weggelegt: Kamerahand
    for i in range(60, 90): an = v.update(liegt, None, i * 0.03)
    assert an                                                                # Hand kurz nicht zu sehen, Controller liegt: bleibt
    for i in range(90, 130): an = v.update(liegt + [0, 0.01 * (i - 90), 0], None, i * 0.03)
    assert not an                                                            # aufgenommen, ohne dass die Kamera die Hand sieht: Controller

def test_gehalten():
    """Controller-Test 2026-12-22: gehaltener, ruhiger Controller -> Griffhand; abgelegter ohne Beruehrung -> keine."""
    g = steuerung.Gehalten(); c = np.array([0.1, 1.1, -0.4])
    assert not g.update(None, True, True, 0.0) and not g.update(c, False, False, 0.1)       # kein Controller / liegt
    assert g.update(c, True, False, 1.0) and g.update(c, False, False, 2.9)                 # Daumen auf Stick/Taste, kurz abgehoben: bleibt
    assert not g.update(c, False, False, 3.1)                                                # 2 s nichts beruehrt, ruhig: abgelegt
    assert g.update(c, False, True, 3.2)                                                     # bewegt: gehalten
    assert not g.update(np.array([np.nan, 0, 0]), True, True, 3.3)

if __name__ == "__main__":
    for f in (test_geste, test_kalib, test_griff, test_einstellungen, test_kopplung_robust, test_vorrang, test_gehalten): f(); print("OK", f.__name__)
