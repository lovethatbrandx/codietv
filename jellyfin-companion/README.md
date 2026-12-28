# CodieTV

A Jellyfin plugin that makes a CODE27 device (a "Codie") watch movies with you: while a movie or episode
plays, the plugin sends the device a frame from the media file plus recent subtitle context, and the Codie
reacts, comments, and answers questions about what you're watching — in its own voice, through its own
device-side chat, with a small recall tool catalog served over the device's executor WebSocket.

## Current state

**Waves 1–3 are shipped and tested**: the device client (`Codie.Code27`), frame + subtitle capture
(`Codie.Companion.Capture`), the reaction engine (`Codie.Companion.Reactions`), the BringUp device
harness, the standalone config-ui, and the Jellyfin plugin glue (`Jellyfin.Plugin.CodieCompanion`:
the §11 controller, pairing + firmware gates, the playback coordinator, the tool-integration host,
the conversation-context feed, and memory cards) — through review cycles, slop/cleanup cycles,
and two BIGHEAD user-test bounce loops (**SHIP** on round 2 for config-ui;
**SHIP** on round 3 for Wave 3). `dotnet test` → **608/608 green**
(Reactions 114 · Code27 156 · Capture 111 · BringUp 23 · Plugin 204), build 0W/0E.
**Not yet run**: the hardware probe on a real device (Q1/Q2/Q3 in [`../STRUCTURE.md`](../STRUCTURE.md) §6)
— the remaining verification.

## Layout

| Path | What |
|---|---|
| `src/Codie.Code27/` | CODE27 device client: signing, pairing, chat turns, tool catalog + executor WS, memory cards, context feed |
| `src/Codie.Companion.Capture/` | ffmpeg frame extraction (quality ladder to the 1 MiB cap) + subtitle window parsing |
| `src/Codie.Companion.Reactions/` | reaction engine: cadence, filters, prompt builder, rolling watch-log |
| `src/Jellyfin.Plugin.CodieCompanion/` | the Jellyfin plugin — composition root + Jellyfin-facing glue (Wave 3) |
| `config-ui/` | the config page: vanilla JS/CSS, no build step — see its [README](config-ui/README.md) |
| `tools/Codie.BringUp/` | device bring-up CLI (`pair`, `sys`, `turn`, `imageturn`, `probe`, `catalog`, `wsdial`) |
| `tests/` | 5 test suites: Code27 (156), Capture (111), Reactions (114), BringUp (23), plugin (204) |
| `docs/` | specs (config page, Wave 3), install runbook, bring-up guide, platform notes, review history |

## Build & test

```powershell
dotnet build Codie.Companion.sln    # 0 warnings / 0 errors
dotnet test  Codie.Companion.sln    # 608 passed
.\pack.ps1                          # release artifact: build → test → stage → GUID-verify →
                                    # pack → verify → dist\CodieCompanion-0.2.1.0.zip
```

Run `.\pack.ps1` **before installing** — it is the release gate, and a red run leaves **no**
zip, never a stale one. Two known timing tests (`FrameExtractorTests.cs:413`,
`ToolIntegrationHostTests.cs:64`) can flake on a loaded machine — isolated reruns are green, so
re-run pack rather than installing from an older artifact. Full runbook:
[`docs/WAVE3-SPIKE.md`](docs/WAVE3-SPIKE.md) ("The artifact").

## Demo the config UI

No build step — open `config-ui/index.html?dev=1` (mock backend + dev state-preview panel), or serve the
folder (`python -m http.server 8741`). Full run instructions, the state tour, and the spec gap log live in
[`config-ui/README.md`](config-ui/README.md).

## Docs index

| Question | Doc |
|---|---|
| What must the product do? | [`../STRUCTURE.md`](../STRUCTURE.md) — requirements (F-items), open questions (Q-table), layout |
| What must Wave 3 build, and how? | [`docs/WAVE3-SPEC.md`](docs/WAVE3-SPEC.md) — the settled build contract (status-code convention, Q18, pinned concurrency edges) |
| How do I pack and install the plugin? | [`docs/WAVE3-SPIKE.md`](docs/WAVE3-SPIKE.md) — day-0 runbook: `pack.ps1` → install → pair → first reaction |
| How do I run the CodieTV Plex host? | [`docs/PLEX-GUIDE.md`](docs/PLEX-GUIDE.md) — install, config file, config page, pairing, known limitations |
| How does the config page behave? | [`docs/CONFIG-UI-SPEC.md`](docs/CONFIG-UI-SPEC.md) — states, copy table (§8), page↔server contract (§11) |
| How do I talk to a real device? | [`docs/BRINGUP.md`](docs/BRINGUP.md) — harness commands, exit codes, Q1/Q2 verdicts |
| Jellyfin 10.10 integration facts? | [`docs/PLATFORM-NOTES.md`](docs/PLATFORM-NOTES.md) — verified against Jellyfin `release-10.10.z` |
| What did reviewers find? | `docs/REVIEW-*.md` — history: wave 1/2 ([`REVIEW-WAVE1`](docs/REVIEW-WAVE1.md), [`REVIEW-WAVE2`](docs/REVIEW-WAVE2.md)), Wave 3 build review ([`REVIEW-WAVE3`](docs/REVIEW-WAVE3.md)), independent review ([`REVIEW-LAURIE`](docs/REVIEW-LAURIE.md)), slop ([`REVIEW-SLOP`](docs/REVIEW-SLOP.md), [`REVIEW-SLOP-W3`](docs/REVIEW-SLOP-W3.md)) |
| What did the user tests verdicts say? | config-ui: [`R1`](docs/REVIEW-USERTEST-R1.md) DON'T SHIP → [`R2`](docs/REVIEW-USERTEST-R2.md) **SHIP** · Wave 3: [`W3`](docs/REVIEW-USERTEST-W3.md) DON'T SHIP → [`W3-R2`](docs/REVIEW-USERTEST-W3-R2.md) DON'T SHIP → [`W3-R3`](docs/REVIEW-USERTEST-W3-R3.md) **SHIP** |
| How do I run the config-ui demo? | [`config-ui/README.md`](config-ui/README.md) — run instructions, states tour, gap log 1–30 |
