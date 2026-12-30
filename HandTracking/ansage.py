"""Sprachansage (Piper, deutsche Stimme) direkt auf den Kopfhoerer der PS VR2.

Grund: Windows-Standardausgabe kann ein anderes Audiogerät sein - die alte Ansage (SoundPlayer) lief dorthin, im Headset war
nichts zu hoeren (Befund 2026-12-13). Jetzt: Ausgabegeraet "PS VR2" gezielt; fehlt es, Windows-Standard.

  python ansage.py "Text"          Ansage
  python ansage.py --test          Testansage aufs Headset, Geraet und Pegel ausgeben
  python ansage.py --test --alle   nacheinander auf JEDEM Ausgabegeraet, jede Ansage nennt ihr Geraet
"""
import io, os, sys, wave, warnings
import numpy as np

HIER = os.path.dirname(os.path.abspath(__file__))
# Frauenstimme (Wunsch 2026-12-23), Datensatz CC0 laut rhasspy/piper-voices MODEL_CARD; Rueckfall: ANSAGE_STIMME=de_DE-thorsten-medium
STIMME = os.path.join(HIER, "stimmen", os.environ.get("ANSAGE_STIMME", "de_DE-kerstin-medium") + ".onnx")
if not os.path.exists(STIMME): STIMME = os.path.join(HIER, "stimmen", "de_DE-thorsten-medium.onnx")
ZIEL = os.environ.get("ANSAGE_GERAET", "")   # leer = Windows-Standard ; z.B. "PS VR2" fuers Headset


def sprich_zu_pcm(text):
    """Text -> (float32-Samples mono, Abtastrate)."""
    warnings.filterwarnings("ignore", category=DeprecationWarning)
    from piper import PiperVoice
    v = PiperVoice.load(STIMME); buf = io.BytesIO()
    with wave.open(buf, "wb") as w: v.synthesize_wav(text, w)
    buf.seek(0)
    with wave.open(buf, "rb") as w:
        sr, n, bw = w.getframerate(), w.getnframes(), w.getsampwidth()
        x = np.frombuffer(w.readframes(n), dtype=np.int16).astype(np.float32) / 32768.0
    return x, sr


def geraete():
    """Ausgabegeraete ueber DirectSound (wandelt die Abtastrate selbst, jedes Geraet erreichbar): [(index, name)]."""
    import sounddevice as sd
    ha = sd.query_hostapis(); out = []
    for i, d in enumerate(sd.query_devices()):
        if d["max_output_channels"] > 0 and ha[d["hostapi"]]["name"] == "Windows DirectSound" and "Prim" not in d["name"]:
            out.append((i, d["name"]))
    return out


def headset():
    if not ZIEL: return None
    return next(((i, n) for i, n in geraete() if ZIEL.lower() in n.lower()), None)


def spiele(x, sr, geraet=None):
    import sounddevice as sd
    st = np.repeat(x[:, None], 2, axis=1)            # stereo: beide Ohren
    sd.play(st, sr, device=geraet, blocking=True)


def ansage(text):
    x, sr = sprich_zu_pcm(text); h = headset()
    try: spiele(x, sr, h[0] if h else None)
    except Exception as ex:                          # Headset weg/belegt -> Windows-Standard
        print("Headset-Ausgabe fehlgeschlagen:", ex, flush=True); spiele(x, sr, None)
    return h


def main(a):
    if "--test" in a:
        h = headset(); print("Headset-Ausgabe:", h[1] if h else "NICHT GEFUNDEN (Headset aus/nicht verbunden?) -> Windows-Standard")
        if "--alle" in a:
            for i, n in geraete():
                x, sr = sprich_zu_pcm(f"Test auf Geraet {geraete().index((i, n)) + 1}.")
                print(f"Geraet {geraete().index((i, n)) + 1}: {n}", flush=True)
                try: spiele(x, sr, i)
                except Exception as ex: print("   Fehler:", ex)
            return 0
        x, sr = sprich_zu_pcm("Test der Sprachansage. Hand-Modus. Controller-Modus.")
        print(f"Laenge {len(x) / sr:.1f} s, Spitzenpegel {20 * np.log10(np.abs(x).max() + 1e-9):.1f} dBFS", flush=True)
        spiele(x, sr, h[0] if h else None); print("abgespielt"); return 0
    text = " ".join(x for x in a if not x.startswith("--")).strip()
    if not text: print(__doc__); return 2
    ansage(text); return 0


if __name__ == "__main__":
    sys.exit(main(sys.argv[1:]))
