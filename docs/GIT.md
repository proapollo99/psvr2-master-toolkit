# Lokalen Ordner mit dem GitHub-Repo verbinden

Das GitHub-Repo ist neu angelegt (Format **SHA-256**). Der lokale Ordner `D:\root\+\PSVR2-FramePacer` hat eine eigene,
ältere Git-Historie im Format SHA-1 – beide lassen sich nicht direkt verbinden (`mismatched algorithms`).
Deshalb einmalig das `.git` des lokalen Ordners austauschen. **Die Arbeitsdateien bleiben unverändert**, die alte Historie bleibt als `.git-alt` liegen.

```powershell
cd 'D:\root\+\PSVR2-FramePacer'
Rename-Item .git .git-alt                                   # alte Historie aufheben
git clone --no-checkout https://github.com/proapollo99/psvr2-master-toolkit "$env:TEMP\pmt"
Move-Item "$env:TEMP\pmt\.git" .git
Remove-Item "$env:TEMP\pmt" -Recurse -Force
git config --global --add safe.directory 'D:/root/+/PSVR2-FramePacer'
git reset                                                   # Index = GitHub-Stand, Dateien bleiben
git restore LICENSE README.md CHANGELOG.md docs             # Doku/Lizenz aus GitHub holen
git status                                                  # zeigt nur echte lokale Änderungen
```

Danach normal arbeiten: `git add`, `git commit`, `git push`.

Hinweis: `.git-alt` enthält die Commits vom 05.–12.12.2026 (Inhalt im CHANGELOG zusammengefasst) und ist per `.gitignore` ausgeschlossen.

`HandTracking/` ist bewusst noch nicht im Repo (kommt, sobald Hand-Tracking eingebaut ist; dann mit eigener `.gitignore`-Regel für Binärdateien).
