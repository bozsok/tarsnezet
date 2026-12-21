# Társnézet projektkontextus

A Társnézet egy könnyű, magyar nyelvű Windows-program interneten történő képernyőmegosztáshoz. Az első két használó barátok. Külön helyen vannak, telefonon Messengeren beszélnek, és közben egyikük megmutatja, mi látszik a monitorán. Például a készülő saját programját, egy képet vagy a böngészőben futó Hero Wars: Dominion Era játékot mutatja.

A kétgépes kapcsolat saját üzemeltetésű Társnézet-kiszolgálót használ. A Windows-klienseken a használathoz nem kell routerbeállítás, porttovábbítás, külső VPN-szolgáltatás vagy szolgáltatói fiók.

- A funkciók és elfogadási feltételek a [PRD-ben](PRD.md) vannak.
- A kliens, a szerver és a képátvitel műszaki terve a [technológiai tervben](tech_stack.md) van.

## Rögzített működés

- A párosítás elmenti, melyik gépnek lehet kérelmet küldeni. Minden új megtekintéshez a fogadó fél jóváhagyása kell.
- A tálcaikon zöld állapota a fogadókészséget jelzi. A fogadó a munkamenet kezdetén kiválasztja, mely monitorok megtekintését engedi.
- Az egér és a billentyűzet külön engedély. Az aktuális állapot mindkét gépen látható, és a fogadó fél bármelyiket egy kattintással visszavonhatja. Új munkamenetben új engedély szükséges.
- A néző ugyanabban az átméretezhető, maximalizálható ablakban számozott monitorikonokkal válthat a jóváhagyott monitorok között. Egyszerre egy monitor képe látszik, arányosan igazítva a rendelkezésre álló helyhez. Az alkalmazás képet továbbít, a beszélgetés telefonon marad.
- A távoli egérmutató alapból látszik, megtekintés közben is. A néző elrejtheti és visszakapcsolhatja a nézőablakból.
- A néző külön visszajelzést kap a várakozásról, az elutasításról, a lejáratról és a megszakadásról. Bontás után ugyanahhoz a géphez küldhet új megtekintési kérést.
- A fogadó gépen a megosztási sáv és a tálcamenü is hozzáférést ad a helyi leállításhoz és visszavonáshoz. A szüneteltetés megállítja a képet és a bevitelt. A munkamenetet a fogadó fél folytathatja.
- A kliensből kimásolható hibajelentés csak technikai állapotot és hibakódokat tartalmaz.
- A fejlesztés és az első helyi próba a munkamappából indulhat. A tárhelyet csak a külső próba előtt kell véglegesíteni.

## Megvalósítás sorrendje

1. Helyi prototípus a tálcaikonnal, a párosítással és a megtekintési kérelem jóváhagyásával. Ezzel párhuzamosan egyszerű nézőablakban korai képátviteli próba két monitorral és **1 → 2 → 1** váltással.
2. Internetes próba a felhasználó két saját gépén, otthoni internet és mobilhotspot között. A párosítás, a kérelemállapotok, az élő kép, a monitorváltás ideje és a bontás utáni új kérés ellenőrzése.
3. Az egy monitorra korlátozott megosztás, a mutató kapcsolója, a maximalizált nézetben látható programkód olvashatósága és a legalább 45 perces munkamenet ellenőrzése.
4. A szüneteltetés, a zárolás, a monitorleválasztás, a társítás törlése, a helyi leállítás és az engedélyek visszavonásának tesztelése. Az eltérő monitorfelbontások, a magyar kiosztás és az AltGr, az úton lévő bevitel eldobása, valamint a hibajelentés ellenőrzése.
5. Verziózott Windows-csomag próbája mindkét gépen, majd kézi frissítés a társítások és beállítások megtartásával.
6. A kétgépes próba alapján döntés az eredeti képméretről, a kézi képminőség-választásról, a lézermutatóról és az egyablakos megosztásról.

