"""Einmaliger Umbau von driver.cpp: Handpose mit der Kopfpose zum Aufnahmezeitpunkt verrechnen und bis jetzt vorausberechnen."""
import re, sys
p = "src/driver.cpp"
s = open(p, encoding="utf-8-sig", newline="").read().replace("\r\n", "\n")
assert "histAt" not in s, "schon umgebaut"

hist = '''
// Verlauf der Kopfpose (Treiberraum), damit eine Handpose mit der Kopfpose zum Aufnahmezeitpunkt verrechnet werden kann.
struct HmdSample { double t; Vec3 p; Quat q; };
constexpr int kHist = 256;
HmdSample g_hist[kHist]; int g_histHead = 0, g_histCount = 0;
void pushHist(const TrackedDevicePose_t &hp) {
  if (!hp.bPoseIsValid) return;
  HmdSample s; s.t = nowSeconds(); s.q = quatFromMatrix(hp.mDeviceToAbsoluteTracking);
  s.p = {hp.mDeviceToAbsoluteTracking.m[0][3], hp.mDeviceToAbsoluteTracking.m[1][3], hp.mDeviceToAbsoluteTracking.m[2][3]};
  g_hist[g_histHead] = s; g_histHead = (g_histHead + 1) % kHist; if (g_histCount < kHist) ++g_histCount;
}
// Kopfpose zur Zeit t (linear/nlerp interpoliert, ausserhalb des Verlaufs auf den Rand begrenzt). false bei leerem Verlauf oder zu altem t.
bool histAt(double t, Vec3 &p, Quat &q) {
  if (g_histCount == 0) return false;
  auto at = [&](int i) -> const HmdSample & { return g_hist[(g_histHead - g_histCount + i + kHist) % kHist]; };
  const HmdSample &first = at(0), &last = at(g_histCount - 1);
  if (t < first.t - 0.3) return false;
  if (t <= first.t) { p = first.p; q = first.q; return true; }
  if (t >= last.t) { p = last.p; q = last.q; return true; }
  for (int i = g_histCount - 1; i > 0; --i) {
    const HmdSample &a = at(i - 1), &b = at(i);
    if (a.t <= t && t <= b.t) {
      double f = (b.t > a.t) ? (t - a.t) / (b.t - a.t) : 0.0;
      p = {a.p.x + (b.p.x - a.p.x) * f, a.p.y + (b.p.y - a.p.y) * f, a.p.z + (b.p.z - a.p.z) * f};
      double d = a.q.x * b.q.x + a.q.y * b.q.y + a.q.z * b.q.z + a.q.w * b.q.w; double sg = d < 0 ? -1.0 : 1.0;
      q = {a.q.x + (sg * b.q.x - a.q.x) * f, a.q.y + (sg * b.q.y - a.q.y) * f, a.q.z + (sg * b.q.z - a.q.z) * f, a.q.w + (sg * b.q.w - a.q.w) * f};
      return normalize(q);
    }
  }
  p = last.p; q = last.q; return true;
}

bool openFeed() {'''
s = s.replace("\nbool openFeed() {", hist, 1)

