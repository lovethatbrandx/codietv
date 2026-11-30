# FIX-1011 docs-first pack — R4 copy gap-report, docs-sync change list, support note

**Status:** docs-first pass for the FIX-1011 wave (lists blank on Jellyfin 10.11.x). Written
before code exists, from `docs/FIX-1011-USERS-SPEC.md` (the wave contract), CONFIG-UI-SPEC
§8/§11, `config-ui/strings.js`, and `config-ui/app.js`. **No user-facing copy is invented
here** (AGENTS.md hard rule): anything missing from CONFIG-UI-SPEC §8 is gap-reported to the
spec owner in §8's own "Open spec decisions" style — candidate strings below are marked
**UNTIL RATIFIED** and are not law.

Three parts: (1) the §8 gap-report for R4's "lists unavailable" message, (2) the docs-sync
change list for after Big Head SHIP, (3) a support note for the "lists blank" symptom.

> **POST-SHIP CORRECTION (2026-11-26, FIX-1011 docs sync).** Mid-wave the owner **ratified the
> empty-set semantics FLIP**: empty `EnabledLibraries`/`EnabledUsers` = **NONE** (react to nothing
> until explicitly picked), **not** "watch ALL". This supersedes **Part 1 §1.5.2 item 2, Part 3's
> "Impact" paragraph, and Part 4 item 4** of this pre-wave pack — correction markers added at each
> spot, original analysis retained below them. §4.1's prose ("Codie simply comments on nothing")
> turned out to be the product truth; WAVE3-SPEC §2g's replacement wording is pending the owner's
> pen (the §2g contract text is untouched). Part 2's docs-sync change list was executed as written;
> Part 1 (gap-report) and the rest of Part 3 stand.

---

## Part 1 — §8 copy gap-report: R4 "lists unavailable" notice

**What R4 asks copy to do:** when `GET /CodieCompanion/Options` fails (any reason), show ONE
clear "lists unavailable" message; never silently render empty lists. Both failure paths:
`boot()`'s `api.options().catch(() => options)` (`app.js:1673`) and `refreshOptions()`'s
catch (`app.js:588`, which today keeps stale boot-era lists with no notice).

### 1.1 Key-or-reuse

Survey of the ratified §8 table (`config-ui/strings.js` mirrors it 1:1):

| Candidate key | Verdict | Why |
|---|---|---|
| `cfg.load-failed` — "Couldn't load the settings — refresh the page to try again." **[ratified]** | **REUSE (interim)** | Its ratified purpose (gap log entry 23) is exactly this failure class: a server read failed, the page cannot show real state, refresh is the retry. Already renders in the save bar (`app.js:1683` boot read-failure, `app.js:1491` post-action re-read failure) and the pairing hero (`app.js:703`). |
| `cfg.save-failed` / `cfg.save-error` | No | Save verb. Nothing was saved. §7 and gap entry 23 pin "load failure is not a save failure" — this was the pre-round-2 bug. |
| `cfg.watch-empty` — "Nothing yet — pick at least one library." | No (and must NOT render over a failed list) | It asserts a user-choice state ("pick at least one") over a load failure and blames the user for a server error. §5.2 tone contract: no blame, state what IS. See §1.5. |
| `pair.search-failed`, other `pair.*` | No | Device-discovery vocabulary, wrong surface. |
| `st.error`, `test.failed` | No | Device-status / test-reaction vocabularies (§5.1 / §6). |

**Verdict:** no ratified §8 string names the *lists* failure precisely. Interim: **reuse
`cfg.load-failed` verbatim** (valid — see §1.3). Follow-up: **one new key** gap-reported
below (§1.4) for the owner's pen.

### 1.2 Render slot — owner decides (§8 "Open spec decisions" precedent)

R4 says "one clear message". Candidates:

| Slot | Precedent | Assessment |
|---|---|---|
| **A. Save-bar status text** (`#save-status` / `saveStatusText()`) | The established load-failure slot: §7 "Load failure is not a save failure" renders `cfg.load-failed` in the bar; gap entry 23 ("renders this (load bar, pairing panel)") | **Recommended interim.** One line, already the load-error vocabulary, survives both failure paths. |
| B. Pairing panel hero | `app.js:703` (unconfigured + settings never loaded) | Right for that state only; wrong place for a paired user whose lists failed. Keep as-is, don't extend. |
| C. Inline note in "What it watches" (§4.1 note slot — where `cfg.watch-empty` renders) | §4.1's inline-note rhythm | Most lists-precise; natural home for a future lists-specific string. Owner may prefer it at ratification. |
| D. Status row (§5.1) | — | Rejected: §5.1 rows describe the *device* (§5), not page loads. |