## Helyi prototípus

A `Tarsnezet.Preview.exe` alapból az **A** próbaablakot indítja. A **Másik próbaablak megnyitása** gombbal elindítható a **B** példány ugyanazon a gépen, azonos Windows-felhasználóval. A két ablak kóddal társítható. Az elérhető, társított társ állapotát a főablak szöveggel és az értesítési terület zöld pipás ikonnal jelzi.

Megtekintési kérésnél a fogadó ablakban lehet jóváhagyni a megosztható monitorokat. Elfogadás után a kép a néző főablakában jelenik meg, számozott monitorválasztóval és az egérmutató kapcsolójával. Az automatizált helyi próba ellenőrizte az **1 → 2 → 1** váltást és a fogadó oldali leállítást. A külön gépek közötti WebRTC-átvitel további lépés.

Az **Internetes próba** külön ablakban nyitja meg az internetes jelzés prototípusát. A Windows-kliens és a PHP-végpont közötti helyi HTTP-próba igazolta a regisztrációt, a párosítást, az elérhetőséget, a megtekintési kérés jóváhagyását és elutasítását, valamint a társítás bontását.

A tankerületi Linux tárhelyen a PHP-konfiguráció közvetlen megnyitásakor a felhasználó `private_config` választ kapott. Az adatbázis beállítása után a `https://petofink.edu.hu/tarsnezet/index.php` végpont POST-próbája HTTP 200 és `identity` választ adott. Ez igazolta a külső HTTPS-elérést, a PHP-konfiguráció betöltését és a MySQL-állapottábla elérését.

A felhasználó és a barátja korábban sikeresen kipróbálta az internetes párosítást és megtekintési kérelmet. A [Windowsos élőképpróba](artifacts/Tarsnezet-ElokepProba-Diagnosztika-Windows-x64.zip) a tankerületi PHP-jelzésen keresztül indítja a közvetlen WebRTC-kapcsolatot. Helyben a jóváhagyás, a közvetlen képkockaátvitel, az **1 → 2 → 1** váltás és a jóvá nem hagyott monitor elutasítása ellenőrizve. Az élőképhez a [kétfájlos szerverfrissítés](server/Tarsnezet-jelzoszerver-elokep-frissites.zip) szükséges.

## Otthoni internetes teszt

A további fejlesztési próbákhoz a felhasználó két saját számítógépét használjuk. A barát gépe és közreműködése kiesett a tesztelésből. A fejlesztőgép az otthoni interneten marad, a második gép pedig kizárólag a telefon mobiladatát megosztó hotspothoz csatlakozik. A fejlesztőgép **B** próbaablakának internetes azonosítója külön van az **A** ablaktól, így az otthoni géppár beállítása mellett a korábbi társítás megmaradhat. Mindkét gép ugyanazt a meglévő HTTPS-jelzőszervert használja.

A vezetékes és a mobilinternetet használó saját gép társítása és a megtekintési kérelem jóváhagyása sikerült. A közvetlen képátvitel az első próbán nem indult el. A [HTTPS-közvetítős klienssel](artifacts/Tarsnezet-ElokepProba-HTTPS-Windows-x64.zip) a felhasználó mindkét irányban sikeresen megosztott képet routerbeállítás nélkül. Először a mobilhotspoton működő gép monitorja jelent meg a vezetékes gépen. Ezután a vezetékes gép két jóváhagyott monitora jelent meg választható forrásként a mobilhotspotos gépen, és a váltás működött.

A helyi PHP-próbán két kliens között működött a titkosított képátvitel, a valós monitorok közötti **1 → 2 → 1** váltás és a megosztás leállítása. A szerver elutasította a jóváhagyás nélküli és az idegen eszközről érkező kérést. A külső próba alapján a kép megjelenése és a monitorváltás igazolt. A váltási idő mérése és a legalább 45 perces stabilitási próba még hátravan.