i0 = s.index("  void Update(const HandFeed *feed, bool feedOk, const TrackedDevicePose_t *hmd) {")
i1 = s.index(" private:\n  void pushInput")
upd = '''  void Update(const HandFeed *feed, bool feedOk, const TrackedDevicePose_t *hmd) {
    if (m_id == k_unTrackedDeviceIndexInvalid) return;
    DriverPose_t p; std::memset(&p, 0, sizeof p);
    p.qWorldFromDriverRotation = {1, 0, 0, 0}; p.qDriverFromHeadRotation = {1, 0, 0, 0};
    p.qRotation = {1, 0, 0, 0}; p.deviceIsConnected = true; p.poseTimeOffset = 0.0;
    const double now = nowSeconds();
    if (feedOk && hmd && hmd->bPoseIsValid && feed->seq != m_lastSeq) {
      m_lastSeq = feed->seq;
      const HandData &h = feed->hands[m_side];
      double tc = feed->timestamp, age = now - tc;   // tc = Aufnahmezeit des Kamerabilds (QPC-Sekunden)
      if (h.valid != 1) m_cur.ok = false;
      else if (age >= 0.0 && age < 0.25 && finite3(h.pos, 3) && finite3(h.quat, 4)) {
        Vec3 lp{h.pos[0], h.pos[1], h.pos[2]}; Quat ql{h.quat[0], h.quat[1], h.quat[2], h.quat[3]};
        Vec3 th; Quat qh;
        if (!histAt(tc, th, qh)) { qh = quatFromMatrix(hmd->mDeviceToAbsoluteTracking); th = {hmd->mDeviceToAbsoluteTracking.m[0][3], hmd->mDeviceToAbsoluteTracking.m[1][3], hmd->mDeviceToAbsoluteTracking.m[2][3]}; }
        double dist = std::sqrt(lp.x * lp.x + lp.y * lp.y + lp.z * lp.z);
        if (dist < 1.5 && normalize(ql)) {
          Vec3 wp = qrot(qh, lp); Quat qw = qmul(qh, ql); normalize(qw);
          Samp s; s.t = tc; s.p = {th.x + wp.x, th.y + wp.y, th.z + wp.z}; s.q = qw; s.ok = true;
          double dt = s.t - m_cur.t;
          if (m_cur.ok && dt > 0.004 && dt < 0.2) {   // Geschwindigkeit: geglaettet, mit Totzone gegen Messrauschen
            Vec3 v{(s.p.x - m_cur.p.x) / dt, (s.p.y - m_cur.p.y) / dt, (s.p.z - m_cur.p.z) / dt};
            m_vel = {0.7 * m_vel.x + 0.3 * v.x, 0.7 * m_vel.y + 0.3 * v.y, 0.7 * m_vel.z + 0.3 * v.z};
          } else m_vel = {0, 0, 0};
          m_cur = s; pushInput(h);
        }
      }
    }
    bool ok = m_cur.ok && (now - m_cur.t) < 0.25;
    if (ok) {
      double sp = std::sqrt(m_vel.x * m_vel.x + m_vel.y * m_vel.y + m_vel.z * m_vel.z);
      double k = std::min(1.0, std::max(0.0, (sp - 0.08) / 0.12));            // Totzone 0.08 m/s
      if (sp > 4.0) k *= 4.0 / sp;                                          // hoechstens 4 m/s
      double ahead = std::min(0.12, std::max(0.0, now - m_cur.t));           // Latenz bis jetzt ausgleichen
      p.vecPosition[0] = m_cur.p.x + m_vel.x * k * ahead; p.vecPosition[1] = m_cur.p.y + m_vel.y * k * ahead; p.vecPosition[2] = m_cur.p.z + m_vel.z * k * ahead;
      p.qRotation = {m_cur.q.w, m_cur.q.x, m_cur.q.y, m_cur.q.z};           // HmdQuaternion_t: w,x,y,z
    }
    p.poseIsValid = ok; p.result = ok ? TrackingResult_Running_OK : TrackingResult_Running_OutOfRange;
    m_pose = p;
    VRServerDriverHost()->TrackedDevicePoseUpdated(m_id, p, sizeof(DriverPose_t));
  }

'''
s = s[:i0] + upd + s[i1:]
s = s.replace("  DriverPose_t m_pose{};\n", "  DriverPose_t m_pose{};\n  struct Samp { double t = 0; Vec3 p{0, 0, 0}; Quat q{0, 0, 0, 1}; bool ok = false; };\n  Samp m_cur; Vec3 m_vel{0, 0, 0}; uint32_t m_lastSeq = 0;\n", 1)
s = s.replace("    for (int s = 0; s < 2; ++s) if (m_hands[s]) m_hands[s]->Update(", "    pushHist(poses[k_unTrackedDeviceIndex_Hmd]);\n    for (int s = 0; s < 2; ++s) if (m_hands[s]) m_hands[s]->Update(", 1)
assert "pushHist(poses" in s and "m_lastSeq = 0" in s
open(p, "w", encoding="utf-8", newline="\n").write(s)
print("ok")
