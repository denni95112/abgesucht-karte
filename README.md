# Abgesucht-Karte

Was haben die Kameras der Drohnen wirklich gesehen, und wo ist noch eine Lücke? Das Programm rechnet aus Position, Blickrichtung und Zoom aller Drohnen mit, welcher Boden im Bild war und wie gut.

**Beta, in Erprobung.** Kamera und Blickrichtung sind an echten Flügen einer M30T und einer M4T geprüft. In einem Einsatz war das Programm noch nicht.

1. Suchgebiet auf der Karte antippen oder aus UAV-BOS übernehmen, Beginn wählen, starten
2. Die Karte färbt sich von selbst: grün gut gesehen, gestreift nur schwach, orange noch offen, grau schraffiert Bäume und Gebäude
3. Die größten Lücken stehen oben, ein Tipp zeigt sie auf der Karte
4. Felder, die ein Trupp zu Fuß oder ein Hund abgesucht hat, hakt ihr von Hand ab
5. Auf Klick stehen Felder und gesehene Flächen in einer Mission in UAV-BOS

- [Grundlagen: Kameras, Zahlen, Quellen](docs/GRUNDLAGEN.md)

> **Im Bild heißt nicht gefunden.** Im Schilf, in Gräben, unter Bäumen und in Gebäuden sieht keine Kamera etwas. Wer sich bewegt, kann in ein abgesuchtes Feld zurücklaufen. Ob ein Gebiet als abgesucht gilt, entscheidet die Einsatzleitung.

## Installieren
Am einfachsten mit [drohnen-programme](https://github.com/denni95112/drohnen-programme): Dort wählst du aus, welche der vier Programme auf dem Rechner laufen sollen. Es richtet sie als Dienst ein und kümmert sich um Updates.

Von Hand geht es auch: Paket unter „Releases“ laden, entpacken, `LIESMICH.txt` lesen. Danach im Browser `http://<Rechner>:5100` öffnen, ein Passwort festlegen und unter „Einstellungen“ Adresse und Key von UAV-BOS eintragen.

## Ausprobieren
Vorführung mit erfundenen Drohnen: `dotnet run --project src/SeenMap.Server -- --demo`, vorher einmal `npm ci && npm run build` in `web/`. Ein Tag wie `0.2.0-beta.1` baut auf GitHub die Pakete.

## Aufbau
| Ordner | Inhalt |
|---|---|
| `src/SeenMap.Core` | Kameras, Blickfeld, Gütemaß, Raster, Felder und Lücken. Ohne Server nutzbar |
| `src/SeenMap.Server` | Server, Schnittstelle, Verbindung zu UAV-BOS |
| `web/` | Seiten in Vue 3 |
| `tests/` | `dotnet test`, Oberfläche mit `node tests/ui/ui.js` |

Karte: © OpenStreetMap-Mitwirkende. Höhendaten: LGLN, [CC BY 4.0](https://creativecommons.org/licenses/by/4.0/deed.de), daraus berechnet.

## Die anderen Programme
- [Drohnen Flugzeit Kalkulation](https://github.com/denni95112/drohnen-flugzeit-kalkulation): Wann muss die Drohne umkehren? Akku, Wind und Umkehrgrenze live auf der Karte
- [Gewässer-Drift](https://github.com/denni95112/gewaesser-drift): Wo treibt eine Person oder ein Gegenstand? Kanäle, Tideems, Dollard und Emsmündung
- [Land-Suche](https://github.com/denni95112/land-suche): Wo wird eine vermisste Person an Land zuerst gesucht, und welche Busse und Bahnen kann sie genommen haben?

## Lizenz
[MIT](LICENSE). Fremde Bestandteile stehen in [LIZENZEN.txt](packaging/LIZENZEN.txt), Datenquellen weiter oben.
