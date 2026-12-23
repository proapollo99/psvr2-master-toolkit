#pragma once

// Eigenbau PSVR2-Tools: Feinabstimmung der Sense-Controller.
// Alle Werte liegen im Abschnitt "playstation_vr2_ex" der steamvr.vrsettings und sind standardmaessig neutral –
// dann verhaelt sich der Treiber exakt wie das Original-Toolkit. Aenderungen wirken live (Abfrage alle 0,5 s).

#include <openvr_driver.h>

#include <cstdint>

namespace psvr2_toolkit {

struct TuningSettings {
  int poseSmoothing = 0;     // toolsPoseSmoothing   0..100  begrenzter Zitterfilter (0 = aus, max. 3 mm / 0,8 Grad Abweichung)
  int posePitchDeg = 0;      // toolsPosePitchDeg  -45..45   Neigung der Hand/des Zeigers in Grad (+ = nach oben)
  int stickDeadzone = 0;     // toolsStickDeadzone   0..50   Totzone der Sticks in %
  int stickCurve = 100;      // toolsStickCurve     50..300  Kennlinie (100 = linear, >100 = feiner um die Mitte)
  int stickMax = 100;        // toolsStickMax       20..100 Hoechsttempo: Ausschlag bei vollem Anschlag (%)
  int triggerStart = 0;      // toolsTriggerStart    0..60   L2/R2: ab hier beginnt der Weg (%)
  int triggerEnd = 100;      // toolsTriggerEnd     40..100  L2/R2: hier ist voll gedrueckt (%)
  int fingerGain = 100;      // toolsFingerGain     25..400  Empfindlichkeit der Finger-Naeherungssensoren (%)
  bool fingerTracking = true; // toolsFingerTracking       Fingerbewegung der virtuellen Hand

  bool enhancedHaptics = true; // useEnhancedHaptics  aus = Sonys Original-Vibration
  bool poseLog = false;        // toolsPoseLog        nur waehrend des Controller-Tests: rohe Posen als CSV (siehe App)
  bool jumpGuard = false;      // toolsJumpGuard      Sprungwaechter (Positionssprung ohne passende Sensorbewegung abfangen)
  bool dwellClick = false;     // toolsDwellClick           Verweil-Klick am Kopf-Zeiger, wenn die Controller aus sind
  int dwellSeconds = 5;        // toolsDwellSeconds   2..10
  bool blinkOn = false;        // toolsBlinkOn              Lidschlag-Aktionen
  int blink[3] = {1, 4, 2};    // toolsBlink2/3/4           Aktion bei 2/3/4 Lidschlaegen: Bestaetigen, Kontextmenue, SteamVR-Menue (head_click.cpp)
  int blinkGapMs = 300;        // toolsBlinkGapMs   250..800  so weit duerfen zwei Lidschlaege auseinander liegen
  int hapticTest = 0;          // toolsHapticTest     neuer Wert = beide Controller kurz (0,6 s) vibrieren
  int ledExtra = 1;            // toolsLedExtra      -3..10  LED-Ringe je Phase so viele Teilschritte (~0,105 ms) laenger/kuerzer
  int hapticStrength = 100;  // toolsHapticStrength 0..200  Vibrationsstaerke in %
  int hapticPitch = 100;     // toolsHapticPitch    25..150  Tonhoehe der erweiterten Haptik in % (<100 = tiefer)

  bool PoseNeutral() const { return poseSmoothing <= 0 && posePitchDeg == 0; }
};

class ControllerTuning {
public:
  /** Aktuelle Einstellungen (zwischengespeichert, alle 0,5 s neu gelesen). */
  static TuningSettings Settings();

  /** Zitterfilter und Neigung auf eine Controller-Pose anwenden. side: 0 = links, 1 = rechts. */
  static vr::DriverPose_t FilterPose(int side, const vr::DriverPose_t &pose);

  /** Rohe Sensorwerte (Beschleunigung, Drehrate) eines Controllers fuer die Aufzeichnung des Controller-Tests (toolsPoseLog). */
  static void LogImu(bool isLeft, const int16_t (&accel)[3], const int16_t (&gyro)[3]);

