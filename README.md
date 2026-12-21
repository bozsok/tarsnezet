# Társnézet

A Társnézet magyar nyelvű, Windows 10/11 (x64) asztali alkalmazás több társított számítógép közötti, jóváhagyáshoz kötött képernyőmegosztáshoz. A két gép elsődlegesen közvetlen, DTLS-titkosított WebRTC P2P kapcsolaton továbbítja a natív felbontású H.265/H.264-videót, hálózati akadály esetén pedig automatikusan visszalép a saját PHP-tárhelyen keresztüli HTTPS-közvetítésre. A néző külön engedélyt kérhet az egér mozgatására, kattintásra, görgetésre és vonszolásra.

## A jelenlegi verzió (v0.2.15)

- **Windows-telepítő (x64):** [Tarsnezet-Telepito-0.2.15-x64.exe](artifacts/Tarsnezet-Telepito-0.2.15-x64.exe)
- **Frissítési jegyzék:** [latest.json](artifacts/latest.json)
- **Kliens felépítése:** C# (.NET Framework 4.8.1, x64) **WPF** felület (`Fluent Slate Mica` világos dizájn, beépített Windows címsorral), a látványtól tisztán leválasztott `Core/` háttérmotorral.
- **PHP jelzőszerver:** [PHP ZIP – Kijelzőadatok](server/Tarsnezet-jelzoszerver-kijelzoadatok-frissites.zip)

### Fő jellemzők

- **Főoldal:** A felső navigációs sávban a **Főoldal**, **Beállítások** és **Névjegy** fülek találhatók (aktív megosztáskor bal oldalon az `ÉLŐ ADATFOLYAM`, jobb oldalon pedig az aktuális felbontás jelenik meg). A társított gép alapértelmezetten kompakt kártyán jelenik meg nagyított, színes izometrikus számítógép-illusztrációval és a **Megtekintés kérése** gombbal; a kibontás ikonra kattintva megtekinthetők a részletes adatok (mért jelzőszerver-késleltetés, kódoló, a célgép csatlakoztatott monitorai), amelyek az első csatlakozás után helyben gyorsítótárazódnak. A **Rendszerállapot** kártya csak a valós jelzőszerver-, titkosítás-, naplózás- és videómotor-állapotot jeleníti meg.
- **Modális jóváhagyás:** A bejövő megtekintési, párosítási, egérkezelési és társítástörlési kérelmek külön, előtérbe kerülő (`Topmost`), fókuszált modális ablakban jelennek meg. Megtekintési kérésnél a megosztó fél pipálja ki, mely monitor(oka)t engedélyezi az adott munkamenetben.
- **Aktív megtekintési nézet:** Natív felbontású, GPU-gyorsított (`WriteableBitmap`) H.265-videó (automatikus H.264 visszalépéssel), hang nélkül. Több jóváhagyott kijelző esetén a felső eszköztár gombjaival lehet váltani a monitorok között, valamint innen kérhető az egérkezelés és a **Teljes képernyő (`F11`)** nézet (`Esc`-cel vagy felső lebegő sávval bezárható).
- **Beállítások, Napló és Névjegy:** A **Beállítások** 2×2-es kártyás elrendezésben fogja össze a jelzőszerver-kapcsolatot, az azonosítást (saját gépnév és helyi társnév), a **menet közben is azonnal váltható** képminőség- és sávszélesség-profilokat (**Takarékos / Normál / Éles**, a megosztás leállítása vagy újraindítás nélkül), az alapértelmezetten bekapcsolt **Windows-indítást (tálcára minimalizálva)**, a bezáráskori tálcára csukást, a programfrissítést és a társítás törlését. A **Napló** a Beállításokból nyílik meg, szegmentált *Helyi napló* / *Szervernapló* váltóval, naplóarchívummal és `.log` exporttal. A **Névjegy** fül a program bemutatását tartalmazza.

## Indítás két gépen

