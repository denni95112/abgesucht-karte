# Änderungen

## 0.2.0-beta.1 (30.12.2026)

Erste Version auf GitHub, als Beta zum Erproben mit mehreren Einheiten.

### Neu

- **Updates:** Unter „Einstellungen“ steht, ob es eine neue Version gibt. Installiert wird nur auf Klick, und nicht, solange eine Suche läuft. Vorher werden die Daten gesichert, und startet die neue Version nicht, läuft die vorige weiter
- Installieren mit [drohnen-programme](https://github.com/denni95112/drohnen-programme): alle vier Programme zur Auswahl
- Pakete auch für gewöhnliche Linux-Rechner (x64)
- „Über die App“ mit Autor, Kontakt und Lizenz, und dieses Changelog im Programm

## 0.1.0 (26.12.2026)

Erste Version. **Erprobung: Die Karte zeigt, was im Bild war, nicht ob dort jemand ist.**

### Neu

- Suchgebiet auf der Karte antippen oder eine Fläche aus einer UAV-BOS-Mission übernehmen, das Programm teilt es in Felder (A1 liegt im Nordwesten)
- Holt für alle eigenen Drohnen lückenlos, was sie seit Beginn der Suche gesehen haben, auch rückwirkend und nach einem Ausfall der Verbindung
- Drei Stufen: gut gesehen, nur schwach, noch offen. Es zählen Abstand, Blickwinkel, Zoom und Zeit im Bild. Unbekanntes zählt als nicht gesehen
- Bäume und Gebäude aus den Höhendaten des LGLN: Dort kann keine Kamera etwas beurteilen, darum sind sie schraffiert und nie grün. Auch der verdeckte Boden dahinter zählt bei schrägem Blick nicht (nur Niedersachsen, einmal laden, dann ohne Internet)
- Höhe über dem Boden aus Laser und Höhendaten, damit die Karte auch am Deich und in den Hügeln stimmt
- Lücken ab 400 m², die größte zuerst, mit den Feldern, in denen sie liegen
- Hinweis je Drohne, warum sie gerade nicht gut zählt: zu schnell, zu flach, zu weit weg, zu dunkel
- Auf die Karte tippen: Wer hat hier hingesehen, wie oft und wann zuletzt?
- Felder von Hand abhaken, mit Notiz, zum Beispiel für einen Trupp zu Fuß. Das bleibt, auch wenn ihr Gebiet oder Feldgröße ändert
- Felder und gesehene Flächen auf Klick in eine UAV-BOS-Mission übertragen, auf einer eigenen Ebene, laufend erneuert. Am Ende bleiben sie als Ergebnis stehen oder verschwinden
- Als KML speichern
- Vorführung mit erfundenen Drohnen

Kameras: M30T und M4T an echten Flügen geprüft. M4TD, M3T, M3TD, H20T, H20N und H30T nur nach Datenblatt, das Programm sagt es dazu.

Noch nicht geprüft: ein echter Einsatz, das Zeichnen im echten UAV-BOS, der Betrieb auf einem echten Raspberry Pi und Windows-PC. Schilf, Gräben und neue Bäume kennt das Programm nicht.
