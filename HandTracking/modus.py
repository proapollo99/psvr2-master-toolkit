"""Modus/Aussehen umschalten (wirkt im laufenden Dienst innerhalb ~0,5 s).
Aufruf: python modus.py haende|controller|wechsel|zeigen  [--aussehen quest3|hell|dunkel|controller|unsichtbar] [--geste an|aus]"""
import argparse, sys, steuerung

def main(argv=None):
    p = argparse.ArgumentParser(description="PSVR2 Handtracking: Modus umschalten")
    p.add_argument("aktion", choices=list(steuerung.MODI) + ["wechsel", "zeigen"])
    p.add_argument("--aussehen", choices=steuerung.AUSSEHEN); p.add_argument("--geste", choices=("an", "aus"))
    a = p.parse_args(sys.argv[1:] if argv is None else argv)
    e = steuerung.lade()
    if a.aktion == "wechsel": e["modus"] = "controller" if e["modus"] == "haende" else "haende"
    elif a.aktion in steuerung.MODI: e["modus"] = a.aktion
    if a.aussehen: e["aussehen"] = a.aussehen
    if a.geste: e["geste"] = a.geste == "an"
    if a.aktion != "zeigen" or a.aussehen or a.geste: steuerung.speichere(e)
    print(f"Modus: {e['modus']}  Aussehen: {e['aussehen']}  Geste: {'an' if e['geste'] else 'aus'}")
    return 0

if __name__ == "__main__": sys.exit(main())
