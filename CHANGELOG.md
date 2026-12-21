# Társnézet változásnapló

A bejegyzések a legújabb verzióval kezdődnek.

## v0.2.15 – Monitorválasztó és egérkezelés a teljes képernyős lebegő sávban

- **Monitorváltás teljes képernyőből kilépés nélkül:** Egynél több engedélyezett kijelzőnél a teljes képernyős felső lebegő sávban is megjelennek a monitorválasztó gombok (`1. monitor`, `2. monitor`…), az aktív kijelző kiemelésével.
- **Egérkezelés a teljes képernyős sávban:** Az *Egérkezelés átvétele / visszavonása / kikapcsolása* gomb teljes képernyős módban is közvetlenül elérhető, az ablakos eszköztárral szinkronban.
- **Teljes egérvédelem a lebegő sáv fölött:** Aktív egérkezelésnél a lebegő sáv fölötti egérmozgatás, kattintás és görgetés sem jut át a távoli számítógépre.

## v0.2.14 – Kulcsképkocka-szinkronizált P2P videóküldés és tiszta kép görgetéskor

- **Kulcsképkocka-szinkronizált hibavédelem (küldő és fogadó oldalon):** Ha a közvetlen WebRTC P2P videócsatornán a pufferkorlát vagy a fogadási sor megtelése miatt egy képkocka kiesik, a küldő és a fogadó is a következő teljes kulcsképkockánál folytatja az átvitelt. Ez megszünteti a görgetéskor jelentkező, elcsúszott vagy egymásra ragadt képrészleteket (terheléskor legfeljebb rövid képmegállás látszódhat a következő kulcsképkockáig).
- **Tömörített GStreamer-pufferek védelme:** A kódoló (`appsink`) és a dekóder (`appsrc`) tömörített videóútvonalán kikapcsolásra került az egyesével történő automatikus képkocka-eldobás (a dekóder bemeneti pufferszintjének figyelésével); a már kikódolt, nyers képekből továbbra is eldobhatók a régiek a késés elkerülése érdekében.
- **Versenyhelyzet-mentes sorlezárás:** A dekóder háttérfeladata minden leállási és lemondási ágon szinkronizált zár alatt választja le, majd szabadítja fel a videósort.

## v0.2.13 – Stabilabb WebRTC P2P videóküldés, részletesebb diagnosztika és néző oldali hibaablak

- **RFC 8831-kompatibilis, legfeljebb 16 KiB-os SCTP-csomagméret és szigorú puffervédelem:** A közvetlen P2P videócsatorna darabmérete a 12 bájtos fejléccel együtt legfeljebb 16 384 bájtra csökkent, így nagy bitrátán (pl. H.265 Éles) kisebb az esélye, hogy a videó feltartsa a vezérlő életjelet. A küldő már a képkocka megkezdése előtt ellenőrzi a teljes csomagméretet a pufferhatárhoz képest (1 MiB kulcsképkockánál, 256 KiB egyébként), és darabonként is megáll a határ előtt, így nem hagy félbe kulcsképkockát.
- **Türelmesebb P2P életjel-időkorlát és pontos csatornadiagnosztika:** A közvetlen életjel (`VIDEO_PING`) időkorlátja 12 másodpercről 20 másodpercre nőtt. A technikai hibaüzenetben mostantól mindkét adatcsatorna valós idejű állapota (`Vezérlő`, `Videó`), a videópuffer aktuális mérete (bájtban) és az utolsó életjel óta eltelt idő is szerepel.
- **Modális hibaablak a néző oldalon is:** Váratlan kapcsolatvesztéskor (ha nem a néző zárta be és nem a társ állította le szabályosan a megosztást) mostantól a néző gépén is automatikusan megjelenik a megszakadási hibaablak a másolható technikai adatokkal.

## v0.2.12 – Szinkronizált P2P→HTTPS visszaváltás, közvetlen vonszolás és tiszta monitorváltás

