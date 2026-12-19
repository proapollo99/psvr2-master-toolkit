"""VR-Spiegel ohne Fenster (2026-12-14): liest das Compositor-Bild (linkes Auge, wie im Headset) per OpenVR GetMirrorTextureGL
und schreibt es als MP4 nach aufnahmen/ - damit Live-Tests das Spielbild auch ohne geoeffnetes "VR-Ansicht"-Fenster aufzeichnen.
Aufruf: python vr_spiegel.py [Sekunden=1800] [fps=10] [Ziel.mp4]. Ende: Zeit abgelaufen oder Datei aufnahmen\\STOP.
Einzelbild: python vr_spiegel.py --bild datei.png"""
import os, sys, time, datetime, ctypes, numpy as np, cv2, openvr, glfw
from OpenGL import GL

HIER = os.path.dirname(os.path.abspath(__file__)); AUF = os.path.join(HIER, "aufnahmen")


# --- D3D11-Weg (GetMirrorTextureGL liefert auf diesem System CompositorError_InvalidTexture) ---
_d3d = ctypes.WinDLL("d3d11")
def _vt(obj, i, res, *args):
    """COM-Methode Nummer i (vtable) von obj (void*) aufrufen."""
    vt = ctypes.cast(ctypes.cast(obj, ctypes.POINTER(ctypes.c_void_p))[0], ctypes.POINTER(ctypes.c_void_p))
    return ctypes.WINFUNCTYPE(res, ctypes.c_void_p, *[ctypes.c_uint if isinstance(a, ctypes.c_uint) else ctypes.c_void_p for a in args])(vt[i])(obj, *args)
class _Desc(ctypes.Structure):
    _fields_ = [("W", ctypes.c_uint), ("H", ctypes.c_uint), ("Mip", ctypes.c_uint), ("Arr", ctypes.c_uint), ("Fmt", ctypes.c_uint),
                ("SC", ctypes.c_uint), ("SQ", ctypes.c_uint), ("Usage", ctypes.c_uint), ("Bind", ctypes.c_uint), ("CPU", ctypes.c_uint), ("Misc", ctypes.c_uint)]
class _Map(ctypes.Structure): _fields_ = [("p", ctypes.c_void_p), ("Row", ctypes.c_uint), ("Depth", ctypes.c_uint)]

