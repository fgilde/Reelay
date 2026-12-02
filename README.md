# Reelay

Reelay liest abonnierte Telegram-Chats über das eigene Konto und legt für Filmlinks `.strm`-Dateien samt `movie.nfo` in einer Jellyfin-Bibliothek ab. Bedient wird es über eine kleine Blazor-Oberfläche (.NET 10).

## Rechtshinweis

Reelay ist nur für legale, frei verfügbare Inhalte gedacht. Abonniere ausschließlich Gruppen und Kanäle, deren Links du rechtmäßig nutzen darfst. Die Verantwortung für die abonnierten Inhalte liegt allein bei dir. Reelay lädt nichts herunter, sondern speichert nur Verweise (.strm) auf die geposteten Links.

## Funktionsweise

- Anmeldung mit dem eigenen Telegram-Konto (Login-Code in der Oberfläche).
- Chats werden per Häkchen abonniert; neue Posts live, ältere beim Abonnieren nachgeholt.
- Erkannt werden nur direkte Medien-Links (Content-Type/Endung).
- Titel und Jahr aus dem Post ergeben `Titel (Jahr)/Titel (Jahr).strm` plus `movie.nfo`. Ohne Jahr landet der Eintrag unter „prüfen“.
- Der Jellyfin-Scan wird entprellt ausgelöst.
- Einmal täglich werden die Links geprüft.

## Konfiguration (Env)

| Variable | Pflicht | Bedeutung |
|---|---|---|
| `REELAY_PASSWORD` | ja | Passwort der Oberfläche. Fehlt es, verweigert Reelay den Start |
| `REELAY_TG_API_ID`, `REELAY_TG_API_HASH` | nein | von my.telegram.org; auch unter Einstellungen eintragbar |
| `REELAY_LIBRARY` | nein (`/library`) | Zielordner für `.strm` |
| `REELAY_DATA` | nein (`/data`) | DB + Telegram-Sitzung |
| `REELAY_JELLYFIN_URL`, `REELAY_JELLYFIN_KEY` | nein | für den automatischen Scan |
| `REELAY_PUBLIC_URL` | nein | Adresse, unter der Jellyfin Reelay erreicht (z. B. `http://host:8080`). Nötig für Videodateien, die direkt in Telegram gepostet werden: Reelay streamt sie dann selbst unter `/stream/…`. Fehlt sie, werden solche Posts übersprungen |
| `TZ` | nein | z. B. `Europe/Berlin`, für lokale Zeiten in der Oberfläche |

Passwort, Telegram-API, Jellyfin und `REELAY_PUBLIC_URL` lassen sich auch unter **Einstellungen** ändern. Dort
gespeicherte Werte liegen in `/data/settings.json` und haben Vorrang vor den Umgebungsvariablen.

## Sicherheit

- Nur im LAN betreiben. Nie über Reverse-Proxy oder Cloudflare veröffentlichen.
- Die Telegram-Sitzung in `/data` ist Vollzugriff auf das Konto. `/data` entsprechend schützen.
- Das Passwort ist Pflicht.

## Lokal entwickeln

```
dotnet test
ASPNETCORE_ENVIRONMENT=Development REELAY_PASSWORD=x REELAY_TG_API_ID=1 REELAY_TG_API_HASH=x   REELAY_LIBRARY=$PWD/tmp/lib REELAY_DATA=$PWD/tmp/data dotnet run --project src/Reelay
```

`Development` ist nötig, weil statische Web-Assets nur dort aus dem Build-Output aufgelöst werden.
Ohne die `REELAY_*`-Variablen startet die App nicht. Absolute Pfade (`$PWD/…`) verwenden: relative
Pfade beziehen sich bei `dotnet run` auf `src/Reelay`, und die Defaults `/library` und `/data` liegen
unter Windows im Laufwerks-Root. Für echten Telegram-Zugriff eigene `api_id`/`api_hash` von my.telegram.org eintragen.

## Image

Fertiges Image (amd64 + arm64): `ghcr.io/fgilde/reelay:latest`, Versionen als `vX.Y.Z`.
Gebaut per GitHub Actions bei jedem Push auf `main` und bei Tags `v*`.

```
docker run -d -p 8080:8080   -e REELAY_PASSWORD=... -e REELAY_TG_API_ID=... -e REELAY_TG_API_HASH=...   -e TZ=Europe/Berlin   -v reelay-data:/data -v /pfad/zur/jellyfin/bibliothek/Telegram:/library   ghcr.io/fgilde/reelay:latest
```

- Container-Port `8080`.
- `/data` (DB, Telegram-Sitzung) und `/library` (Ziel der `.strm`) einbinden.
- Den Bibliotheksordner in Jellyfin einer Film-Bibliothek hinzufügen (Dashboard › Bibliotheken).
- Für den automatischen Scan `REELAY_JELLYFIN_URL` und einen API-Key aus Jellyfin (Dashboard › API-Schlüssel) setzen.

Lokal bauen: `dotnet publish src/Reelay -c Release -t:PublishContainer`.

## Lizenz

MIT, siehe [LICENSE](LICENSE).