- **Kétoldalúan szinkronizált P2P→HTTPS visszaváltás:** A néző az első ténylegesen megjelenített közvetlen képkocka után `VIDEO_READY` nyugtát küld, és csak a megosztó `VIDEO_OK` válasza után zárja le a szerveren a tartalék `relay` munkamenetet. Ha a P2P az első kép előtt vagy a nyugta elvesztésekor szakad meg, a szerver `relay_viewer_ready` jelzése és a megosztó 5 másodperces türelmi ablaka biztosítja, hogy mindkét gép ugyanazzal a jóváhagyott kéréssel és monitorokkal váltson át HTTPS-közvetítésre. *(A szerverre a frissített `Signaling.php` fájlt is fel kell tölteni.)*
- **Egérvonszolás közvetlen P2P módban:** A közvetlen WebRTC kapcsolat bekapcsolt gyors egérkezeléssel (`fastMouse: true`) indul, így az ablakok húzása (`LDOWN / MOVE / HOLD / LUP`) közvetlen módban is hibátlanul működik.
- **Tiszta monitorváltás közvetlen módban:** A szigorúan növekvő `streamId` szűrés (`sid + 1`) és a `PostVideoFrame` `directVideoStop` token-ellenőrzése kizárja az előző monitor még úton lévő vagy sorba állított képkockáit.

## v0.2.11 – Elsődleges közvetlen WebRTC P2P kapcsolat automatikus HTTPS-visszalépéssel

- **Elsődleges közvetlen P2P kapcsolat (WebRTC + STUN):** Két frissített kliens jóváhagyás után nyilvános STUN szerverek segítségével megkísérli a közvetlen, DTLS-titkosított P2P összekapcsolódást (`tarsnezet-video-v1` bináris adatcsatornán, H.265/H.264, több monitor, minőségprofil és gyors egér támogatással). Siker esetén **0 videókérés** terheli a webtárhelyet, a felületen pedig `Full HD · Közvetlen` és `DTLS (Közvetlen P2P)` jelenik meg.
- **Automatikus, újrajóváhagyás nélküli visszalépés:** Ha valamelyik router vagy mobilnet blokkolja a P2P kapcsolatot, a kliens a helyi STUN/ICE-címgyűjtés, a társ SDP-válaszára vonatkozó várakozás (legfeljebb 14 mp) és a 6 másodperces közvetlen összekapcsolódási ablak után automatikusan átvált a `v0.2.10`-ben átalakított, lock-mentes PHP-közvetítésre (`Full HD · HTTPS`). A szerveren maradt tartalék `relay` munkamenet csak az első sikeresen megjelenített közvetlen képkocka után zárul le.
- **Élő kapcsolatfelvételi visszajelzés és P2P-naplózás:** A Főoldal állapotsora lépésről lépésre jelzi a folyamatot (`Külső hálózati cím felderítése (STUN)…` → `Várakozás a társ hálózati adataira (P2P)…` → `Közvetlen P2P összekapcsolódás…`), a helyi és szervernapló pedig `P2pConnected` és `P2pFallback` bejegyzésekkel rögzíti a kapcsolatfelvétel idejét és esetleges elakadási pontját. *(A szerverre a frissített `Signaling.php` fájlt is fel kell tölteni.)*

## v0.2.10 – Lock-mentes videótárolás, kíméletes PHP-közvetítés és megszakadási hibaablak

