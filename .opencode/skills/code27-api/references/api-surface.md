# API surface map (firmware 1.6.0)

Sources: `../../../codie-openapi-en.json` (121 paths, server base `/v1/api`),
`../../../codie-openapi-en.json` old contract
`codie_stream_play/codie_stream_play/third_party/workshop_inner_sdk/docs/1.5.3/openapi.json`
(83 paths), and the reference clients `../../../local_api.py`, `../../../external_tools.py`,
`../../../media_session.py` (which also document the WebSocket routes — those are **not**
in the OpenAPI `paths`, which covers HTTP only).

Conventions: route paths below are relative to `/v1/api` (the `servers` entry of the
contract). The **device URL** passed to clients is bare (`http://DEVICE_IP:8081`) — never
include `/v1/api` in it (`local_api.py` docstring). Envelope: `{"data": …}`;
signing: see [`signing.md`](signing.md).

## Route groups

| Group | Representative routes | Notes |
| --- | --- | --- |
| Auth / pairing | `GET /auth/bootstrap`, `POST /auth/pair/request`, `POST /auth/pair/confirm`, `POST /auth/pair/cancel`, `GET /auth/ping` | The three used by `LocalAPI.pair()` are **public** (unsigned); see below |
| Chat | `POST /data/user/chat/turns`, `GET …/turns/{turn_id}`, `POST …/turns/{turn_id}/cancel`, `POST …/turns/{turn_id}/input/complete`, `GET/DELETE /data/user/chat/history*` | Turn state polled to `completed`/`failed`/`cancelled` |
| TTS | `POST /data/user/tts/utterances`, `GET …/{utterance_id}`, `POST …/{utterance_id}/cancel`, `POST /data/user/tts_audition` | Async task pattern (`local_api.py`, `speak()`) |
| Tool integrations | `GET /data/user/tool-integrations`, `GET/PUT/DELETE /data/user/tool-integrations/{integration_id}` | 1.6.0-only. Registration + executor WS below |
| Media sessions | `GET /data/user/media/capabilities`, `GET/POST /data/user/media/sessions`, `GET/DELETE …/sessions/{session_id}`, `POST …/sessions/{session_id}/actions` | 1.6.0-only. Multipart upload below |
| Memory cards | `GET /data/user/memory/cards`, `GET/PUT/DELETE /data/user/memory/cards/{cardId}` | `?characterId=` requirement below |
| Device / state | `GET /data/user/device/state`, `GET/PUT /data/user/device/brightness`, `PUT /data/user/device/mode`, `GET/PUT /data/user/device/screen`, `GET /data/user/system`, `GET/PUT /data/user/slot` | `device/state` exposes `conversation_blocked` (checked before chat in `local_api.py`); `system` exposes the `capabilities` map — see gotchas before trusting it |
| Character | `GET/PUT /data/user/character`, `…/character/list`, `…/character/model*`, `…/character/outfit/*`, `…/character/reset*` | Model control routes are 1.6.0-only |
| Music / sound | `/data/user/music/*` (control, playback, source, upload, bluetooth, …), `POST /data/user/sound/control` | `music/library`, `music/space`, `music/dance-mode` are 1.6.0-only |
| Lights | `/data/user/light-projects/*`, `/data/user/light-master-switch` | |
| Clothing | `/data/user/cloth/*` (chunked upload jobs) | |
| Render library | `/data/user/render-library*` | Entire group is 1.6.0-only |
| AI config | `/data/user/ai/*` (provider-profiles, system-prompt, backend, capability-routes, …) | Entire group is 1.6.0-only except `ai-language` |
| PIM | `/data/user/diary/*`, `/data/user/memos/*`, `/data/user/alarm*` | |
| Voice clone | `/data/user/voice_clone/*` | `display_name`, `quota` are 1.6.0-only |
| Misc | `/data/user/proactive/config`, `/data/user/agent/results`, `/data/user/ability/group-keys` | `agent/results` is 1.6.0-only |
| Static resources | `/resources/system/*`, `/resources/user/*` | Unsigned asset GETs |

The table is condensed; the contract itself is the authority for request/response shapes.

## Pairing flow

`../../../local_api.py`, `LocalAPI.pair()` (all three steps `public=True`, i.e. unsigned):

