# FFXIV Mod Organizer

Verwaltet eine **gemeinsame** FFXIV-Mod-Bibliothek für mehrere Personen an verschiedenen
PCs. Die Mod-Ordner werden über Nextcloud (oder Syncthing o. Ä.) synchronisiert, die
Metadaten — Kategorien, Tags, Bewertungen, Kommentare — liegen in einer gemeinsamen
Postgres-Datenbank.

.NET 8 · WPF · Npgsql/Dapper · PostgreSQL (LISTEN/NOTIFY für den Live-Abgleich)

## Was es kann

- **Galerie** mit Vorschaubildern, virtualisiert (eine Bibliothek mit tausenden Mods
  materialisiert ~20 Kacheln, nicht alle)
- **Mehrbenutzer**: eine Bibliothek ist für alle dieselbe, aber jeder ordnet ihr den Ordner
  auf seinem eigenen PC zu — unterschiedliche Laufwerksbuchstaben sind der Normalfall
- **Live-Abgleich** über Postgres LISTEN/NOTIFY: Änderungen der anderen erscheinen sofort,
  inklusive Anzeige, wer gerade welchen Mod ansieht, und @Erwähnungen
- **Penumbra-Abgleich**: zeigt, welche Mods bei wem in welcher Collection aktiv sind
- Tags mit UND/ODER/NICHT-Filter, smarte Sammlungen, Bewertungen, Markdown-Kommentare
- **Duplikatsuche** über Namen und Dateihashes
- **Posen-Bibliotheken**: erkennt `.pose`-Dateien und beliebig tief verschachtelte Ordner
- Papierkorb mit Wiederherstellung, Aktivitätsverlauf, HTML-Export, Statistik

## Voraussetzungen

- Windows 10/11
- Ein PostgreSQL-Server (ab Version 13), den alle Benutzer erreichen. Fertige
  Docker-Einrichtung in [`deploy/postgres`](deploy/postgres), siehe unten.

Die App bringt die .NET-Laufzeit mit — es ist eine einzelne `.exe`, keine Installation.

## Server einrichten

Ein kleiner VPS oder ein Rechner, der ohnehin läuft (z. B. der Nextcloud-Server), reicht.
Port 5432 muss von den PCs der Benutzer erreichbar sein.

```bash
cd deploy/postgres
echo "POSTGRES_PASSWORD=<langes Admin-Passwort>" > .env
docker compose up -d
```

Beim ersten Start erzeugt der Container ein Zertifikat und lässt von außen nur
SSL-Verbindungen zu. Außerdem legt er die Rolle `mo_app` an, der die Tabellen gehören.

**Benutzer anlegen**, einmal pro Person:

```bash
docker exec -i mo-postgres psql -U postgres -d modorganizer -v ON_ERROR_STOP=1 \
    -v name=ely -v password='<passwort>' -v email='<email aus Supabase>' < add-user.sql
```

Die E-Mail verknüpft den neuen Login mit dem bisherigen Benutzer, damit Kommentare,
Ordner-Zuordnungen und der Penumbra-Stand bei derselben Person bleiben. Für jemand Neuen
`email=''`.

### Umzug von Supabase

Das Supabase-Projekt muss dafür laufen („Resume project“). Auf einem PC mit Docker:

```powershell
.\deploy\postgres\migrate-from-supabase.ps1 `
    -Source 'postgresql://postgres.<ref>:<db-passwort>@aws-0-<region>.pooler.supabase.com:5432/postgres' `
    -Target 'postgresql://postgres:<admin-passwort>@<server>:5432/modorganizer?sslmode=require'
```

`-Source` ist in Supabase unter **Connect → Session pooler** zu finden. Das Skript kopiert
die App-Tabellen, überspringt Supabase-eigene Reste (Policies, `auth`) und setzt die
Besitzrechte. Danach die Benutzer wie oben anlegen, **mit** ihrer Supabase-E-Mail.

## App einrichten

Beim ersten Start fragt die App nach dem Server und legt ihn hier ab:

```
%LOCALAPPDATA%\FFXIVModOrganizer\appsettings.json
```

```jsonc
{
  "Postgres": {
    "ConnectionString": "Host=<server>;Port=5432;Database=modorganizer;SSL Mode=Require"
  },
  "Update": {
    "Enabled": true,
    "Repository": "ElyFura/ModOrganizer"
  }
}
```

Benutzername und Passwort stehen **nicht** in der Datei: Die App fragt sie beim Start ab.
Mit „Angemeldet bleiben“ wird das Passwort verschlüsselt für das Windows-Konto gespeichert
(`token.dat`). Das Datenbankschema legt die App beim Start selbst an.