class SpiegelD3D:
    def __init__(self):
        self.dev, self.ctx, fl = ctypes.c_void_p(), ctypes.c_void_p(), ctypes.c_uint()
        hr = _d3d.D3D11CreateDevice(None, 1, None, 0, None, 0, 7, ctypes.byref(self.dev), ctypes.byref(fl), ctypes.byref(self.ctx))
        if hr != 0: raise OSError(f"D3D11CreateDevice {hr:#x}")
        openvr.init(openvr.VRApplication_Background); self.c = openvr.VRCompositor(); self.stg = None; self.d = None

    def bild(self, auge=openvr.Eye_Left):
        # pyopenvr reicht das Geraet per byref (void**) weiter, die C-API erwartet void* -> Funktionstabelle direkt aufrufen
        srv = ctypes.c_void_p(); err = self.c.function_table.getMirrorTextureD3D11(auge, self.dev, ctypes.byref(srv))
        if err != 0 or not srv.value: print("Spiegel: Fehler", err, flush=True); return None
        res = ctypes.c_void_p(); _vt(srv, 7, None, ctypes.byref(res))                       # ID3D11View::GetResource
        d = _Desc(); _vt(res, 10, None, ctypes.byref(d))                                     # ID3D11Texture2D::GetDesc
        if self.stg is None or (self.d.W, self.d.H, self.d.Fmt) != (d.W, d.H, d.Fmt):
            s = _Desc(d.W, d.H, 1, 1, d.Fmt, 1, 0, 3, 0, 0x20000, 0); self.stg = ctypes.c_void_p()
            hr = _vt(self.dev, 5, ctypes.c_long, ctypes.byref(s), None, ctypes.byref(self.stg))   # CreateTexture2D
            if hr != 0: raise OSError(f"CreateTexture2D {hr:#x}"); 
            self.d = d
        _vt(self.ctx, 47, None, self.stg, res)                                               # CopyResource
        m = _Map(); hr = _vt(self.ctx, 14, ctypes.c_long, self.stg, ctypes.c_uint(0), ctypes.c_uint(1), ctypes.c_uint(0), ctypes.byref(m))
        img = None
        if hr == 0:
            buf = (ctypes.c_ubyte * (m.Row * d.H)).from_address(m.p)
            a = np.frombuffer(buf, np.uint8).reshape(d.H, m.Row // 4, 4)[:, :d.W].copy()
            _vt(self.ctx, 15, None, self.stg, ctypes.c_uint(0))                             # Unmap
            img = a[:, :, [2, 1, 0]] if d.Fmt in (28, 29, 27) else a[:, :, :3]               # RGBA -> BGR; BGRA bleibt
        _vt(res, 2, ctypes.c_ulong); self.c.function_table.releaseMirrorTextureD3D11(srv)
        return img

    def ende(self): openvr.shutdown()

class Spiegel:
    def __init__(self):
        if not glfw.init(): raise RuntimeError("glfw.init")
        glfw.window_hint(glfw.VISIBLE, glfw.FALSE)
        self.win = glfw.create_window(64, 64, "vr_spiegel", None, None); glfw.make_context_current(self.win)
        openvr.init(openvr.VRApplication_Overlay); self.c = openvr.VRCompositor()

    def bild(self, auge=openvr.Eye_Left):
        """-> BGR-Bild (H, W, 3) oder None."""
        try: tex, handle = self.c.getMirrorTextureGL(auge)
        except openvr.error_code.CompositorError as ex: print("Spiegel:", ex, flush=True); return None
        try:
            self.c.lockGLSharedTextureForAccess(handle)
            GL.glBindTexture(GL.GL_TEXTURE_2D, tex)
            w = GL.glGetTexLevelParameteriv(GL.GL_TEXTURE_2D, 0, GL.GL_TEXTURE_WIDTH); h = GL.glGetTexLevelParameteriv(GL.GL_TEXTURE_2D, 0, GL.GL_TEXTURE_HEIGHT)
            roh = GL.glGetTexImage(GL.GL_TEXTURE_2D, 0, GL.GL_BGR, GL.GL_UNSIGNED_BYTE)
            img = np.frombuffer(roh, np.uint8).reshape(h, w, 3)[::-1].copy()   # GL: Zeile 0 unten
        finally:
            self.c.unlockGLSharedTextureForAccess(handle); self.c.releaseSharedGLTexture(tex, handle)
        return img

    def ende(self): openvr.shutdown(); glfw.terminate()


if __name__ == "__main__":
    s = SpiegelD3D()
    if "--bild" in sys.argv:
        img = s.bild(); print(None if img is None else img.shape); cv2.imwrite(sys.argv[sys.argv.index("--bild") + 1], img) if img is not None else None
        s.ende(); sys.exit(0)
    dauer = float(sys.argv[1]) if len(sys.argv) > 1 else 1800.0; fps = float(sys.argv[2]) if len(sys.argv) > 2 else 10.0
    ziel = sys.argv[3] if len(sys.argv) > 3 else os.path.join(AUF, f"test_{datetime.datetime.now():%Y-%m-%d_%H%M%S}_vr-spiegel.mp4")
    vw = None; n = 0; t0 = time.perf_counter()
    try:
        while time.perf_counter() - t0 < dauer and not os.path.exists(os.path.join(AUF, "STOP")):
            t = time.perf_counter(); img = s.bild()
            if img is not None:
                img = cv2.resize(img, (960, int(960 * img.shape[0] / img.shape[1]) // 2 * 2), interpolation=cv2.INTER_AREA)
                if vw is None: vw = cv2.VideoWriter(ziel, cv2.VideoWriter_fourcc(*"mp4v"), fps, (img.shape[1], img.shape[0])); groesse = img.shape[:2]
                if img.shape[:2] != groesse: img = cv2.resize(img, (groesse[1], groesse[0]))
                cv2.putText(img, f"{datetime.datetime.now():%H:%M:%S.%f}"[:-4], (8, 22), cv2.FONT_HERSHEY_SIMPLEX, 0.6, (0, 255, 255), 1)
                vw.write(img); n += 1
            time.sleep(max(0.0, 1.0 / fps - (time.perf_counter() - t)))
    finally:
        if vw is not None: vw.release()
        s.ende(); print(f"{n} Bilder -> {ziel}", flush=True)
