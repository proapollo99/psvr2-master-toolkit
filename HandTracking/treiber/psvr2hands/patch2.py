p = "src/driver.cpp"; s = open(p, encoding="utf-8").read()
a = "else if (age >= 0.0 && age < 0.25 && finite3(h.pos, 3) && finite3(h.quat, 4)) {"
b = "else if (age >= 0.0 && age < 0.25 && finite3(h.pos, 3) && finite3(h.quat, 4) && (std::memcmp(h.pos, m_lastPos, sizeof m_lastPos) != 0 || std::memcmp(h.quat, m_lastQuat, sizeof m_lastQuat) != 0)) {   // gleiche Daten = nur gehalten, kein neues Messergebnis"
assert a in s; s = s.replace(a, b, 1)
a = "          m_cur = s; pushInput(h);"
assert a in s; s = s.replace(a, "          m_cur = s; std::memcpy(m_lastPos, h.pos, sizeof m_lastPos); std::memcpy(m_lastQuat, h.quat, sizeof m_lastQuat); pushInput(h);", 1)
a = "Samp m_cur; Vec3 m_vel{0, 0, 0}; uint32_t m_lastSeq = 0;"
assert a in s; s = s.replace(a, a + " float m_lastPos[3] = {0, 0, 0}, m_lastQuat[4] = {0, 0, 0, 0};", 1)
open(p, "w", encoding="utf-8", newline="\n").write(s); print("ok")