- **Átalakított, lock-mentes PHP videótárolás:** A `video_push` és `video_fetch` kérések kikerültek a zárolt `tarsnezet_signaling` JSON-sorból egy külön, automatikusan létrejövő `tarsnezet_video_chunks` MySQL-táblába, a munkamenet-időkorlát egységesen 30 másodpercre emelkedett, és a rendszeres `poll` is életben tartja az aktív kapcsolatot. *(A szerverre az `index.php` és a `Signaling.php` fájlt is fel kell tölteni.)*
- **Kisebb szerverterhelés:** Nagyobb csomagolási ablak (`130 ms`, `160 KiB`, visszafelé kompatibilis max. 4 képkocka/csomag) és adaptív lekérdezési ütem (`90–280 ms` statikus képnél), amely kb. harmadára csökkenti a webtárhely felé küldött kérések számát, valamint türelmesebb újrapróbálkozás átmeneti `403`/`429`/hálózati hibáknál.
- **Megszakadási hiba-modális ablak:** Váratlan kapcsolatvesztéskor automatikusan megjelenik egy érthető magyar magyarázatot, kijelölhető technikai diagnosztikai adatokat és egykattintásos **Másolás vágólapra** gombot tartalmazó modális ablak (rendes leállításkor nem jelenik meg).

## v0.2.9 – Több mentett társ (címjegyzék) és statikus képernyő javítása

- **Több mentett társ támogatása:** Egy géphez immár több társított számítógép is menthető (legfeljebb 16) a meglévők törlése nélkül. A **Főoldalon** a társított gépek egymás mellett, külön kompakt kártyákon jelennek meg saját elérhetőségi jelvénnyel, kibontható monitorlistával és **Megtekintés kérése** gombbal, alattuk a **`+ Új gép társítása`** gombbal. Egyszerre továbbra is csak egy aktív megosztás futhat.
- **Külön társkezelés a Beállításokban:** Több társított gép esetén legördülő választóval adható meg az egyes gépek megjelenített neve (alias), és egyenként törölhetők a társítások a többi megőrzésével. *(A több társ támogatásához a frissített `Signaling.php` fájlt is fel kell tölteni a szerverre.)*
- **Statikus képernyő miatti megszakadás javítása:** A videórögzítő és -fogadó 10 másodperces időtúllépése már csak az első képkocka megérkezése előtt érvényes, így mozdulatlan képernyőnél (pl. olvasás közben) a kapcsolat többé nem szakad meg tévesen. A hibafázisok szövege általános `Videó …` megnevezésre frissült.

## v0.2.8 – Teljes képernyő (F11), rendszertálca, Windows-indítás és minőségválasztó

- **Teljes képernyős nézet (`F11`):** A néző eszköztárába bekerült a **Teljes képernyő** gomb (`F11`), amellyel 1:1 pixelarányban látható a megosztott kijelző. Teljes képernyőben rövid kilépési útmutató (`Esc` vagy `F11`) és a felső szélre vitt egérrel előhívható lebegő vezérlősáv segíti a kezelést.
- **Képminőség és sávszélesség választó:** A **Beállításokban** három fokozat közül lehet választani (**Takarékos**, **Normál**, **Éles**), amely menet közben is azonnal életbe lép a megosztás leállítása és a program újraindítása nélkül (H.265-nél `1500 / 2800 / 4500 kbit/s`, H.264-nél `2500 / 4500 / 7000 kbit/s`), PHP-szerver módosítás nélkül.
- **Rendszertálcára csukás és automatikus Windows-indítás:** A **Beállításokban** bekapcsolható a bezáráskori tálcára csukás (óra melletti ikonra, egykattintásos megnyitással és közvetlen *Tálcaikonok…* Windows-beállítás gombbal), valamint az automatikus indítás a Windows-zal rögtön a tálcára minimalizálva (`--talcan`), amely alapértelmezetten bekapcsolva indul és bármikor kikapcsolható.
- A néző eszköztárának átviteli jelvényéről lekerült a duplikált kodeknév (a `H.265` / `H.264` kizárólag a felső fejléc bal oldalán, az `ÉLŐ ADATFOLYAM · H.265` jelvényben jelenik meg mindkét gépen).

## v0.2.7 – Egységes fejléc-kodekjelzés és H.265 telepítési súgó

