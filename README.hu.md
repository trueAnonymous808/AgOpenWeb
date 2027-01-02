# AgOpenWeb

[English](README.md) · **Magyar** · [Русский](README.ru.md)

[![Kiadás](https://img.shields.io/github/v/release/trueAnonymous808/AgOpenWeb)](https://github.com/trueAnonymous808/AgOpenWeb/releases/latest)
[![Licenc](https://img.shields.io/badge/license-Apache%202.0-blue)](LICENSE.md)

GPS-es sorvezetés traktorhoz, kombájnhoz és permetezőhöz. Végigkormányoz a vonalaidon, megfordul a táblavégen,
kapcsolja a szakaszokat, és rögzíti, mit műveltél már meg. A program a fülkében lévő számítógépen fut, a képernyője
pedig egy weboldal: használhatod azon a gépen, vagy bármelyik táblagépen és telefonon ugyanazon a hálózaton.

**[⬇️ A legújabb kiadás letöltése](https://github.com/trueAnonymous808/AgOpenWeb/releases/latest)**

![Szántó traktor a szimulátorban](Docs/images/field-work.jpg)

![Önjáró permetező munka közben a szimulátorban, mögötte a szórókerete](Docs/images/field-spraying.jpg)

> **Mielőtt használod:** a kormányzást eddig csak szimulációban és automatikus tesztekkel ellenőriztük, **táblán még
> nem mértük meg**. Először üres táblán, lassan próbáld ki, és legyen kéznél a kézi leállítás. Minden kiadás leírja az
> ismert korlátait.

Ez egy önálló változat, amely a [hivatalos AgOpenWebre](https://github.com/AgOpenGPS-Official/AgOpenWeb) épül, és
rendszeresen átveszi annak javításait. Maga az AgOpenWeb az
[AgOpenGPS](https://github.com/AgOpenGPS-Official/AgOpenGPS) újraírása HTML/JS és .NET alapon.

## Letöltés és indítás

A .NET-et nem kell telepíteni.

| Rendszer | Fájl | Indítás |
|---|---|---|
| Windows x64 | `agopenweb-win-x64.zip` | csomagold ki, majd `AgOpenWeb.Desktop.exe` |
| Windows x64, a géppel együtt indul, ablak nélkül | `agopenweb-win-x64.zip` | `install-service.cmd`, Futtatás rendszergazdaként |
| Linux asztali gép x64 / arm64 | `agopenweb-launcher-linux-<arch>.tar.gz` | `./run.sh` |
| Linux képernyő nélkül x64 / arm64 | `agopenweb-linux-<arch>.tar.gz` | `sudo ./install.sh --from app` |

- **Táblagép és telefon:** nyisd meg a böngészőben a `http://<számítógép>:5174` címet. Ennek a változatnak nincs
  Androidos, iOS-es vagy macOS-es csomagja.
- **Kész terminál:** az [AgOpenOS](https://github.com/trueAnonymous808/AgOpenOS) olyan terminállá alakít egy
  táblagépet vagy mini PC-t, amely egyenesen az AgOpenWebbel indul.
- **Frissítés:** Segítség > Frissítések keresése. Az előző verzió megmarad, és ugyanitt egy érintéssel
  visszatehető, internet nélkül is.
- **Nincs kéznél traktor?** A szimulátor be van építve.

Bővebben: [Docs/INSTALLATION.md](Docs/INSTALLATION.md) (angolul).

## Mit tud

**Kormányzás**
- AB vonalak, ívek, kontúrok, körök a táblahatár mentén és felvett útvonalak.
- Hét kormányzási módszer: Pure Pursuit, Stanley, MPC, LQR, Hibrid, iLQR és Automatikus, amely magától választ.
  Az új járművek az Automatikussal indulnak.
- Menet közben behangolja a kormányzást, és megtanulja a dőlés nullpontját.
- Kikapcsolja magát, és megmondja, miért, ha elvész a GPS, a kormány nem követi a parancsot, vagy a traktor
  letér a forduló ívéről.

**Fordulók és akadályok**
- Automata fordulók. A térképen megjelölheted, hol kezdődjenek, és menet közben is eltolhatod őket.
- Magától kikerüli a megjelölt akadályokat.

**Munka**
- Legfeljebb 64 szakasz, amelyeket a már megművelt terület, a táblahatár és a forgó szerint kapcsol.
- Munkagépek az ekétől és a vetőgéptől a permetezőig és a kombájn vágóasztaláig, mindegyik saját modellel és saját
  mintával a talajon; az önjáró permetező maga viszi a szórókeretét.
- A munkagép szakaszait a saját, soros kábelen csatlakozó termináljával is kapcsolja, átadja neki a sebességet vagy a
  dózist, és a virtuális terminál ablakában mutatja, amit a terminál mond, meg hogy mennyi van még a tartályban, bármilyen munkagépnél: Rauch és Kuhn QUANTRON, Väderstad
  ControlStation, Bogballe CALIBRATOR, Hardi HC 5500/6500, Agromehanika AG-Tronik
  ([így csatlakoztasd](Docs/IMPLEMENT_TERMINAL.md), angolul). Valódi munkagépen még nem próbáltuk.
- Több munka egy táblán. A megművelt területet menet közben menti, és áramszünet után újra nyitva van a tábla és
  a munka.

**Képernyő**
- Az AgOpenGPS elrendezése vagy az AgOpenWeb sajátja, egyetlen gombbal. Nappali és éjszakai színek.
- Egy képernyő irányít, a többi figyel. A telefon is kaphat teljes hozzáférést.
- Magyarul, angolul és további 30 nyelven.

**Kapcsolatok**
- Az AgIO a program része: NTRIP, rádió, soros portok, UDP, valamint a modulok beállítása és firmware-e.
- Működik az AiO lapokkal. A firmware az [AOGConfigOMatic](https://github.com/trueAnonymous808/AOGConfigOMatic)
  tárolóban van.
- ISOBUS feladatvezérlő és Virtual Terminal a csomagban lévő
  [AOG-TaskControllerrel](https://github.com/AgOpenGPS-Official/AOG-TaskController).
- Táblákat, járműveket és munkagépeket másol pendrive-ra és vissza, és AgOpenGPS-mappából is átveszi őket.
  Tábla KML- és ISOXML-fájlból is jöhet.

A soros portokat, a firmware feltöltését, a rádiót és az ISOBUS-részeket valódi eszközzel még nem próbáltuk.

## Hibák és ötletek

Kérjük, [ennek a tárolónak a hibajegyei között](https://github.com/trueAnonymous808/AgOpenWeb/issues) jelezd őket,
bármilyen nyelven, ne a hivatalos AgOpenWebnél. Az űrlapot a program is kitöltheti helyetted: főmenü > Hibajelentés
állomány > Jelentés a GitHubon. Az az oldal nyilvános, a program által készített zip-fájlban pedig benne vannak a
tábláid és a helyzeted. Csak akkor csatold, ha nem bánod, hogy mások is látják.

## Fordítás forráskódból

A .NET 10 SDK-val:

```bash
dotnet run --project Platforms/AgOpenWeb.Desktop -p:DesktopOnly=true
dotnet test Tests/AgOpenWeb.Services.Tests -p:DesktopOnly=true   # a Tests minden mappája külön tesztsor
```

A `DesktopOnly=true` kihagyja azt, ami csak Androidhoz és iOS-hez kell, és külön összetevőket igényelne. Azok a
projektek a hivatalos AgOpenWebből származnak, itt nem fordítjuk és nem teszteljük őket.

- **Háttérprogram:** .NET 10 és C#, minden rendszeren ugyanaz. **Képernyő:** HTML és JavaScript CanvasKittel, a rendszer
  saját webes nézetében vagy böngészőben.
- Angolul: [Docs/ARCHITECTURE.md](Docs/ARCHITECTURE.md): a felépítése. [BUILD.md](BUILD.md): az előkészületek
  rendszerenként. [CONTRIBUTING.md](CONTRIBUTING.md): a kód szabályai, a hivatalos csapattól.

## Köszönet és licenc

Köszönet az AgOpenWeb csapatának, Brian Tischlernek és mindenkinek, aki az AgOpenGPS mögött áll, valamint azoknak,
akiknek a javításait és észrevételeit a kiadások leírása megnevezi.

[Apache License 2.0](LICENSE.md). A `ThirdParty` mappában lévő részekre a saját licencük érvényes.
