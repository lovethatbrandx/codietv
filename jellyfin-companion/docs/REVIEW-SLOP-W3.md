# Slop check — Wave 3 delta (reviewer: JIAN-YANG, 2026-11-24)

**VERDICT: not hot dog.** Plugin is well-fed overall (error handling everywhere, deliberate fail-silent, specs cited, no placeholders, no console/debugger/TODO in shipped files), but structural validation found dead code in three places. "This is sushi: the plating is beautiful, but three pieces on the plate were never cooked." Mostly a deletion job — small precise map.

State at check: 522/522 green (verified), build 0/0, LAURIE Wave 3 review dispositioned 15/15 (REVIEW-WAVE3.md), prior slop rounds closed.

## STRUCTURAL VIOLATIONS — must-fix

### src\Jellyfin.Plugin.CodieCompanion
- `Config\OptionSnapshot.cs:17,41,43,45,47,50,52` + writes `:66-73,113-121` — **8 dead fields**: `Cadence`, `MemoryCardsEnabled`, `ToolsEnabled`, `EnabledTools`, `ExecutorReconnectPolicy`, `ExecutorReconnectMinutes`, `ReconnectPolicy`, `ReconnectGiveUpMinutes` — all `required`, populated in `From()`, read NOWHERE repo-wide (grep incl. tests: every consumer — ToolIntegrationHost:388/396, MemoryCardService:52, DevicePairingService:70/518/527, ToolIntegrationHost:230 — reads `IConfigSource.Current` directly; ConfigCadencePolicy builds its own CadenceOptions). Half an options-mapping layer filled and never opened.
- `Config\OptionSnapshot.cs:220-221` — `WatchFilter.Matches()` zero callers (LAURIE deferred as deletable — this pass is that cleanup).
- `Device\DevicePairingService.cs:395-396` — `public string Gate => _status.Snapshot().Gate;` never called (WatchCoordinator.cs:642 reads Snapshot().Gate itself); doc comment "used by TestReaction's immediate rejection" is a lie. Dead member + lying comment.

## SLOP VIOLATIONS

- `Device\ToolIntegrationHost.cs:258-261` — fix-narration: "used to both pass the check…" re-states the 🟡8 diff; keep invariant ("claim lives inside this lock"), drop history.
- `Api\StatusResponse.cs:242` — `PairBeginRequest.DeviceId` bound but never read by BeginAsync (server works from saved DeviceBaseUrl; only mock.js:236 consumes it). Dead DTO field.
- `Reactions\ReactionSinkImpl.cs:167,213` — `ToFrameGrab`/`ToSubtitleWindow` production-dead (only Q18 round-trip test calls). Defensible as pinned boundary-conversion API — INFO, leave.

## tests (126) — three defects
- `RegistratorTests.cs:69-80` — **name lies**: `SessionStateSignal_WiresHandlerFailuresToTheHostLogger_WhenOneExists` asserts only `Assert.NotNull(signal)` — never throws a handler, never checks logger. Fix or rename (`...ResolvesWithALoggingProvider`).
- `WatchCoordinatorTests.cs:258` — `Assert.True(world.Subtitles.QueryCount >= 1)` after awaited recall = tautology (recall increments it); the pre-warm it comments about never pinned.
- `ToolIntegrationHostTests.cs:160-161` — `await Task.Delay(400)` then exact `Assert.Equal(2, RequestCount)`: restart backoff is 1 s → slow CI tick flips 2→4. Widen delay or `<= 2`.
- `ControllerContractTests.cs:437` — comment cites "(REVIEW-WAVE3 🟡5)" — ticket-tag residue.

## src\Codie.Companion.Capture (race-fix delta) — CLEAN
Ordering airtight (kill armed before first OCE point; `_started` before stderr redirect can fault; kill/reap safe on never-started; reap can't mask OCE). +5 tests deterministic where claimed (signal-gated WaitArmed, pre-cancelled token, cancel-mid-kill hook), honestly tagged where not (real-process scan). Only nit: `SystemProcessRunner.cs:152-157` narrates the pre-fix bug ("used to sit above handle creation") — trim to invariant.

## config-ui (delta) — functionally clean, comment residue
Old confirm-save fully gone (only :853 useAddress + :1393 manual Save, both legitimate §7); reconcileTest never consults Date.now(); refreshOptions covers paired transition; watchingLabel null-year; rereadConfig zero-write-on-fail holds.
- **Ticket-tag fix-narration — must-fix**: `app.js:111,164,571,926,1242,1284,1342,1470` + `mock.js:10,20,94,161,262,296,310,346,379` — `REVIEW-WAVE3 🔴4/🟡9/🟢13/🟢12`, `LAURIE 🔴1/🔴3` tags re-state the diff inside comments that otherwise explain the why. Strip tags, keep reasoning.
- `app.js:1343` (rereadConfig) vs `:1517` (boot) — duplicated success path ({...DEFAULTS,...loaded} → savedConfig → configLoaded → syncForm → renderToolState) — extract one loader.
- `mock.js:99-121` vs `:387-399` — reset() re-literals every state field (firmware {2.4.1/2.5.0} twice) — one `initialState()` factory removes drift.
- `dev-preview.js`, `README.md` — clean (README's REVIEW-WAVE3 section = deliberate record, accurate).

## Diagnostic residue — CLEAN repo-wide
Zero console.*/debugger/TODO/FIXME in src or config-ui; no #if DEBUG or dev flags outside the designed `?dev=1` gate (mock.js:13 early-return as designed).

## HAND-OFF FOR @thecleaner (in order)
1. Delete 8 dead OptionSnapshot fields + From() initializers (no caller updates — no callers).
2. Delete WatchFilter.Matches (OptionSnapshot.cs:220).
3. Delete DevicePairingService.Gate (:395) + its false doc line.
4. Fix or rename RegistratorTests.SessionStateSignal_WiresHandlerFailuresToTheHostLogger_WhenOneExists (:69).
5. Strip ticket tags (REVIEW-WAVE3 …, LAURIE …) from comments in app.js, mock.js, ControllerContractTests.cs:437 — keep reasoning.
6. Nice-to-haves: tautological assert (WatchCoordinatorTests:258), flake window (ToolIntegrationHostTests:160), fix-narration trims (ToolIntegrationHost:258, SystemProcessRunner:152), boot/rereadConfig dedupe (app.js:1343/1517), mock initialState() factory (mock.js:387), dead DeviceId DTO field (StatusResponse.cs:242).

Investor line: "eight fields filled with water and never poured — they do not laugh, they ask who approved the glass."
