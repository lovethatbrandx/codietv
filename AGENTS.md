# AGENTS.md — CodieTV (CodieCompanion)

Jellyfin plugin (C#/.NET 8, in-process) that makes a CODE27 Codie device react to what's
being watched (ffmpeg frame grabs + subtitle context → in-character comments) plus recall
tools. Name settled 2026-11-29 by the owner: **CodieTV** (was working name CodieTube — which
lives on in code/docs until the display-rename wave runs; the plugin GUID must NEVER change).
Distributed as a "spellbook" on CodieHub.

## Repo layout (this directory = repo root)

- `jellyfin-companion/` — THE project: `src/`, `tests/`, `docs/`, `config-ui/`, `pack.ps1`, `dist/`
- `STRUCTURE.md` — canonical requirements (F-numbers). Read before changing behavior.
- `codie-openapi-en.json` — device API contract (firmware 1.6.0). Old firmware contract:
  `codie_stream_play/**/docs/1.5.3/openapi.json` (proves which features are 1.6.0+).
- `local_api.py`, `external_tools.py`, `media_session.py` — device API reference clients
  (request signing, tool catalog, memory cards, media sessions).
- `CodieGameBuddySource-0.1.21/` — third-party reference only. Its
  `codie_host/src/agentd/tools/catalog.mjs` mirrors the device's catalog validation rules.
- `.opencode/skills/code27-api/` — `@code27-api` skill: packaged device API knowledge (signing, routes, gotchas) for future sessions.
- Gitignored forever: `CodieGameBuddySource-*`, `codie_stream_play/`, `twitter_read_play/`,
  `bin/`, `obj/`, `dist/`, `*.zip`, `*.log`. Never commit them.

## Hard rules

- **Never invent user-facing copy.** CONFIG-UI-SPEC §8 strings are the product owner's pen;
  missing copy = gap report, not new strings. Same for the failed-unpair copy candidates
  (§8 "Open spec decisions", UNTIL RATIFIED). **Terminology + pronouns (owner rules, 2026-12-01):
  the DEVICE is the CODE27; "Codie" is the word for the PERSONA living inside it. In all copy:
  CODE27 = hardware concerns (pairing, firmware, address, on-screen code, the shelf); Codie =
  persona concerns (comments, opinions, memory, going quiet). Refer to BOTH as it/its or by
  name — NEVER "she/her" or "he/him". The CODE27 has **internal memory** and writes **diary
  entries** — "memory cards" is API-internal vocabulary ONLY, never in user-facing copy
  (product copy uses "written to Codie's memory" / "diary entries").**
- Plugin **id/GUID never changes** (installs update in place). Display name can change.
- `STRUCTURE.md` and `docs/WAVE3-SPEC.md` are contracts — requirement wording changes need
  the owner. `docs/REVIEW-*.md` are historical records — never rewrite them.
- Device credentials never live in this repo; they stay in the Jellyfin plugin config on
  the host machine.

## Build & verification

- `cd jellyfin-companion; .\pack.ps1` — THE release gate: build → test → stage →
  GUID-verify → pack → reopen+set-compare. **A red run leaves NO zip** (fail-closed).
- `dotnet test` for speed. `dotnet format --verify-no-changes` must exit 0.
- Test baseline: **683/683** (Wave A; was 608/608 pre-wave). Known flaky tests (re-run before
  concluding red): `FrameExtractorTests.cs:413`, `ToolIntegrationHostTests.cs:64`; observed once,
  never reproduced, passed re-run + pack — owner note for @gilfoyle:
  `ControllerContractTests.TestReaction_WhenAccepted_Is200Ok` (2026-12-28).
- Windows/PowerShell environment; git's LF→CRLF warnings are normal (autocrlf).

## Device facts (learned from live hardware — do not re-derive)

- The `capabilities` map in `GET /data/user/system` is a **feature-policy flag list**
  (`lab.*`, `admin.*`, …), NOT feature support. Never gate on keys like `retention` /
  `tool_integrations` — they exist there on no real device. F18 floor = unsigned route
  probe of `/v1/api/data/user/tool-integrations`: 401/403 ⇒ route present ⇒ floor MET;
  404 with empty body ⇒ pre-1.6.0 ⇒ gated; anything else ⇒ inconclusive ⇒ preserve the
  last PROVEN gate (never stamp "ok" over unproven).
- Discriminator: unknown route ⇒ 404 empty body; real route unsigned ⇒ 401.
- DELETE/GET `/data/user/memory/cards/{cardId}` **require** `?characterId=`. Resolve the
  character FIRST; a wire failure during unpair must KEEP pairing (unreachable ≠
  unresolvable — never silently leave cards on the device).
- Catalog PUT rules: every object schema declares `properties` + `additionalProperties:
  false`; empty tool list rejected; depth ≤6, ≤64 props, ≤8 KiB; no unions/`$ref`/`pattern`.
  Enforced locally in `ToolCatalog.Validate()` — keep it in sync with `catalog.mjs`.
- Executor lifecycle: cycle-ownership scheme (cycleId + LiveCycle registry); unpair stops
  EVERY live cycle; zero-tools config idles as status `disabled` (never `disconnected`).
- Live device: `http://192.168.1.253:8081`, firmware 1.6.0 (latest). Live pairing needs a
  human at the device with a fresh 6-digit code.

## How work ships (the pipeline)

Spec → build (specialists) → independent review (@laurie) → slop check (@jian-yang) →
cleanup (@thecleaner) → user test (@bighead — SHIP / DON'T SHIP is the gate, max 3 bounce
rounds) → docs sync → pack → report. Bug fixes run the same tail. Only a DON'T SHIP sends
work backward; each stage runs once per wave. The user loads builds — no QA checklists from
them.

## Current state (update this section when it drifts)

- **`main` is 0.3.0.0 (2027-01-01)** — version pins in `build.yaml`, csproj Assembly/FileVersion, and the meta.json contract test. `release/10.11` stays at 0.2.2.0 (tag `v0.2.2-jellyfin10`). Next main bump comes with the Jellyfin 12 retarget. Solution baseline: 683/683 across five test projects (`dotnet test Codie.Companion.sln`).
- **Wave A built + Big Head SHIP 2026-12-28 — pending owner load/live verification:**
  FIX-CADENCE-SPEC wave (reaction-cadence reliability + subtitle extraction), 1 bounce round.
  Shipped: D1 transition-only cadence diagnostics (seek-reset with numbers; five blocked reasons
  on transitions only; attempt outcome + next-due; turn-drop at Information; gate/firmware both
  edges), D2 observed-position seek fix, the resume seam (`ICadencePolicy`/`IReactionEngine`/
  `ConfigCadencePolicy.OnResume`, coordinator `_resumePending` — consumed on the first Watching
  tick with a fresh position, deliberately NO log line), D3 subtitle backoff (30 s → 120 s →
  give-up; first-loud/one-give-up; `ResetBackoff` at playback start), D4 fresh post-await
  position, gate↔ambient cross-edge fixes. **Gates green: 683/683, format exit 0, pack.ps1 green
  → `dist\CodieCompanion-0.2.2.0.zip` (2026-12-28; version bumped 0.2.1.0 → 0.2.2.0 by owner
  decision 2026-12-28 so the wave's zip is distinguishable from the pre-wave box build).**
  One existing assertion edited under the
  ratified exception (cap-coherence `NotDue` → `None`). Accepted residuals (Big Head + rulings):
  sub-tick pause never arms the resume, pause inside an extraction stall (at most one early
  comment), D4 window stays tick-start-anchored, ambient-off at resume defers the resume until
  reactions re-enable. Docs synced at this stage: `docs/FIX-CADENCE-SPEC.md` (shipped status),
  `docs/PLATFORM-NOTES.md` §16 (operator-facing behavior).
- **RESOLVED 2026-12-28 — version bumped to 0.2.2.0 (owner decision):** `build.yaml` +
  csproj Assembly/FileVersion + the meta.json contract pin all moved to 0.2.2.0; Wave A re-packs
  as `CodieCompanion-0.2.2.0.zip`. (History: build.yaml sat at 0.2.1.0 since the muxer-fix
  commit `be75040`, which exists on the owner's box as a box-local build — two distinct
  0.2.1.0 zips would be ambiguous for the CodieHub manifest. Version drift note: this section's
  "released" line still says 0.2.0.0 — no confirmed CodieHub-published release past 0.2.0.0;
  0.2.1.0/0.2.2.0 have only existed as box-local builds so far.)
- **Branch `release/10.11`** (at `379fe6d`, tag `v0.2.2-jellyfin10`, pushed) = last
  10.11-compatible line, created for the Jellyfin 12 retarget (see
  `docs/JELLYFIN12-RETARGET-BRIEF.md`). **Never merge with main** — net8.0 vs net10.0 diverge
  permanently at the retarget; open ONLY for a 10.11 hotfix (fix → bump 0.2.3.0 → pack). The
  retarget runs ON MAIN.

- **Released 2026-11-29 evening — CodieTV 0.2.0.0** (`dist\CodieCompanion-0.2.0.0.zip`): the rename
  wave (owner: "CodieTV everywhere" — plugin display name, page titles, meta.json, CodieHub manifest;
  version 0.1.0.0 → 0.2.0.0; manifest timestamps → 2026-11-29; GUID `7f3c9d21-…` byte-untouched, so
  installs upgrade in place). Full tail run (review caught a runbook pointing at the stale pre-rename
  zip — deleted; slop caught three "Codie Companion" H1 ducks; cleaner swept; Big Head SHIP with
  DLL byte-scan + meta.json verification). Everything below shipped earlier the same day.
  **Announcement posts published 2026-12-01 (Discord + website, the community is now watching).**
- **Shipped 2026-11-29 (BUG-1129 wave, 2 lanes + 1 bounce each):** — **LIVE ACCEPTANCE PASSED same
  day**: Codie comments on live TV playback (real tree, real gate, real hardware). (1) **Library-gate capture fix** —
  capture was `GetTopParent()?.Id`, which is NULL on every real Jellyfin tree (CollectionFolder under
  UserRootFolder has no `IsTopParent`) → **every playback session was silently rejected** (Codie never
  commented; the Channel-based test fixture masked it). Now `ILibraryManager.GetCollectionFolders(item)`
  → CollectionFolder ids "N", whole-set **any-of**, strict fail-closed (PLATFORM-NOTES §14). Tick recheck
  now mirrors the start gate (user + item-type added — R5 "empty users = react to nothing" now enforces
  mid-watch, stops within one tick); gate-rejected re-start runs the full stop (no zombie track reacting
  to the previous item's media); `Track.LibraryIds` refreshes on same-session item changes. Tests rebuilt
  on REAL tree shapes; the regression pin asserts `GetTopParent()` IS null on real trees. (2) **config-ui
  CSS wave** — checkbox/label rows vs Jellyfin 10.11 dashboard collision (legacy label-class markup vs
  repurposed `.emby-checkbox` = hidden input; rows misaligned/wrapped, toggles invisible) + long-name
  overflow clamp (unbreakable names blew out rows → page scrollbar). Dev repro shim added (unshippable,
  verified 3 ways). **Test baseline 608/608** (593 + 15 new). Big Head SHIP on both lanes. Also: `@code27-api`
  skill authored (`.opencode/skills/code27-api/` — device API knowledge for future sessions) and the
  product name settled: **CodieTV**.
- **Shipped 2026-11-26 (FIX-1011):** Jellyfin 10.11.x user-model-drift wave + 1 bounce round.
  Fixed the broken watch→react pipeline + blank dropdowns on 10.11.x (reflection anti-corruption
  probe `Api/UserInfoProbe.cs`, no compile-time `User`/`Users` bind, 10.10 ABI kept), fail-loud
  `GET /Options` → `500 { errCode:"options-unavailable" }`, strict library gate (react only to
  picked libs), friend-gate (pick just-yourself; empty = follow no one), playlist-safe (playlist
  items resolve to their media's library). **Owner-ratified flip:** empty `EnabledLibraries`/
  `EnabledUsers` = **NONE** (react to nothing until picked) — WAVE3-SPEC §2g WORDING PENDING owner
  sign-off. Config-ui: error surfacing (`cfg.load-failed` reuse), "Everyone" toggle fixed,
  hostile-write bar, empty=none rendering, race fence, malformed-shape tolerance. **Test baseline
  593/593** (567 + 26). Big Head **SHIP**.
- **Shipped 2026-11-26:** 3-bug live-hardware wave + 1 bounce round (firmware gate probe,
  unpair characterId, catalog schema validation, executor ownership race). 567/567, pack
  green, format clean, Big Head SHIP.
- **Remote:** `github.com/lovethatbrandx/codietv` (private; renamed from codietube 2027-01-01, local `origin` updated). The gh fine-grained PAT
  cannot see it (selected-repos list predates the repo) — git works via Git Credential
  Manager; add the repo to the PAT's access list to use `gh` CLI on it.
- **Pending owner decisions:** **Q4 conversation-continuity test** (owner, 2026-12-01): talk to
  the Codie mid-watch right after a comment — does it continue the conversation (context feed TTL
  is 20 s refreshed on ticks; recall tools hold the thread)? Log the result; **dialog-quiet
  window (`SkipWhenDialogRecent`, 15 s) — owner reports it doesn't work in practice (reaction
  delay ≈ 30 s sampling; Codie speaks over dialogue that started after its window). Claim removed
  from the release posts. Owner DECIDED 2026-12-01: **leave the code as-is for now** — revisit
  after watching a few things with it on (then fix the timing or remove); Q1–Q3 hardware checks (multipart
  chat-turn signing, `image_text` shape, subtitle coverage — whenever convenient); WAVE3-SPEC §2g
  empty=NONE wording sign-off (behavior ratified, exact words pending) + §2g multi-library **any-of**
  wording ratification (implemented + tested, wording silent on multi-library items); same-session
  cross-content recall leak (recall tools quote the previous item ~2 min after a queue advance — fix
  if wanted; series-continuity may be intended); CSS wrap-quality MINOR (period-hyphen names break
  mid-word on mobile — `overflow-wrap: anywhere` trade-off; polite fix needs JS `<wbr>`); `cfg.lists-unavailable`
  copy gap-report (interim `cfg.load-failed` reused); ~~CodieTube poll close → rename~~ **SHIPPED
  2026-11-29 evening: CodieTV 0.2.0.0 released** (display strings + version + timestamps renamed;
  GUID unchanged, in-place upgrade; stale 0.1.0.0 artifact deleted); MINORs (in-repo regression tests for the executor race — currently pinned only by
  Big Head's temp harness; `_everReady`/`deadPeer` tech-row nuance); mystery of the TWO folders
  created in the Jellyfin plugins dir (owner, 2026-11-29 night — prime suspect: install folder +
  SubtitleWindowProvider's subtitle-extraction cache dir (CacheDirOverride default resolution in
  Registrator — trace where cacheDirectory resolves); alt: old-install leftover); errata ratification across
  R1/R2/W3; two old config-ui MINORs (pack-gate timing flakes, in-flight-Save keystroke edge);
  deferred 10.11 retarget + `targetAbi`-loader question (later wave).
- **Owner roadmap (captured 2026-11-29, not scheduled):** (1) **Plex support** and (2) **Kodi
  support** — new watch→react frontends over the Reactions core (Jellyfin pipeline is
  server-event-driven; Plex = webhooks/notifications, Kodi = JSON-RPC/event clients — spike each
  first); (3) **tray/menubar companion app** — desktop toggle for the plugin (ambient on/off etc.);
  (4) **cold-open title greeting** — SPEC'D already (`docs/FEATURE-COLD-OPEN-BRIEF.md`, owner's
  shaping answers captured 2026-11-26; blocker FIX-1011-USERS shipped today → ready to schedule;
  one open definition: the "new thing vs continue" binge window; needs one §8 copy gap-report);
  (5) **Netflix / YouTube / Crunchyroll support** — investigation only for now (no server-side
  session model; likely per-platform capture agents — browser extension / TV-side hooks; spike
  before scoping). Companion brief also queued: `docs/FEATURE-SCENE-CADENCE-BRIEF.md`. (6)
  **Local-network-only commenting** (owner, 2026-11-29 evening): IP allowlist gate on the session's
  `RemoteEndPoint` — comment only for LAN playback (remote streams silent; "phone on WiFi" falls out
  of the same rule); CIDR config + `WatchFilter` predicate at start gate + tick recheck, fail-closed;
  spike-check the reverse-proxy X-Forwarded-For classification first (channelz domain vs direct LAN);
  needs one §8 copy gap-report. Small wave. (7)
  **Persona override / custom system prompt** (owner, 2026-12-01): a config spot for a
  system-prompt that overrides the default persona (e.g. a "movie critic" Codie) — prompt seam in
  `Codie.Companion.Reactions` PromptBuilder, multi-line config field, §8 copy gap-report; pairs
  with the cold-open brief's personality work.
- **Temp test suites** live in `%TEMP%\opencode\` (uitest = jsdom, bighead = Playwright,
  bighead\harness = executor-race harness) — they die with sessions and are NOT in the repo.
- Playwright runs: kill stale python servers on port 8741 first (stale ones cause FATAL).