**Interim (this wave), recommended and to be ratified: A — the save bar**, exactly once per
failure event, covering both `boot()` and `refreshOptions()` paths. If the owner later wants
list-local messaging, the follow-up string can move to slot C — that is a two-sub-decision
(shape of the failed-Unpair open decision): which key/copy **and** where it renders.

### 1.3 Ship policy — is the interim reuse legitimate under §8? Yes.

The FIX spec's interim policy: reuse ratified `cfg.load-failed` copy verbatim now; gap-report
the precise "lists unavailable" string as follow-up. Validation:

1. **Reuse is not invention.** §8's law forbids *inventing* user-facing copy. `cfg.load-failed`
   is ratified (2026-11-24 docs sync, gap log entry 23) and is being reused verbatim, for its
   ratified meaning, in its ratified slot family. Precedent for pure reuse with zero new keys:
   config-ui README gap log rounds 3 and 4 — "All three bugs are served by §8 strings that
   already exist (ratified) … No gap-fill key was added."
2. **The failure class matches the string's ratified purpose.** Entry 23 exists for "a server
   read failed → the page cannot honestly show state → refresh is the retry." An Options
   fetch is a server read of the settings surface. Same class, same honesty shape.
3. **Known precision gap (why the follow-up is owed):** when `loadConfig()` succeeds but
   `Options` fails, "Couldn't load the settings" under-describes (the settings loaded; the
   lists didn't), and "refresh the page to try again" coexists with a still-armed Save (R6
   allows preserve-on-save). Imprecise but honest beats the current bug (silence) — that is
   exactly the trade R4's ship policy makes. The follow-up string should name the lists and
   fit the "lists degraded, rest of the form saveable" state.

**Exact reuse statement (what ships this wave):**

- **String:** `cfg.load-failed` = *"Couldn't load the settings — refresh the page to try
  again."* (§8 → Settings labels & notes, **[ratified]**; `strings.js:196`.)
- **Where:** save-bar status text (§1.2 slot A), shown once on any Options failure — boot
  fetch (replacing `app.js:1673`'s silent `.catch(() => options)`) and post-pair
  `refreshOptions()` (replacing `app.js:588`'s silent catch). The pairing-hero render
  (`app.js:703`) is unchanged. No other string is used, changed, or added; `strings.js` and
  `index.html` need no copy changes this wave.
- **Not where:** never in the lists' own empty-state slot (`cfg.watch-empty` must not render
  over a failed list — §1.5).

### 1.4 Follow-up gap — candidates **UNTIL RATIFIED** (gap-report style; nothing below is law)

The precise "lists unavailable" string, for the owner's pen. Suggested key: **`cfg.lists-unavailable`** (aligns with the backend's stable `errCode: "options-unavailable"`; the
owner may prefer `cfg.options-unavailable` for symmetry).

| Candidate | String (voice-matched to §8; composes with nothing — this is a page-load fact, not a device error) |
|---|---|
| A — names the lists, mirrors `cfg.load-failed` | "Couldn't load your libraries and users — refresh the page to try again." |
| B — names all three lists | "Couldn't load the library, user, and language lists — refresh the page to try again." |
| C — names the likely cause | "Couldn't load your libraries and users. This Jellyfin version may need a plugin update — refresh the page to try again." |

Whoever ratifies also decides: the render slot (save bar, "What it watches" inline note, or
both), whether the message should differ when *some* lists loaded (the wave builds all-or-nothing fail-loud — R3 — so likely no), and whether the copy should be errCode-aware
(`options-unavailable` is stable server-side; the message needs no error code per §5.2).

### 1.5 Collisions & flags (recorded for the owner)

1. **`cfg.watch-empty` collision.** On a failed list, `renderLibraryList()`'s note logic
   (`app.js:408`) would show "Nothing yet — pick at least one library." if the saved
   `EnabledLibraries` is empty — asserting a user-choice state that never loaded. R4's
   honesty rule ("never silently render empty lists") implies the note is suppressed while
   lists are degraded. Behavior decision for the build; **no copy change**; ratify alongside
   the render slot.