- Aktív videómegosztáskor a felső fejléc bal oldali jelvénye **mindkét gépen** (az adó és a néző oldalon is) egységesen mutatja a használt kodeket: **`ÉLŐ ADATFOLYAM · H.265`** (vagy **`ÉLŐ ADATFOLYAM · H.264`**).
- Olyan gépeken, ahol még csak H.264 érhető el, a **Főoldal → Rendszerállapot → Videómotor** sorban megjelenik egy kattintható kék információs ikon (`ⓘ`), amely megnyitja a **H.265 (HEVC) gyorsítás bekapcsolása** súgóablakot (gépi kódoló-/dekódoló-állapottal, Microsoft Store HEVC-bővítmény hivatkozással és telepítési tanácsokkal).

## v0.2.6 – H.265 kodek-egyeztetés javítása a jelzőszerverhez

- A H.265-egyeztetés átállt a PHP jelzőszerver által engedélyezett szabványos `VIDEO <munkamenet> <szám>` parancsformátumra (a `+1000`-es monitorszám-eltolással), így a szerver nem utasítja el a H.265-kérelmet, és a régebbi verziókkal való automatikus H.264 visszalépés is hibátlanul működik.

## v0.2.5 – Hardveres H.265 (HEVC) támogatás automatikus H.264 visszalépéssel

- Hardveres **H.265 (HEVC)** videótámogatás (`mfh265enc` / `d3d11h265dec` / `h265parse`) ~30%-kal kisebb hálózati adatforgalommal és javított képminőséggel, extra DLL-ek és PHP-szerver módosítás nélkül.
- **Automatikus, kétirányú visszafelé kompatibilitás:** ha mindkét gép támogatja a hardveres H.265-öt, a kapcsolat automatikusan H.265-öt használ; ha valamelyik gép nem rendelkezik hardveres HEVC-támogatással vagy régebbi Társnézet verziót futtat, a képátvitel zökkenőmentesen **H.264**-re lép vissza.
- A **Főoldal → Rendszerállapot → Videómotor** sor, a társkártya kódoló-csempéje és az aktív megtekintési sáv a ténylegesen elérhető/használt kodeket (`H.265` vagy `H.264`) jeleníti meg.

## v0.2.4 – Egységes oldalfejlécek és letisztított Névjegy tartalom

- Mind a négy nézet (**Főoldal**, **Beállítások**, **Napló**, **Névjegy**) fejléckártyája pixelpontosan azonos méretű és elrendezésű lett; az overlay görgetősáv (`PageScrollViewer`) miatt fülváltáskor nem ugrik el az oldalak szélessége.
- A **Névjegy** fül csak a lényeges, felhasználói bemutatást és fő jellemzőket jeleníti meg (az *Indítás két gépen* technikai rész és az alatta lévő fejlesztői szakaszok a `README.md` fájlban megmaradnak, de a Névjegyben nem jelennek meg).

## v0.2.3 – Kompakt társkártya, izometrikus ikon és Névjegy nézet

- A **Főoldalon** a társított gép kártyája alapértelmezetten kompakt csempeként jelenik meg nagyított, színes izometrikus számítógép-illusztrációval, a társ nevével, elérhetőségi állapotával, **Aktív társítás** jelvénnyel és a **Megtekintés kérése** gombbal. A sarokban lévő kibontás ikonnal a kártya teljes szélességűre nyitható (a kis izometrikus ikonnal, statisztikákkal és a célgép monitorlistájával).
- A felső navigációs sáv letisztult: a bal oldali verziószám és a `KÉSZENLÉT` jelvény lekerült (az `ÉLŐ ADATFOLYAM` jelvény csak aktív megosztáskor látható), és megjelent a 3. fül, a **Névjegy**, amely a beágyazott `README.md` tartalmát jeleníti meg formázva.

## v0.2.2 – Letisztított verziójelzés a fejlécben

- A főablak fejlécében a verziószám mellől lekerült a felesleges `(x64)` jelölés (pl. `v0.2.2`).

