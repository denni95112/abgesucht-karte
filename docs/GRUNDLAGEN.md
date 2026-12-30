# Grundlagen

Stand 26.12.2026. Drei Recherchen (Kameras, Erkennung, vorhandene Programme), jede von einer zweiten Stelle gegengeprüft, dazu eigene Messungen an rund 35 Flügen mit M30T und M4T. Die Flugdaten sind nicht Teil dieses Projekts.

## Wohin sieht die Kamera?
| | Ergebnis an echten Flügen |
|---|---|
| Richtung | Nase der Drohne. Gegen den Laser: M30T 0,5° daneben, M4T 0,0° (Mitte) |
| `yaw_deg` der Kamera | unbrauchbar, bis etwa 30° daneben, von Flug zu Flug anders |
| M30T geschwenkt | Sie kann ±90° zur Seite sehen. Weicht der Laser über 10° (und unter 100°) von der Nase ab, gilt der Laser, danach noch 60 s lang. Dann ist die Richtung unbekannt, bis er wieder misst. **Ohne Laser bemerkt niemand den Schwenk** (71 % der Flugzeit war vorher noch kein Laserwert da) |
| H20T, H20N, H30T | drehen frei. Ohne Lasermessung ist die Richtung unbekannt. Dann zählt nur der Kreis unter der Drohne, der bei jeder Richtung im Bild ist, also fast nur der Blick senkrecht nach unten |

Bildmitte am Boden gegen den Laser, Boden aus früheren Messungen:

| Neigung | M30T Mitte / 90 % | M4T Mitte / 90 % |
|---|---|---|
| steiler als 60° | 0,3 / 1 m | 0,1 / 2 m |
| 30 bis 60° | 0,6 / 24 m | 2 / 10 m |
| 10 bis 30° | 6 / 37 m (nur 66 Messungen) | 4 / 33 m |

Flache Blicke sind also ungenauer. Sie zählen wegen des Blickwinkels langsamer, aber nicht wenig: Ein Viertel (M30T) bis ein Drittel (M4T) der grünen Fläche in den echten Flügen kommt nur aus Blicken flacher als 30°. Gegen den Laser im selben Moment lag bei der M4T davon 1 % falsch. Für die M30T gibt es dafür zu wenige Messungen.

**Höhe über dem Boden:** Die Drohne meldet nur die Höhe über dem Startplatz. Liegt das Suchgebiet höher oder tiefer, wäre alles verschoben. Darum gilt der Reihe nach:
1. Wo der Laser in der Nähe gemessen hat, zählt seine Bodenhöhe. Werte, die nicht zu den Höhendaten passen, fallen weg. Kommen sie mehrmals gleich, ist die Höhe unklar, und nichts zählt.
2. Sonst rechnet das Programm Startplatz minus Boden aus den Höhendaten des LGLN. Den Start findet es auch, wenn die Drohne schon bis zu 45 Minuten vor der Suche in der Luft war. Höhe über dem Meer minus Höhe über dem Startplatz bleibt vom Start bis zur Landung gleich (in 35 echten Flügen bis auf 0,4 m). Ändert sich der Wert, ist es ein neuer Start. Ist der Startplatz unbekannt, zählt ohne Laser nur in flachem Gelände etwas.
3. Ohne beides (kein Suchgebiet, außerhalb Niedersachsens) gilt der Boden als so hoch wie der Startplatz. **In den Hügeln stimmt die Karte dann nicht**, an der Küste schon.

Gegenprobe an echten Höhendaten aus Harz, Heide und Küste mit einem unabhängigen Kameramodell (494 Flüge ohne Laser, Boden 50 m tiefer bis 50 m höher): 0,1 % des Grüns war nie im Bild. Vor dieser Rechnung waren es bei 30 m höherem Boden 40 %.

## Zoom
| Kamera | Zahl für das ganze Bild | Bemerkung |
|---|---|---|
| M30T Tageslicht | 1 | ganze Zahlen, darum rechnet das Programm mit einem halben mehr |
| M4T Tageslicht | 0,568 (180/317) | eigene Einheit: angezeigter Zoom = Zahl × 1,761 |
| M30T Wärmebild | 1 | **bleibt immer 1, auch wenn jemand vergrößert** |
| M4T Wärmebild | 2 | 2 ist das ganze Bild, nicht zweifach |