1. Telepítsd a `Tarsnezet-Telepito-0.2.15-x64.exe` telepítőt mindkét gépen (rendszergazdai jog nem szükséges; a telepítő a teljes GStreamer H.265/H.264 futtatókörnyezetet is tartalmazza).
2. Indítsd el a **Társnézet** programot. Mentett szervercímmel automatikusan csatlakozik. Első indításkor nyisd meg a **Beállítások** fület, add meg ugyanazt a HTTPS-címet és a saját tárhelyed belépési kulcsát, majd kattints a **Csatlakozás a központhoz** gombra.
3. A **Főoldalon** indítsd el a **Társítás** folyamatát: az egyik gépen hozz létre hatjegyű kódot, a másikon írd be és küldd el, majd az első gépen hagyd jóvá a felugró ablakban.
4. A néző gépén kattints a **Megtekintés kérése** gombra. A megosztó gépen megjelenő modális ablakban válaszd ki a megosztandó monitor(oka)t, majd fogadd el a kérést.
5. Távoli egérhez a néző válassza az **Egérkezelés átvétele** gombot. A megosztó a felugró ablakban engedélyezi a vezérlést, és a Főoldalon bármikor visszavonhatja.

A Windows-kliens .NET Framework 4.8.1-et céloz. A H.264-videóhoz a Windows Media Foundation és a Microsoft Visual C++ x64 futtatókörnyezete is szükséges. Ha `vcruntime140.dll` hiányát jelzi a rendszer, telepítsd a [Microsoft hivatalos x64-es futtatókörnyezetét](https://aka.ms/vc14/vc_redist.x64.exe).

### Frissítés (egykattintásos, saját tárhelyről)

1. Új kiadás elkészítése után másold fel az `artifacts/latest.json` és az `artifacts/Tarsnezet-Telepito-<verzió>-x64.exe` fájlokat a szerver `tarsnezet` mappájába (az `index.php` mellé).
2. A klienseken a Társnézet indításkor a háttérben ellenőrzi a `latest.json` fájlt (kézzel is elindítható a **Beállítások → Frissítés keresése** gombbal).
3. Ha újabb verzió érhető el, a fejléc alatt megjelenik egy kék értesítősáv a **Frissítés most** gombbal.
4. Kattintás után a program letölti a telepítőt, ellenőrzi annak **SHA-256** kivonatát, szabályosan lezárja a szerverkapcsolatot, csendesen frissíti magát és automatikusan újraindul az új verzióval.
5. A mentett társítások, szervercím, aliasok, gyorsítótárazott kijelzőadatok és naplóbeállítások (`%LocalAppData%\Tarsnezet\InternetesProba`) frissítés után is érintetlenek maradnak.

## Saját PHP-tárhely

A jelző- és közvetítőszerver PHP 8.2+, PDO MySQL és InnoDB-s MySQL-adatbázis mellett fut, otthoni porttovábbítás nélkül.

- **Első telepítéskor:** importáld a [táblasémát](server/signaling/schema.sql), és a [konfigurációs minta](server/signaling/config.example.php) alapján hozd létre a védett `config.private.php` fájlt (`allow_picture_relay => true`, `allow_h264_https => true`). Részletek a [technológiai tervben](tech_stack.md).
- **Frissítéskor:** másold az `index.php` és `Signaling.php` fájlokat a meglévő végpont mappájába a korábbi konfiguráció megtartásával.

## Fejlesztés és fordítás

Fordítás a projekt gyökeréből .NET 10 SDK-val, PowerShellben:

```powershell
dotnet build .\src\Tarsnezet.Preview\Tarsnezet.Preview.csproj -c Release
```

Windows-telepítő készítése (Inno Setup 6 szükséges):

```powershell
.\installer\Build-Installer.ps1
```

- **Architektúra:** `src/Tarsnezet.Preview/Core/` (alkalmazás- és nézőmotor, gyorsítótár) és `src/Tarsnezet.Preview/UI/` (WPF ablakok, nézetek, téma).
- **Helyi tesztelés:** a helyi PHP-szerver a [Start-LocalSignal.ps1](server/signaling/Start-LocalSignal.ps1) szkripttel indítható. Egy gépen a második kliens a `--teszt-tars` kapcsolóval nyitható meg. H.264 futtatásához a `gstreamer` mappának az EXE mellett kell lennie (vagy a `TARSNEZET_GSTREAMER` környezeti változónak kell rá mutatnia).

- [Változásnapló](CHANGELOG.md)
- [Termékkövetelmények](PRD.md)
- [Projektkontextus és mérések](project-context.md)
- [Technológiai terv és tárhelybeállítások](tech_stack.md)
