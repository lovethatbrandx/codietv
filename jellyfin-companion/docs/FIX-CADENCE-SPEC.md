# FIX SPEC — reaction-cadence reliability + subtitle extraction (Wave A)

**Status:** **SHIPPED 2026-12-28 — `dist\CodieCompanion-0.2.2.0.zip`** (pack.ps1 green:
build → **683/683** tests → stage → GUID-verify → pack → reopen+set-compare; `dotnet format
--verify-no-changes` exit 0; Big Head **SHIP** after bounce round 1). Owner load / live
verification still pending. The body below remains the Wave A contract, written **before any
code exists** (docs stage) — source line numbers cited in it are design-time references from
that pre-code read and may have drifted; verify against the shipped file before trusting one.
Builders and reviewers work from this document. This is a bug-fix wave; the tail runs
(independent review → slop check → cleanup → user test → docs sync → pack). GUID/display-name
untouched; `STRUCTURE.md` and `docs/WAVE3-SPEC.md` contracts untouched; `docs/REVIEW-*.md`
historical, never rewritten. **No user-facing copy is invented** — every line this wave adds is an
operator/server log line, so CONFIG-UI-SPEC §8 is not engaged and **no §8 gap-report is needed**.

**Platform:** builds and runs on the Jellyfin **10.11.x** ABI (current shipped line; `build.yaml`
= 0.2.2.0 after the Wave A release bump). The **Jellyfin 12 retarget is an explicitly separate
later wave** — nothing here
retargets, and nothing here touches `targetAbi`.

## Problem (owner's reports)

1. **Cadence:** "AmbientIntervalSeconds set to 280 — Codie maybe only comments once; manual time
   tweaks don't work."
2. **Subtitle extraction:** live logs show **60-second subrip (`-c:s srt`) timeouts on every
   stream, retried every tick**. (An older ffmpeg muxer failure — exit 234 from the undeclared
   output muxer — is **already fixed in 0.2.1.0** (`be75040`) with its regression test; verify
   only — see D3a.)

## Root cause — the seek bug

`src/Codie.Companion.Reactions/CadencePolicy.cs:87-92`, the drift math:

```csharp
double drift = (signal.Position - lastPos).TotalSeconds - (now - lastAt).TotalSeconds;
if (Math.Abs(drift) >= _options.SeekTolerance.TotalSeconds)   // SeekTolerance = 5 s (ICadencePolicy.cs:21)
{
    Schedule(now);                                            // _nextDue = now + interval (+jitter)
}
```

`_lastPositionAt` (`lastAt`) is refreshed **on every Evaluate** (`CadencePolicy.cs:96` — reached on
every 1-second WatchCoordinator tick), while `track.Position` only advances when the client sends a
progress report (`WatchCoordinator.OnPlaybackProgress`, `:240`). So at the tick where a late report
is first observed:

- `signal.Position - lastPos` = the **whole inter-report gap** (the position advanced once, in a
  lump, since the previous observed position);
- `now - lastAt` ≈ 1 s (lastAt is just the previous tick);

⇒ drift ≈ gap − 1. **Any inter-report gap ≥ 6 s reads as a fake seek** (|drift| ≥ 5 s) →
`Schedule(now)` → `_nextDue = now + interval` **on every report**. With AmbientIntervalSeconds = 280
and reports arriving every ~10 s, `_nextDue` is re-pushed ~280 s into the future before it can ever
come due → **cadence may never fire**, and a manual interval tweak is swallowed by the same
mechanism.

| Wall clock | Position (client reports every ~10 s) | `drift` at that tick | Verdict |
|---|---|---|---|
| t=0 (report) | P | — | schedule |
| t=1..9 (ticks) | P (static) | −1 (Δpos 0 vs 1 s elapsed) | no reset |
| t=10 (report first seen) | P+10 | +10 − 1 = **+9 ≥ 5** | **fake seek → Schedule** |
| every later report | … | ≥ +5 | **fake seek → Schedule again → never due** |

**Arithmetic note (why this is not the whole story):** regular ≥6 s gaps predict **zero** comments
under the bug, but the owner saw ~one — so coexisting causes are plausible and expected: the
60-second subtitle stalls (D3) **mask** the drift pattern while they last (the tick loop is blocked
inside the subtitle await; position advances with wall clock, so the first post-stall drift ≈ 0),
and an external nudge flood (mine-with-codie operational issue, different repo) can hold
`DeviceBusy` on an otherwise-due tick. **D1 exists precisely to name the actual cause live** — the
numbers in the log, not this document, are the verdict on the owner's box.

