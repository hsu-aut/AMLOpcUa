# AMLOpcUa: Kurzanleitung

AMLOpcUa ist ein Plugin für den AutomationML Editor. Es holt OPC-UA-Modelle als
AutomationML-Bibliotheken ins Dokument, legt Instanzen ihrer Typen an und
prüft sie, verbindet das Dokument mit laufenden OPC-UA-Servern, stellt das
Dokument selbst als Server bereit und schreibt es als NodeSet zurück. Diese
Seite zeigt die häufigsten Wege. Alles Weitere steht im
[Handbuch](manual.md) (englisch).

Neu bei OPC UA? Lies [OPC UA for AutomationML users](opcua-for-aml-users.md).
Neu bei AutomationML? Lies [AutomationML for OPC UA developers](aml-for-opcua-developers.md).

## Installieren

1. Schließe alle anderen Fenster des AutomationML Editors (Version 6.4 oder
   neuer).
2. Öffne **PlugIns** › **PlugIn Manager**, wähle die Quelle
   **PublicSource**, markiere **AMLOpcUa** und installiere es.
3. Starte den Editor neu und schalte das Plugin einmal ein: **PlugIns** ›
   **AMLOpcUa** › **Activate**.

Das Plugin spricht Deutsch, wenn Windows Deutsch spricht. Umstellen geht über
**Einstellungen ▾** › **Sprache**. Es braucht Dokumente in CAEX 3.0; von
einem CAEX-2.15-Dokument speichert **CAEX-3.0-Kopie speichern…** eine Kopie.

## Nur zeigen, was du brauchst

**Funktionen** unten in der Statusleiste blendet Gruppen von Befehlen ein
oder aus. **Einfach** zeigt nur Verbinden, Binden, Live-Werte und
Beobachten, **Alle** zeigt alles. Jeder Haken wirkt sofort, das Plugin merkt
sich die Wahl. Braucht eine Lektion etwas Ausgeblendetes, fragt sie, ob sie
es einschalten darf.

## Erst das Tutorial

**Tutorial** unten rechts in der Statusleiste öffnet sechs kurze Lektionen.
Jeder Schritt rahmt den Knopf ein, um den es geht, und hakt sich selbst ab,
sobald er erledigt ist. Nimm dafür ein neues, leeres Dokument und speichere
es vor dem ersten Import; der erste Schritt bietet dafür auch
**Übungsdokument speichern…** an.

1. Modelle ins Dokument: DI importieren, ansehen, einen Typ zeichnen.
2. Instanzen und Prüfen.
3. Die Übungsanlage: die MPS 500 als Server starten, verbinden, ihre
   Stationen übernehmen, Werte live verfolgen.
4. Eigene Elemente binden: ein Element deines Modells an eine Variable der
   Anlage binden und den Wert lesen.
5. Dein Dokument als Server.
6. Ein eigenes Modell im Modeler.

Jedes **?** im Plugin erklärt den Teil daneben in wenigen Sätzen, mit
Begriffen zum Anklicken und Verweisen auf Lektion und Handbuch.
**Anleitung** in der Statusleiste öffnet diese Seite.

## Ein OPC-UA-Modell ins Dokument holen

- **Companion Specs…** listet alle veröffentlichten Companion Specifications
  der OPC Foundation, ohne Konto. Suche nach dem Namen oder dem Kürzel:
  "Device Integration" oder "DI", "Machinery", "Robotics". Dann
  **Herunterladen und importieren**.
- **NodeSet importieren…** nimmt eine NodeSet-Datei von der Platte. Fehlen
  Modelle, die sie braucht, bietet das Plugin an, sie zu holen.

Jeder Namespace wird zu bis zu vier Bibliotheken: `ATL_`, `ICL_`, `RCL_` und
`SUC_`, je nachdem, welche Arten von Knoten er festlegt.
Ein zweiter Import desselben Namespace aktualisiert sie.

## Eine Instanz anlegen und prüfen

1. **Neue Instanz…**, Typ suchen, Namen geben, **Anlegen**. Alle
   Mandatory-Kindelemente entstehen mit, Optionale nur angehakt.
2. **Prüfen** vergleicht jede Instanz mit ihrem Typ. Ein Doppelklick auf
   einen Befund wählt das Element im Editor.

Für ein Gerät taugt DI allein nicht: DeviceType und ComponentType sind
abstrakt, und die Prüfung meldet eine Instanz davon als Fehler UA002. Nimm
den konkreten Typ einer Companion Specification für deine Geräteart, etwa
MotionDeviceType aus Robotics, oder leite im Modeler einen eigenen Typ von
DeviceType ab.

## Werte einer SPS ins vorhandene Anlagenmodell

1. Lege jeden Wert als eigenes Element an, nicht als Attribut: zum Beispiel
   ein InternalElement `Drehzahl` unter `Motor1`. Eine OPC-UA-Variable ist
   ein Knoten, und das Plugin bindet Elemente.
2. Reiter **Server**: Endpunkt eintragen, etwa `opc.tcp://sps:4840`,
   **Verbinden**, das Zertifikat des Servers prüfen und ihm vertrauen.
3. Im Adressraum die Variable wählen, **An Element binden…**, dein Element
   wählen. Das Element bekommt die Attribute NodeId und Value. Jeder Wert
   braucht einen eigenen Dialog; viele auf einmal bindet das Plugin nicht.
   Die Statuszeile zeigt danach den Wert der Anlage neben dem des Modells,
   und der Knoten trägt im Adressraum eine Kette. Ein Rechtsklick auf ihn
   löst die Bindung wieder.
