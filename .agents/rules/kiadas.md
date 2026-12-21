---
trigger: always_on
---

# Társnézet – Kiadási folyamat (projekt-szintű szabály)

Amikor a felhasználó új kiadást kér a Társnézet projekthez, kötelezően az alábbi sorrendben kell eljárni:

1. **Verziószám léptetése:** Léptesd a `<Version>` értékét `preview` utótag nélkül (pl. `0.2.2`) a `src/Tarsnezet.Preview/Tarsnezet.Preview.csproj` fájlban.
2. **Dokumentáció frissítése:** Jegyezd be az új verzió változásait a `CHANGELOG.md` fájl tetejére, és frissítsd a verziószámot valamint a telepítő hivatkozását a `README.md` fájlban.
3. **Telepítő és frissítési jegyzék készítése:** Futtasd a `.\installer\Build-Installer.ps1` szkriptet, hogy elkészüljön az új `artifacts/Tarsnezet-Telepito-<verzió>-x64.exe` telepítő és a pontos SHA-256 kivonatot tartalmazó `artifacts/latest.json` fájl.
4. **Figyelmeztetés a feltöltésre:** A kiadás elkészülte után minden alkalommal figyelmeztesd a felhasználót, hogy az elkészült `latest.json` és `Tarsnezet-Telepito-<verzió>-x64.exe` fájlokat másolja fel a szerver `tarsnezet` (`Tarsnezet`) mappájába.
