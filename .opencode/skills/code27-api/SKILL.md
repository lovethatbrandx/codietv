---
name: CODE27 Device API
description: Working with the CODE27 Codie device API — request signing (LocalHMAC), tool integrations and the executor WebSocket, media sessions, memory cards, pairing, firmware gates, catalog validation, executor lifecycle. Use when a task says "call the Codie device", "sign a device request", "register tools", "pair a device", "memory card", "media session", or "firmware gate", or when touching the device reference clients or the OpenAPI contracts.
---

# CODE27 Device API

## When to load

Load this whenever the task touches the CODE27 Codie device over its local network API:
signing requests, pairing, registering external tools, running the tool executor, media
sessions, memory cards, chat/TTS turns, or deciding what a firmware version supports.

Authoritative sources (every fact here traces to one of them — never invent API facts):

| Source | What it is |
| --- | --- |
| `../../../codie-openapi-en.json` | Device API contract, firmware 1.6.0 (121 routes) |
| `../../../local_api.py` | Canonical signing + pairing + chat/TTS client |
| `../../../external_tools.py` | Tool registration + executor WebSocket client |
| `../../../media_session.py` | Media session upload/control client (multipart signing variant) |
| `../../../AGENTS.md` | Hard rules + device facts learned from live hardware |
| `CodieGameBuddySource-0.1.21/codie_host/src/agentd/tools/catalog.mjs` | Device-side catalog validation rules |
| `codie_stream_play/**/docs/1.5.3/openapi.json` | OLD firmware contract (gitignored, on disk) — reference for what is 1.6.0-only |

Detail lives in [`references/`](references/): [`signing.md`](references/signing.md),
[`api-surface.md`](references/api-surface.md), [`gotchas.md`](references/gotchas.md).

## Hard rules

- **Device credentials never appear in this repo or in any doc/skill.** Secrets stay in the
  Jellyfin plugin config on the host machine. No `local_secret`, no tokens, no live config
  values (`../../../AGENTS.md`, "Hard rules").
- **No invented API facts.** If the sources disagree or are silent, say so explicitly.
- **Keep `ToolCatalog.Validate()` in sync with `catalog.mjs`** —
  `jellyfin-companion/src/Codie.Code27/Models/ToolIntegration.cs` mirrors the device's
  validation rules (`../../../AGENTS.md`, "Hard rules").

## Request signing (summary — do not re-implement from this)

Use `LocalAPI.headers()` in `../../../local_api.py` as the canonical implementation;
explain it, point at it, don't fork it. In one line: HMAC-SHA256 over
`METHOD|PATH|TIMESTAMP|NONCE|PAYLOAD_MODE|BODY_HASH|USER_ID`, keyed by the **UTF-8 bytes of
the raw `local_secret` string** (never hex-decoded), sent as `X-Local-*` headers. Two
variants exist (multipart body-hash `UNSIGNED-PAYLOAD`; WebSocket query-param transport) —
see [`references/signing.md`](references/signing.md).

## Load-bearing gotchas (full table: [`references/gotchas.md`](references/gotchas.md))

| # | Fact | Source |
| --- | --- | --- |
| 1 | The `capabilities` map in `GET /data/user/system` is a **feature-policy flag list** (`lab.*`, `admin.*`, …), NOT feature support. Never gate on keys like `retention` / `tool_integrations` — they exist there on no real device. | `AGENTS.md` |
| 2 | F18 firmware-floor probe = **unsigned** GET of `/v1/api/data/user/tool-integrations`: 401/403 ⇒ route present ⇒ floor MET; 404 + empty body ⇒ pre-1.6.0 ⇒ gated; anything else ⇒ inconclusive ⇒ **preserve the last PROVEN gate** (never stamp "ok" over unproven). | `AGENTS.md` |
| 3 | Route discriminator: unknown route ⇒ 404 empty body; real route unsigned ⇒ 401. | `AGENTS.md` |
| 4 | Memory-card `DELETE`/`GET /data/user/memory/cards/{cardId}` require `?characterId=`. Resolve the character FIRST. A wire failure during unpair must **KEEP** pairing (unreachable ≠ unresolvable — never silently leave cards on the device). | `AGENTS.md`, `codie-openapi-en.json` |
| 5 | Catalog PUT: every object schema declares `properties` + `additionalProperties: false`; empty tool list rejected; depth ≤6, ≤64 props, ≤8 KiB per schema; no unions/`$ref`/`pattern`; ≤16 tools. Enforced locally by `ToolCatalog.Validate()` — keep it in sync with `catalog.mjs`. | `catalog.mjs`, `codie-openapi-en.json`, `AGENTS.md` |
| 6 | Executor lifecycle is cycle-owned (cycleId + `LiveCycle` registry in `ToolIntegrationHost.cs`); unpair stops EVERY live cycle; zero-tools config idles as status `"disabled"` (never `"disconnected"`). | `AGENTS.md` |
| 7 | Timestamps are Unix seconds with 300 s tolerance; nonce is fresh per request, 1–128 chars, no pipe. | `codie-openapi-en.json` |
| 8 | HTTP 200 may mean read/save/command-enqueued and 202 means accepted — neither proves playback or rendering completion. Do not blindly retry writes. | `codie-openapi-en.json` (info) |

## Live environment (as of 2026-11-26)

- Device: `http://192.168.1.253:8081`, firmware 1.6.0 (latest).
- Live pairing needs a **human at the device** with a fresh 6-digit code.
- Device URL in clients is bare (`http://DEVICE_IP:8081`) — **no `/v1/api` suffix**; the
  `/v1/api` prefix is part of every route path (`../../../local_api.py` docstring).

### Firmware boundary (1.5.3 → 1.6.0)

The plugin-critical 1.6.0-only features are **tool integrations** (`/data/user/tool-integrations*`,
including the executor WebSocket) and **media sessions** (`/data/user/media/sessions*`), plus
AI provider profiles, render-library, character model control, device brightness/mode/screen,
music library/space/dance-mode. Full 38-route delta and per-group map:
[`references/api-surface.md`](references/api-surface.md). Probing rules for "does this device
have 1.6.0?" — never trust the capabilities map; use gotcha #2.

## Where things live

| Thing | Location |
| --- | --- |
| Canonical signing | `../../../local_api.py` → `LocalAPI.headers()`, `LocalAPI.request()`, `LocalAPI.websocket_url()` |
| Pairing flow | `../../../local_api.py` → `LocalAPI.pair()` |
| Tool registration + executor WS | `../../../external_tools.py` |
| Media sessions (incl. multipart signing) | `../../../media_session.py` |
| Device-side catalog validation | `CodieGameBuddySource-0.1.21/codie_host/src/agentd/tools/catalog.mjs` |
| Mirrored local validation (SYNC DUTY) | `jellyfin-companion/src/Codie.Code27/Models/ToolIntegration.cs` (`ToolCatalog.Validate()`, `ToolCatalogJson`) |
| Executor cycle-ownership / LiveCycle | `jellyfin-companion/src/Jellyfin.Plugin.CodieCompanion/Device/ToolIntegrationHost.cs` |
| 1.6.0 contract | `../../../codie-openapi-en.json` |
| 1.5.3 contract (old firmware reference) | `codie_stream_play/codie_stream_play/third_party/workshop_inner_sdk/docs/1.5.3/openapi.json` |