2. **§4.1 prose vs §2g empty-set semantics (pre-existing, out of wave, errata candidate).**
   **POST-SHIP CORRECTION (2026-11-26): resolved the OTHER way — the owner ratified empty = NONE,
   so §4.1's prose is the product truth and WAVE3-SPEC §2g is the text being corrected
   (replacement wording pending the owner's pen). Retained pre-wave analysis below.**
   §4.1 says an empty library selection means "Codie simply comments on nothing", but
   WAVE3-SPEC §2g / `OptionSnapshot.cs:112,138,141` (and FIX spec R5) pin empty
   `EnabledLibraries`/`EnabledUsers` = **watch ALL**. Support must answer per §2g (Part 3).
   Fixing §4.1's wording is a spec change — owner's call.
3. **R6 adjacency (no copy, but affects what the message accompanies).** The "Everyone"
   auto-check from `[].every(...)` (`app.js:414`) means a failed users list currently shows
   "Everyone" ticked with no users beneath it. After the R6 fix the message stands next to
   non-asserted, preserved selections — no new copy needed, but the support note describes
   both shapes (pre/post fix).

---

## Part 2 — Docs-sync change list (runs after Big Head SHIP)

Precision list of doc drift caused by this wave. `docs/REVIEW-*.md` are historical — **never
rewrite**. `STRUCTURE.md` and `docs/WAVE3-SPEC.md` are contracts — wording changes need the
owner.

### 2.1 `docs/CONFIG-UI-SPEC.md` §11 (page ↔ server contract)

1. **Endpoint table:** `GET /CodieCompanion/Options` line gains the failure shape:
   **non-2xx, explicitly-JSON `{ errCode: "options-unavailable" }`**; **never a 200 with
   partial or empty lists** (R3 fail-loud all-or-nothing — a 200 `users:[]` is
   indistinguishable from genuinely-empty and is dishonest).
2. **"GET /Options (Wave 3)" paragraph:** add the failure-mode sentence and record how
   `IntegrationId` survives a failed Options call **as actually built** (R3: never dropped by
   a Jellyfin API failure; the UI has the `config.IntegrationId` fallback —
   `refreshOptions()` `app.js:589`). Match the built behavior, not the spec's shorthand.
3. **errCode vocabulary paragraph** ("errCode values for Pair/Begin & Pair/Confirm map 1:1…"):
   note `options-unavailable` as the Options endpoint's `errCode`. `errCode`/`errKind` remain
   separate vocabularies (WAVE3-SPEC §0b); the page maps the Options failure to the §8 notice
   regardless of slot.
4. **REVIEW-WAVE3 finding #11 write-back items (Discover/Options/status-code/empty-set/Q18):**
   the current §11 already carries paragraphs for all five (manual-only Discover, status-code
   convention, empty-set semantics, Q18 mapping). At docs-sync: verify each against the
   shipped (post-fix) controller and either mark verified or report residual mismatches to
   the owner as errata — the REVIEW record itself stays untouched (its "🟢11 pending" row is
   history; errata ratification is the owner's process, on the AGENTS.md pending list).

### 2.2 Jellyfin 10.11.x version/compat note

Home: `docs/PLATFORM-NOTES.md` (currently "Jellyfin 10.10 platform notes") — add a section,
or a sibling note if the owner prefers the 10.10 doc stay pure. Content (from the FIX spec's
version table — facts only):

| Jellyfin | `IUserManager.Users` | `User` entity namespace |
|---|---|---|
| 10.10.x (compile target) | `Users` → `IEnumerable<Jellyfin.Data.Entities.User>` | old |
| 10.11.8 | `Users` present, returns `IEnumerable<Jellyfin.Database.Implementations.Entities.User>` | moved |
| 10.11.9+ | `Users` **removed** (`GetUsers()` / `GetUsersIds()`) | moved |

Plus: the throw is at method-JIT time (escapes the action's own try/catch → Jellyfin
`ExceptionMiddleware` → generic "Error processing request."); the fix keeps the **10.10 ABI**
(`targetAbi 10.10.0.0` unchanged) and spans versions via a contained reflection probe (R1);
leaf-builder JIT isolation is the pattern for any static-token API surface (R3); and the
**explicitly deferred unknown**: whether Jellyfin 10.11.9+ loads a `targetAbi 10.10.0.0`
plugin at all (owner's later wave with a live reaction-path regression).

### 2.3 `docs/FIX-1011-USERS-SPEC.md`

Record-only annotations (contract — requirement wording untouched): Status gains the outcome
(DoD met / actual test count **567 + N** / Big Head SHIP date), and the R4 copy decision as
taken (interim `cfg.load-failed` reuse in the save bar + follow-up gap pending ratification,
pointing at this pack).

### 2.4 `config-ui/README.md` gap log

New round entry (round 5): R4 Options-failure notice = ratified `cfg.load-failed` **reuse**
(no new key; entries 23 + rounds 3–4 precedent), the §1.4 follow-up gap (or the ratified
strings if the owner rules first), the `cfg.watch-empty` suppression pin, and any behavioral
pinning the build settles (the rounds 2–4 pattern).

### 2.5 `config-ui/strings.js` + `index.html`

**Zero copy-table changes this wave** (reuse only). If the owner ratifies
`cfg.lists-unavailable` (or successor): add to §8 table marked **[ratified]**, add the key to
`strings.js`, wire the render site, and keep the data-i18n binding accounting honest (entry
26's file-count == live-DOM-count rule).

### 2.6 Baseline numbers & everything else

- "567/567" references drift to **567 + N** (N per the wave's test plan) wherever they live:
  AGENTS.md "Current state" + test-baseline line (AGENTS.md instructs updating the Current
  state section when it drifts). Known-flaky list unchanged (`FrameExtractorTests.cs:413`,
  `ToolIntegrationHostTests.cs:64`).
- **Contracts untouched unless the owner rules:** `STRUCTURE.md`; `docs/WAVE3-SPEC.md` — if
  `options-unavailable` should be registered in §0b's errCode vocabulary, that is a contract
  change routed to the owner; otherwise §11 alone carries it.
- `docs/REVIEW-*.md`: read-only, forever.

---

## Part 3 — Support note: "the library/user/language lists are blank"

*(Internal support note. It describes shipped UI text; it adds none. Any new user-facing
phrasing — a KB article headline, a user-visible notice — goes through the Part 1 gap-report,
not through support.)*

**Symptom.** On the plugin's config page, the "What it watches" section shows no libraries
and no users (pre-fix: silently; post-fix: accompanied by one clear message — interim copy
*"Couldn't load the settings — refresh the page to try again."* in the save bar), and the
"Comment language" dropdown offers only "Same as the Codie's own language". Pre-fix extras
users may mention: "Everyone" appears ticked under an empty user list (auto-assert bug, FIX
R6), and after pairing the lists may stay stale without any notice (the `refreshOptions()`
swallow). Everything else — pairing, status, test comments, reactions — keeps working.

**What it means.** The plugin's `GET /CodieCompanion/Options` call failed on the Jellyfin
server. Known cause on **Jellyfin 10.11.x**: the host moved/removed `IUserManager.Users`, so
the endpoint throws `System.MissingMethodException: Method not found:
…MediaBrowser.Controller.Library.IUserManager.get_Users()` (visible in the Jellyfin log) at
method-JIT time, before the endpoint's own error handling runs. It is **not** a Codie-device
problem, **not** a pairing problem, and **not** a corruption of the plugin's settings.

**Impact — non-blocking.** Watching and commenting continue exactly as configured: the saved
library/user selections are still enforced, and (post-fix) a failed list is preserved verbatim
on Save — a degraded list can never silently rewrite the selection. **CORRECTED post-ship
(2026-11-26 — the pre-wave text here said "empty saved set means watch ALL"; that was superseded
mid-wave):** an **empty saved set now means react to NOTHING** (owner-ratified flip; WAVE3-SPEC
§2g's replacement wording pending the owner's pen) — a fresh or empty selection is quiet until
the owner picks libraries and users. The failure limits only *viewing and editing* those lists on
the config page.

**What to check.** (1) Jellyfin server version — 10.11.x is the known trigger. (2) Jellyfin
log for the `MissingMethodException … IUserManager.get_Users` signature. (3) Plugin version —
the silent-blank behavior (no message at all) means a pre-fix build.

**Resolution.** Update the plugin to the FIX-1011 build (reflection probe + fail-loud error),
then refresh the config page. No settings need re-entering; pair/test/reactions are untouched.

**Escalate.** (a) A user on **Jellyfin 10.11.9+ whose plugin does not load at all** — the
`targetAbi 10.10.0.0`-loader question is a known deferred unknown (owner's later wave); collect
Jellyfin version + log and escalate. (b) Blank lists **without** the error message on the new
build — that is a regression of R4, route to the wave.

---

## Part 4 — Decisions awaiting the spec owner (product owner's pen)

1. **Follow-up string (§1.4):** ratify key + wording for the precise "lists unavailable"
   message — candidates A/B/C UNTIL RATIFIED. Interim `cfg.load-failed` reuse ships either way.
2. **Render slot (§1.2):** save bar (interim recommendation) vs "What it watches" inline note
   vs both — including permanence for the follow-up string.
3. **`cfg.watch-empty` suppression over a failed list (§1.5.1):** ratify the honesty behavior
   (no copy change).
4. **§4.1 errata (§1.5.2):** **RESOLVED post-ship (2026-11-26) — no owner wording decision
   needed for the copy:** the owner ratified empty = NONE, so "Codie simply comments on nothing"
   is the product truth and §4.1 needs no change (WAVE3-SPEC §2g's own wording is the remaining
   owner item). *Pre-wave framing, retained:* "Codie simply comments on nothing" vs §2g
   empty-set = watch ALL — which is the product truth the copy should state.
5. **WAVE3-SPEC §0b registration (§2.6):** does `options-unavailable` join the contract's
   errCode vocabulary (contract change) or live only in CONFIG-UI-SPEC §11?