A felhasználó maximalizált ablakban olvashatónak látta a szöveges dokumentumot, de a kép életlen volt. A képélességi frissítés veszteségmentes PNG-t és finomabb JPEG-lépcsőket használ. A felhasználó dokumentumán a néző gép `FrameStats` sorainak utolsó két értéke mutatja, milyen felbontásban érkezik a kép.

A vezetékes gép és a mobilhotspotos néző mentett képein az apró szöveg és az ablakkeretek eltérése jól látható. A vezetékes gép 1911 × 1022 képpontos mentésével a helyi HTTPS-próbán a normál mód 1200 × 641, az **Élesebb kép** mód 1911 × 1022 képpontot továbbított. A két külön hálózat közötti élő próbán a felhasználó látványosnak találta a javulást, és megfelelőnek ítélte a képélességet.

A hosszabb éles kép próbán a mobilhotspotos néző 44 perc 33 másodperc alatt 691 képkockát jelenített meg. A napló 1920 × 1080 képpontos mintákat és a munkamenet végén képkocka-időtúllépést rögzített. A megszakadás oka a két naplóból nem állapítható meg pontosabban. A javított kliens és közvetítő helyi próbán 12 másodperces átmeneti kimaradás után ugyanabban a munkamenetben folytatta a képet. A javított változat külső stabilitási próbája még hátravan.

A Windows beépített H.264-kódolójával és -dekódolójával sikerült a Full HD, 15 képkocka/másodperces szintetikus próba. A helyi WebRTC-videósáv fogadója mind a 30 képkockát ellenőrizte. A GStreamer további helyi próbája valódi Full HD monitor görgetett tesztszövegét rögzítette és küldte H.264-es WebRTC-videóként. A nézőoldali dekóder után a szövegminta olvasható volt. A helyi mérés mediánja 124 ms volt a forrás rajzolásától a dekódolásig. A két hálózat közötti H.264-próba még hátravan. [Mérési jegyzőkönyv](artifacts/Tarsnezet-GStreamer-FullHD-meres.txt) · [Dekódolt minta](artifacts/Tarsnezet-GStreamer-FullHD-szovegminta.png)

A helyi fejlesztői változatban a H.264-videó a Társnézet szokásos megtekintési kéréséből indul. Két helyi klienssel, valódi monitorral ellenőrizve, hogy a jóváhagyás előtt nincs kép, a jóváhagyott monitor 1920 × 1080-as képe a nézőablakban megjelenik, és a néző leállításakor a rögzítés a megosztón is véget ér. A videó mellett helyben ellenőriztük a külön egérengedélyt, a kattintást, a görgetést és a vonszolást szimulált egérműveletekkel. Lejárt parancs és visszavont engedély esetén a művelet elutasításra került, a 1920 × 1080-as kép pedig tovább futott. A következő próba a vezetékes és a mobilhotspotos gép közötti H.264-kapcsolat és az egérkezelés késésének ellenőrzése.

A HTTPS-közvetítéshez elkészült a külön engedélykéréssel működő egérkezelés. Helyi közvetítővel ellenőriztük az elutasítást, a jóváhagyást, a monitor és a koordináták ellenőrzését, valamint azt, hogy visszavonás után az egérparancs elutasításra kerül és az élőkép fut tovább. A Windows elfogadta a helyi egérmozgási próbát. A mozgás, kattintás és görgetés ellenőrzése a két külön gépen még hátravan.

A két saját gépen az egérkattintás és a görgetés mindkét irányban működött. A felhasználó későnek vagy esetenként kimaradónak érezte a kattintás visszajelzését, és a korábbi változatból hiányzott a vonszolás. A javítás a képtől függetlenül továbbítja az egérparancsokat, külön kezeli a bal gomb lenyomását és felengedését, és rövid kiesés esetén automatikusan felengedi a gombot. Helyi teszten a vonszolás parancsai várakozó képkocka mellett is célba értek.