```mermaid
sequenceDiagram
    participant C as Client
    participant D as Device
    C->>D: GET /v1/api/auth/bootstrap (public)
    D-->>C: data.user_id
    C->>D: POST /v1/api/auth/pair/request (public)
    D-->>C: data.challenge_id
    Note over C: human reads 6-digit code on the device
    C->>D: POST /v1/api/auth/pair/confirm (public)<br/>challenge_id, pairing_code, auth_scope
    D-->>C: data.local_secret, local_session_id,<br/>local_session_expires_at_ms, auth_scope
```

- `auth_scope` is `session` or `permanent` (`local_api.py` CLI).
- REST clients keep only `local_secret`, `local_session_id`,
  `local_session_expires_at_ms`, `auth_scope` + `user_id` from bootstrap — **ignore
  additional Agent Service fields** in the confirm response (`local_api.py` comment).
- `local_api.py` saves credentials to a file created exclusively with mode `0600`,
  never overwriting an existing file.
- **Live pairing needs a human at the device with a fresh 6-digit code** (`AGENTS.md`).

## Tool integrations (1.6.0-only)

HTTP: `GET /data/user/tool-integrations` (list), `GET/PUT/DELETE
/data/user/tool-integrations/{integration_id}` (`codie-openapi-en.json`;
`external_tools.py` uses `GET` to read the current `revision` before `PUT`).

`PUT` body (contract schema, `codie-openapi-en.json`):

| Field | Rule |
| --- | --- |
| `protocol_version` | const `"v1"` ("External-tool protocol version, currently v1 only") — but see the discrepancy note below |
| `expected_revision` | optimistic lock: `0` on create, current `GET` revision on update; re-read after conflict |
| `name`, `enabled` | string / boolean |
| `tools` | array, **max 16**, **must be non-empty** (`catalog.mjs` rejects empty) |

Per tool (`catalog.mjs`, contract schema): `name` `^[a-z][a-z0-9_]{0,23}$` (unique),
`version` `^[A-Za-z0-9_.-]{1,32}$`, `description` 1–512 chars, `parameters` and
`result_schema` are object-root schemas, `risk` ∈ `read|reversible|consequential`,
`idempotent` + `confirmation_required` booleans, `timeout_ms` 100–20000 (default 5000),
optional `completion` (only value: `async`).

Schema subset (`catalog.mjs` `checkSchemaShape`, contract `parameters`/`result_schema`
descriptions): every object declares `properties` **and** `additionalProperties: false`;
every array declares `items`; `required` lists distinct names that exist in `properties`
(null refused with 400); supported types `object/array/string/integer/number/boolean/null`;
`enum`, numeric/length/item bounds and `description` allowed; **no `$ref`, unions, or
`pattern`**; max nesting depth 6, max 64 properties, max 8 KiB per schema
(`parameters` and `result_schema` each). Local enforcement:
`jellyfin-companion/src/Codie.Code27/Models/ToolIntegration.cs` (`ToolCatalog.Validate()`).

> **Source discrepancy (unresolved):** the contract says `protocol_version` is `"v1"`
> only, while `catalog.mjs` exports `catalogProtocol = tools => (tools.some(t =>
> t.completion) ? 'v2' : 'v1')`. The sources describe protocol negotiation differently.
> Do not guess which one the 1.6.0 device honors; check against live hardware before
> relying on `completion`/`v2`.

### Executor WebSocket