  /** Vibrations-Bauteil eines Controllers, wie Sonys Treiber es angelegt hat (fuer den Testimpuls). */
  static vr::VRInputComponentHandle_t HapticComponent(vr::PropertyContainerHandle_t container);
};

/** Aufbau von IVRDriverInput_003 (diese Version nutzt der PS VR2-Treiber). */
class IVRDriverInput003 {
public:
  virtual vr::EVRInputError CreateBooleanComponent(vr::PropertyContainerHandle_t ulContainer, const char *pchName, vr::VRInputComponentHandle_t *pHandle) = 0;
  virtual vr::EVRInputError UpdateBooleanComponent(vr::VRInputComponentHandle_t ulComponent, bool bNewValue, double fTimeOffset) = 0;
  virtual vr::EVRInputError CreateScalarComponent(vr::PropertyContainerHandle_t ulContainer, const char *pchName, vr::VRInputComponentHandle_t *pHandle,
                                                  vr::EVRScalarType eType, vr::EVRScalarUnits eUnits) = 0;
  virtual vr::EVRInputError UpdateScalarComponent(vr::VRInputComponentHandle_t ulComponent, float fNewValue, double fTimeOffset) = 0;
  virtual vr::EVRInputError CreateHapticComponent(vr::PropertyContainerHandle_t ulContainer, const char *pchName, vr::VRInputComponentHandle_t *pHandle) = 0;
  virtual vr::EVRInputError CreateSkeletonComponent(vr::PropertyContainerHandle_t ulContainer, const char *pchName, const char *pchSkeletonPath,
                                                    const char *pchBasePosePath, vr::EVRSkeletalTrackingLevel eSkeletalTrackingLevel,
                                                    const vr::VRBoneTransform_t *pGripLimitTransforms, uint32_t unGripLimitTransformCount,
                                                    vr::VRInputComponentHandle_t *pHandle) = 0;
  virtual vr::EVRInputError UpdateSkeletonComponent(vr::VRInputComponentHandle_t ulComponent, vr::EVRSkeletalMotionRange eMotionRange,
                                                    const vr::VRBoneTransform_t *pTransforms, uint32_t unTransformCount) = 0;
};

/** Sitzt zwischen PS VR2-Treiber und SteamVR: Sticks, Trigger, Finger-Sensoren und Handskelett werden hier angepasst. */
class DriverInputProxy : public IVRDriverInput003 {
public:
  static DriverInputProxy *Instance();
  void SetDriverInput(void *pRealInput) { m_pReal = static_cast<IVRDriverInput003 *>(pRealInput); }

  vr::EVRInputError CreateBooleanComponent(vr::PropertyContainerHandle_t ulContainer, const char *pchName, vr::VRInputComponentHandle_t *pHandle) override;
  vr::EVRInputError UpdateBooleanComponent(vr::VRInputComponentHandle_t ulComponent, bool bNewValue, double fTimeOffset) override;
  vr::EVRInputError CreateScalarComponent(vr::PropertyContainerHandle_t ulContainer, const char *pchName, vr::VRInputComponentHandle_t *pHandle,
                                          vr::EVRScalarType eType, vr::EVRScalarUnits eUnits) override;
  vr::EVRInputError UpdateScalarComponent(vr::VRInputComponentHandle_t ulComponent, float fNewValue, double fTimeOffset) override;
  vr::EVRInputError CreateHapticComponent(vr::PropertyContainerHandle_t ulContainer, const char *pchName, vr::VRInputComponentHandle_t *pHandle) override;
  vr::EVRInputError CreateSkeletonComponent(vr::PropertyContainerHandle_t ulContainer, const char *pchName, const char *pchSkeletonPath, const char *pchBasePosePath,
                                            vr::EVRSkeletalTrackingLevel eSkeletalTrackingLevel, const vr::VRBoneTransform_t *pGripLimitTransforms,
                                            uint32_t unGripLimitTransformCount, vr::VRInputComponentHandle_t *pHandle) override;
  vr::EVRInputError UpdateSkeletonComponent(vr::VRInputComponentHandle_t ulComponent, vr::EVRSkeletalMotionRange eMotionRange, const vr::VRBoneTransform_t *pTransforms,
                                            uint32_t unTransformCount) override;

private:
  IVRDriverInput003 *m_pReal = nullptr;
};

} // namespace psvr2_toolkit