Wer aus einer alten Supabase-Konfiguration kommt: den Eintrag `ConnectionString` auf den
neuen Server ändern und `Username`/`Password` daraus entfernen. Der Abschnitt `Supabase`
wird ignoriert.

> Ein Connection-String **mit** Passwort überspringt die Anmeldung. Das ist für Admin- und
> Einzelplatzbetrieb gedacht. Die App meldet sich dann als genau diese Rolle an.

### Server in die exe einbetten

Damit niemand nach einem Update oder auf einem neuen PC die `appsettings.json` anfassen
muss, kann der Server beim Build in die exe wandern:

1. `src/ModOrganizer.App/appsettings.build.example.json` nach `appsettings.build.json`
   (gleicher Ordner) kopieren und den Server eintragen. Die Datei ist gitignored.
2. Bauen oder veröffentlichen wie gewohnt. Der Build meldet „Eingebettete Konfiguration“.

Beim Start gewinnen die eingebetteten Werte über die lokale Datei. Eine neue Version mit
neuem Server wird also ohne Zutun übernommen. Was die Build-Datei nicht nennt
(Benutzername, „Angemeldet bleiben“, Ansicht), bleibt lokal.

**Kein Passwort eintragen:** Die exe ist öffentlich herunterladbar. Der Build bricht ab,
sobald die Datei eines enthält.

Für Releases über GitHub Actions den Inhalt der Datei als Repository-Secret
`APPSETTINGS_BUILD_JSON` hinterlegen (**Settings → Secrets and variables → Actions**). Ohne
Secret entsteht eine exe ohne Vorgabe, die wie bisher nach dem Server fragt.

### Bibliothek einrichten

1. **Einstellungen → Bibliothek hinzufügen** und den Mod-Ordner wählen.
2. Beim zweiten Benutzer erscheint dieselbe Bibliothek, aber ohne Ordner. Einmal
   **„Alle auf einmal zuordnen…"** klicken und den eigenen Sync-Ordner wählen — die
   Zuordnung wird über den längsten passenden Pfad-Abschnitt gefunden.
3. **Verschachtelt** ankreuzen, wenn die Mods tiefer liegen als `Bibliothek/Kategorie/Mod`
   (typisch für Posen-Sammlungen: `Solo/NSFW/Sitzend/<Pose>`).

## Bauen

```bash
dotnet build ModOrganizer.sln
dotnet test src/ModOrganizer.Core.Tests/ModOrganizer.Core.Tests.csproj
dotnet publish src/ModOrganizer.App/ModOrganizer.App.csproj -c Release -o publish
```

Ergebnis ist eine einzelne, eigenständige `publish\ModOrganizer.App.exe` (~69 MB).

## Kommandozeile

`ModOrganizer.Cli` ist das Werkzeug für Diagnose und Wartung ohne Oberfläche:

| Befehl | Zweck |
| --- | --- |
| `scan <ordner> <verbindung>` | Bibliothek einlesen |
| `verify <verbindung>` | Migrationen anwenden, jede Abfrage messen, Integrität prüfen |
| `selftest <verbindung>` | Anlegen/Umbenennen/Löschen auf einer Wegwerf-Kategorie |
| `roots <verbindung>` | Bibliotheken, Zuordnungen je Benutzer, Penumbra-Stand |
| `roots <verbindung> --as <benutzer>` | Zeigt, was dieser Benutzer sähe |
| `missing <verbindung> [--purge]` | Mods, deren Ordner verschwunden ist |
| `scanmode <verbindung> <id> <fixed\|auto>` | Flaches oder verschachteltes Ordnermodell |
| `profile <verbindung> --as <benutzer> [--name <name>]` | Anzeigename |
| `penumbra <verbindung>` | Lokalen Penumbra-Stand ausgeben |
| `tag` / `untag` | Tags setzen und entfernen |

## Releases

Ein Tag `v<version>` baut über GitHub Actions die exe und hängt sie an ein Release. Die App
prüft beim Start, ob dort eine neuere Version liegt, und aktualisiert sich auf Wunsch
selbst.

Vor dem Tag `<Version>` in `src/ModOrganizer.App/ModOrganizer.App.csproj` hochzählen — der
Workflow bricht ab, wenn Tag und Version nicht zusammenpassen.

## Aufbau

```
src/ModOrganizer.Core    Datenbank, Scanner, Abfragen, Penumbra — testbar, ohne UI
src/ModOrganizer.App     WPF-Oberfläche
src/ModOrganizer.Cli     Diagnose- und Wartungsbefehle
src/ModOrganizer.Core.Tests
deploy/postgres          Docker-Compose, Rollen-Setup, Umzug von Supabase
```