## Deliverables

### D1 — Cadence verdict diagnostics (operator logs; no product copy)

All logging lives in **WatchCoordinator** — the ONLY logger (Seam 1). Transition state
(last-logged reason) also lives there. Inventory:

| # | Site | Level | What | Style |
|---|---|---|---|---|
| 1 | ambient decision handling (`:464-492`) | Information | **Seek-reset line with numbers**: drift seconds, Δpos, elapsed-since-last-position-change (from `decision.Diagnostic`) | every seek event |
| 2 | ambient decision handling | Information | **Due-but-blocked transitions** for exactly five reasons: `DialogQuiet`, `HourCapReached`, `DeviceBusy`, `DeviceUnavailable`, `FrameUnavailable` | **transitions only** — log on entry into the blocked state (including the first), silent on steady repeats; re-logs only after leaving and re-entering |
| 3 | after `SubmitAsync` + `RecordOutcome` (`:484-485`) | Information | **Attempt outcome + resulting next-due** | every attempt (an attempt is an event) |
| 4 | turn-lock drop (`:477`) | Information (**was** LogDebug) | ambient turn dropped — device slot busy | event |
| 5 | start-gate recheck silent return (`:393-400`) | Information | reaction path gated this tick (user / item-type / library / schedule) | **both edges** — transition into the gated state AND when it clears (ratified by spec author at review: symmetric edges, matches the build brief) |
| 6 | AmbientEnabled / firmware gate (`:419`) | Information | reaction path skipped (toggle off / firmware-too-old) — position record and feed keep ticking (F19 unchanged) | **both edges** — transition into the skipped state AND when it clears (ratified as above) |

- **Never logged:** per-tick **`NotDue`** (spam — it is the steady state of a healthy cadence).
- **Subtlety — read the diagnostic, never the reason:** a verdict of `NotDue` **carrying a
  `SeekReset` diagnostic IS logged** (item 1). `NotDue` is excluded **only** from blocked-transition
  logging (item 2). A seek tick is always `NotDue` by construction (`Schedule` pushes `_nextDue`
  past `now`), so excluding the reason wholesale would swallow every seek line.
- Item 2 exists because `DeviceBusy` and `HourCapReached` return **on every 1-second tick**
  pathologically — without transition-only style they would flood the log exactly like `NotDue`.
- Item 3 makes `RecordAttempt(success: false) → full-interval cooldown` **visible for the first
  time** (the failure branch schedules `now + Interval`, no jitter — today invisible in logs).
- Item 5 is the per-tick mirror of the start gate: today a bare `return`, so a mid-watch un-pick
  (FIX-1011 R5) makes Codie go quiet with zero trace. Item 6 distinguishes "off by config /
  firmware-gated" from "cadence quiet".

### D2 — Seek fix: anchor drift to observed position changes only

In `CadencePolicy.EvaluateLocked`:

- Run the drift check **only when `signal.Position` changed since the last Evaluate**.
  `Δpos == 0` → **skip the check and do not touch the anchor** (this also fixes today's slow-tick
  false seek).
- **Drift formula unchanged** (`:87`); `SeekTolerance` unchanged; **`ConfigCadencePolicy` untouched
  on this path**; **no new `PlaybackSignal` field**.
