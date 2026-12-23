# Misst natürliches und absichtliches Blinzeln (nur lesend, über die Toolkit-CAPI). SteamVR an, Brille auf.
# Aufruf: python blinzel_messung.py          Selbsttest ohne Brille: python blinzel_messung.py --test
import ctypes, os, statistics, struct, subprocess, sys, time

DLL = r"C:\Program Files (x86)\Steam\steamapps\common\PlayStation VR2 App\SteamVR_Plug-In\bin\win64\psvr2_toolkit_capi.dll"
PHASEN = [("normal", 90, "Phase eins. Neunzig Sekunden ganz normal schauen und blinzeln, nicht daran denken."),
          ("2x", 30, "Phase zwei. Immer zweimal absichtlich blinzeln, dann zwei Sekunden Pause. Dreißig Sekunden lang."),
          ("3x", 30, "Phase drei. Immer dreimal blinzeln, dann Pause."),
          ("4x", 30, "Phase vier. Immer viermal blinzeln, dann Pause.")]


def sage(text):
    print(text)
    subprocess.run(["powershell", "-NoProfile", "-Command",
                    "Add-Type -AssemblyName System.Speech; (New-Object System.Speech.Synthesis.SpeechSynthesizer).Speak($env:SAG)"],
                   env=dict(os.environ, SAG=text), check=False)


def lidschlaege(proben):
    """proben: (zeit_s, zu) -> Liste (start, ende) je Lidschlag, Messflackern unter 50 ms verworfen."""
    out, start = [], None
    for t, zu in proben:
        if zu and start is None:
            start = t
        elif not zu and start is not None:
            if out and start - out[-1][1] < 0.02:  # Aussetzer mitten im Lidschlag, wie im Treiber
                out[-1] = (out[-1][0], t)
            elif t - start >= 0.05:
                out.append((start, t))
            start = None
    return out


def folgen(schlaege, pause, laengstens=0.6):
    """Wie im Treiber (BlinkCounter): Anzahl Lidschläge je Folge."""
    out, n, ende = [], 0, None
    for a, b in schlaege:
        if n and a - ende > pause:
            out.append(n)
            n = 0
        if b - a > laengstens:
            n = 0
            continue
        n, ende = n + 1, b
    if n:
        out.append(n)
    return out


def bericht(name, schlaege, dauer):
    d = [(b - a) * 1000 for a, b in schlaege]
    p = [(schlaege[i + 1][0] - schlaege[i][1]) * 1000 for i in range(len(schlaege) - 1)]
    print(f"\n== {name}: {len(schlaege)} Lidschläge in {dauer} s")
    if d:
        print(f"   Dauer ms: kurz {min(d):.0f} / Mitte {statistics.median(d):.0f} / lang {max(d):.0f}")
    if p:
        print(f"   Pause ms: kurz {min(p):.0f} / Mitte {statistics.median(p):.0f}")
    for pause in (0.3, 0.35, 0.45, 0.6):
        f = folgen(schlaege, pause)
        print(f"   Pause {pause * 1000:.0f} ms: Folgen 2x={f.count(2)} 3x={f.count(3)} 4x={f.count(4)}")


def messen():
    capi = ctypes.CDLL(DLL)
    capi.psvr2_toolkit_init.restype = ctypes.c_int
    capi.psvr2_toolkit_gaze_status.restype = ctypes.c_bool
    capi.psvr2_toolkit_gaze_status.argtypes = [ctypes.c_void_p, ctypes.c_uint32]
    r = capi.psvr2_toolkit_init()
    if r != 0:
        sys.exit(f"Toolkit-Verbindung fehlgeschlagen ({r}). Läuft SteamVR?")
    buf = ctypes.create_string_buffer(0x148)
    ziel = os.path.join(os.environ["LOCALAPPDATA"], "PSVR2-Master-Toolkit", "blinzel_messung.csv")
    os.makedirs(os.path.dirname(ziel), exist_ok=True)
    ergebnis = []
    try:
        with open(ziel, "w") as csv:
            csv.write("phase;s;zu\n")
            for name, dauer, ansage in PHASEN:
                sage(ansage)
                proben, ende, alt = [], time.monotonic() + dauer, None
                while time.monotonic() < ende:
                    if not capi.psvr2_toolkit_gaze_status(buf, 50):
                        continue
                    frame = struct.unpack_from("<I", buf, 88)[0]
                    if frame == alt:
                        time.sleep(0.002)
                        continue
                    alt = frame
                    # Auge links ab 92, rechts ab 164; is_blink_valid +64, blink +68
                    zu = all(all(struct.unpack_from("<II", buf, o + 64)) for o in (92, 164))
                    t = time.monotonic()
                    proben.append((t, zu))
                    csv.write(f"{name};{t:.4f};{int(zu)}\n")
                if len(proben) < dauer * 20:
                    sys.exit("Keine Blickdaten. Brille aufsetzen, SteamVR an, dann erneut starten.")
                ergebnis.append((name, lidschlaege(proben), dauer))
    finally:
        capi.psvr2_toolkit_deinit()
    sage("Fertig. Danke.")
    for e in ergebnis:
        bericht(*e)
    print("\nRohdaten:", ziel)


def test():
    proben = [(i / 100, 100 <= i < 115 or 130 <= i < 145 or 300 <= i < 302) for i in range(400)]
    s = lidschlaege(proben)
    assert len(s) == 2, s
    assert folgen(s, 0.45) == [2] and folgen(s, 0.1) == [1, 1]
    assert folgen([(0, 1.0)], 0.45) == []
    print("OK")


if __name__ == "__main__":
    test() if "--test" in sys.argv else messen()
