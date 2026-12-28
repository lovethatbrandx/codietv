# CodieTV — Requirements & Project Structure

See also: `../CodieReads/STRUCTURE.md` (separate product — own folder since 2026-12-27, was `codie-reads/`).

Status: v1 definition. No implementation code in this document.
Implementation status (2026-11-25): Waves 1–2 (Codie.Code27 + BringUp, Capture + Reactions), the config-ui, and Wave 3 (the Jellyfin plugin glue) are **complete, reviewed, and shipped as a tested unit** — all review cycles closed (Wave 1/2 fixes applied and verified, REVIEW-LAURIE dispositions complete, Wave 3 review fixes applied and verified, slop + cleanup cycles complete); the BIGHEAD user-test bounce loops closed with **SHIP on round 2** for config-ui (`jellyfin-companion/docs/REVIEW-USERTEST-R2.md`) and **SHIP on round 3** for Wave 3 (`jellyfin-companion/docs/REVIEW-USERTEST-W3-R3.md`). Solution **522/522 tests green** (Reactions 114 · Code27 148 · Capture 111 · BringUp 23 · Plugin 126), build 0W/0E; artifact packed via `jellyfin-companion/pack.ps1`. Nothing is verified on hardware; the device probe has not run (Q1/Q2/Q3 open — the remaining verification). Platform facts below are verified against Jellyfin `release-10.10.z` source — see `jellyfin-companion/docs/PLATFORM-NOTES.md`.
Prepared by: Monica (Business Logic & Project Architecture). Technical system design (signing internals, prompt strategy) is Richard/Gilfoyle's call; this defines what it must do and where it lives.

Reference sources present: `codie-openapi-en.json` (CODE27 Local Network API v1), `local_api.py`, `external_tools.py`, `media_session.py`, and the sibling product sources `CodieGameBuddySource-0.1.21/` (`codie_game_buddy` + `codie_host`), `codie_stream_play/`, `twitter_read_play/` (third sibling, not yet analyzed).
Measured evidence cited throughout: `CodieGameBuddySource-0.1.21/codie_game_buddy/docs/spikes/2026-10-29-nested-turn-results.md` (nested-turn spike: tool-call reliability, `EXTERNAL_TOOL_RESULT_UNKNOWN`, image-count eviction) and `CodieGameBuddySource-0.1.21/codie_host/docs/handoff/2026-10-28-clt01-requests.md`. Siblings are evidence + pattern sources only (window sampling and comment cadence in Game Buddy; text filtering in Stream Play) — nothing in this layout depends on their code.

---

## 1. Requirements

### 1.1 Functional

