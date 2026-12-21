# Társnézet termékkövetelmények

Az első kiadás egy magyar nyelvű Windows 10/11 asztali alkalmazás két barát számára. Külön internetkapcsolatról használják, hogy egyikük megmutathassa, mi látszik a monitorán. Ilyen lehet a saját fejlesztésű programja, egy kép vagy egy böngészőben megnyitott oldal. Beszélgetéshez telefonon Messengert használnak. A Társnézet élő képet továbbít, hang nélkül.

A kétgépes kapcsolat saját üzemeltetésű. A Társnézet használatához külső távoli asztali szolgáltatás, VPN-szolgáltatás vagy szolgáltatói fiók nem szükséges. A két Windows-gépen a kapcsolat a programból indítható a router, a porttovábbítás és a nyilvános IP-cím beállítása nélkül. Ha közvetítés szükséges, a kliens a Társnézet saját kiszolgálójához csatlakozik.

## Használati folyamat

1. Mindkét gépen ugyanaz a program fut. A bejelentkezéskori automatikus indítás beállítható. A főablak bezárásakor a program a tálcán marad. Dupla kattintás az ikonra megnyitja a főablakot.
2. Társítás hiányában a **Kapcsolat kezdeményezése** gomb megnyitja a varázslót. A fogadó gép egyszer használható, lejáró kódot mutat. A kezdeményező beírja, a fogadó jóváhagyja a társítást. A kapcsolat alapja ezután a mentett géppár, külön felhasználói fiók nélkül.
3. A társított gépek **Lista** és **Rács** nézetben is megjelennek. Mindkettő mutatja a gép nevét és elérhetőségét. A rács gépenként képes csempét mutat. Javasolt alapértelmezés a géphez rendelt kép vagy monitorikon, amelyhez nem kell a képernyőt rögzíteni.
4. A tálcaikon zöld, ha legalább egy társított gép képes kérelmet fogadni, egyébként szürke. A **Kapcsolat kezdeményezése** az egyetlen társított gépet, illetve több gépnél a kiválasztott gépet célozza. A gép csempéjére kattintva ugyanez a kérés indul. Ha a gép elérhetetlen, a felület ezt jelzi.
5. A fogadó gép felismeri a csatlakoztatott monitorokat. A megtekintési kérés ablakában a fogadó fél a kezdeményező neve mellett látja a monitorokat, és kiválasztja, melyiket vagy melyeket engedi megtekinteni az adott munkamenetben. A fogadó gép jelzi, éppen melyik monitor látszik a nézőnél, és egy kattintással leállíthatja a megosztást.
6. A néző főablakában számozott monitorikonok jelennek meg az engedélyezett monitorokhoz. Például a **2** ikon a második monitor képére vált, az **1** ikon visszavált az elsőre. A váltás ugyanabban a munkamenetben történik, és az éppen látható monitor ikonja kiemelt. Egyszerre egy monitor képe jelenik meg, arányosan igazítva az átméretezhető, maximalizálható ablakhoz.
7. A fogadó fél egérmutatója alapból látszik az élő képen. A néző a nézőablakban elrejtheti vagy újra megjelenítheti. A mutató megjelenítése csak megtekintéshez is működik.
8. A fejléc gombjai **Egérkezelés**, **Billentyűzetkezelés** és **Beállítások**. Aktív megosztás alatt az első két gomb külön jóváhagyó ablakot nyit a fogadó gépen. Mindkét fél külön látja az egér és a billentyűzet engedélyállapotát. A fogadó fél bármelyik engedélyt egy kattintással visszavonhatja. Az engedélyek a munkamenet végén megszűnnek. Engedélyezett egérvezérlés esetén a műveletek az éppen megjelenített monitor képéhez igazodnak.
9. A nézőablak jelzi, ha a megtekintési kérés jóváhagyásra vár, elutasították, lejárt vagy megszakadt a kapcsolat. Megszakadás után az **Új kérés küldése** gomb új megtekintési kérést küld ugyanannak a gépnek. A fogadó fél az új munkamenetet külön jóváhagyja.
10. A fogadó gépen megosztási sáv jelzi az aktív vagy szünetelő megosztást. A **Szüneteltetés**, a **Megosztás leállítása** és az engedélyek visszavonása a tálcamenüből is elérhető, amikor a főablak háttérben van. Szüneteltetéskor a kép továbbítása és a távoli bevitel leáll. A néző az élő kép helyén **A megosztás szünetel** állapotot lát. A megosztást csak a fogadó fél folytathatja.
11. Kapcsolati hiba esetén a néző egy rövid hibajelentést másolhat ki. A jelentés az elérhető technikai állapotot és hibakódot tartalmazza, például a kapcsolat típusát, a felbontást, a késleltetést és a csomagvesztést.

## Beállítások

Az első kiadás javasolt beállításai a saját gép neve, az automatikus indulás és a társítások törlése. A társítást bármelyik fél megszüntetheti.

## Telepítés és frissítés

Mindkét fél ugyanazt a verziózott Windows-csomagot kapja. Az első kiadásnál a frissítés kézzel történik. A következő verzió telepítése után a meglévő társítások és beállítások használhatók maradnak.

## Kétgépes próba után értékelendő lehetőségek