4. **Werte ins Dokument lesen** liest einmal, **Dokumentwerte live halten**
   folgt jeder Änderung. Strg+S speichert. **Verlauf…** im Rechtsklickmenü
   einer Variable zeigt, welche Werte der Server von ihr aufbewahrt hat. In die andere Richtung schreibt
   **Modellwerte auf die Anlage schreiben…** die Werte des Modells auf die
   Anlage, nach einer Tabelle, die beide nebeneinander zeigt, und einer
   Rückfrage; **Stoppen** hält zwischen zwei Werten an. Jeder geschriebene
   Wert steht im Schreibprotokoll (**Einstellungen ▾ › Schreibprotokoll öffnen**).
5. Viele Bindungen auf einmal: **Bindungen aus Signalliste…** (Mehr ▾) liest
   eine Excel-Tabelle oder CSV beliebigen Aufbaus. Du wählst die Spalte für
   das Element und die für die Variable (NodeId, Pfad oder Name); jede Zeile
   sagt, was sie gefunden hat. **Bindungen als Tabelle speichern…** schreibt
   alle Bindungen als Tabelle, die so auch wieder eingelesen wird.
6. **Bindungen prüfen** (Mehr ▾) zeigt alle gebundenen Werte in der Liste
   **Bindungen**. Löse an der Anlage ein Signal aus: Die Zeile, deren Wert
   sich ändert, leuchtet auf und rutscht nach oben. Das Häkchen setzt du
   selbst, ein Klick auf die Zeile wählt das Element im Editor.

Die Bindungen gelten für den Server, an den du gebunden hast: Die NodeId
nennt ihn in `ServerInstanceUri`, und Elemente eines anderen Servers lässt
das Lesen aus. In einer **Kopie ohne Serveradressen…** nennen sie keinen
Server mehr und werden vom gerade verbundenen Server gelesen, sofern er
dieselben Knoten hat.

**Ins Dokument übernehmen** ist der andere Weg: Es legt eine Kopie der
angehakten Knoten in der Hierarchie aus **Knoten in** an und lässt dein Modell
unverändert. Namen werden dabei nie verglichen, nur NodeIds.

Lässt die SPS nur bekannte Clients zu, braucht ihr Administrator das
Zertifikat des Plugins:
`%LOCALAPPDATA%\AMLOpcUa\pki\own\certs\AMLOpcUa [<Fingerabdruck>].der`.

Keine Anlage zur Hand? **Übungsanlage** startet die MPS 500 mit simulierten
Werten auf diesem Rechner.

## Alarme

- Unter dem Adressraum zeigt der Reiter **Ereignisse** die Ereignisse und
  Alarme des verbundenen Servers, jede Änderung als eigene Zeile, die neueste
  oben. **Nur offene Alarme** zeigt jeden Alarm einmal, solange er aktiv oder
  nicht quittiert ist.
- **Quittieren…** quittiert den gewählten Alarm nach Rückfrage, mit einem
  Kommentar, wenn du einen gibst. Die Steuerung erhält die Quittierung sofort.
- **Ereignisse speichern…** legt die Liste als CSV-Datei ab oder als Anhang an
  ein Element. Bei einem .amlx bietet der Editor beim Speichern an, die Datei
  in den Container aufzunehmen; lass sie dort angehakt.
- **Alarm anlegen…** neben **Neue Instanz…** legt für den im Editor gewählten
  Wert einen Alarm nach OPC UA Teil 9 an: Grenzwert oben oder unten bei einer
  Zahl, Zustand bei true/false. Der Dokumentserver löst ihn aus.
- Die Übungsanlage hat vier feste Alarme, etwa "Bohrspindel überlastet".

## Das Dokument als Server, das Dokument weitergeben

- **Bereitstellen** macht die InstanceHierarchies des Dokuments zu einem
  OPC-UA-Server, nur lesbar, standardmäßig nur für diesen Rechner
  (`opc.tcp://127.0.0.1:48400/AMLOpcUa`). **Werte simulieren** lässt die Werte
  schwanken wie in einer laufenden Anlage. Mit **im Netzwerk** erreichen ihn
  andere Rechner; einen abgewiesenen Client lässt du unter **Clients…** zu.
- **Kopie ohne Serveradressen…** speichert eine Kopie ohne Endpunkte und
  Server-URIs, zum Weitergeben. Das Protokoll nennt jede Stelle, an der noch
  ein Rechnername steht.
- **NodeSet exportieren…** schreibt das Dokument als NodeSet, oder ein
  importiertes Modell so zurück, wie es war.
- **UAFX-Descriptor ▾ › Als UAFX-Descriptor speichern…** packt das Dokument
  mit Manifest, deinen Anhängen und deiner Signatur in einen AML-Container
  nach OPC 10000-83. **UAFX-Descriptor prüfen…** prüft einen erhaltenen:
  Manifest, Dateien und jede Signatur mit ihrem Zertifikat. Bevor du einem
  Unterzeichner vertraust, vergleiche seinen Fingerabdruck mit dem Absender.

## Wenn etwas nicht klappt

- **Strg+Z nimmt die Änderungen des Plugins nicht zurück.** Speichere vor
  größeren Schritten.
- **Protokoll** in der Statusleiste zeigt, was passiert ist; es zählt
  Warnungen, die du noch nicht gesehen hast.
- Ein Knopf ist grau: Meist fehlt ein Dokument in CAEX 3.0, eine Verbindung
  zum Server oder eine Auswahl im Adressraum, oder das Plugin arbeitet noch
  (der Fortschrittsbalken läuft).
- Weitere Fälle stehen im Handbuch unter
  [Troubleshooting](manual.md#troubleshooting).