| ID | Requirement |
|----|-------------|
| F1 | While a Jellyfin movie/episode plays for an enabled user, the plugin periodically sends the Codie a frame extracted from the media file at the current playback position (via jellyfin-ffmpeg `-ss` input seek — **never** screen capture) plus a window of recent subtitle dialog as text context. |
| F2 | The Codie responds with short, natural, in-character spoken comments (`output.speech = "device"`). The device's own personality/voice/avatar performs; the plugin sends neutral framing context only — it does **not** manage characters, roles, or voice. |
| F3 | **Watch-together conversation (core experience, on par with F1)**: the user watches the movie and talks to the Codie through its own normal voice conversation ("did you see that scene?", "what just happened?", "what did he say a minute ago?") and the Codie answers in character. Boundary, stated once: user questions arrive through the Codie's own device-side voice chat; this plugin supplies facts via external tools (F5), memory-free reactions (F8), and optional memory cards (F6). We do **not** build a second conversation path. **Known risk, priced (Q17)**: the device model does not reliably call declared tools — the recall channel ships with a measured acceptance gate and no-amnesia fallbacks (§3.4). |
| F4 | **Rolling watch-log buffer** (lives in the Reactions module): bounded, in-memory, **per active playback session** record of {item title/episode/year, current position, recent subtitle lines with timestamps (look-back ~2–3 min), and **moments** — timestamped reaction/seek events carrying playback position, the Codie's own line, and the dialog lines near it (v1 has no scene-change detection; moments originate from our reactions and position jumps)}. Backs both reaction context and the recall tools. **Data edges**: (a) multi-user — tools answer from the reaction-owning session (first-wins, no interleaving) and can report who is watching; (b) episode boundaries — the log is **held through a stop→start transition of the same series within 15 s** (autoplay-next; entries tagged per item so the Codie can tell episodes apart), any other stop clears it. `recall_dialog(at_seconds)` reads the whole parsed subtitle cache and answers "a minute ago" beyond the look-back window. |
| F5 | **External tool integration as the recall channel** to the Codie's conversational brain: it answers the user's spoken questions device-side; our tools supply the facts. Register a catalog via `PUT /data/user/tool-integrations/{integration_id}` (reference pattern: `external_tools.py` — protocol v1, ≤ 16 tools, JSON Schema params/results, optimistic-lock `expected_revision`) and serve invocations over the `/v1/ws/tool-integrations/{integration_id}/executor` WebSocket (`ready` handshake → `invoke` → `result` frames; connection held open while watching; reconnect + resubscribe logic). Tools: `get_now_watching()` → {title, episode, year, position, short synopsis}; `recall_recent_moments(lookback_seconds)` → recent dialog lines + scene moments with timestamps; `recall_dialog(at_seconds)` → subtitle lines near a timestamp. Tool results are text JSON only (handlers never call `chat/turns` — §3.4); the Codie speaks the answers in its own voice. **Registration happens at setup/config time, never mid-movie**: the device freezes tool declarations for new chat sessions. |
| F6 | Optional, config-gated memory cards at playback start/stop ("Right now we're watching Blade Runner (1982) together") via `/data/user/memory/cards` CRUD, so the Codie can bring it up proactively. **Default: off.** |
| F7 | User controls, all via the plugin config page: which content is watched (libraries, item types, per-user), comment cadence, subtitle/content filter rules, retention and interrupt policy, tool integration (which tools), watch-log size, memory cards on/off. |
| F8 | Reaction retention must not pollute **any** device memory — diary, chat history, or conversation state. Ambient and diagnostic turns default to `retention = none` (configurable `none|chat|full` for users who want otherwise). Measured (Game Buddy production): `chat` retention writes ~3 chat records per remark against a device conversation context of only ~46 records — ~15 remarks evict the user's own conversation; the device LLM caps 3 images per request and historical image turns break subsequent voice turns; history messages > 1200 bytes are dropped. **Conversation memory is carried by the watch-log + recall tools (F4/F5) only — chat history is not the memory substrate.** The goal: don't pollute diary, chat history, or device memory. |
| F9 | Ambient reactions must never hijack the device: `interrupt = false` (a busy device fails with `DEVICE_BUSY` and the reaction is silently dropped). Diagnostic turns use `interrupt = true`. Both configurable. |
| F10 | Filter rules apply to **subtitle text only** — blocked-words list, skip when no dialog, max context chars — before anything is sent. **Stated limitation (also surfaced in the config UI)**: the frame image reaches the device unfiltered — burned-in subtitle text during transcode, on-screen text, and everything else visible. The promise is scoped to text; nothing claims to sanitize the image. |
| F11 | Pairing with the device (bootstrap → pair/request → pair/confirm with the 6-digit on-device code) is performed from the config page. Credentials (`local_secret`, `user_id`, `local_session_id`) persist in plugin configuration. **Default auth scope: `permanent`** — a headless server cannot re-enter a pairing code every 12 hours (see Q7). Pairing/setup also enforces the firmware floor (F18) as a hard gate. |
| F12 | Every device request is signed per the CODE27 contract: HMAC-SHA256 over `METHOD|PATH|TIMESTAMP|NONCE|PAYLOAD_MODE|BODY_HASH|USER_ID`, key = raw UTF-8 bytes of `local_secret`; fresh timestamp/nonce per request; ±300 s device clock tolerance assumed. |
| F13 | Reaction turns use `input.type = "image_text"` (multipart: JSON `request` part + `image` part, file ≤ 1 MiB) with idempotency: a turn is identified by `request_id` (UUID); retries reuse the same `request_id` **and byte-identical content** with a fresh nonce/signature; conflicting content must never be retried (409). |
| F14 | Device capability check (`GET /data/user/system` → `capabilities` map) at setup and on connection recovery; handle `403 CAPABILITY_REQUIRED` gracefully. Wires the firmware floor (F18) into the same gate. |
| F15 | Pause/seek/stop handling: reactions suspend on pause, resume on play, reset cadence on seek, and stop cleanly on playback stop (watch-log cleared). A FIFO turn lock serializes device turns — ambient reactions skip while busy, never queue (the device has no queue; see Q4). |
| F16 | Diagnostics, not features: a config-page `TestReaction` action and an undocumented debug endpoint send one immediate reaction. No keyboard/quick-action trigger surface exists or is planned. |
| F17 | **Anti-repetition machinery (requirement, measured in production — not flavor)**: reaction context carries the last N reaction texts (N≈5, newest first); an angle-rotation rule never repeats the last 2 angles (moment/world/mood/genre); the Codie is explicitly permitted to output an empty/nothing response when nothing is new; a "worn words" phrase blacklist derived from recent reactions suppresses tired phrasing. All quoted text is escaped so it cannot break prompt tags (strip `<>` from quoted text — Game Buddy precedent). |
| F18 | **Firmware floor (hard gate)**: the device must run firmware supporting the `retention` field on `chat/turns` **and** tool-integrations/executor WS. Enforced at pairing/setup with a hard gate and a clear diagnostics state ("update your Codie"). Rationale: without retention support every ambient turn (default `none`) fails `INVALID_INPUT` — install #1 would look like a dead plugin. (Evidence: Game Buddy design doc — "Device firmware without it rejects every such turn… this build goes only to devices already updated.") |
| F19 | **Conversation-context feed (v1 feature, config-gated, default ON)**: while playing, each cadence tick also `PUT /data/user/conversation/context` with the frame already extracted at that tick (`image_base64`, ≤ ~700 KiB source; base64 must fit the ~1 MiB JSON cap) plus one now-playing line (`text`) and `ttl_ms` ~20 s; `DELETE`/clear on stop/pause. Gives the Codie live "sight" during device-side voice chat with **zero history pollution** (TTL expiry — no chat records, no history images, dodging every measured retention problem in F8) and acts as the hedge when the model fails to call tools (Q17). The seam is `IConversationContextFeed` (§3.5) — its own component, fed by the cadence loop. |
| F20 | **Cleanup & unpair**: the unpair action must DELETE the tool catalog (and memory cards, if used) from the device; the same cleanup is documented and run on uninstall — hook verified: override `BasePlugin.OnUninstalling()` (PLATFORM-NOTES §9). On the Plex host there is no uninstall hook; use Unpair for device-side cleanup (tool catalog + managed memory cards). Startup catalog reconcile covers drift; deleting the host folder without unpairing leaves the catalog on the device until the next paired host reconciles it. On plugin startup the device-side catalog is reconciled against the current tool set (re-register if drifted) — covers a plugin upgrade mid-session where `PlaybackStopped` never fired. |
| F21 | **Explicitly out of v1**: video playback on the device screen (CODE27 media-session endpoints), custom characters/roles, client-side screen capture, accounts/cloud services, calling OpenSubtitles ourselves (the Jellyfin OpenSubtitles fetcher plugin is the supported answer for missing subtitles), and full-script preloading into the Codie (spoiler + context-bloat risk — the rolling window is the subtitle surface). A designed extension point exists for media-session output (see §3.5). |
| F22 | **CodieTV for Plex**: a standalone host for Plex Media Server provides the same watch→react experience (F1–F20) over a polled `/status/sessions` playback source; config, pairing, gates, schedule, TestReaction, recall tools, memory cards, context feed and tool integrations are served by the same shared core. Host-specific differences are documented limitations. |

### 1.2 Non-functional

- **Target platform**: Jellyfin Server **10.10.x** (assumption stated per instruction; API-compatible with 10.9.x). Target framework **net8.0**. A 10.11+/net9.0 build variant is a later concern, not a v1 blocker.
- **Deployment**: pure in-process Jellyfin plugin. No sidecar, no accounts, no cloud, no telemetry. CodieTV for Plex (F22) runs as a standalone local host process — the one external app, launched by the user. Configuration lives in the plugin config page: served by the Jellyfin Dashboard for Jellyfin, and by the Plex host on loopback for Plex.
- **Network**: LAN-only device communication (e.g. `http://192.168.1.253:8081`, API prefix `/v1/api`). No inbound exposure beyond Jellyfin's own HTTP surface.
- **Safety**: the plugin must never crash or block the server host or the playback pipeline. All device I/O and ffmpeg work is off the request path, wrapped, and fail-silent to playback.
- **Resource use**: ≤ 1 concurrent ffmpeg frame grab; frame images downscaled to ≤ 1 MiB (JPEG, ~640 px wide default); bounded temp cache with cleanup; reaction rate hard-capped (configurable, default ~1/90 s ± jitter).
- **Testability**: signing, subtitle parsing, cadence/filter/prompt logic are deterministic and unit-testable without a device or a Jellyfin server. Device integration tests are env-gated (real device on LAN).
- **Security**: `local_secret` is stored in Jellyfin plugin configuration (plaintext XML — LAN device secret; documented risk, see Q9). The debug endpoint and config-page actions use Jellyfin's own authentication.

---

## 2. Repo / project layout

The workspace `codie-stuff/` is the reference folder (spec + official examples + sibling product references). The product repo lives in its own subfolder, named consistently with the sibling products:

```
codie-stuff/
├─ STRUCTURE.md                     ← this document
├─ codie-openapi-en.json            ← device API spec (reference, do not vendor into build)
├─ local_api.py                     ← reference: signing, pairing, chat turns, turn polling
├─ external_tools.py                ← reference: tool catalog registration + executor WS (core v1 — §3.4)
├─ media_session.py                 ← reference: multipart signing (UNSIGNED-PAYLOAD), extension point
├─ CodieGameBuddySource-0.1.21/     ← sibling sources: codie_game_buddy + codie_host (evidence docs cited above)
├─ codie_stream_play/               ← sibling source (text-filter pipeline patterns)
├─ twitter_read_play/               ← sibling source, not yet analyzed
└─ jellyfin-companion/              ← product repo root (git repo)
   ├─ Codie.Companion.sln
   ├─ Directory.Build.props         (shared net8.0, nullable, analyzers, version)
   ├─ build.yaml                    (Jellyfin plugin-repo manifest: guid, name, versions — verify convention, §4)
   ├─ src/
   │  ├─ Codie.Code27/                    # CODE27 device client library (C# port of local_api.py + multipart from media_session.py)
   │  ├─ Codie.Companion.Capture/         # ffmpeg frame extraction + subtitle window extraction/parsing
   │  ├─ Codie.Companion.Reactions/       # reaction engine: cadence, filters, prompts, sinks
   │  └─ Jellyfin.Plugin.CodieCompanion/  # the Jellyfin plugin: composition root + all Jellyfin-facing glue
   ├─ tests/
   │  ├─ Codie.Code27.Tests/              (signing golden vectors, multipart encoding, idempotency)
   │  ├─ Codie.Companion.Capture.Tests/   (SRT/VTT/ASS parsing, windowing, ffmpeg arg contracts via fake runner)
   │  ├─ Codie.Companion.Reactions.Tests/ (cadence, filters, prompt builder — deterministic clock)
   │  ├─ Codie.BringUp.Tests/             (CLI contract: exit codes, arg/env ordering, help)
   │  └─ Jellyfin.Plugin.CodieCompanion.Tests/ (controller contract, coordinator/registry/host, Q18 conversion, GUID/meta assertions)
   ├─ tools/
   │  └─ Codie.BringUp/                   # console bring-up harness (pair/turn/probe/catalog/wsdial — docs/BRINGUP.md)
   ├─ config-ui/                          # vanilla no-build-step config page (app/strings/mock/dev-preview/index/css + README gap log)
   ├─ dist/                               (built install artifact: CodieCompanion-0.2.0.0.zip — dll + deps + meta.json)
   └─ docs/
      ├─ CONFIG-UI-SPEC.md               (UX contract: states, §8 strings, §11 page↔server)
      ├─ PLATFORM-NOTES.md / BRINGUP.md   (verified Jellyfin 10.10 facts / harness runbook)
       ├─ WAVE3-SPEC.md / WAVE3-SPIKE.md   (Wave 3 build contract / install runbook)
       └─ REVIEW-*.md                      (review history: waves 1-3, LAURIE ×2, slop ×2, user tests — records, not requirements)
```

Naming decisions:
- **Plugin assembly** `Jellyfin.Plugin.CodieCompanion` follows Jellyfin convention (tooling, manifest conventions, and dashboard expectations line up). Display name: "CodieTV" (owner-ratified 2026-11-29 — renamed from "Codie Jellyfin Companion"; display strings only, the plugin GUID never changes).
- **The device client is not Jellyfin-namespaced** (`Codie.Code27`): it is the one piece Game Buddy and Stream Play can share later. Same for `Codie.Companion.Capture` and `Codie.Companion.Reactions` — deliberately product-neutral, no Jellyfin types in their public surface.
- **"Capture", not "Media"**: avoids collision with the CODE27 media-session concept (the v2 extension point). Capture = "get a frame + subtitle window from a media file", nothing else.
- Four source projects is the right amount of granularity. If `Capture` and `Reactions` want to merge after v1, fine — do it then, not now. If anyone adds a fifth project before v1 ships, I've seen the invoice for it.

Internal layout of the plugin project (Jellyfin-facing glue only):

```
Jellyfin.Plugin.CodieCompanion/
├─ CodieCompanionPlugin.cs          (BasePlugin<PluginConfiguration>, manifest/GUID, OnUninstalling, ConfigurationChanged)
├─ Registrator.cs                   (IPluginServiceRegistrator — parameterless ctor; hosted services registered here)
├─ PluginConfiguration.cs           (the config model — §5; embedded configPage.html generated at build)
├─ Config/
│  ├─ PluginConfigSource.cs         (live config + ConfigurationChanged → next-tick snapshots — §2f)
│  └─ OptionSnapshot.cs             (typed per-tick options: filters, schedule, cadence, feed)
├─ Api/
│  ├─ CodieApiController.cs         (§11: Status, Options, Discover, Pair/Begin|Confirm|Cancel, Unpair, TestReaction)
│  ├─ UserInfoProbe.cs              (FIX-1011 reflection probe: Id/Username + user enumeration — no compile-time User/Users bind, 10.10 ABI on 10.11.x; PLATFORM-NOTES §12)
│  └─ StatusResponse.cs             (DTOs — §0b status-code convention pinned by contract tests)
├─ Playback/
│  ├─ WatchCoordinator.cs           (single global cadence loop; Idle→Watching→Suspended→Idle; one tick = one extraction)
│  ├─ PlaybackObserver.cs           (ISessionManager events → session signal; keyed on PlaySessionId)
│  ├─ SessionStateSignal.cs         (Started/Paused/Resumed/Stopped fan-out with failure logging)
│  └─ JellyfinMediaSourceResolver.cs (BaseItem/session → MediaSourceRef DTO via session's MediaSourceId — ISO/BDMV/multi-version safe)
├─ Reactions/
│  ├─ WatchLogRegistry.cs           (per-session IWatchLog collection; first-wins ownership; options factory)
│  └─ ReactionSinkImpl.cs           (implements Reactions' IReactionSink; Q18 status→frame-only/NoDialog conversion; turn-lock gate)
├─ Status/
│  └─ RuntimeStatusPublisher.cs     (aggregates §11 Status fields; clock-skew inference from REQUEST_EXPIRED)
├─ Adapters/
│  └─ CaptureAdapters.cs            (ICaptureLogger / IPathSubstitutor / IFfmpegLocator — Jellyfin ↔ frozen Capture)
└─ Device/
   ├─ DevicePairingService.cs       (pairing flow + F14 probe + F18 firmware-floor gate, wraps Codie.Code27)
   ├─ DeviceClientFactory.cs        (client construction/retirement on config change)
   ├─ TurnLock.cs                   (Q4 FIFO turn lock + IDeviceGate — Busy ≠ Unavailable; feed PUT not subject)
   ├─ ToolIntegrationHost.cs        (catalog + executor WS lifecycle: dead-peer, revision-verified reconnect, startup reconcile; handlers read IWatchLog)
   ├─ ToolHandlers.cs               (text-JSON results: recall_dialog, recall_recent_moments, get_now_watching…)
   ├─ ContextFeedService.cs         (F19 conversation-context feed — PUT/DELETE on cadence ticks / stop+pause)
   └─ MemoryCardService.cs          (F6 start/stop memory cards; IHostedService-forced resolution; deleted on unpair/uninstall — F20)
```

---

## 3. Module boundaries & contracts

Dependency graph (arrows = "references"):

```
Jellyfin.Plugin.CodieCompanion ──► Codie.Companion.Reactions
                                 ──► Codie.Companion.Capture
                                 ──► Codie.Code27
Codie.Companion.Reactions      ──► (nothing — all external services behind its own interfaces)
Codie.Companion.Capture        ──► (nothing)
Codie.Code27                   ──► (nothing — BCL only)
```

No cycles. Jellyfin types (`BaseItem`, `SessionInfo`, `EncodingOptions`, …) never cross into the other three projects. `Codie.Companion.Reactions` and `Codie.Companion.Capture` define their own DTOs and service interfaces; the plugin provides the Jellyfin-backed implementations. The tool/executor addition does **not** change this graph: tool definitions and handlers live in the plugin, they read `IWatchLog` through Reactions' interface, and `Codie.Code27`'s executor client is generic — no new edges. **Accepted Wave 2 contract**: Capture and Reactions keep **zero NuGet references** — the plugin adapts through `ICaptureLogger` / `IPathSubstitutor` / `IReactionFrameSource` seams; Jellyfin `ILogger` etc. never cross the boundary.

### 3.1 Codie.Code27 — device client library (port of `local_api.py`)

Public surface (contracts only):
- `ICode27Client`: `PairAsync(pairingCode, authScope)`, `GetSystemAsync()` (capabilities/user_id), `GetDeviceStateAsync()` (`conversation_blocked`, etc.), `GetSlotAsync()`, `SubmitChatTurnAsync(ChatTurnRequest)` → **HTTP 200 with a turn snapshot** (state `queued`/`thinking`), `GetChatTurnAsync(turnId)` → state/error/assistant_text, `CancelChatTurnAsync(turnId)`.
- `Code27Credentials` (`local_secret`, `user_id`, `local_session_id`, `auth_scope`, `local_session_expires_at_ms`).
- `ChatTurnRequest`: `request_id` (client-generated UUID), `slot` (fetched at submit time), `input` (`text` or `image_text` + JPEG bytes), `output.speech`, `retention` (`full|chat|none`), `interrupt` (bool), `tools` (`all|none`).
- **Firmware-compat field omission**: optional fields are sent **only when non-default** — `interrupt` only when `false`, `retention` only when not `full`, `tools` only when not `all`. Older firmware rejects unknown fields with `INVALID_INPUT`; firmware without retention/tools support rejects the whole turn.
- **Chat-turn lifecycle**: `POST …/chat/turns` returns **HTTP 200 with a turn snapshot**; the client then polls `GET …/chat/turns/{turn_id}` every ~300 ms to a terminal state. `speech: device` turns resolve only after device playback finishes. Poll cap 180 s (`MAX_WAIT_MS`); **a timed-out turn is treated as heard** (do not resend). The 202-then-poll shape belongs to `tts/utterances` and `agent/results` only — never use it for chat turns.
- **Turn admission (device has no turn queue — Q4)**: the device runs ONE turn at a time, FIFO, with no queue. Enforced client-side by a FIFO turn lock; ambient reactions SKIP while busy (never queue); drop on `DEVICE_BUSY` / `DEVICE_INTERRUPTED` / `DEVICE_BLOCKED` / `AMBIENT_MODE_BLOCKED` with one full cooldown backoff; never resend the same frame.
- **Pairing hardening**: `pair/confirm` returns the device master secret **in clear over LAN HTTP** (documented, unfixed — Q9). v1 stores `{local_secret, user_id}` at permanent scope, like `local_api.py`. Upgrade path: mint a labeled client credential (`POST /v1/api/auth/credentials`; 404 = older firmware) and/or verify a device-proof challenge-response (HMAC-SHA256 over `codie-device-proof|v1|<context>|<challenge>`, timing-safe compare) before trusting a device address.
- `IToolIntegrationClient`: `GetCatalogRevisionAsync(integrationId)`, `RegisterCatalogAsync(integrationId, ToolDefinition[] tools, expectedRevision)` (PUT `/data/user/tool-integrations/{integration_id}`, optimistic lock), plus `ToolExecutorConnection` — WS client for `/v1/ws/tool-integrations/{integration_id}/executor` (signed GET query params; `ready` handshake → `invoke` frames in → `result` frames out; held open while watching). **Dead-peer detection is mandatory** — "reconnect + resubscribe" alone is insufficient: after a device reboot the socket can sit half-open and tools silently vanish. Ping/pong or a 60 s message-timeout dead threshold (sibling precedent: 20 s pings, 60 s dead). **On reconnect, verify before writing**: re-read the catalog revision via GET and only re-PUT if drifted — never blindly re-PUT. **On plugin startup, reconcile** the device-side catalog against the current tool set (re-register if drifted) — covers plugin upgrades mid-session where `PlaybackStopped` never fired. `ToolDefinition` = name + JSON Schema params/results; ≤ 16 tools.
- `IMemoryCardClient`: `UpsertMemoryCardAsync` / `DeleteMemoryCardAsync` / `ListMemoryCardsAsync` (`/data/user/memory/cards` CRUD).
- Internal: `RequestSigner` (canonical string, HMAC), JSON and multipart encoders, retry policy.

Signing contract to port exactly (verified against `local_api.py` / `media_session.py`):
- Canonical: `METHOD|unquote(path incl. /v1/api, excl. query)|TIMESTAMP|NONCE|PAYLOAD_MODE|BODY_HASH|USER_ID`, HMAC-SHA256 keyed by **raw UTF-8 bytes** of `local_secret` (not hex-decoded), hex digest. `METHOD` is **upper-cased before building the canonical string** (normalize in C# regardless of caller — the Go SDK does `ToUpper` explicitly). Path is percent-**decoded**; query excluded.
- Headers: `X-Local-Sig`, `X-Local-Timestamp` (unix seconds), `X-Local-Nonce` (fresh UUID per request), `X-Local-Payload-Mode`, `X-Local-Body-Hash`, `X-Local-User-Id`, plus `X-Local-Session-Id` for session credentials. The HTTP client must **not follow redirects** (`AllowAutoRedirect = false`) — a followed redirect re-sends the signed request to a different path.
- `BODY_HASH` for `json`/`empty` modes = SHA-256 hex of exact body bytes (SHA-256 of empty bytes for empty). **For `multipart` mode the official example signs the literal string `UNSIGNED-PAYLOAD` as body hash** (`media_session.py`) — the C# client must support both; multipart chat turns use `UNSIGNED-PAYLOAD` pending device verification (Q1).
- WebSocket URLs (executor WS + events WS): sign a `GET` and pass header values as query params (`sig`, `timestamp`, `nonce`, `payload_mode`, `body_hash`, `user_id`, `session_id`) — port from `local_api.py`; required in v1 for the executor WS.
- Idempotent retry: same `request_id` + same content, fresh nonce/signature each attempt; never retry on 409; only retry transient failures for the same content.

### 3.2 Codie.Companion.Capture — frame + subtitle window

Public surface (contracts only):
- `IFrameExtractor`: `ExtractAsync(MediaSourceRef source, TimeSpan position, FrameOptions opts)` → `FrameGrab` (JPEG bytes, width/height, **requested seek target** — input seek clamps to keyframes so the actual PTS is not observable on this path; this corrects §3.2's earlier "actual position" wording, accepted deviation per REVIEW-WAVE2.md item 8). Implementation invokes jellyfin-ffmpeg with input seeking (`-ss` before `-i`), single frame output (`-frames:v 1`), then a **quality ladder** to fit the hard 1 MiB upload cap (device rejects oversized files with `413 IMAGE_TOO_LARGE`): try JPEG quality 80 → 65 → 50 → 35, downscaling toward `FrameMaxWidth` between attempts, stop at first fit. **Accepted Wave 2 contracts**: ladder rung 1 runs at **native width** — `FrameMaxWidth` is the downscale target only (never upscales; otherwise the ladder is dead code at 640 px); config `JpegQuality` (0–100) maps internally to ffmpeg mjpeg qscale 2–31 (80→8, 65→12, 50→17, 35→21) — ladder semantics and the config field are unchanged. `FrameMaxWidth`/`JpegQuality` config are the ladder's starting point. Serializes concurrent grabs (cap 1). Typed errors: file-not-found, ffmpeg-missing, timeout, oversized.
- `ISubtitleWindowProvider`: `GetWindowAsync(MediaSourceRef source, TimeSpan position, SubtitleWindowOptions opts)` → `SubtitleWindow` (ordered lines of `{start, end, text}` covering `[position − lookBehind, position + lookahead]`). **Accepted Wave 2 contract**: embedded extraction resolves Jellyfin's **global** `MediaStream.Index` to the subtitle-stream **ordinal** (`SubtitleOrdinal`) — `MediaSourceRef.SubtitleStreams` must enumerate every embedded subtitle stream unfiltered or `-map 0:s:N` breaks on multi-stream files; embedded ASS→SRT conversion is real-ffmpeg-unverified (hardware-probe Q-item); external `.sub` is classified by content (NUL-density sniff), not extension — MicroDVD/SubViewer parse as text.
- `IFfmpegLocator`: resolves the ffmpeg binary (explicit override → Jellyfin `EncodingOptions.EncoderAppPath` (user-set) / `EncoderAppPathDisplay` (resolved, in use) → well-known jellyfin-ffmpeg locations → PATH).
- `MediaSourceRef` DTO: absolute path, container, duration, candidate subtitle streams (`IsExternal`, path or embedded stream index, codec, language) — resolved by the plugin from Jellyfin types **using the playback session's `MediaSourceId`** (ISO/BDMV/multi-version items have several sources; always resolve the one actually playing). Capture never sees a `BaseItem`.
- Internal: process runner (**timeout must reap the child process tree** — kill the whole tree on timeout; a hung network share otherwise leaves orphaned jellyfin-ffmpeg processes chewing the server; stderr capture; temp-file hygiene), SRT/VTT/ASS→plain-text parsers, embedded-subtitle extraction cache (extract once per media+stream to SRT via ffmpeg, cache under the plugin data folder — `BasePlugin.DataFolderPath` = `PluginsPath/<assembly-name>` — with bounded size), text-encoding handling, **bad-rip detector** (log a warning when an extracted subtitle line's end exceeds the container duration — corrupt timing or wrong source).

Bitmap subtitle codecs (PGS, VobSub/DVD) have no text: excluded in v1 (Q3). **Verified (PLATFORM-NOTES §5)**: use Jellyfin's own predicates — `IsTextSubtitleStream` / `IsPgsSubtitleStream` / `IsExtractableSubtitleStream` — instead of reimplementing codec classification; evaluate `ISubtitleEncoder` in Wave 3 before keeping our own embedded extraction (it may already solve language/encoding handling).

**Subtitle source policy**: v1 consumes subtitles Jellyfin already has — embedded text streams and external files (this design stands as-is). Missing subtitles are out of scope: the Jellyfin **OpenSubtitles fetcher plugin** is the supported answer; we do not call OpenSubtitles ourselves. Full-script preloading into the Codie is explicitly rejected (spoiler + context-bloat risk) — the rolling watch-log window (§3.3) is the only subtitle surface. A fuller "script index" tool (quote lookup by timestamp) is a possible later extension.

**Known limitation — subtitle offsets**: Jellyfin per-client subtitle delay/offset settings are invisible to the plugin (they live in client playback config, not server state). A `SubtitleOffsetSeconds` config field lets the user compensate manually; the dialog-quiet cadence rule considers the look-ahead window too, so offset drift at least doesn't cause talking-over-dialog at the trailing edge.

### 3.3 Codie.Companion.Reactions — the reaction engine

Public surface (contracts only):
- `IReactionEngine`: consumes `PlaybackSignal` (item identity, position, paused/playing, session/user id) and `TriggerKind` (ambient tick | diagnostic); produces `ReactionRequest` or a documented skip reason.
- `IReactionSink`: `SubmitAsync(ReactionRequest, ct)` → `ReactionOutcome` (turn id, terminal state, error). **This is the designed extension point** (§3.5).
- `ReactionRequest`: `FrameGrab`, `SubtitleWindow`, `ReactionContext` (title/episode/year, language, last N reaction texts — N≈5, newest first), `Retention`, `Interrupt`, `Tools`, `RequestId`, `TextBudget`. **Accepted Wave 2 deviation**: the request carries Reactions-local `ReactionFrame`/`DialogWindow` types (identical shape to Capture's `FrameGrab`/`SubtitleWindow`); Wave 3 performs two trivial boundary conversions at the seam — noted in §3.6.
- `IWatchLog`: the **rolling watch-log buffer** (F4) and the read surface the recall tools (§3.4) answer from. Bounded, in-memory, **per active playback session**. Records: item identity (title/episode/year + short synopsis), current position, recent subtitle lines with timestamps (look-back ~2–3 min), and **moments** — timestamped reaction/seek events carrying playback position, the Codie's own line, and the dialog lines near it. **Accepted Wave 2 pruning semantics**: moments are count/char-bounded but **not age-pruned** (so the last-5 anti-repetition window spans past the 180 s look-back); dialog lines and positions age-prune at `WatchLogLookbackSeconds`; recall queries filter by age at read time. **Data edges**: multi-user — one log per session; tools answer from the reaction-owning (first-wins) session and can name who's watching; episode boundaries — the log **survives the autoplay-next stop→start transition of the same series within 15 s** (entries stay tagged per item so a mixed log remains interpretable); any other stop clears it. Timestamped entries so tool answers can qualify themselves after seeks; `recall_dialog(at_seconds)` reads the whole parsed subtitle cache and covers "a minute ago" beyond the look-back window. **Accepted Wave 2 fixes**: all methods are **synchronized** (private lock — recall-tool/executor-WS reads are concurrent with cadence/playback writes; thread-safety is a Wave 3 implementation contract on the interface); new `LatestReactions(count)` read surface feeds anti-repetition **reaction-only**, and reaction moments are eviction-reserved (seek-storms cannot empty the last-5 quotes or the last-2 angle blacklist).
- `ICadencePolicy`: min/max interval with jitter, per-hour cap, seek/pause resets, "don't speak over dialog" rule — evaluated against the look-ahead window too, not just trailing dialog (see the subtitle-offset limitation in §3.2). **Accepted Wave 2 contracts**: failure cooldown is an exact 90 s (no jitter draw); success schedules the next tick at interval ± jitter; `MaxReactionsPerHour` counts **attempts, not successes** (device protection).
- `IFilterPipeline`: blocked words, no-dialog skip, char budget. Filtering happens **before** prompt assembly — filtered text never leaves the server. **Accepted Wave 2 filter contract**: a **null** subtitle window (context off/unavailable) passes → frame-only reaction; an **empty** window (context on, nothing in range) → `NoDialog` skip. Open mapping question: Q18.
- `IPromptBuilder`: assembles neutral framing text (what is playing, recent dialog verbatim, "react briefly") ≤ 16 000 chars. No persona/character directives — the Codie is the performer. Carries the anti-repetition machinery (F17): last N reaction texts (N≈5, newest first) in context; angle-rotation rule (never repeat the last 2 angles: moment/world/mood/genre); explicit permission to output an empty/nothing response when nothing is new; a "worn words" phrase blacklist derived from recent reactions. All quoted text is escaped so it cannot break prompt tags (strip `<>` from quoted text).
- `IDeviceGate`: `EvaluateAsync()` → `DeviceGateVerdict { Available, Busy, Unavailable }` (device state pre-check: `conversation_blocked`, reachability, plus turn-lock **busy** per F9/Q4 — Wave 3 must never conflate busy with unreachable) so skipped reactions cost nothing.

Tips/guide enrichment was cut from v1; an enricher hook can be added later without touching the above.

Everything is clock-injected and deterministic; the engine knows nothing about Jellyfin, ffmpeg, or HTTP.

### 3.4 Conversation recall tools (v1) — the watch-together channel

Boundary, stated once: **user questions arrive through the Codie's own device-side voice conversation**; the Codie answers in character, in its own voice. This plugin never builds a second conversation path — it supplies facts (tools), memory-free reactions (F8), and optional memory cards. Nothing else.

**Tool handlers return text JSON only.** Nested `chat/turns` inside an executor invocation do **not** run on current firmware — they queue behind the outer turn and the outer turn fails `EXTERNAL_TOOL_RESULT_UNKNOWN`. No vision-in-tool, no side-effect turns. Handlers read the watch-log and answer; the Codie does the talking.

**Tool-selection risk is priced, not assumed** (measured: `codie_game_buddy/docs/spikes/2026-10-29-nested-turn-results.md` — with a camera photo on the voice turn the model never called a declared tool in 4 tries and invented answers instead; real-device hit rate 4/5 with a "says it's doing it but doesn't call" failure mode and mis-copy of long `ext_<32hex>_<name>` invocation names). Mitigations are requirements:
- **(a) Acceptance criterion (tools milestone gate)**: ≥ 80 % tool-call hit rate on a scripted ~20-question voice battery run on real hardware. Below that, the recall channel is not shippable — treat the tools milestone as failed, not "mostly working".
- **(b) Descriptions written against the known failure modes**: every tool description carries explicit "do not describe X without calling this tool" phrasing; one-call-per-question instruction; handlers are idempotent and dedupe identical invokes within a turn (the model may repeat or double-call).
- **(c) Invocation-name robustness**: verify the firmware supports short tool aliases (`MapToolCallNames`) — default invocation names are 61 chars (`ext_<32hex>_<name>`) and the model mis-copies them. If alias support is missing, this is a **firmware dependency**, not a bug we can code around; gate the tools milestone on it.
- **(d) Graceful no-tool-call behavior**: when the Codie answers from context without calling a tool, the answer must not read as amnesia. Prompt framing supplies enough context (recent moments + now-playing) that a no-call answer is still coherent; handlers and the battery scoring treat "answered correctly without a call" as a soft pass only if the answer is factually grounded in the supplied context.

Registered as an external-tool catalog (`PUT /data/user/tool-integrations/{integration_id}`, protocol v1, ≤ 16 tools, JSON Schema params/results, optimistic-lock `expected_revision`; reference pattern: `external_tools.py`) and served over `/v1/ws/tool-integrations/{integration_id}/executor` (`ready` handshake → `invoke` → `result` frames; connection held open while watching; reconnect + resubscribe on drop). Tool definitions and handlers live in the plugin (`Device/ToolIntegrationHost.cs`); handlers read only from `IWatchLog`:

| Tool | Params | Result (text JSON) |
|------|--------|--------------------|
| `get_now_watching()` | — | {title, episode, year, position, short synopsis, who's watching} |
| `recall_recent_moments(lookback_seconds)` | seconds | recent dialog lines + scene/reaction moments with timestamps; `position_jumped` flag after long pauses/seek gaps |
| `recall_dialog(at_seconds)` | playback timestamp | subtitle lines near that timestamp (the answer for "a minute ago" beyond the rolling look-back window) |

The Codie turns tool results into spoken answers itself. Results carry timestamps so answers can qualify themselves after seeks (bounded in-memory data may be stale). Handlers answer from the reaction-owning session's log and can name who's watching when several sessions are active (Q5).

**Registration timing caveat** (device doc): tool declarations **freeze for new chat sessions**. Catalog registration/updates happen at setup and config-save time — never mid-movie. Changing the tool set mid-session may not take effect until the device starts a new chat session (Q15).

### 3.5 Extension points

**Media-session output (v2)** — `IReactionSink` is the seam. v1 ships `ChatTurnReactionSink` only. A future `MediaSessionReactionSink` (CODE27 `/data/user/media/sessions`, per `media_session.py`) can drop in for on-device visuals without touching Capture or Reactions. v1 explicitly does not implement it; the contract keeps the door open. Likewise, a fuller "script index" tool (quote lookup by timestamp, §3.2) would extend §3.4's catalog — not v1.

**Conversation-context feed (v1 — shipped, config-gated, default ON — F19)** — its own seam (`IConversationContextFeed` in the plugin's Device folder, implemented by `ContextFeedService`). Minimal shape: `PUT /data/user/conversation/context` with the frame already extracted at the cadence tick (`image_base64`, ≤ ~700 KiB source; base64 must fit the ~1 MiB JSON cap) plus one now-playing line (`text`), `ttl_ms` ~20 s; refreshed on cadence ticks while playing; `DELETE` on pause/stop (TTL expiry is the backstop if the delete is missed). This is how Game Buddy gives the Codie live "sight" of the current frame during device-side voice chat — with **zero history pollution** (context expires via TTL; no chat records, no history images, dodging every measured retention problem in F8). It is also the **hedge when the model fails to call tools** (Q17): a Codie that answers from live context without a tool call still sees the frame. Media-session visuals stay v2.

### 3.6 Data flow

```
playback position (SessionManager event, PositionTicks)
      │  PlaybackObserver → PlaybackSignal
      ▼
WatchCoordinator (per-session state machine: Idle → Watching → Suspended/Paused → Idle)
      │                                  │ populate (position, dialog lines, moments, Codie's own lines)
      │                                  ▼
      │                     IWatchLog (bounded, in-memory, cleared on stop)
      │                          ▲                    │
      │                          │ read               │ read
      ▼                          │                    ▼
CHAT-TURN PATH                   │        TOOL/EXECUTOR PATH (user asks the Codie
cadence tick (ICadencePolicy)    │        device-side; it calls our tools)
      │  —or— diagnostic trigger │          Codie.Code27 ToolExecutorConnection
      ▼   (TestReaction/debug)   │          WS /v1/ws/tool-integrations/{id}/executor
Capture: IFrameExtractor ─┐      │            get_now_watching() / recall_recent_moments()
   ISubtitleWindowProvider ─┤    │            recall_dialog(at_seconds)
      ▼                    │    │                    │
IFilterPipeline + IDeviceGate   │          result frames (text JSON)
      ▼                          │                    │
IPromptBuilder (frame + window + neutral framing)     ▼
      ▼                          │        the Codie answers in its own voice/character
ReactionRequest (retention/interrupt/tools policy)    │
      ▼                          │
IReactionSink → Codie.Code27 → POST /v1/api/data/user/chat/turns (multipart image_text, retention=none)
      ▼
HTTP 200 + turn snapshot → poll GET …/chat/turns/{turn_id} every ~300 ms (cap 180 s; timed-out = heard) → outcome ("what the Codie said") recorded into IWatchLog
      (the IReactionSink seam performs Wave 3's two trivial boundary conversions: ReactionFrame/DialogWindow ↔ FrameGrab/SubtitleWindow)

SIDE BAND (config-gated, default off): memory card at playback start/stop
      → /data/user/memory/cards CRUD ("Right now we're watching Blade Runner (1982) together")

CONTEXT FEED (config-gated, default ON — F19): reuses the frame already grabbed on each cadence tick
      → PUT /data/user/conversation/context (image_base64 + one now-playing line, ttl ~20 s)
      → DELETE on pause/stop (TTL expiry is the backstop)
```

Cadence defaults: ambient reaction every 90 s ± 30 s (configurable), skipped when the last N seconds contain subtitle dialog. **Turn lock**: the device runs ONE turn at a time with no queue (Q4) — a FIFO lock serializes our turns; ambient reactions SKIP while busy and never queue. Drop on `DEVICE_BUSY` / `DEVICE_INTERRUPTED` / `DEVICE_BLOCKED` / `AMBIENT_MODE_BLOCKED` with one full cooldown backoff — exact 90 s, no jitter draw (success ticks use interval ± jitter; next tick after the cooldown re-captures — never resend the same frame). A diagnostic trigger replaces the next ambient tick rather than queueing. The executor connection is supervised by `ToolIntegrationHost`: opened when watching starts, held open while watching, closed (and its registration left intact) when playback stops.

---

## 4. Jellyfin integration points to research/verify during build

These are the known unknowns of the Jellyfin side. Verify each against the **10.10 plugin template** and Jellyfin.Controller/Model NuGets before writing glue. (Gilfoyle territory for implementation mechanics; this is the checklist.)

1. **Plugin manifest & GUID**: current `jellyfin-plugin-template` conventions — stable plugin GUID (`BasePlugin<Guid>` / `meta.json` / `build.yaml`), `AssemblyVersion` → manifest version mapping, and whether the `Jellyfin.Plugin.Build` MSBuild targets generate `meta.json` or it is hand-maintained.
2. **`BasePlugin<TPluginConfiguration>` + config page**: `IHasWebPages` / `PluginPageInfo` and the embedded-resource naming convention (`{Namespace}.Configuration.configPage.html` vs. `codiecompanion.html`), plus how the page binds to `PluginConfiguration` (auto form binding vs. custom JS save).
3. **DI registration** *(verified — PLATFORM-NOTES §3)*: `IPluginServiceRegistrator` — **requires a parameterless ctor** (no ctor injection of Jellyfin services into the registrator); hosted services (WatchCoordinator loop, executor WS, context feed) must be **separate classes** from the plugin class, registered via the registrator (`IHostedService` is the sanctioned background-loop mechanism). Safe-to-consume services: `ISessionManager`, `ILibraryManager`, `IMediaSourceManager`, `IConfigurationManager`.
4. **Playback lifecycle events**: `ISessionManager.PlaybackStart / PlaybackProgress / PlaybackStopped` — exact event args (`PositionTicks`, `PlayState.IsPaused`, `SessionInfo.UserId`, `BaseItem`), how often Progress fires (may need our own position polling between events), and behavior for direct-stream vs. transcode vs. remote sessions. **Explicitly verify PlaybackProgress behavior for PAUSED sessions** — whether progress events stop, keep firing with a frozen position, or transition through a distinct pause event; the pause/resume/seek state machine (F15) depends on the answer.
5. **Subtitle access** *(mostly verified — PLATFORM-NOTES §5)*: enumerate via `MediaSourceInfo.MediaStreams` (`Type == Subtitle`; `Codec`/`Language`/`Index`/`IsExternal`/`Path`). **Use Jellyfin's predicates — `IsTextSubtitleStream` / `IsPgsSubtitleStream` / `IsExtractableSubtitleStream` — do not reimplement codec classification** (note the microdvd exception; ASS/SSA refuse conversion — parse in place). **Evaluate `ISubtitleEncoder` in Wave 3** before keeping our own embedded extraction (it may carry language/encoding handling Jellyfin already solved). Still open: external-subtitle path convention under path substitution; per-user subtitle language preference (`SubtitlePlaybackMode`/`SubtitleLanguagePreference`).
6. **Transcoder path discovery** *(verified — PLATFORM-NOTES §6)*: `IConfigurationManager.GetConfiguration<EncodingOptions>("encoding")` → **`EncoderAppPath`** (user-set) / **`EncoderAppPathDisplay`** (resolved, in use) — `EncoderPath` does not exist; `EncodingOptions.TranscodingTempPath` is the temp-frame candidate. Fallback to jellyfin-ffmpeg next to the server binary / PATH; containerized-server path mapping (`PathSubstitution` in network config) still open.
7. **API controller exposure**: plugin assembly auto-discovered as MVC Application Part in 10.10; auth attributes for the debug endpoint and config-page actions (Jellyfin user auth vs. custom token); route prefix conventions (`/CodieCompanion/...`).
8. **Diagnostic trigger surface**: config-page `TestReaction` action wiring, plus the undocumented debug endpoint (auth: Jellyfin user auth — verify policy attributes; never advertised as a feature). `IScheduledTask` (Dashboard "play" button) is a no-code fallback if the config-page action is awkward.
9. **Config storage location & lifecycle** *(verified — PLATFORM-NOTES §2)*: config XML persists at `PluginConfigurationsPath/<AssemblyFileName>.xml` (contains `local_secret` — Q9). Save fires **`ConfigurationChanged`** (`EventHandler<BasePluginConfiguration>`) — `OnConfigurationUpdated` does not exist; don't cache config, re-read via the plugin instance. Safe reconfiguration behavior (e.g. changing device URL mid-playback) still open. **Uninstall hook (F20)**: `BasePlugin.OnUninstalling()` is `virtual` — override it for device-side cleanup; no invention required. **Licensing**: Jellyfin server packages are GPLv3 — a distributed plugin must be GPLv3-compatible; repo is private today (release-time decision, recorded in Decisions).
10. **Logging**: `ILogger<T>` conventions and how plugin logs surface in the Dashboard.
11. **Device discovery**: the device advertises mDNS `_codie-config._tcp` with TXT keys `device_id` / `name` / `ipv4` — **take the IP from TXT, not A-records** (`.local` resolution is flaky on Windows). Default port 8081. Discovery is a convenience for filling the device URL in the config page; **manual IP entry remains primary**. Verify a usable mDNS library on net8.0/Windows (or treat discovery as v1.1 and ship manual-only).

---

## 5. Config surface sketch (fields only — a designer specs the UI)

**Device**
- `DeviceBaseUrl` (text; e.g. `http://192.168.1.253:8081`, no `/v1/api`)
- Pairing panel: pair action + code entry field, pairing status display, `AuthScope` (choice: session | permanent; default **permanent**), unpair action (**deletes the tool catalog and any memory cards from the device** — F20; same cleanup runs on uninstall on Jellyfin — the Plex host has no uninstall hook, so Unpair is the cleanup path there)
- Stored credentials (`local_secret`, `user_id`, `local_session_id`, expiry) — managed fields, not user-typed
- `ReconnectPolicy` (choice: retry forever | give up after N minutes — persisted as `ReconnectGiveUpMinutes`)
- Firmware gate state (read-only): "update your Codie" when the device lacks `retention` / tool-integration support (F18) — pairing does not complete past this point

**What it watches**
- `EnabledLibraries` (multi-select of library names/ids)
- `EnabledUsers` (multi-select; default: all)
- `ItemTypes` (choice set: Movies | Episodes | …)
- `EnabledDays/Hours` (optional schedule; default always)

**Cadence**
- `AmbientEnabled` (bool)
- `AmbientIntervalSeconds` (int, default 90) + `AmbientJitterSeconds` (int, default 30)
- `MaxReactionsPerHour` (int, default 40) — counts **attempts, not successes** (device protection)
- `SkipWhenDialogRecent` (bool) + `DialogQuietWindowSeconds` (int, default 15)

**Comment policy**
- `AmbientRetention` (choice: none | chat | full; default **none** — no diary, no chat history, no memory pollution; the watch-log + tools are the memory)
- `DiagnosticRetention` (choice: none | chat | full; default **none**; applies to TestReaction/debug)
- `AmbientInterrupt` (bool, default **false**)
- `DiagnosticInterrupt` (bool, default **true**)
- `Tools` (choice: all | none; default **none**)
- `ReactionStyleHints` (optional textarea, short free text; max ~500 chars)
- `CommentLanguage` (choice: auto (device ai_language) | fixed)

**Subtitles & filters**
- `IncludeSubtitleContext` (bool)
- `SubtitleLookBehindSeconds` (int, default 30) / `SubtitleLookAheadSeconds` (int, default 5)
- `SubtitleLanguagePreference` (choice: auto | specific)
- `SubtitleOffsetSeconds` (number, default 0 — manual compensation; Jellyfin per-client subtitle offsets are invisible to the plugin)
- `BlockedWords` (text list) — **applies to subtitle text only**; the frame image reaches the device unfiltered (burned-in subs, on-screen text) — stated in the UI (F10)
- `MaxContextChars` (int, default 4 000)

**Tool integration (conversation recall)**
- `ToolIntegrationEnabled` (bool, default **on**)
- `IntegrationId` (stable lowercase UUID, generated once at setup)
- `EnabledTools` (multi-select: get_now_watching | recall_recent_moments | recall_dialog; default all)
- `ExecutorReconnectPolicy` (choice: always while watching | retry N minutes — persisted as `ExecutorReconnectMinutes` | never; default **always while watching**)

**Watch-log**
- `WatchLogLookbackSeconds` (int, default 180)
- `WatchLogMaxEntries` (int, default 50)
- Episode-boundary hold: same-series stop→start grace (fixed 15 s in v1; not user-configurable)
- `MemoryCardsEnabled` (bool, default **off**)

**Conversation-context feed (F19)**
- `ContextFeedEnabled` (bool, default **on**)
- `ContextFeedTtlMs` (int, default 20000) — refreshed on cadence ticks while playing; deleted on pause/stop

**Frame capture**
- `FFmpegPathOverride` (text, optional)
- `FrameMaxWidth` (int, default 640) / `JpegQuality` (int, default 80) — the **quality ladder's starting point** (80 → 65 → 50 → 35, downscale toward `FrameMaxWidth` between attempts, fit the 1 MiB cap)
- `FrameTimeoutSeconds` (int, default 15)
- `CacheDirOverride` (text, optional; default plugin data dir)

**Diagnostics**
- `TestReaction` action (sends one reaction now — diagnostic, not a feature)
- Undocumented debug endpoint (same behavior; auth'd; never advertised)
- Status panel: device reachability, capabilities, **firmware-floor state ("update your Codie")**, tool-executor connection state (incl. dead-peer detection status), last reaction time/turn state, last error
- **Clock-skew surfaced distinctly**: signature failures show "signature rejected — check server clock sync" (device tolerance ±300 s) instead of a generic auth error

---

## 6. Open questions & risks

Status (2026-11-25): all review cycles closed — Wave 1 (4🔴/10🟡) and Wave 2 (1🔴 + 15🟡) fixes applied and **verified**, Wave 3 review (REVIEW-WAVE3) fixes applied and **verified**, REVIEW-LAURIE dispositions complete, slop + cleanup cycles complete (incl. REVIEW-SLOP-W3), and both user-test bounce loops closed with **SHIP on round 2** for config-ui (REVIEW-USERTEST-R2.md) and **SHIP on round 3** for Wave 3 (REVIEW-USERTEST-W3-R3.md). Solution **522/522 green** (Reactions 114 · Code27 148 · Capture 111 · BringUp 23 · Plugin 126), build 0W/0E; artifact packed via `jellyfin-companion/pack.ps1`. **No row below is verified on hardware** — the device probe has not run; Q1/Q2/Q3 remain untouched (the remaining verification).

| # | Item | Impact / plan |
|---|------|----------------|
| Q1 | **Multipart signing for chat turns**: `media_session.py` signs multipart bodies as `UNSIGNED-PAYLOAD`; the chat-turn spec doesn't restate it. | Verify against a real device; support both hash modes in `Codie.Code27` so switching is one line. |
| Q2 | **`image_text` multipart exact shape**: spec shows parts `request` (JSON: request_id, slot, input{type:"image_text", text}, output, interrupt, retention, tools) + `image` (binary), ≤ 1 MiB per file. | Build against spec; confirm on device; size-guard every JPEG before submit. |
| Q3 | **Subtitle format coverage**: SRT/VTT/ASS text are in scope; PGS/VobSub bitmap subtitles cannot be text-extracted (OCR is out of scope). Embedded text subs need ffmpeg extraction. External-file naming/encoding edge cases (Latin-1, forced subs, multi-track). | Start with external + embedded-text codecs; log-and-skip bitmap; tests per format. |
| Q4 | **Chat-turn rate limits / busy behavior — root cause: the device has no turn queue.** It runs ONE turn at a time (FIFO); there is no documented rate limit; 256-turn/30-min idempotency cache; VAD can interrupt turns (`DEVICE_INTERRUPTED`); busy states also include `DEVICE_BLOCKED` / `AMBIENT_MODE_BLOCKED`. | FIFO turn lock (§3.6); ambient SKIP while busy, never queue; drop with one full cooldown backoff; never resend the same frame; timed-out turns are treated as heard (180 s cap). |
| Q5 | **Data edges: multi-user and episode boundaries.** One physical device, several simultaneous playback sessions; and autoplay-next blurs "cleared on playback stop". | v1 policy: `IWatchLog` is **per active session**; tools answer from the reaction-owning (first-wins) session and can name who's watching (no interleaving — `EnabledUsers` is the escape hatch). Episode boundaries: the log **survives a same-series stop→start within 15 s** (entries tagged per item), any other stop clears it. `recall_dialog(at_seconds)` covers "a minute ago" beyond the look-back window; `position_jumped` flags long pauses. |
| Q6 | **Turn completion feedback**: polling `GET /chat/turns/{turn_id}` is the baseline; `/v1/ws/events` exposes a `chat_turn` topic that could replace polling. | Poll in v1 (simple, reliable); WS subscription is a contained upgrade inside `Codie.Code27`. |
| Q7 | **Session-auth expiry (12 h)** on an unattended server is unworkable (no one to re-enter the code). | Default `permanent` scope; surface expiry warnings if the user chooses session. |
| Q8 | **Path access**: containerized Jellyfin or split storage may make media/ffmpeg paths resolvable differently than the transcoder expects. | Reuse Jellyfin's own encoding config + path substitutions (§4.6); clear error state in the status panel. |
| Q9 | **Credential exposure**: `pair/confirm` returns the device master secret **in clear over LAN HTTP** (documented, unfixed), and `local_secret` sits plaintext in the plugin config XML — location now known: `PluginConfigurationsPath/<AssemblyFileName>.xml` (host-admin-only file). | Accepted for v1 (permanent scope, like `local_api.py`). Upgrade path: mint a labeled client credential (`POST /v1/api/auth/credentials`; 404 = older firmware) and/or device-proof challenge-response (HMAC-SHA256 `codie-device-proof|v1|<context>|<challenge>`, timing-safe compare) before trusting a device address. DPAPI/keyring at-rest is platform-specific and not worth it yet. |
| Q10 | **Jellyfin version drift**: 10.11+ moves to newer runtime; plugin API surface may shift. | Pin 10.10 as primary; keep Jellyfin types quarantined in the plugin project so porting = one project. |
| Q11 | **ffmpeg contention** with active transcoding: low cadence mitigates; `-ss` input seek before `-i` is fast for typical containers but poor for some (e.g. long-GOP network shares). | Timeout + skip-on-failure per grab; never retry a failed grab within the same tick. |
| Q12 | **Idempotency cache is lost on device restart**; conflicting retry → 409. | Only retry same request_id + byte-identical content; treat 409 as terminal failure, log it. |
| Q13 | **Chat-history growth if a user opts into `chat`/`full` retention** (the reason the default is `none` — measured: `chat` retention writes ~3 records per remark against a ~46-record conversation context, so ~15 remarks evict the user's own conversation; the LLM caps 3 images/request and historical image turns break later voice turns; history messages > 1200 bytes are dropped). | Default `none` — chat history is not the memory substrate; the watch-log + tools are. `chat`/`full` remain available for users who accept the trade-off; config page carries the warning. |
| Q14 | **Executor WS lifecycle vs playback lifecycle**: the connection is held open while watching and must survive network drops and device restarts, close cleanly at playback stop, and never leak sockets across sessions/users. **"Reconnect + resubscribe" alone is insufficient** — after a device reboot the socket can sit half-open and tools silently vanish. | Single supervised connection owned by `ToolIntegrationHost`; **dead-peer detection** via ping/pong or 60 s message-timeout (sibling precedent: 20 s pings, 60 s dead threshold); on reconnect **verify before write** — re-read catalog revision via GET, only re-PUT if drifted; **startup reconciliation** of the device-side catalog against the current tool set (covers plugin upgrades mid-session where `PlaybackStopped` never fired). |
| Q15 | **Tool declarations freeze for new chat sessions**: catalog changes made mid-session may not take effect until the device starts a new chat session. | Register only at setup/config-save, never mid-movie (F5); surface "takes effect on next chat session" in the status panel. |
| Q16 | **Spoiler/reveal risk**: a frame at position N can show an on-screen reveal before the dialog gets there, and the Codie may react to it in character. | Accepted v1 risk — reacting to what's on screen is the product; filter rules and cadence are the only levers; per-item spoiler flags are a later idea. |
| Q17 | **Tool-selection risk — the model does not reliably call declared tools** (measured: `codie_game_buddy/docs/spikes/2026-10-29-nested-turn-results.md` — 0/4 calls with a camera photo on the voice turn, answers invented instead; real-device 4/5 with a "says it's doing it but doesn't call" failure mode; mis-copy of 61-char `ext_<32hex>_<name>` invocation names). | Priced in §3.4: **≥ 80 % tool-call hit rate on a ~20-question scripted voice battery on real hardware is the tools-milestone gate**; descriptions written against the failure modes ("don't describe X without calling the tool", one-call-per-question, idempotent + dedup'd handlers); verify firmware short tool-alias support (`MapToolCallNames`) — missing means the mis-copy bug is a **firmware dependency**, gate on it; no-call answers must stay grounded in supplied context (no amnesia). |
| Q18 | **What Capture's `NoSubtitleFound`/`BitmapSkipped` statuses map to (frame-only vs skip)** — the filter contract (§3.3) settles null→frame-only and empty→`NoDialog` skip, but these two Capture statuses are unmapped. | Wave 3 decision; pick per status and pin it in `IFilterPipeline` tests. |

---

## Decisions made (summary)

1. **Jellyfin 10.10.x / net8.0** as the target; 10.9 expected compatible; net9.0 variant deferred.
2. **Four projects**: `Codie.Code27` (device client), `Codie.Companion.Capture` (ffmpeg + subtitles), `Codie.Companion.Reactions` (decision engine + `IWatchLog`), `Jellyfin.Plugin.CodieCompanion` (glue + composition + tool handlers). Jellyfin types never leave the plugin project.
3. **`IReactionSink` is the v2 media-session extension point** (§3.5); v1 = chat turns only.
4. **Ambient defaults keep every device memory clean**: retention **`none`** for ambient and diagnostic turns (measured: `chat` retention writes ~3 records/remark against a ~46-record context and historical image turns break voice turns — see F8/Q13), `interrupt=false`, **`tools=none` stays** (measured: with tools enabled the model invoked `ask_agent` in 5/48 turns — a prompt-injection risk when reacting to on-screen text), 90 s ± 30 s cadence, skip while busy. Chat history is not the memory substrate; the watch-log + tools are.
5. **Permanent pairing scope by default** — headless servers can't re-pair every 12 hours. Master-secret-over-HTTP accepted for v1 with the labeled-credential / device-proof upgrade path documented (Q9).
6. **Multipart signing quirk captured** (`UNSIGNED-PAYLOAD` body hash per `media_session.py`) and flagged for device verification instead of being discovered during debugging at 2 a.m. Chat turns are **200 + snapshot + ~300 ms poll**, never 202-then-poll.
7. **No "look now" feature.** Diagnostics only: config-page `TestReaction` + an undocumented debug endpoint. Nothing else triggers reactions.
8. **Workspace shape**: product code in `codie-stuff/jellyfin-companion/`; siblings `CodieGameBuddySource-0.1.21/` (codie_game_buddy + codie_host), `codie_stream_play/`, `twitter_read_play/` are evidence + pattern references (key docs cited in the header); nothing blocks on them.
9. **The watch-together conversation rides on external tools**, not a second chat path: catalog registered at setup (declarations freeze per chat session — Q15), executor WS held open while watching, answers come from the bounded in-memory `IWatchLog`. Handlers return text JSON only — no nested turns (firmware: `EXTERNAL_TOOL_RESULT_UNKNOWN`).
10. **Memory cards are opt-in (default off)** — they write to the Codie's persistent memory and the core experience works without them; enable for proactive bring-up.
11. **Subtitle policy**: only what Jellyfin already has (embedded text + external files); missing subtitles → the Jellyfin OpenSubtitles fetcher plugin (we never call OpenSubtitles); no full-script preloading (spoiler + context-bloat); the rolling window is the subtitle surface, a "script index" tool is a later extension.
12. **Conversation-context feed ships in v1** (config-gated, default ON — F19): the frame already captured on each cadence tick plus one now-playing line, `ttl_ms` ~20 s, deleted on pause/stop. Zero history pollution (the correct answer to every measured retention problem in F8) **and** the hedge when the model fails to call tools (Q17) — the Codie answers from live context even on a no-call turn. Its own seam (`IConversationContextFeed`); media-session visuals stay v2.
13. **Anti-repetition is requirements, not flavor** (F17): last-5 reaction texts in context, angle rotation with a 2-angle blacklist, empty-response permission, worn-words list, `<>`-stripped quotes. Measured in production; shipped as-is.
14. **Release-time decision recorded (not blocking today)**: Jellyfin server packages are GPLv3 — a distributed plugin must be GPLv3 or a license linkable against GPLv3. Repo is private; revisit before any public release (PLATFORM-NOTES §11).
