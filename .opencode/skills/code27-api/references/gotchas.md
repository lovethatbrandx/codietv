# Device API gotchas (learned the hard way — do not re-learn)

Each row cites its source. `AGENTS.md` rows are from the "Device facts (learned from live
hardware — do not re-derive)" and "Hard rules" sections; contract rows are from
`../../../codie-openapi-en.json` (or the 1.5.3 contract where noted); client rows are from
the reference clients at repo root. When sources and reality ever disagree on live
hardware, **record the observation** — don't quietly edit history.

## Capability & firmware gates

| # | Gotcha | Detail | Source |
| --- | --- | --- | --- |
| 1 | **The `capabilities` map is a feature-policy flag list, NOT feature support.** | `GET /data/user/system` returns a `capabilities` map whose keys are policy flags (`lab.*`, `admin.*`, …). Never gate on keys like `retention` / `tool_integrations` — they exist there on **no real device**. (Note: the contract info says "Feature availability follows the capabilities returned by /data/user/system"; the live-hardware rule above overrides naive key-gating.) | `AGENTS.md` |
| 2 | **F18 firmware-floor probe has exact semantics.** | Unsigned route probe of `/v1/api/data/user/tool-integrations`: **401/403 ⇒ route present ⇒ floor MET**; **404 with empty body ⇒ pre-1.6.0 ⇒ gated**; **anything else ⇒ inconclusive ⇒ preserve the last PROVEN gate** (never stamp "ok" over unproven). | `AGENTS.md` |
| 3 | **401/404 is the route-existence discriminator.** | Unknown route ⇒ 404 with empty body; real route called unsigned ⇒ 401. Use this to distinguish "firmware lacks the route" from "I forgot to sign". | `AGENTS.md` |

## Memory cards & unpair

| # | Gotcha | Detail | Source |
| --- | --- | --- | --- |
| 4 | **`characterId` is mandatory on memory-card reads and deletes.** | `GET /data/user/memory/cards` (list) and `GET`/`DELETE /data/user/memory/cards/{cardId}` all require `?characterId=`. `PUT /data/user/memory/cards/{cardId}` does not declare it (contract parameters) — don't invent one. | `AGENTS.md`, `codie-openapi-en.json` |
| 5 | **Resolve the character BEFORE touching cards.** | Character resolution must happen first so card operations have their `characterId`. | `AGENTS.md` |
| 6 | **A wire failure during unpair must KEEP pairing.** | Unreachable ≠ unresolvable. Never silently leave memory cards on the device because the network blipped; the pairing (and thus the cleanup duty) survives the failed call. | `AGENTS.md` |

## Catalog validation (tool registration)

| # | Gotcha | Detail | Source |
| --- | --- | --- | --- |
| 7 | **Every object schema must close itself.** | Each `type: object` schema must declare `properties` **and** `additionalProperties: false`; every `type: array` must declare `items`; `required` must be a list of distinct names that exist in `properties` (null is refused with 400). | `catalog.mjs` (`checkSchemaShape`), `codie-openapi-en.json` |
| 8 | **Size caps: depth ≤ 6, ≤ 64 properties, ≤ 8 KiB per schema, ≤ 16 tools, non-empty list.** | Depth counts nesting (root = 1). The 8 KiB cap applies to `parameters` and `result_schema` **each**. An empty `tools` list is rejected; max 16 tools per integration. | `catalog.mjs` (`MAX_TOOLS`), `codie-openapi-en.json` (maxItems 16), `ToolIntegration.cs` |
| 9 | **No `$ref`, no unions, no `pattern` in tool schemas.** | Supported types: `object/array/string/integer/number/boolean/null`; `enum`, numeric/length/item bounds and `description` are the allowed vocabulary. Name/version patterns (`^[a-z][a-z0-9_]{0,23}$`, `^[A-Za-z0-9_.-]{1,32}$`) apply to tool fields, not inside schemas. | `codie-openapi-en.json` (schema descriptions), `catalog.mjs` |
| 10 | **`ToolCatalog.Validate()` mirrors `catalog.mjs` — keep them in sync.** | Local enforcement lives in `jellyfin-companion/src/Codie.Code27/Models/ToolIntegration.cs` (`ToolCatalog.Validate()`, `ToolCatalogJson`); the device's reference rules live in `CodieGameBuddySource-0.1.21/codie_host/src/agentd/tools/catalog.mjs`. Any rule change must land in both or the plugin will diverge from the device. | `AGENTS.md` (Hard rules) |
| 11 | **`protocol_version` sources disagree.** | Contract: `protocol_version` is const `"v1"` ("currently v1 only"). `catalog.mjs`: `catalogProtocol` returns `"v2"` when any tool declares `completion`. Unresolved — verify against live hardware before using `completion`/`v2`; don't guess. | `codie-openapi-en.json`, `catalog.mjs` |

