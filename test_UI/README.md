# test_UI – felületterv (előnézet)

Önálló, kattintható terv a KDNP Porta modul új felületéhez. **Az éles kódhoz nem nyúl, nem csatlakozik a szerverhez vagy a vezérlőkhöz**, minden adat kitalált minta.

## Megnyitás

Nyissa meg az `index.html` fájlt böngészőben. Telepítés és internet nem kell. Frissítéskor (F5) az adatok visszaállnak.

A felső **sárga sáv** csak az előnézethez tartozik: szerepváltás, a 41 szcenárió listája, alaphelyzet. Belépés: `porta` / `porta` vagy `admin` / `admin`.

## Jogosultságok

| Oldal | PORTA | ADMIN |
| --- | --- | --- |
| Vendégek (beléptetés, kiléptetés) | igen | – |
| Lakók | keresés, adatlap, vendégtiltás | felvétel, szerkesztés, törlés, import |
| Vezérlés, egyszeri nyitás, élő események | igen | – |
| Kártyák, Látogatások, Napló | – | igen |
| Vezérlők, Felhasználók, Beállítások | – | igen |

A felosztás a mostani felületet követi. (Az API az ADMIN-nak a PORTA-műveleteket is engedi, de a mostani felület sem mutatja őket.)

## Mi változik a mostani felülethez képest

- Bal oldali navigáció mindkét szerepnél; összecsukható, keskeny ablakban magától ikonsávvá válik.
- A Vezérlés legördülő menü helyett külön oldal, az egyszeri nyitás is itt van.
- Egysoros, 30 px magas listasorok, rögzített fejléc, gyorsszűrők darabszámmal, rövid dátum (`Ma 16:05`; a teljes érték rámutatáskor látszik).
- A vendéglista távozás szerint rendezett, így a lejárt kártyák vannak felül.
- A szerkesztés és törlés gombja a sor végén van.
- Az élő eseményeknél látszik a szobaszám (vendégnél a vendégfogadó szobája).
- **Tiltott lakóhoz nem menthető látogatás:** a Mentés gomb zárolva van, amíg tiltott lakó van kiválasztva. (Most csak figyelmeztetés jelenik meg.)
- ADMIN > Látogatások > **Vendégfogadások mentése**: kezdő- és végdátum, majd CSV-fájl `Név`, `Darabszám` és `Összeg` oszloppal. A darabszám az összes látogatás, az összeg az éjszakák száma × 1500 Ft (`NIGHT_FEE`). Az éjszakák számát az alábbi szabály adja; az összeg csak a fájlban szerepel, a képernyőn nem.
- **Éjszakai vendég, valós idő szerint:** aki 23:00 és 06:00 között bent van, éjszakai. A nappali vendég 23:00 után magától átvált; 23:00 és 06:00 között csak éjszakai vendég vehető fel. Minden megkezdett 23:00–06:00 sáv egy éjszaka, a kiléptetésig (nyitott látogatásnál a jelen pillanatig). A 23:00 előtt távozó éjszakai vendég után nincs díj. A látogatás teljes összege az érkezés napjához tartozik.
- Világos és sötét mód, magyar és angol nyelv. A Napló továbbra is mindig angol.

## Beépítéskor figyelni kell rá

- A Kártyák oldal **Birtokos** oszlopához a `GET /api/cards` válaszába név is kell (most csak `resident_id` van benne).
- A gyorsszűrők egy része (például Szabad, Állandó) új szűrőparamétert igényel a lapozott listáknál.
- A tiltást a szervernek is ellenőriznie kell a `POST /api/visits` hívásnál, és a nyitott űrlapnak frissülnie kell, ha közben érkezik tiltás. A felhasználói kézikönyv szerint a tiltás most nem akadályozza a beléptetést, ezt is módosítani kell.
- Az élő események válaszába (`GET /api/events/recent` és WebSocket) szobaszám is kell.
- Az összesítéshez új, csak ADMIN által elérhető lekérdezés kell (vendégfogadónként, érkezési dátum szerint).
- Az éjszakai átváltást a szervernek kell végeznie (akkor is, ha nincs nyitott böngésző), és ugyanezzel a szabállyal kell számolnia az exportot.
- Az új szövegek az `index.html` `NEW` blokkjában vannak; a többi a `hu.json` és `en.json` másolata.