- **Eredeti képméret.** Az ablakhoz igazított nézet mellé akkor érdemes hozzáadni, ha a lekicsinyített kód vagy apró felirat nehezen olvasható.
- **Képminőség választása.** Az **Élesebb kép** és a **Folyamatosabb kép** beállításról a két tényleges hálózaton szerzett tapasztalatok alapján érdemes dönteni.
- **Lézermutató.** A néző ideiglenes jelöléssel mutathat egy pontra a megosztott képen. A jelölés nem mozgatja a fogadó fél egerét, és nem küld kattintást.
- **Egyetlen ablak megosztása.** A fogadó fél egy konkrét programablakot választhat a monitor helyett.

## Elfogadási feltételek

| Terület | Sikeres próba |
| --- | --- |
| Társítás | Két gép külön hálózatról társítható. Újraindítás után is megjelennek egymásnál. Lejárt vagy már felhasznált kóddal a társítás sikertelen. |
| Külön hálózatok | Az otthoni interneten és a mobilhotspoton működő gépek között jóváhagyás után megjelenik a kép. A két felhasználó csak a Társnézetet használja. |
| Elérhetőség | A főablak bezárása után is érkezik kérés. Kilépés, alvó mód vagy hálózatvesztés után az ikon a státusz elévülésekor szürkére vált. Visszatéréskor újra zöld. |
| Megtekintés | Elutasításkor, válasz hiányában vagy a monitorválasztás megszakítása után nincs kép. Legalább egy monitor jóváhagyása után elindul az élő kép. Leállításkor a képfolyam lezárul. |
| Monitorkép | A fogadó fél ugyanazon a kiválasztott monitoron vált az asztal, a saját programja, egy megnyitott kép és a böngészőben futó Hero Wars: Dominion Era között. A néző végig látja a monitor aktuális tartalmát. |
| Monitorváltás | Két jóváhagyott monitor esetén az **1 → 2 → 1** kattintássorozat a megfelelő monitor élő képére vált ugyanabban a főablakban, új kapcsolódás és új jóváhagyó ablak nélkül. Ha csak a második monitor van jóváhagyva, csak a **2** ikon jelenik meg, és csak annak képe érhető el. A leválasztott monitor ikonja eltűnik. |
| Nézőablak | Átméretezéskor és maximalizáláskor a teljes megosztott kép az elérhető területhez igazodik, megtartja a képarányát, és egyik széle sem vágódik le. |
| Távoli egérmutató | Csak megtekintés módban a néző alapból látja a fogadó fél mutatóját az aktív monitoron. A kapcsolóval elrejtheti és visszakapcsolhatja. A kapcsoló egyik állása sem ad egérvezérlési engedélyt. |
| Kapcsolati állapot | A várakozás, az elutasítás, a lejárat és a bontás külön visszajelzést kap. Bontás után az új kérés ugyanahhoz a géphez érkezik. A megosztás csak az új jóváhagyás után indul. |
| Szüneteltetés és helyi leállítás | A fogadó a tálcamenüből is szüneteltetheti vagy leállíthatja a megosztást, és visszavonhatja a vezérlést. Szüneteltetéskor a néző állapotjelzést kap, a háttérben megnyitott tartalom nem jelenik meg, és a távoli bevitel nem hajtódik végre. A képet a fogadó fél folytathatja. |
| Zárolás, monitorleválasztás és társítás törlése | A fogadó Windows zárolásakor és az aktív monitor leválasztásakor a kép és a bevitel megáll. Feloldás után csak a fogadó folytathatja a megosztást. A monitor leválasztásakor a néző tájékoztatást kap, és kézzel válthat másik, még csatlakoztatott és jóváhagyott monitorra. Ha bármelyik fél törli a társítást, az aktív munkamenet véget ér, és a gépek között új kérelemhez ismét párosítás kell. |
| Időtartam | Javasolt próba legalább 45 perc stabil interneten, automatikus időkorlát miatti bontás nélkül. A termékben nincs munkamenet-hosszkorlát. |
| Képminőség és helyreállás | Maximalizált nézetben a fogadó fél által mutatott programkód olvasható. A két hálózaton mérjük a kattintástól az új monitor első megjelenített képkockájáig eltelt időt. A próba mérései alapján állapítjuk meg a célértéket. Rövid hálózati kiesés után a felület jelzi a kapcsolat állapotát és bontáskor felkínálja az új kérés küldését. |
| Távoli vezérlés | Normál jogosultságú alkalmazásban az egér és a billentyűzet külön kipróbálható, és a két engedély állapota mindkét gépen látható. Egy engedély visszavonásakor a másik állapota megmarad. Elutasítás, visszavonás, bontás és új kapcsolódás után az érintett bevitel engedély nélkül nem jut a fogadó gépre. |
| Bevitel megszakításkor | Kapcsolatvesztés vagy monitorváltás alatt távoli kattintás nem hajtódik végre. Fókuszvesztéskor, bontáskor és visszavonáskor a távolról lenyomott érintett gombok felengednek. A próbán külön szerepelnek az eltérő felbontású monitorok és a magyar billentyűzetkiosztás, beleértve az AltGr billentyűt. |
| Hibajelentés | Hibánál kimásolható a rendelkezésre álló technikai állapot és hibakód. A jelentésből kimarad a képernyő tartalma, a leütött billentyűk, a párosítókód és a hitelesítési titkok. |
| Telepítés és frissítés | Mindkét gépen elindul a verziózott kiadás. Kézi frissítés után a korábban társított gép és a mentett beállítások továbbra is elérhetők. |

Az első helyi prototípus a társítást, a tálcaállapotot és a megtekintési kérelem elfogadását vagy elutasítását igazolja. Az első kiadás elfogadásához az élő képnek és mindkét vezérlési módnak is működnie kell.