Zoom im Wärmebild ist nur ein Ausschnitt: Das Bild wird schmaler, zeigt aber nicht mehr. Im Tageslichtbild bringen nur die Linsen mehr (M30T 4,7- bis 16,9-fach, M4T 3- und 7-fach).

## Bildwinkel (Breite) und Bildpunkte
| | Tageslicht | Wärmebild |
|---|---|---|
| M30T | 71,5° | 45,8°, 640 Punkte |
| M4T, M4TD | 69,6° | 35,8°, 640 Punkte |
| M3T / M3TD | 71,5° / 69,6° | 45,8°, 640 Punkte |
| H20T | 70,5° | 31,8°, 640 Punkte |
| H20N | 66,2° | 35,5°, 640 Punkte |
| H30T | 69,7° | 35,5°, 1280 Punkte |

Beim Tageslicht zählen höchstens 1920 Punkte, mehr zeigt kein Controller. Bild 16:9, Wärmebild 5:4. Von jedem Rand zählen 5 % nicht, dort sieht niemand hin.

Quellen: Datenblätter und Handbücher auf [enterprise.dji.com](https://enterprise.dji.com), [Cloud API](https://developer.dji.com/doc/cloud-api-tutorial/en/api-reference/dock-to-cloud/mqtt/aircraft/m30-properties.html), für die Zoomzahlen eigene Messwerte.

## Wann gilt etwas als gesehen?
Jede Sekunde im Bild zählt mit einem Gewicht von 0 bis 1. Seht ihr Wärmebild und Tageslicht nebeneinander, zählt je Stelle das bessere der beiden:

**Gewicht = Bildpunkte × Blickwinkel**

| | nichts | voll | Herkunft |
|---|---|---|---|
| Wärmebild, Punkte über die Schulterbreite (0,5 m) | 2 (25 cm je Punkt) | 7 (7 cm je Punkt) | Rehkitzrettung 7 cm, norwegische Polizei 9 cm |
| Tageslicht | 5 (10 cm je Punkt) | 20 (2,5 cm je Punkt) | Erkennung fällt von 95 % bei 2,5 cm auf 14 % bei 6 cm |
| Blickwinkel über dem Boden | 10° | 60° | Gras und Gräben verdecken bei flachem Blick |

Die Zeit wirkt nach `P = 1 − exp(−t / 5 s)`. **Gut gesehen** ist ab 63 %, also nach 5 s mit dem besten Blick. „Streng“ verlangt 80 %, also 8 s. Die 5 s stammen aus Versuchen mit Personen, die bewegte Luftbilder absuchten (Mardell). Eine Wiederholung ergab 3 s, das Programm nimmt den vorsichtigen Wert.

Außerdem:
- Lücken über 6 s in den Messwerten zählen nicht, Schwenks über 40°/s auch nicht
- Zoomt jemand mit dem Tageslicht über 3-fach, zählt das Wärmebild daneben nur schwach. Fehlt der Zoomwert, gilt der letzte bekannte, ohne einen zählt es auch nur schwach
- Tageslicht zählt nur, wenn die Sonne höchstens 3° unter dem Horizont steht

**Felder und Lücken:** Eine Lücke steht ab 400 m² in der Liste, kleinere Stücke als Summe. Ein Feld heißt „gesehen“, wenn höchstens 5 % fehlen und keine Lücke aus der Liste hineinreicht. In UAV-BOS stehen die 40 größten gesehenen Flächen ab 400 m², vereinfacht auf 6 m, ohne Bäume und Gebäude. Was dort fehlt, sagt das Programm dazu.

**Gegenprobe:** Die norwegische Polizei sucht live mit Wärmebild aus 100 m, Kamera 75° nach unten, Bahnen alle 50 m, 2 bis 5 m/s. Mit der M4T bei 3 m/s ergibt das hier 100 % gut gesehen, bei 10 m/s nur 20 %.

## Bäume und Gebäude
Das LGLN gibt die Höhe der Oberfläche (DOM1, mit Bäumen und Dächern) und des Geländes (DGM1) frei heraus. Steht in einem Feld von 5 m an vier von neun Punkten etwas über 2 m Höhe, gilt es als „nicht zu beurteilen“, egal wie gut eine Kamera hinsah.

- Schaut die Kamera schräg, prüft das Programm die Sichtlinie: Was hinter einer Baumreihe, einem Haus oder Deich liegt, zählt aus dieser Richtung nicht. Bei 45° ist der Schatten so lang wie das Hindernis hoch
- Geladen wird je Quadratkilometer nur die Stufe mit 2 m, rund 2 MB. Das Ergebnis (einige 100 KB) bleibt gespeichert und reicht danach ohne Internet
- Dabei erfährt das LGLN, für welche Gegend jemand Höhendaten abruft, sonst nichts
- Es zählt der neueste Flug, oft einige Jahre alt und im Frühjahr ohne Laub. Neue Bäume fehlen, Büsche und Schilf unter 2 m auch
- Außerhalb Niedersachsens gibt es keine Daten, das steht dann dabei

## Was die Karte nicht kann
- **Niemand hat gemessen, wie viele Personen so gefunden werden.** Deshalb zeigt das Programm keine Wahrscheinlichkeit. Der Kontrast macht viel aus: warmer Boden am Nachmittag kostet beim Wärmebild leicht die Hälfte.
- **Schilf, Gräben, neue Bäume** kennt sie nicht, ebenso wenig geparkte Autos, Zäune und alles, was seit dem letzten Messflug entstanden ist. Unter geschlossenem Laub kommt weder Licht noch Wärme durch. In Norwegen fanden Drohnen im Offenen 93 %, im dichten Fichtenwald 73 %, jeweils nach vollständiger Suche.
- **Eine stehende Person** ist von oben nur so breit wie ihre Schultern. Mehrere Richtungen helfen, die Karte nennt ihre Zahl beim Antippen.
- **Wer sich bewegt**, kann in ein abgesuchtes Feld zurücklaufen. Darum steht die Zeit des letzten Blicks dabei.

## Quellen
- Morse, Engh, Goodrich 2010, [UAV Video Coverage Quality Maps](https://students.cs.byu.edu/~mike/mikeg/papers/MorseEnghGoodrichHRI2010.pdf): „Es war im Bild“ täuscht Gründlichkeit vor
- Norwegische Polizei, [White Paper Suchtechniken](https://www.politiet.no/globalassets/tall-og-fakta/droner-i-politiet/white-paper---norwegian-police-drone-search-techniques-in-sar-operations.pdf): Höhe, Kamerawinkel, Bahnabstand
- Büttner, Pinzer 2026, [Flughöhen für Wärmebild](https://arxiv.org/pdf/2612.32479)
- [SAVIOUR 2024](https://www.preprints.org/frontend/manuscript/ec34396c0debc9c7db78fb966fe18a63/download_pub): Feldversuch mit 28 Drohnenflügen
- Mardell, [Dissertation](https://spiral.imperial.ac.uk/handle/10044/1/24156): Zeit im Bild und Erkennen
- [Karst-Datensatz](https://www.mdpi.com/2504-446x/9/7/473): Tageslicht und Bodenauflösung
- Israel 2011, [Rehkitzsuche](https://isprs-archives.copernicus.org/articles/XXXVIII-1-C22/51/2011/isprsarchives-XXXVIII-1-C22-51-2011.pdf): Bewuchs und Blickwinkel
- Bayerische Jagdverbände, [Praxis der Rehkitzrettung](https://jagd-bayern.de/download/607/kitzcon-2026/152439/praktische_anwendung_der_rehkitzrettung_mit_hilfe_von_drohnen_kitzcon_bvcp.pdf): 7 cm je Bildpunkt
- IdF NRW, [Luftunterstützung](https://www.idf.nrw.de/rechtsvorschriften/eingebundene_dokumente/katastrophenschutz/fachinformation_luftunterstuetzung_in_nrw_v2.pdf): geschlossenes Laub
- brandwacht 4/2024, [Vermisste Personen](https://brandwacht.bayern.de/mam/archiv/beitraege_pdf/bw4_164-167_vermisstepersonen_04.pdf): „Schlecht gesucht ist nicht gesucht“
- DJI, [Matrice 4](https://enterprise.dji.com/matrice-4-series): beobachteter Bereich in Pilot 2
- LGLN, [Geländemodell](https://dgm.stac.lgln.niedersachsen.de/) und [Oberflächenmodell](https://dom.stac.lgln.niedersachsen.de/) (CC BY 4.0)