## v0.2.1 – Saját tárhelyes, egykattintásos frissítés

- A kliens indításkor a háttérben (és a **Beállítások → Frissítés keresése** gombbal kézzel is) ellenőrzi a jelzőszerver mappájában lévő `latest.json` fájlt.
- Újabb verzió esetén értesítősáv jelenik meg a **Frissítés most** gombbal; letöltés után a program SHA-256 kivonattal ellenőrzi a telepítőt, szabályosan lezárja a kapcsolatot, csendesen frissíti magát és automatikusan újraindul.
- A `Build-Installer.ps1` automatikusan legenerálja a telepítő mellé a pontos SHA-256 ellenőrzőösszeget tartalmazó `artifacts/latest.json` fájlt.

## v0.2.0 – WPF felület, szétválasztott motor és Windows-telepítő

- A felület és a háttérmotor tisztán különvált: a hálózati, videó-, monitor-, egér- és naplózási vezérlés a `Core/` rétegbe (`TarsnezetEngine`, `ViewerEngine`, `PeerCache`), a megjelenítés pedig WPF (`UI/`) nézetekbe került, a meglévő protokollok és mentett felhasználói adatok megtartásával.
- Új, egységes `Fluent Slate Mica` világos dizájn beépített Windows címsorral, új többméretes alkalmazásikonnal (`Tarsnezet.ico`), középre igazított kártyaelrendezéssel (`1160 px` maximális szélességgel), ClearType szövegélesítéssel és felesleges díszletelemek nélkül.
- A **Főoldal** kártyái csak valós, mért vagy az első csatlakozás után helyben gyorsítótárazott adatokat jelenítenek meg (kijelzők, mért jelzőszerver-késleltetés, kódoló); a célgép monitorai tájékoztató kártyákként láthatók.
- A bejövő megtekintési, párosítási, egérkezelési és társítástörlési megerősítések külön, fókuszálható, `Topmost` WPF modális ablakban jelennek meg natív `CheckBox` monitorkártyákkal és teljes billentyűzet-navigációval (`Tab` / `Szóköz`).
- Megújult a **Beállítások** (2×2-es kártyás elrendezés) és az onnan nyíló **Napló** nézet (szegmentált *Helyi napló* / *Szervernapló* váltóval és világos naplókártyával).
- Teljesítményjavítás az aktív nézőablakban: újrahasznált `WriteableBitmap` és egyetlen videópuffer nulla képkockánkénti memóriafoglalással, valamint felesleges UI-újrarajzolások és időzítő-újraindítások megszüntetése egérkezelés közben.

## Teljes főoldali látványterv

- A főoldal átvette a látványterv fejlécét, információs sávját, részletes monitorkártyáit, Rendszerállapot paneljét és alsó állapotsávját. A Napló továbbra is a Beállítások alól érhető el.
- A monitorlista gombjai kezdő kijelzőt választanak. A kezdő forrás a megosztó által jóváhagyott kijelzők közül kerül ki.
- A még nem mért vagy nem ismert adatok helyén **„—”** látható. [Windows ZIP](artifacts/Tarsnezet-Fooldal-Latvanyterv-Windows-x64.zip)

## Főoldali fülek és kijelzőadatok

- A **Főoldal** és **Beállítások** fülek középre kerültek, bal oldalon a tényleges előnézeti verzió látható.
- A társ kártyája az elérhető társ monitorainak számát, felbontását, tájolását és elsődleges kijelzőjét mutatja. A jelzőszerver ezt a kijelző-összefoglalót az elérhető, kölcsönösen társított gépnek adja át.
- [Windows ZIP](artifacts/Tarsnezet-Fooldal-FulekEsMonitorok-Windows-x64.zip) · [PHP ZIP](server/Tarsnezet-jelzoszerver-kijelzoadatok-frissites.zip)

## Új főoldal

