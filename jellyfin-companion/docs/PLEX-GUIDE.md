# CodieTV for Plex — Setup Guide

The CodieTV Plex host (`Codie.Companion.PlexHost`) gives a Plex Media Server the same
watch→react experience as the Jellyfin plugin: while a movie or episode plays, the host sends
the Codie a frame from the media file plus recent subtitle context, and the Codie reacts and
comments in its own voice. It is a **standalone console host** — Plex has no in-process plugin
API — and it serves the identical config page, pairing flow, gates, schedule, TestReaction
diagnostic, recall tools, memory cards, context feed, and tool integrations as the Jellyfin
plugin, all from the same shared core.

The host polls `GET http://<plex>:32400/status/sessions` every 1–2 seconds (default
**1500 ms**, tunable via `plex.pollIntervalMs`) to see what is playing.

Architecture detail lives in [`PLEX-ARCHITECTURE.md`](PLEX-ARCHITECTURE.md); this guide is the
runbook.

## Requirements

- **.NET 8 ASP.NET Core runtime** on the host machine (the publish zips are
  framework-dependent — not self-contained).
- **ffmpeg** (or jellyfin-ffmpeg) findable on the host machine — set `FFmpegPathOverride` in
  the config page if it is not on `PATH`.
- The host must run **where your media files are readable** — frames are extracted from the
  file on disk. In practice: the machine running Plex Media Server.

## Install

1. Build the release artifacts with `.\pack.ps1` (the fail-closed release gate). Alongside the
   plugin zip it produces:
   - `dist\CodieTV-PlexHost-<version>-win-x64.zip`
   - `dist\CodieTV-PlexHost-<version>-linux-x64.zip`
2. Unzip the zip for your platform on the host machine. Each zip contains a single root
   folder, `CodieTV-PlexHost-<rid>\`.
3. Run the host:
   - Windows: `CodieTV-PlexHost-win-x64\Codie.Companion.PlexHost.exe`
   - Linux: `CodieTV-PlexHost-linux-x64\Codie.Companion.PlexHost`

The host runs in the foreground (no service, no auto-start, no tray — the tray companion is a
separate roadmap item).

## Configuration

All settings live in **one config file**: `<dataDir>/config.json`.

| Platform | Data directory |
|---|---|
| Windows | `%LOCALAPPDATA%\CodieTV\` |
| Linux | `$XDG_DATA_HOME/CodieTV` or `~/.local/share/CodieTV` |

The file has two sections:

```json
{
  "codie": { …the same settings schema as the Jellyfin plugin's config… },
  "plex":  { "baseUrl": "http://…:32400", "token": "…",
             "httpPort": 5678, "pollIntervalMs": 1500 }
}
```

- **`plex` (host-only, edited in the file):**
  - `baseUrl` — your Plex server URL, e.g. `http://192.168.1.253:32400`.
  - `token` — the `X-Plex-Token` for your Plex account; the host sends it on every poll.
  - `httpPort` — the config-page port (default **5678**).
  - `pollIntervalMs` — session poll interval (default **1500**).
- **`codie` (the CodieTV settings):** edited through the config page — gates, schedule,
  cadence, filters, pairing, TestReaction, and the rest. A save from the config page replaces
  only the `codie` section; it can never wipe your Plex URL or token.

**The token stays on the host machine.** It lives only in `config.json` on that machine — never
in this repo, never in a test fixture, never in any committed file. Device credentials
(`local_secret`, `user_id`, `local_session_id`) are stored the same way, in the `codie` section.

The data directory also holds `subtitle-cache\` (extracted embedded subtitles).

## The config page

The host serves the CodieTV config page **on loopback only**:

```
http://127.0.0.1:5678/
```

- Same UI as the Jellyfin plugin's Dashboard config page — the same `config-ui` page, served
  by the host instead of Jellyfin.
- Port overridable with `plex.httpPort` in `config.json`.
- Loopback-only binding: the page and the token-bearing config routes are never reachable
  from the LAN. The host additionally rejects any request whose `Host`/`Origin` is not
  `127.0.0.1`/`localhost` (DNS-rebinding and CSRF protection). No login — loopback + Host +
  Origin checks are the auth.

## Pairing your Codie

Pairing is performed from the config page, exactly as on Jellyfin:

1. Open the config page → pairing panel → start pairing.
2. Read the **6-digit code** shown on the Codie's screen.
3. Enter the code on the config page and confirm. The default auth scope is **`permanent`**
   (a headless host cannot re-enter a pairing code every 12 hours).
4. The firmware floor (F18) is a hard gate: if the device firmware is too old, pairing does
   not complete and the status shows the "update your Codie" state.

Credentials persist in the `codie` section of `config.json` and survive host restarts.

**Unpair** (also on the config page) deletes the tool catalog and any managed memory cards
from the device — this is the device-side cleanup path for the Plex host (see limitation 2
below).

## Testing it works

The config page's **TestReaction** action sends one immediate diagnostic turn. On the Plex
host the no-playback diagnostic text is:

> Test message from your Plex server: reply with one short sentence confirming you received this.

Then start something in Plex — when a session appears in `/status/sessions` and its file is
readable on the host machine, Codie starts reacting on the configured cadence.

## Known limitations

All of the following are ratified, documented behavior — not bugs:

1. **Remote/transcode playback with no readable file path → Codie stays silent.** No frame, no
   reaction. Frames come from the media file on disk; sessions without a readable path on the
   host machine produce nothing.
2. **One companion host at a time per CODE27.** The turn lock, executor cycle ownership, and
   memory-card writes are all per-process — two companion processes against the same device at
   once interleave turns, evict each other's executor cycle, and race memory-card writes. Run
   the Jellyfin plugin *or* the Plex host against a given Codie, not both. Details:
   [`PLATFORM-NOTES.md`](PLATFORM-NOTES.md) §15.
3. **External subtitle parity break (vs. Jellyfin).** Sidecar files that do not follow
   Plex's usual `<base>.<lang>.<ext>` naming next to the video are omitted; embedded subtitle
   streams are omitted when stream-index data is absent. In the omitted cases reactions still
   work — they are frame-only, without subtitle context.
4. **The users gate lists only the owner account in v1.** Home/managed users come later; for
   now only the owning account is offered in the user gate.
5. **Poll failures are logged by the host only.** If the Plex server is unreachable, the host
   writes to its log — there is no status-page or config-page surfacing in v1.
6. **The language list shows English display names.**

## See also

- [`PLEX-ARCHITECTURE.md`](PLEX-ARCHITECTURE.md) — settled architecture for this host
- [`../STRUCTURE.md`](../STRUCTURE.md) — requirements, including F22 (CodieTV for Plex)
- [`WAVE3-SPIKE.md`](WAVE3-SPIKE.md) — the Jellyfin plugin install runbook
- [`PLATFORM-NOTES.md`](PLATFORM-NOTES.md) — platform facts, §15 cross-process limitation
