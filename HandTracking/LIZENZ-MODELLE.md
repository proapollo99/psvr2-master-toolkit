# Lizenz der Handerkennungs-Netze

Diese Netze liegen nur in den Installationspaketen (Release), nicht im Quelltext. Für sie gilt **nicht** die MIT-Lizenz des Projekts.

## `modelle/handpose_estimation_psvr2.onnx` (nachtrainiert): CC BY-NC-SA 4.0

Lizenz: <https://creativecommons.org/licenses/by-nc-sa/4.0/deed.de>. **Keine kommerzielle Nutzung**, Weitergabe nur unter derselben Lizenz und mit dieser Namensnennung.

- Ausgangsnetz: `handpose_estimation_mediapipe_2023feb.onnx` aus dem [OpenCV Zoo](https://github.com/opencv/opencv_zoo/tree/main/models/handpose_estimation_mediapipe) (aus MediaPipe umgewandelt, Apache 2.0). **Geändert:** mit PSVR2-Kamerabildern und zusätzlichen Daten nachtrainiert.
- Trainingsdaten unter anderem aus **HOT3D** (Banerjee et al., „HOT3D: Hand and Object Tracking in 3D from Egocentric Multi-View Videos“, CVPR 2025, Meta; <https://www.projectaria.com/datasets/hot3D/>). Die Handannotationen stehen unter CC BY-NC-SA 4.0, die Aufnahmen unter CC BY-SA 4.0.
- Synthetische Bilder aus der [WebXR-Hand](https://github.com/immersive-web/webxr-input-profiles) (MIT, © 2019 Amazon).
- Die Trainingsdaten selbst werden nicht weitergegeben.

Die HOT3D-Lizenz sagt nichts darüber, ob sie auch für damit trainierte Netze gilt. Vorsorglich wird die strengste Lizenz der Daten übernommen.

## Übrige Netze: Apache 2.0

`palm_detection_mediapipe_2023feb.onnx`, `handpose_estimation_mediapipe_2023feb.onnx` (OpenCV Zoo) und `hand_landmarker.task` (Google MediaPipe).
