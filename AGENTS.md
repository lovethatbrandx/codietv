# AGENTS.md — CodieTube (CodieCompanion)

Jellyfin plugin (C#/.NET 8, in-process) that makes a CODE27 Codie device react to what's
being watched (ffmpeg frame grabs + subtitle context → in-character comments) plus recall
tools. Working name **CodieTube** (Discord poll open — display-rename wave pending; the
plugin GUID must NEVER change). Distributed as a "spellbook" on CodieHub.

## Repo layout (this directory = repo root)

- `jellyfin-companion/` — THE project: `src/`, `tests/`, `docs/`, `config-ui/`, `pack.ps1`, `dist/`
- `STRUCTURE.md` — canonical requirements (F-numbers). Read before changing behavior.
- `codie-openapi-en.json` — device API contract (firmware 1.6.0). Old firmware contract:
  `codie_stream_play/**/docs/1.5.3/openapi.json` (proves which features are 1.6.0+).
- `local_api.py`, `external_tools.py`, `media_session.py` — device API reference clients
  (request signing, tool catalog, memory cards, media sessions).
- `CodieGameBuddySource-0.1.21/` — third-party reference only. Its
  `codie_host/src/agentd/tools/catalog.mjs` mirrors the device's catalog validation rules.
- Gitignored forever: `CodieGameBuddySource-*`, `codie_stream_play/`, `twitter_read_play/`,
  `bin/`, `obj/`, `dist/`, `*.zip`, `*.log`. Never commit them.

## Hard rules

- **Never invent user-facing copy.** CONFIG-UI-SPEC §8 strings are the product owner's pen;
  missing copy = gap report, not new strings. Same for the failed-unpair copy candidates
  (§8 "Open spec decisions", UNTIL RATIFIED).
- Plugin **id/GUID never changes** (installs update in place). Display name can change.
- `STRUCTURE.md` and `docs/WAVE3-SPEC.md` are contracts — requirement wording changes need
  the owner. `docs/REVIEW-*.md` are historical records — never rewrite them.
- Device credentials never live in this repo; they stay in the Jellyfin plugin config on
  the host machine.

## Build & verification

- `cd jellyfin-companion; .\pack.ps1` — THE release gate: build → test → stage →
  GUID-verify → pack → reopen+set-compare. **A red run leaves NO zip** (fail-closed).
- `dotnet test` for speed. `dotnet format --verify-no-changes` must exit 0.
- Test baseline: **567/567**. Known flaky tests (re-run before concluding red):
  `FrameExtractorTests.cs:413`, `ToolIntegrationHostTests.cs:64`.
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

- **Shipped 2026-11-26:** 3-bug live-hardware wave + 1 bounce round (firmware gate probe,
  unpair characterId, catalog schema validation, executor ownership race). 567/567, pack
  green, format clean, Big Head SHIP.
- **Remote:** `github.com/lovethatbrandx/codietube` (private). The gh fine-grained PAT
  cannot see it (selected-repos list predates the repo) — git works via Git Credential
  Manager; add the repo to the PAT's access list to use `gh` CLI on it.
- **Pending owner decisions:** install + live pair test; CodieTube poll close → rename wave
  (display strings only); MINORs (in-repo regression tests for the executor race — currently
  pinned only by Big Head's temp harness; `_everReady`/`deadPeer` tech-row nuance); errata
  ratification across R1/R2/W3; two old config-ui MINORs (pack-gate timing flakes,
  in-flight-Save keystroke edge).
- **Temp test suites** live in `%TEMP%\opencode\` (uitest = jsdom, bighead = Playwright,
  bighead\harness = executor-race harness) — they die with sessions and are NOT in the repo.
- Playwright runs: kill stale python servers on port 8741 first (stale ones cause FATAL).