- A társ neve, elérhetősége és a fő művelet egy lekerekített kártyára került. A keskenyebb **Rendszerállapot** kártya a jelzőszerver és a helyi naplózás valódi állapotát mutatja.
- Keskeny ablakban a két kártya egymás alá kerül. A bejövő kérés jóváhagyásakor a megosztó a monitorok felbontását is látja. [Windows ZIP](artifacts/Tarsnezet-Fooldal-Windows-x64.zip)

## Kilépési jelzés

- Kilépéskor és kézi kapcsolatbontáskor a kliens jelzi a távozást a szervernek. A társ a következő ellenőrzéskor látja a **Nem elérhető** állapotot, és az esetleg futó közvetített megosztás szabályosan lezárul.
- A szerver figyelmen kívül hagyja a korábbi kapcsolat késve érkező kilépési üzenetét. Kapcsolatvesztésnél az utolsó sikeres kérés óta eltelt 20 másodperc jelzi a gép eltűnését.
- [Windows ZIP](artifacts/Tarsnezet-KilepesiJelzes-Windows-x64.zip) · [PHP ZIP](server/Tarsnezet-jelzoszerver-kilepes-frissites.zip)

## Naplóarchívum

- Újraindításkor a főablak és a Napló alapnézete az új eseményekkel indul. A megőrzött korábbi helyi és szerveres bejegyzések a Beállítások Napló nézetéből érhetők el a **Naplóarchívum** gombbal. [Windows ZIP](artifacts/Tarsnezet-NaploArchivum-Windows-x64.zip)

## H.264 monitorváltás

- Egy kérésben több monitor jóváhagyható. A néző a számozott gombokkal válthat az engedélyezett kijelzők között.
- A 1080 × 1920-as álló monitor képe natív felbontással jelenik meg. A megosztó oldalán az egérbevitel az aktív, jóváhagyott monitorhoz kötött, a néző pedig az új kép megérkezése után küldhet koordinátát.
- [Windows ZIP](artifacts/Tarsnezet-HaromMonitor-Windows-x64.zip) · [PHP ZIP](server/Tarsnezet-jelzoszerver-monitorvaltas-frissites.zip)

## Egyedi társnév és leállításjelzés

- A Beállításokban helyi név adható a társított gépnek. A név újracsatlakozás után is megmarad, üresre állítva pedig az eredeti gépnév jelenik meg.
- A **Megosztás leállítása** és a **Megtekintés leállítása** művelet mindkét gépen szerepkörnek megfelelő állapotüzenetet ad. A váratlan hálózati bontás továbbra is hibaként jelenik meg.
- [Windows ZIP](artifacts/Tarsnezet-AliasEsLeallitas-Windows-x64.zip) · [PHP ZIP](server/Tarsnezet-jelzoszerver-leallitas-frissites.zip)

## Egyablakos Társnézet

- A társítás, a bejövő képernyő- és egérengedély, valamint az élőkép ugyanabban a főablakban jelenik meg.
- Társított gépnél a fő művelet a **Megtekintés kérése**. A megtekintési eszköztár monitorválasztója több engedélyezett monitor esetén jelenik meg.
- A Napló, a szerverbeállítások és a társítás törlése a Beállítások alá kerültek. A kliens a mentett szerverhez indításkor csatlakozik. [Windows ZIP](artifacts/Tarsnezet-EgyAblak-Windows-x64.zip)

## Megtekintési jelzés

- Bejövő megtekintési kérésnél a fogadó Társnézet ablak visszaáll, ha kis méretben volt. A jóváhagyó ablak a normál ablakok fölött jelenik meg.
- Ha a jóváhagyó ablak megjelenéskor nem kap billentyűfókuszt, felvillan a Társnézet tálcagombja.
- Ez Windows-kliensfrissítés. [Windows ZIP](artifacts/Tarsnezet-H264-HTTPS-MegtekintesiJelzes-Windows-x64.zip)

## Élő vezérlés