## Executor lifecycle

| # | Gotcha | Detail | Source |
| --- | --- | --- | --- |
| 12 | **Executor runs are cycle-owned.** | `ToolIntegrationHost` assigns each run a `cycleId` and registers a `LiveCycle` (client + cancellation); stale cycles are marked stopped and retired. An executor surviving a restart or unpair is structurally impossible by design. | `AGENTS.md`, `ToolIntegrationHost.cs` |
| 13 | **Unpair stops EVERY live cycle.** | No stragglers: every `LiveCycle` in the registry is collected and stopped on unpair. | `AGENTS.md` |
| 14 | **Zero-tools config reports status `"disabled"`, never `"disconnected"`.** | With zero enabled tools the executor idles as `disabled`; a `disconnected` row with no error would be a lie. Don't "fix" one into the other. | `AGENTS.md`, `ToolIntegrationHost.cs` |

## Signing & transport

| # | Gotcha | Detail | Source |
| --- | --- | --- | --- |
| 15 | **`local_secret` is used as UTF-8 text, not hex.** | HMAC key = `local_secret.encode()` — explicitly "do not decode it as hexadecimal". Getting this wrong yields valid-looking but universally rejected signatures. | `local_api.py` (`LocalAPI.headers()` comment) |
| 16 | **Timestamp tolerance is 300 s; nonce is per-request, 1–128 chars, no `\|`.** | Clock drift beyond 5 minutes breaks everything; reused nonces are rejected. | `codie-openapi-en.json` (`LocalHMAC.description`) |
| 17 | **Sign the URL-decoded path without the query string.** | Canonical PATH slot: `unquote(urlsplit(path).path)`. Query params (e.g. `characterId`) are excluded from the signature. | `codie-openapi-en.json`, `local_api.py` |
| 18 | **Device URL is bare — no `/v1/api`.** | `http://DEVICE_IP:8081`; clients prepend route paths that already contain `/v1/api`. Passing a URL with a path is rejected by `LocalAPI.__init__`. | `local_api.py` (docstring + constructor) |
| 19 | **Multipart uploads sign differently.** | `X-Local-Payload-Mode: multipart`, `X-Local-Body-Hash: UNSIGNED-PAYLOAD`, canonical string uses those literals. See [`signing.md`](signing.md#variant-1-multipart-media-session-upload). | `media_session.py` (`upload()`) |
| 20 | **WebSockets carry the signature as query params.** | `sig`, `timestamp`, `nonce`, `payload_mode`, `body_hash`, `user_id`, `session_id`; computed as a `GET` on the WS path; scheme `ws`/`wss`. See [`signing.md`](signing.md#variant-2-websocket-transport). | `local_api.py` (`websocket_url()`) |

## Response semantics & pairing hygiene

| # | Gotcha | Detail | Source |
| --- | --- | --- | --- |
| 21 | **HTTP 200/202 do not prove the effect happened.** | 200 may mean read, save, or command-**enqueued**; 202 means **accepted**. Neither proves playback/rendering completion — poll the resource to a terminal state before claiming done. | `codie-openapi-en.json` (info), `local_api.py` (`wait_for_completion`) |
| 22 | **Do not blindly retry writes.** | Preserved-`APIError` semantics in the client exist for a reason; a retried write may double-apply. | `codie-openapi-en.json` (info), `local_api.py` (`request()`) |
| 23 | **Error `code` is a machine id; diagnostic text is not a stable enum.** | Some older endpoints return only `message`/`error`. Match on `code` where present; never parse human text. | `codie-openapi-en.json` (info), `local_api.py` (`APIError`) |
| 24 | **`missing`, `null`, `0`, `""` are distinct.** | Field semantics distinguish all four; don't coerce. | `codie-openapi-en.json` (info) |
| 25 | **Live pairing needs a human at the device.** | A fresh 6-digit code shown on the device is required; pairings can't be fabricated from the network side. | `AGENTS.md` |
| 26 | **Keep pairing credentials minimal and file-safe.** | REST clients keep only `local_secret`, `local_session_id`, `local_session_expires_at_ms`, `auth_scope` + bootstrap `user_id` — ignore extra Agent Service fields from `/auth/pair/confirm`. `local_api.py` writes the credentials file exclusively (`O_EXCL`) with mode `0600` and never overwrites. **Device credentials never live in this repo** — they stay in the Jellyfin plugin config on the host machine. | `local_api.py` (`pair()`, `main()`), `AGENTS.md` (Hard rules) |
