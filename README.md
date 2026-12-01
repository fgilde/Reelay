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
| `REELAY_TG_API_ID`, `REELAY_TG_API_HASH` | ja | von my.telegram.org |
| `REELAY_LIBRARY` | nein (`/library`) | Zielordner für `.strm` |
| `REELAY_DATA` | nein (`/data`) | DB + Telegram-Sitzung |
| `REELAY_JELLYFIN_URL`, `REELAY_JELLYFIN_KEY` | nein | für den automatischen Scan |
| `TZ` | nein | z. B. `Europe/Berlin`, für lokale Zeiten in der Oberfläche |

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

## Build und Deploy

```
dotnet publish src/Reelay -c Release -t:PublishContainer -p:ContainerImageTag=v1
docker save reelay:v1 | ssh <host> docker load
```

- Container-Port `8080`.
- Volumes `/library` (Ziel der `.strm`) und `/data` müssen eingebunden und für uid 1654 (Benutzer `app`) beschreibbar sein. Frisch angelegte Docker-Named-Volumes gehören root: einmal `chown 1654:1654` ausführen, sonst bricht der Start mit „Access to the path '/data' is denied“ ab.
- Zeitzone per `TZ` setzen (im Basisimage vorhanden).

AspireUI-Beispiel (Platzhalter ersetzen, Secrets aus dem Vault holen, nie ins Repo):

```csharp
var reelay = builder.AddContainer("reelay", "reelay", "v1");
reelay.WithHttpEndpoint(port: <host-port>, targetPort: 8080);
reelay.WithBindMount("<host-pfad>/Telegram", "/library");
reelay.WithBindMount("<host-pfad>/reelay-data", "/data");
reelay.WithEnvironment("REELAY_PASSWORD", "<aus Vault>");
reelay.WithEnvironment("REELAY_TG_API_ID", "<aus Vault>");
reelay.WithEnvironment("REELAY_TG_API_HASH", "<aus Vault>");
reelay.WithEnvironment("REELAY_JELLYFIN_URL", "http://<jellyfin-host>:<port>");
reelay.WithEnvironment("REELAY_JELLYFIN_KEY", "<Jellyfin-API-Key>");
reelay.WithEnvironment("TZ", "Europe/Berlin");
```

Den Bibliotheksordner (z. B. `/vod/Telegram` aus Sicht von Jellyfin) zur Jellyfin-Bibliothek „Filme“ hinzufügen:

```
POST http://<jellyfin-host>:<port>/Library/VirtualFolders/Paths?refreshLibrary=false
Authorization: MediaBrowser Token="<Jellyfin-API-Key>"
{"Name":"Filme","PathInfo":{"Path":"/vod/Telegram"}}
```

Erwartet: `204`; `GET /Library/VirtualFolders` listet den Pfad unter „Filme“.