- Az egéresemények sorszámozva kerülnek a PHP-közvetítőhöz. A néző a szerver átvételi nyugtája után küldheti a következőt. Az egérengedélyről továbbra is a megosztó dönt.
- A néző kérésenként több H.264-csomagot is letölthet. Ha lemarad és van frissebb kulcsképkocka, onnan folytathatja a dekódolást.
- Egy helyi, mesterséges hálózati késéssel végzett próbán a vonszolás eredménye 1,37 helyett 0,83 másodperc után látszott a nézőn. A [projektkontextus](project-context.md#nyitott-kérdések) külön rögzíti a vezetékes és mobilhotspotos mérést.
- [Windows ZIP](artifacts/Tarsnezet-H264-HTTPS-EloVezerles-Windows-x64.zip) · [PHP ZIP](server/Tarsnezet-jelzoszerver-elo-vezerles-frissites.zip)

## Egérkezelés és naplóbeállítások

- Rövidebb várakozás az egérparancs átvétele és visszaigazolása előtt. A Full HD felbontás és a H.264 kódoló bitrátája azonos maradt.
- A helyi naplózás alapból bekapcsolt. A kliens újraindítás után is megjegyzi a naplózás és a szerverfeltöltés beállítását. [Windows ZIP](artifacts/Tarsnezet-H264-HTTPS-EgerEsNaplo-Windows-x64.zip)

## Naplónézet és nagy képkockák

- A **Naplónézet ürítése** gomb után csak az új bejegyzések jelennek meg. Új megtekintési kéréskor a főablak elrejti a társ korábbi hibajelzését. [Naplónézet ZIP](artifacts/Tarsnezet-H264-HTTPS-NaploNezet-Windows-x64.zip)
- Az egy csomagba nem férő H.264-képkockákat a küldő feldarabolja, a néző pedig dekódolás előtt összeállítja. [Nagy képkockák ZIP](artifacts/Tarsnezet-H264-HTTPS-NagyKepkockak-Windows-x64.zip)

## H.264-indítás és automatikus hibajelentés

- A kliens megtekintés előtt ellenőrzi a GStreamer és a szükséges Windows-összetevők betöltését. Az indítási hiba megnevezi az érintett összetevőt vagy lépést. [Indításjavítás ZIP](artifacts/Tarsnezet-H264-HTTPS-Inditasjavitas-Windows-x64.zip)
- Engedélyezett szerverfeltöltésnél a kliens képátviteli hibakor azonnal megkísérli a bejegyzés feltöltését. A társ gépe automatikusan beolvassa az eseményt. A másolható hibajelentés a saját és a társ gépéről megkapott hibát is tartalmazza. [Automatikus naplózás ZIP](artifacts/Tarsnezet-H264-HTTPS-AutomatikusNapló-Windows-x64.zip)

## Full HD H.264 HTTPS-en

- Megjelent a natív 1920 × 1080-as H.264-videó a saját PHP-közvetítőn át. A videó titkosítva halad, és egy jóváhagyott monitort mutat. A Windows ZIP tartalmazza a GStreamer-futtatókörnyezetet.
- [Windows ZIP](artifacts/Tarsnezet-ElokepProba-H264-HTTPS-Windows-x64.zip) · [PHP ZIP](server/Tarsnezet-jelzoszerver-h264-https-frissites.zip)

## Korábbi próbaállomások

- Helyi társítás, jelenlétjelzés és tálcaikon, majd két kliens közötti helyi monitorpróba.
- Internetes társítás és külön jóváhagyáshoz kötött megtekintés. Közvetlen WebRTC-, majd PHP-n át közvetített képátviteli próba.
- Több jóváhagyott monitor közötti váltás az állóképes próbában. Külön engedélyhez kötött kattintás, görgetés, vonszolás és az egérengedély visszavonása.
- A korábbi csomagok és mérések a [projektkontextusban](project-context.md) követhetők.