A vonszolás a vezetékes és a mobilhotspotos gép között mindkét irányban működött. A felhasználó szerint az egérkezelés gyakorlati használatát a kép késése korlátozta. A **Gyors nézet** egérengedély mellett folyamatosan a legújabb, kisebb képet mutatja. A megosztott kép újrakódolásával végzett helyi közvetítőpróbán három másodperc alatt tíz képkocka érkezett. A gyors nézet külön hálózatokon mért kép- és műveleti késése még hátravan.

## Próbagépek Windows-adatai

| Gép | Kiadás | Verzió | Build | Rendszertípus |
| --- | --- | --- | --- | --- |
| Jelenlegi fejlesztőgép, lehetséges nézőgép | Windows 10 Pro | 22H2 | 19045.6466 | x64 |
| Második saját gép, mobilhotspotos próba | Ellenőrizendő | — | — | — |
| A barát gépe, korábbi próba | Windows 11 Pro | 26H2 | 26300.9974 | x64 |

Ha a néző másik gépen próbálja az alkalmazást, annak Windows-adatait is fel kell venni.

## Nyitott kérdések

A vezetékes megosztó és a mobilhotspotos néző közötti H.264-próbán a felhasználó a vonszolás megjelenését a megosztón körülbelül 1,5 másodpercre, a nézőn 4–5 másodpercre becsülte. A következő próbacsomag sorban továbbítja az egéreseményeket, egy videólekérésben több csomagot hozhat vissza, és lemaradáskor egy elérhető frissebb kulcsképkockát választ. A két hálózat közötti késést az új PHP- és Windows-verzióval kell újramérni.

Egy helyi összehasonlító próbán a közvetítő minden HTTP-kéréshez 60 ms oda- és 60 ms visszaúti késést adott. A szimulált vonszolás az előző klienssel 813 ms után futott le a megosztón és 1373 ms után látszott a Full HD nézőképen. Az új csomagnál ugyanez 392 ms és 830 ms volt. A megosztó ablak színváltása adta a képen ellenőrzött visszajelzést.

Az új csomaggal a felhasználó jelentős javulást jelzett. A vonszolás az egyik próbán a vezetékes gépen körülbelül fél másodperc után indult meg, és a mobilnetes nézőn további 0,75–1 másodperc elteltével látszott. A másik irányban gördülékenyebbnek érezte a képet. A külön megfigyelt két érték az egérparancs megérkezése és a képi visszajelzés közötti késést mutatja.

A jóváhagyott Full HD H.264-próba a meglévő PHP-webtárhelyet használja jelzésre és titkosított videó továbbítására. Két helyi Windows-klienssel, valódi 1920 × 1080-as kijelzővel a helyi PHP-közvetítőn öt másodperc alatt 146 képkocka jelent meg. A külön egérengedélyt, a kattintást, a görgetést és a vonszolást szimulált bevitellel ellenőriztük. Az első próba munkamenetenként egy natív Full HD kijelzőt használ. [Windows-csomag](artifacts/Tarsnezet-ElokepProba-H264-HTTPS-Windows-x64.zip) · [PHP-frissítés](server/Tarsnezet-jelzoszerver-h264-https-frissites.zip)

| Kérdés | Mikor kell válasz |
| --- | --- |
| Elég folyamatos-e a H.264-videó és az egér visszajelzése a meglévő PHP-tárhelyen? | A tárhely frissítése után, a vezetékes és mobilhotspotos gépen. |
| Milyen gyorsan frissül a kép a HTTPS-közvetítéssel? | Az otthoni internet és a mobilhotspot közötti próbán. |
| Milyen monitorváltási idő ad jó élményt a két gépen? | A kétgépes próba mérései alapján kell megállapítani. |

A képes csempe első változata választható gépképpel vagy alap monitorikonnal tervezett. A megjelenés és a beállítások részletei a helyi prototípus kipróbálásakor pontosíthatók.
