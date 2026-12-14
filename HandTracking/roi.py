"""Entzerrter Hand-Ausschnitt: virtuelle Lochkamera, die auf die Hand schaut, Hand aufrecht. Liefert genauere Landmarks als das Fischaugenbild."""
import numpy as np, cv2, mediapipe as mp
from mediapipe.tasks.python import vision, BaseOptions
import geom

S = 256  # Kantenlaenge des Ausschnitts in Pixeln

class Roi:
    def __init__(self):
        o = vision.HandLandmarkerOptions(base_options=BaseOptions(model_asset_path="modelle/hand_landmarker.task"),
            running_mode=vision.RunningMode.IMAGE, num_hands=1, min_hand_detection_confidence=0.3, min_hand_presence_confidence=0.3, min_tracking_confidence=0.3)
        self.det = vision.HandLandmarker.create_from_options(o); self.clahe = cv2.createCLAHE(clipLimit=3.0, tileGridSize=(8, 8))

    @staticmethod
    def optisch(cam, px):
        """Pixel -> Strahlen im optischen Kamerarahmen (x rechts, y unten, z vorn), Einheitsvektoren."""
        c = geom.cal[str(cam)]
        x, y, res = geom.undistort(np.array(c["p"]), (px[:, 0] - c["cx"]) / c["fx"], (px[:, 1] - c["cy"]) / c["fy"])
        r = np.stack([x, y, np.ones_like(x)], 1)
        return r / np.linalg.norm(r, axis=1, keepdims=True)

    @staticmethod
    def kopf(cam, r):
        """optische Strahlen -> Kopfraum (OpenVR: y oben, -z vorn)."""
        d = np.stack([r[:, 0], -r[:, 1], -r[:, 2]], 1)
        return (geom.T[cam][:, :3] @ d.T).T

    def run(self, cam, bild, px):
        """px: ungefaehre Landmarks (21,2) im Rohbild des Auges -> (Label, Strahlen Kopfraum (21,3), optisch) oder None."""
        r = self.optisch(cam, px); zc = r.mean(0); zc /= np.linalg.norm(zc)
        theta = float(np.arccos(np.clip(r @ zc, -1, 1)).max())
        up = r[0] - r[9]; up -= zc * np.dot(up, zc)              # Handgelenk -> Mittelfinger-Grundgelenk zeigt nach oben im Ausschnitt
        n = np.linalg.norm(up)
        if n < 1e-6 or theta < 1e-3: return None
        yv = -up / n; xv = np.cross(yv, zc); xv /= np.linalg.norm(xv); yv = np.cross(zc, xv)   # y zeigt nach unten im Bild: Finger oben
        Rv = np.stack([xv, yv, zc], 1)
        f = float(np.clip(S * 0.5 * 0.65 / np.tan(min(theta, 1.2) + 0.05), 60, 1200))
        u, v = np.meshgrid(np.arange(S), np.arange(S)); g = np.stack([(u - S / 2 + .5) / f, (v - S / 2 + .5) / f, np.ones_like(u, float)], -1).reshape(-1, 3) @ Rv.T
        c = geom.cal[str(cam)]; p = np.array(c["p"]); ok = g[:, 2] > 0.05
        xd, yd = geom.distort(p, g[:, 0] / np.where(ok, g[:, 2], 1), g[:, 1] / np.where(ok, g[:, 2], 1))
        mx = (c["cx"] + c["fx"] * xd).reshape(S, S).astype(np.float32); my = (c["cy"] + c["fy"] * yd).reshape(S, S).astype(np.float32)
        crop = cv2.remap(np.ascontiguousarray(bild), mx, my, cv2.INTER_LINEAR, borderMode=cv2.BORDER_CONSTANT, borderValue=0)
        crop = self.clahe.apply(crop)
        res = self.det.detect(mp.Image(image_format=mp.ImageFormat.SRGB, data=cv2.cvtColor(crop, cv2.COLOR_GRAY2RGB)))
        if not res.hand_landmarks: return None
        lm = res.hand_landmarks[0]; q = np.array([[(p_.x * S - S / 2) / f, (p_.y * S - S / 2) / f, 1.0] for p_ in lm]) @ Rv.T
        q /= np.linalg.norm(q, axis=1, keepdims=True)
        return res.handedness[0][0].category_name, self.kopf(cam, q), q
