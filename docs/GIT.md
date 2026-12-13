# Lokalen Ordner mit dem GitHub-Repo verbinden

Das GitHub-Repo wurde aus dem Stand vom 13.12.2026 neu angelegt (ein Start-Commit). Der lokale Ordner
`D:\root\+\PSVR2-FramePacer` hat eine eigene, ältere Git-Historie. Einmalig verbinden – **Dateien im Ordner bleiben unverändert**:

```powershell
cd 'D:\root\+\PSVR2-FramePacer'
git -c safe.directory='D:/root/+/PSVR2-FramePacer' remote add origin https://github.com/proapollo99/psvr2-master-toolkit.git
git -c safe.directory='D:/root/+/PSVR2-FramePacer' fetch origin
git -c safe.directory='D:/root/+/PSVR2-FramePacer' branch backup-alt-historie          # alte Historie behalten
git -c safe.directory='D:/root/+/PSVR2-FramePacer' reset --mixed origin/main           # Index auf GitHub-Stand, Dateien bleiben
git -c safe.directory='D:/root/+/PSVR2-FramePacer' restore README.md CHANGELOG.md docs # Doku aus GitHub holen
git -c safe.directory='D:/root/+/PSVR2-FramePacer' branch -u origin/main
git -c safe.directory='D:/root/+/PSVR2-FramePacer' status                              # sollte sauber sein
```

Tipp: `git config --global --add safe.directory 'D:/root/+/PSVR2-FramePacer'` spart das `-c …` bei jedem Aufruf.

Danach normal arbeiten: `git add`, `git commit`, `git push`.

`HandTracking/` ist bewusst noch nicht im Repo (kommt, sobald Hand-Tracking eingebaut ist; dann mit eigener `.gitignore`-Regel für Binärdateien).