`/v1/ws/tool-integrations/{integration_id}/executor` (`external_tools.py`; not in the
OpenAPI `paths`). Signed via query params ([`signing.md`](signing.md#variant-2-websocket-transport)).

```mermaid
sequenceDiagram
    participant D as Device
    participant E as Executor (client)
    D-->>E: {"type":"ready"}
    D->>E: {"type":"invoke","data":{invocation_id, arguments}}
    E->>D: {"type":"result","data":{invocation_id, status:"succeeded", data}}
    Note over D,E: or {"type":"error","data":{code}} for protocol errors
```

External tools are available to both CODE27 and custom provider models (`external_tools.py`
docstring). The registration ID is a stable lowercase UUID chosen by the application.

## Media sessions (1.6.0-only)

`../../../media_session.py` + `codie-openapi-en.json`. **Media resources are not persisted
on the device; files stream from disk** (`media_session.py` docstring).

- `POST /data/user/media/sessions` — multipart upload ([`signing.md`](signing.md#variant-1-multipart-media-session-upload)),
  1 byte – 128 MiB. JSON `request` part: `request_id`, `conflict_policy`
  (`reject`|`replace`), `layout` (`x_percent`, `y_percent`, `width_percent`,
  `height_percent`, `fit`: `contain`|`cover`|`stretch`) for non-audio, `playback`
  (`loop`, `muted`, `volume`, `start_position_ms`) for non-image, optional
  `max_duration_ms`. The device identifies actual content; `--kind` only shapes the request.
- `GET /data/user/media/sessions` — list; `GET/DELETE /data/user/media/sessions/{session_id}`.
- `POST /data/user/media/sessions/{session_id}/actions` — `action` ∈
  `pause|resume|seek|set_volume|set_muted|set_layout` plus the action's field
  (`position_ms` / `volume` / `muted` / `layout`).
- `GET /data/user/media/capabilities`.

## Memory cards

`codie-openapi-en.json` parameters + `AGENTS.md` device facts (see
[`gotchas.md`](gotchas.md) for the unpair semantics):

- `GET /data/user/memory/cards?characterId=…` — **required** `characterId` query param;
  optional `page`, `pageSize`.
- `GET` / `DELETE /data/user/memory/cards/{cardId}` — **required** `?characterId=`.
- `PUT /data/user/memory/cards/{cardId}` — `cardId` path only; the contract does **not**
  declare `characterId` for PUT (do not invent one; if live hardware disagrees, record it).
- **Resolve the character FIRST**; a wire failure during unpair must keep pairing
  (`AGENTS.md`).

## WebSocket chat audio (context for turn handling)

`/v1/ws/chat/turns/{turn_id}/audio` (`local_api.py`, `chat_microphone()`; not in the
OpenAPI `paths`): binary frames prefixed with a 4-byte big-endian sequence number;
JSON events `audio.start` / `audio.segment.end` / `audio.end` / `turn.end`; client sends
`{"type":"input.complete"}` and `{"type":"audio.ack","sequence":n}`. Signed via query
params. A cancel is `POST /v1/api/data/user/chat/turns/{turn_id}/cancel` while the stream
is still connected, so the device receives an intentional stop.

## Firmware boundary: 1.5.3 vs 1.6.0

Old contract (83 paths): `codie_stream_play/codie_stream_play/third_party/workshop_inner_sdk/docs/1.5.3/openapi.json`
(gitignored, present on disk). New contract (121 paths): `../../../codie-openapi-en.json`.
Every 1.5.3 route still exists in 1.6.0 (0 removed). The 38 routes added in 1.6.0:

- **Tool integrations (plugin-critical):** `/data/user/tool-integrations`,
  `/data/user/tool-integrations/{integration_id}`
- **Media sessions (plugin-critical):** `/data/user/media/capabilities`,
  `/data/user/media/sessions`, `/data/user/media/sessions/{session_id}`,
  `/data/user/media/sessions/{session_id}/actions`
- **AI config:** `/data/user/agent/results`, `/data/user/ai/about-me`,
  `/data/user/ai/architecture`, `/data/user/ai/backend`, `/data/user/ai/backend/switch`,
  `/data/user/ai/capability-routes`, `/data/user/ai/capability-routes/{capability}`,
  `/data/user/ai/provider-errors/latest`, `/data/user/ai/provider-profiles`,
  `/data/user/ai/provider-profiles/{id}`, `/data/user/ai/provider-profiles/{id}/test`,
  `/data/user/ai/providers/catalog`, `/data/user/ai/system-prompt`
- **Character model:** `/data/user/character/model`,
  `/data/user/character/model/animation-bindings`, `/data/user/character/model/control`,
  `/data/user/character/model/expression-bindings`, `/data/user/character/outfit/thumbnail`
- **Device:** `/data/user/device/brightness`, `/data/user/device/mode`,
  `/data/user/device/screen`
- **Music:** `/data/user/music/dance-mode`, `/data/user/music/library`,
  `/data/user/music/space`
- **Render library:** `/data/user/render-library`, `/data/user/render-library/apply`,
  `/data/user/render-library/bindings/characters/{slot_number}`,
  `/data/user/render-library/bindings/characters/{slot_number}/outfits/{cloth_number}`,
  `/data/user/render-library/bindings/global`, `/data/user/render-library/presets/{preset_id}`
- **Voice clone:** `/data/user/voice_clone/display_name`, `/data/user/voice_clone/quota`

To decide whether a specific device supports these, do **not** read the `capabilities`
map — use the F18 unsigned-probe rule in [`gotchas.md`](gotchas.md).