- Real seeks still reset **both directions** (forward and backward — `|drift|`).
- F15 paths keep `Schedule(now)` **before** the drift block and **also re-anchor**:
  - **session reset (`:51-60`)** — already nulls `_lastPosition`/`_lastPositionAt` before
    `Schedule`; keep that (null anchors are the re-anchor);
  - **resume from pause** — **RESUME SEAM (spec-author ruling, Big Head bounce round 1):**
    the in-policy resume branch (`:75-79`) is unreachable in the shipped path (the tick loop
    returns before `Evaluate` when the phase is not Watching, and the engine short-circuits
    `Paused` before cadence — so the policy never sees `Paused`), and the Δpos==0 skip means
    NOTHING else resets cadence at resume — pre-wave, only the phantom-seek path did, so the
    skip introduced a regression (pause past `nextDue` → immediate attempt at resume; proven
    against a pre-wave control). Mechanism: **`OnResume(now, position)` method seam — NOT a
    `PlaybackSignal` field** (the no-new-field constraint stands; a method sidesteps the
    default-value trap Gavin flagged). `ICadencePolicy.OnResume` → `Schedule(now)` + re-anchor
    to `(position, now)` under `_sync`; `IReactionEngine.OnResume` forwards;
    `ConfigCadencePolicy` return-forwards. `WatchCoordinator` detects the resume edge
    (suspended-phase return sets a flag; first Watching tick calls `engine.OnResume` BEFORE
    `DecideAsync`, then clears it) — flag also cleared on playback start / owner change. The
    in-policy resume branch stays (F15 tests drive it directly, green unmodified). Side
    benefit: the ruling-(2) phantom seek line at resume disappears (anchor refreshed at
    resume → first post-resume drift ≈ 0). Required facts: policy-level OnResume → NotDue on
    the resume tick; coordinator E2E — pause past nextDue → resume with frozen position →
    NO immediate request (Big Head's HammerA A1/B2 as the repro).
- Consequence: `_lastPositionAt` becomes "time of last **observed position change**" — the anchor
  D1's elapsed number reads from — instead of "time of last Evaluate".
- **PROOF-OF-CAUSE:** a unit test simulating a **~10-second-report client** that **fails against
  pre-fix code** (fake seek every report → never due). The pre-fix proof lives **in this test**, not
  in live logs.

### D3 — Subtitle extraction

**(a) VERIFY ONLY — no code.** The `-f srt` muxer fix (explicit muxer; ffmpeg exit 234 from the
hidden `.srt` extension) and its regression test `EmbeddedExtraction_DeclaresSrtMuxer_Explicitly`
(`SubtitleWindowProviderTests.cs:239`) **already shipped in 0.2.1.0 (`be75040`)**. Do not
duplicate, do not revert; the wave's test gate re-runs it.

**(b) In-memory failure backoff.**

- New **`SubtitleExtractionBackoff`** — `internal`, owned by `SubtitleWindowProvider` (a field
  **parallel to `_cache`**). `EmbeddedSubtitleCache` stays **success-only** (commit on success,
  unchanged); the backoff observes failures only.
- Keyed **`(source.Path, stream index)`** → **item change auto-misses** (different key = no entry =
  attempts normally).
- **`ResetBackoff()`** — new member on **`ISubtitleWindowProvider`**, called from
  **`WatchCoordinator.OnPlaybackStart`, before `PrewarmSubtitles`, for session change**.
  Implementers to update: `SubtitleWindowProvider` (real) and `FakeSubtitleProvider`
  (`TestWorld.cs:136`, test double).
- Delay ladder = **internal constants** — **no config fields, no schema/UI surface**. (Rung
  durations are the build's call; the architecture pins the shape, not the numbers.)
- **Short-circuit BEFORE the shared ffmpeg `SemaphoreSlim`** — the gate at
  `Registrator.cs:101-103` is **one** `SemaphoreSlim(1,1)` shared by the frame extractor
  (`:105-108`) **and** the subtitle provider (`:116-123`): a hung 60-s extraction holding it
  **starves frame grabs too**. A backing-off candidate returns `ExtractionFailed` without touching
  the gate and without invoking the runner.
- Logging (all via `ICaptureLogger`, which stays **Warn-only**): **first failure loud with full
  stderr; attempts 2..N silent; one give-up line** when the ladder is exhausted. Give-up is
  **per-session, not permanent** (restart clears; `ResetBackoff()` re-arms). The backoff is
  **in-memory, never persisted** — a plugin/host restart clears it. "First loud, later quiet" is
  achieved by **not logging** — **never** by adding a Debug level.

**(c) stderr on timeout.** `SystemProcessRunner` **already returns partial stderr on timeout**
(`SystemProcessRunner.cs:177`) — include it in the timeout warning at
**`SubtitleWindowProvider.cs:340`** (today it logs only `Describe(candidate)`). **Empty stderr
gets a distinct marker** (ffmpeg may hang silently — an empty string must not be
indistinguishable from "no message captured").

### D4 — Stale-position re-read

`RunTickAsync` captures `position` at **`:402`**, *before* the subtitle await at **`:426`**. After a
60-second extraction stall the reaction/dialog/frame are built against a minute-old moment. Fix:
**fresh locked read of `track.Position` at the `:454` signal-construction site** (under `_sync`), so
the `PlaybackSignal` — engine decision, quiet check, `request.Position` — reflects the position
**after** the await.

```mermaid
flowchart LR
    A["position captured :402"] --> B["subtitle await :426<br/>(may stall 60 s;<br/>track.Position keeps advancing)"]
    B --> C["TickFrameSource :443<br/>(feed path stays<br/>tick-start-anchored — non-goal)"]
    C --> D["signal built :454<br/>FRESH locked read<br/>of track.Position"]
    D --> E["DecideAsync :464"]
```

The **`:732` TestReaction site is already fresh** (it reads `track.Position` at construction, after
its own subtitle await at `:708-710`) — **untouched**.

## Files

- `src/Codie.Companion.Reactions/ICadencePolicy.cs` — Seam 1 (`CadenceDiagnostic` beside
  `CadenceVerdict`, optional third param), Seam 2 (`RecordAttempt` → `DateTimeOffset`),
  `OnResume` (resume seam)
- `src/Codie.Companion.Reactions/CadencePolicy.cs` — D2 (anchor logic, diagnostic values),
  `OnResume`
- `src/Codie.Companion.Reactions/ReactionEngine.cs` — Seam 1 (copy at six return points), Seam 2
  (`RecordOutcome` → `DateTimeOffset`), `OnResume` forward
- `src/Codie.Companion.Reactions/ReactionDecision.cs` — Seam 1 (the decision carries `Diagnostic`)
- `src/Codie.Companion.Reactions/IReactionEngine.cs` — Seam 2 signature, `OnResume` signature
- `src/Codie.Companion.Core/Playback/WatchCoordinator.cs` — D1 (all logging), D4 (fresh read),
  `ResetBackoff()` call site, `_resumePending` resume seam
- `src/Codie.Companion.Core/Config/OptionSnapshot.cs` — `ConfigCadencePolicy` forwards Seam 2
  return and `OnResume`
- `src/Codie.Companion.Capture/Subtitles/ISubtitleWindowProvider.cs` — `ResetBackoff()` member
- `src/Codie.Companion.Capture/Subtitles/SubtitleWindowProvider.cs` — D3(b) backoff, D3(c) timeout
  stderr
- `src/Codie.Companion.Capture/Subtitles/SubtitleExtractionBackoff.cs` — D3(b) ladder (new file)
- `tests/` — see Test plan

## The two seams (name them exactly; builders must not improvise)

### Seam 1 — verdict seam (`CadenceDiagnostic`)

- **`CadenceDiagnostic`** record lives in **`ICadencePolicy.cs`, beside `CadenceVerdict`**.
  Fields: `SeekReset`, `SeekDriftSeconds`, `SeekDeltaPositionSeconds`, `SeekElapsedSeconds`,
  `QuietLineCount`, `QuietNearestOffsetSeconds`.
- **`CadenceVerdict` gains an optional third parameter** (the diagnostic) — existing two-argument
  construction sites stay valid.
- **`ReactionEngine` copies `verdict.Diagnostic` onto the decision at ALL SIX post-Evaluate return
  points** — `ReactionEngine.cs:67` (cadence skip), `:73` (filter), `:80` (`DeviceBusy`), `:85`
  (`DeviceUnavailable`), `:100` (`FrameUnavailable`), `:154` (built) — so a seek event survives
  later filter/gate/frame skips and reaches the logger no matter where the decision stopped.
- `ConfigCadencePolicy` forwards free (`Evaluate` unchanged).
- **WatchCoordinator is the ONLY logger** — the **Reactions project stays logger-free (zero
  `Microsoft.Extensions.Logging`)**; the diagnostic is data, the log line is Core's.

### Seam 2 — outcome seam (next-due returns)

- **`ICadencePolicy.RecordAttempt`** and **`IReactionEngine.RecordOutcome`** change from `void` to
  returning **`DateTimeOffset` — the resulting next-due** (failure branch = `now + Interval`, no
  jitter).
- Ripple **audited**: every current call site is a statement call (`ReactionEngine.cs:170,174`;
  `WatchCoordinator.cs:485,800`; the `ConfigCadencePolicy` forward; tests) — unaffected; **no
  fakes** implement either interface (implementers: `CadencePolicy`, `ConfigCadencePolicy`,
  `ReactionEngine` only); **no contract pins** reference these signatures.

## Deliberate non-goals

- **Dialog-quiet semantics untouched.** D1 logs exactly **five** blocked reasons; **`NoDialog` and
  `BlockedContent` are deliberately excluded** (confirmed by the spec author) — they are
  filter-contract states, not cadence-due states.
- **Ambient turn admission unchanged** (`:475-491`) — log level only (Debug → Information).
- **No config/UI/schema changes** — backoff constants are internal; no §8 strings, no gap-report.
- **Diagnostic-path attempt logging** (`RunEngineDiagnosticAsync`, `WatchCoordinator.cs:799-800`)
  is **left off** — spec-silent, possible follow-on. (Note for that follow-on: **diagnostic turns
  DO advance cadence** — they call `RecordOutcome` → `RecordAttempt` at `:800`.)
- **Feed-path frame position** (`TickFrameSource._position`, constructed at `:443`, used by
  `EnsureFrameAsync`) stays **tick-start-anchored** — accepted residual.
- **mine-with-codie nudge flood** — operational-only, different repo.
- **Jellyfin 12 retarget** — separate wave.

## Owner pre-brief (read before enabling the extraction fixes)

The extraction fixes will **unmask dialog-quiet for the first time on embedded streams.**
`ReactionSinkImpl.ToDialogWindow` maps `ExtractionFailed → null` today
(`ReactionSinkImpl.cs:203-206`), which means `CadencePolicy.HasQuietWindowDialog` **never actually
ran for embedded streams** (a null window skips the quiet check at `CadencePolicy.cs:111`). The
owner's separate complaint that the quiet window "doesn't work" **shares this root cause** — on
embedded-subtitle streams there was no window to be quiet about.

Once extraction works, **quiet-window activates and may block comments in dialogue-dense scenes**
(15 s each side of the position; `SkipWhenDialogRecent` default on). That is intended semantics,
not a regression — but it becomes *visible* for the first time. The D1 `DialogQuiet` transition
lines carry **`QuietLineCount` (lines in window) + `QuietNearestOffsetSeconds` (nearest line
offsets)** precisely so any later semantics change (an owner complaint about over-blocking) is an
**informed owner call** made with numbers, not a guess.

## Test plan (prove the bug CLASS, not the happy path)

- **`CadencePolicyTests`** (extend):
  - **Repro fact:** a ~10-second-report client (1-s Evaluate ticks, position +10 s every 10
    ticks) — **fails against pre-fix code** (fake seek per report → never due), passes post-fix
    (due at the interval). This test IS the pre-fix proof (D2).
  - Same-position, long-elapsed tick → **no reset** (anchor untouched).
  - Slow-tick static position → **no reset**.
  - Backward seek → **still resets** (`|drift|`).
  - Diagnostic numbers: `SeekReset`/`SeekDriftSeconds`/`SeekDeltaPositionSeconds`/`SeekElapsedSeconds`
    exact; quiet-context verdict carries `QuietLineCount`/`QuietNearestOffsetSeconds`.
- **`ReactionEngineTests`** (extend): diagnostic copied onto decisions at skip **and** built return
  points; `RecordOutcome` returns next-due (success = jittered draw, failure = exact
  `now + Interval`).
- **`OptionsAndFilterTests`** (extend): `ConfigCadencePolicy` forwards the new return values.
- **NEW `WatchCoordinatorDiagnosticsTests.cs`:** blocked reason logged **once across 2+ ticks**
  (transition-once); **`NotDue` never logged**; gate-edge logging (transition into the `:393-400`
  gated state); attempt line **carries next-due**; turn-drop line **at Information** (level
  asserted).
- **`SubtitleWindowProviderTests`** (extend): backoff short-circuit **skips gate + runner** —
  assert an injected `SemaphoreSlim.CurrentCount` **stays 1** (never acquired) and the runner was
  not invoked; give-up = **single line**; first failure logs **full stderr**; timeout line includes
  stderr, **empty-stderr marker** distinct; `ResetBackoff()` re-arms; item change auto-misses (new
  key attempts).
- **`WatchCoordinatorTests`** (extend): stale-position re-read via a **`FakeSubtitleProvider`
  `OnQuery` hook** (hook mutates `track.Position` mid-await; assert the built request/signal
  carries the fresh position). The fake gains the `OnQuery` hook and the `ResetBackoff()` member.
- **Gate:** `pack.ps1` green (build → test → stage → GUID-verify → pack → reopen+set-compare; **a
  red run leaves NO zip**), `dotnet format --verify-no-changes` exit 0, baseline **683/683**
  (the pre-wave 608/608 + Wave A facts; verified green 2026-12-28, zip
  `dist\CodieCompanion-0.2.2.0.zip`). Known flakes — **re-run before concluding red**:
  `FrameExtractorTests.cs:413`, `ToolIntegrationHostTests.cs:64`. One NEW transient observed
  **once** during the wave and never reproduced: `ControllerContractTests.TestReaction_WhenAccepted_Is200Ok`
  — passed on re-run and in the pack; owner note for @gilfoyle (open item, not a blocker).
- **Ratified review rulings (spec author, Laurie review):** (1) transition-state clear added on
  the gate-blocked and ambient-skip early-return edges, so a block re-logs after the path leaves
  and re-enters a gated state (fix round; **extended in bounce round 1**: each enter-block also
  clears the OTHER transition state, so gate↔ambient cross-edges can't print a false "reactions
  resume" or swallow a skip re-log — Big Head MINOR #2); (2) ~~pause→resume phantom "seek
  reset" line accepted~~ **SUPERSEDED in bounce round 1**: Big Head's pre-wave control proved the
  resume path regressed (immediate attempt at resume), so ruling (2)'s "cadence outcome is
  correct" was wrong — the resume seam above fixes the outcome AND eliminates the phantom line
  (anchor refreshed at resume); the in-policy resume branch stays dead in production by design
  (direct-drive tests only); (3) items 5/6 log BOTH edges (see table); (4) D4 residual: after a
  stall the subtitle window stays tick-start-anchored while the quiet check runs at the fresh
  position — `DialogQuiet` can under-block on that one tick; confirmed intended, `QuietLineCount`
  numbers make it visible live if it matters; (5) **gate-cleared accuracy (bounce round 1,
  ratified):** the gate-cleared line is conditioned on `ambientSkip is null` — while the
  reaction path is still skipped (AmbientEnabled off / firmware-too-old) a gate clear must NOT
  claim "reactions resume"; the ambient-skip line carries the truth until the path actually runs;
  (6) **deferred resume consumption (deliberate, bounce round 1):** `_resumePending` is consumed
  only on a tick that reaches the engine — ambient-off at resume defers `OnResume` until
  reactions re-enable, so the fresh interval starts from when reactions actually resume (never
  from a skipped tick); (7) **accepted residuals (Big Head + spec author, bounce round 1):**
  (a) a sub-tick pause — pause+resume entirely between two consecutive ticks — never arms the
  resume flag (a blip must not restart the clock); (b) a pause entirely inside a
  subtitle-extraction stall can produce at most one early comment. Both accepted, not bugs.
- **Ratified exception (spec author, during build):** exactly one existing assertion is edited —
  `CadencePolicyTests.ConcurrentEvaluateAndRecordAttempt_NoExceptions_CapMathCoherent` final
  assertion `NotDue` → `None` (+ comment). The old assertion only passed because of the false-seek
  bug D2 removes (static position, 7200 s elapsed → phantom reset → NotDue; absent the bug the
  eval is due — last attempt ≈T0, interval 90 s, cap window rolled off). It is a cap-coherence
  test, not an F15 test; all F15 tests stay green unmodified (stop-and-report condition
  unchanged).

## Constraints

- Plugin **GUID never changes**; display name unchanged. **No invented user-facing copy** (all new
  lines are operator log lines). Device credentials never in the repo.
- Release gate = `jellyfin-companion/pack.ps1`. `STRUCTURE.md` / `docs/WAVE3-SPEC.md` = contracts
  (owner's pen). `docs/REVIEW-*.md` = historical, never rewrite. **AGENTS.md is touched only at
  the docs-sync stage** (open item 1 below — closed 2026-12-28).

## Definition of Done

`pack.ps1` green (**683/683**), format clean, **Big Head SHIP** — build-side DoD met 2026-12-28
(zip `dist\CodieCompanion-0.2.2.0.zip`); the owner's-box checklist below is the remaining
live-verification step: the D1 log lines name the actual cause of the silent cadence (seek-reset
numbers vs DeviceBusy vs stall-masked), a ~10-second-report client produces comments on cadence
again, subtitle extraction no longer re-runs a 60-second hang every tick (first failure loud →
quiet → one give-up line), and a post-stall reaction carries a fresh position.

## Docs-sync open items (closed at the 2026-12-28 docs sync)

1. **AGENTS.md "Current state" drift** — CLOSED: Current state + test-baseline line updated
   (Wave A entry, 683/683 baseline, version-drift flag as an open item for the owner/Richard).
2. **`docs/PLATFORM-NOTES.md`:** cadence diagnostics + subtitle backoff notes — CLOSED: added
   as §16 (operator-facing behavior: transition-only logging and what the lines mean,
   backoff/give-up lifecycle, resume-seam silence, D4 residual).
