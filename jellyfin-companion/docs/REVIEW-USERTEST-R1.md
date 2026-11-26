# User test — round 1 (tester: BIGHEAD, 2026-11-24)

**VERDICT: DON'T SHIP** — 13 bugs: 2 CRITICAL, 4 MAJOR, 7 MINOR. Build pass (0W/0E), 374/374 re-run green, `node --check` clean on all 4 JS files. Bounce-loop round 1 of 3. BigHead touched no repo files; Playwright 1.63 + Chromium 143 substituted for the disconnected in-app browser; screenshots under `%TEMP%\opencode\bighead\`.

Ownership map: @dinesh = bugs 1–8, 11–13 (config-ui) · @gilfoyle = bugs 9–10 (BringUp CLI).

## CRITICAL

**1. Three "question tool" checkboxes cannot be toggled; save bar lies about it** — @dinesh
`config-ui\app.js:248-250` (bind `after=renderToolState`) + `:271` + `:276-283`. Listener order: bind listener runs first (key null → skips config write) and calls `renderToolState`, which re-checks the box from STALE config (`:271`, setter trace `SET checked=true at renderToolState ← app.js:181`); the config-writing listener then sees the reverted value → `config.EnabledTools` never changes. All three boxes stuck; save bar still "Unsaved changes". Playwright: "Clicking the checkbox did not change its state." **REVIEW-SLOP line 58 called these binds harmless "duplicate markDirty" — that reading was wrong; this is a functional dead control.** Repro: `?dev=1` → Questions & memory → click any box → snaps back; `CodieMock.state.config.EnabledTools` unchanged after Save. Spec: §2 Questions & memory card, §8 `cfg.tool-*`, STRUCTURE F7.

**2. Mock + dev harness activate on ANY `?dev` value — contradicts README; the gauntlet item, still broken** — @dinesh
`config-ui\mock.js:12`, `dev-preview.js:8`, `app.js:10` — all `has('dev')` instead of `dev === '1'`. README says "Active only with `?dev=1`"; panel says "Open the page without ?dev=1 to hide this panel"; REVIEW-LAURIE 🔴3 disposition left this nit "for the gauntlet" — now upgraded: `index.html?dev=0` AND bare `index.html?dev` load a fully fake backend (`typeof CodieMock === 'object'`), show the dev panel, and drive fake pairing end-to-end ("Paired. Codie is ready." against nothing). Any query containing `dev` makes the shipped page entirely fake. Repro: `http://127.0.0.1:8741/index.html?dev=0` → probe `window.CodieMock` + `#codie-devpanel` → both active.

## MAJOR

**3. Empty cadence field serializes to `0` and saves "Saved." — range clamp bypassed** — @dinesh
`app.js:170` (`Number('')===0`) + `:1336` (blur clamp `if (input.value === '') return;` skips empty). Repro: Fine-tune timing → clear "Comment every" → blur (stays empty, no clamp) → Save → payload `AmbientIntervalSeconds: 0` (number) + "Saved." Spec §7 clamps mirror §5 (min 30). Captured: `window.__lastPayload`.

**4. Production mode, API absent: fake "Couldn't save" on first paint + silently wrong defaults** — @dinesh
`app.js:1352-1355` (boot catch sets `config={}` then writes `cfg.save-error` into save bar), `:174-176` (undefined→false), `:431-433` (no schedule keys → "overnight"). On first paint, no interaction: save bar reads "**Couldn't save — something went wrong on our side**" (no save attempted, no "Save again"); "Codie comments while you watch" renders OFF (§5 default true); schedule reads "— overnight" (§5 default Always); pairing panel asserts "Codie isn't set up yet." as fact. Load failure reported as save failure with vendor-blaming copy instead of naming the cause. Repro: prod mode, any static server → read `#save-status` immediately. Screenshot `prod.png`.

**5. Discover failure reports a fake result: "No Codie found nearby"** — @dinesh
`app.js:712` (`.catch(() => null)` → non-array `:719`) + `:721-722`. Any Discover failure (prod: 501/404) → "**No Codie found nearby. Type its address instead…**" + Search again — a completed search found nothing when the search never ran. §3.1 `search-empty` = "returned nothing"; §11 has distinct `Discover → {error}`. Error, `{error}`, empty-result collapse into one dishonest state. Repro: prod → Find my Codie → after 8s.

**6. Clock-skew meta: "Off by about 0 minutes · Codie tolerates 5." — fix misses zero** — @dinesh
`app.js:1114-1117` (test skew meta, `!= null` guard) + `:519-520` (pair overlay meta); `dev-preview.js:43` baseline `clockSkewSeconds: 0`. Status-face jump resets skew to 0; terminal skew `lastTest` + 10s poll renders "…clock is off… **Off by about 0 minutes**" — off by zero. Hit organically mid-session. §11 types field `int | null` — 0 is legal. REVIEW-LAURIE 🟡9 fixed null only. Repro: dev=1 → Test → skew flow → jump any status row → wait for poll → read `#test-result`.

## MINOR

**7. Save has no in-flight guard** — @dinesh — `app.js:1256/:1230-1256`: button never disabled during Saving…; double-click → 2 `updatePluginConfiguration` calls (captured calls=2); benign today, race waiting for a payload edit between clicks.
**8. Validation error with no label renders "Couldn't save — check ."** — @dinesh — `app.js:1239` `x.label` null-joined; should fall back to `cfg.save-error`. Repro: `setScript({saveResult:'invalid', saveErrors:[{field:'TotallyBogusField', label:null}]})`.
**9. CLI `--help` = "unknown command"; env check runs before usage** — @gilfoyle — `Program.cs:21-26` (CODIE_URL check first) vs `:28-32` (no-args usage) vs `:54-56`. `--help` with CODIE_URL unset → only the env error, exit 2; with it set → unknown command + usage, exit 2. Conventional: usage, exit 0, reachable without env vars. Usage content itself accurate (7 commands ✓, class doc has `catalog` ✓).
**10. CLI missing-arg handling inconsistent, misreports exit codes** — @gilfoyle — `probe` no jpeg → "harness failure: image not found: " (empty path) + **exit 1** (usage error reported as harness failure); `wsdial`/`turn` missing args don't validate (proceed to credentials check); `catalog` correct (exit 2) ✓; `:61` `device error [HTTP ]` empty bracket on transport failures. Spec: BRINGUP.md "exit 2 on usage errors".
**11. Horizontal overflow 8px at 375px** — @dinesh — `config.css:514-515` `.codie-savebar { margin-left/right: -16px }` vs 0-padding container: `scrollWidth 383 > clientWidth 375`, savebar rect [-8…383], both modes. §10 no sideways scroll. Screenshots `prod-mobile.png`.
**12. Touch targets under 44px at mobile** — @dinesh — `config.css:501-518` covers `details.codie-card > summary` only: Technical details = 25px, Only at certain times = 31px, Fine-tune timing = 31px (card summaries 52 ✓, checkbox labels 44-49 ✓, segmented 44 ✓). §10 ≥44px.
**13. "Use this address" failure claims pairing failed** — @dinesh — `app.js:750-751` `catch → overlayFor('other')`: the failed action was persisting the address (§7 pairing actions persist immediately); message should name that cause. Repro: prod, dead backend → type address → Use this address → "**Pairing didn't work — something went wrong on our side.**"

## CONFUSING BUT SPEC-CONFORMANT (product-owner list — not bounce bugs)
- Save-failure field labels render spec's literal blanks: "Couldn't save — check Comment every __ seconds." (§4.2/§7's own label text — reads like a worksheet).
- "something went wrong on our side" (§8 fallback) says "our side" even when cause is "endpoint doesn't exist."
- API absent → polls GET /CodieCompanion/Status every 10s forever (§5.3); browser logs 404 each cycle; no spec'd state for "controller missing."
- Cancel during searching → `checking` when address configured (sensible, spec silent); empty address + Use this address = silent no-op; 10,012-char address accepted (mock lax; real backend → unreachable per §3.1).
- Unpair failure would write "Couldn't save" into save bar though §7 says pairing/unpair ignore the bar (source-read; unreachable while backend dead).
- Harness "Test → …" flow buttons silently no-op while firmware gate holds (clicks a disabled button) — arguably correct, no feedback.
- Success headline "Paired. Codie is ready." persists until a later poll replaces with "Codie is here — all set." — moment spec'd (§3.3), revert timing isn't.
- Native dialog Tab cycle through `<body>` — identical in bare showModal(); Chromium behavior, not their code.

## WORKED BETTER THAN EXPECTED (must not regress)
- All 78 harness states + scripted flows + 60 rapid state jumps: zero console messages, zero page errors, zero state leaks.
- Validation opens the exact closed card and focuses the field even deep inside collapsed advanced cards; "Save again" + field label present — §7 promise working.
- Focus discipline: real modal (initial focus, Esc, restore/invoker-gone fallback, single dialog on double-click); wrong-code focus + select-all; 2px accent rings; roving-tabindex radiogroup with arrows.
- Input honesty: 0/-5/huge clamp 30/30/3600 on blur; presets exact (60/20/50, 90/30/40, 180/60/20) + Custom timing on edit; "about every minute" composed.
- Disabled stays disabled (gated test + exact tooltip; verifying disables Pair/Cancel; Pair <6 digits; letters swallowed; maxlength=6).
- Reduced motion instant; mobile stacks 44px segmented + sticky safe-area save bar; Dismiss survives polls; Show-all expands quote; secrets never in DOM; GUID on the wire; tools-updating note appears.
- CLI contract matches BRINGUP.md on every reachable path; usage/class doc list all 7 commands; README commands work verbatim.

## Disposition — bounce round 1 (all RESOLVED 2026-11-24)

| # | Owner | Status | Resolution + proof |
|---|---|---|---|
| 1 🔴 dead tool checkboxes | @dinesh | **RESOLVED** | Root cause: keyless `bind()` re-rendered from stale config before the config writer ran. Now `bind()` refuses keyless registrations; one authoritative listener per box (event → config → re-render). Chromium (BigHead's exact probe): real click sticks, EnabledTools changes post-save, 0 console errors |
| 2 🔴 `?dev` gate | @dinesh | **RESOLVED** | All three gates `get('dev') === '1'`; `?dev=0`/`?dev`/`?dev=false` → no CodieMock, no panel, fetch untouched (jsdom + Chromium); `?dev=1` fully live |
| 3 🟡 empty cadence → 0 | @dinesh | **RESOLVED** | Chose §7 clamp reading; shared `numericValue()` on read + blur; audited EVERY numeric field (interval→30, cap→1, frame-width→64; 0-default fields stay 0). Real-browser repro identical |
| 4 🟡 fake load-failure | @dinesh | **RESOLVED** | New `cfg.load-failed` bar state (never save copy), Save disabled + `saveConfig` refuses (never clobber unread config), §5 DEFAULTS merged under every payload (ambient ON, schedule Always), pairing panel no longer asserts "isn't set up yet" on failed load |
| 5 🟡 discover fake-empty | @dinesh | **RESOLVED** | Three outcomes: empty → `search-empty`; transport/HTTP/{error}/timeout → new `search-failed` state (message + Search again + address field). All four branches asserted |
| 6 🟡 "off by 0 minutes" | @dinesh | **RESOLVED** | Meta renders only when measured magnitude rounds ≥1 min (null, 0, sub-minute, negative-magnitude handled) at both sites |
| 7 ⚪ save double-click | @dinesh | **RESOLVED** | `saving` flag + disabled; triple-click → exactly 1 updatePluginConfiguration (jsdom + Chromium) |
| 8 ⚪ "check ." dangling | @dinesh | **RESOLVED** | Label-less validation → `cfg.save-error` fallback |
| 9 ⚪ CLI `--help`/env order | @gilfoyle | **RESOLVED** | `RunAsync` order: no-args → help (exit 0, env-independent) → arg validation (exit 2) → env (exit 2) → dispatch. BigHead's full matrix re-run; 4 ordering tests incl. DoesNotContain("CODIE_URL") on arg paths |
| 10 ⚪ CLI missing-arg exits | @gilfoyle | **RESOLVED** | Uniform pre-env validation, catalog-style messages, exit 2 ×5 commands + flag-in-positional rejection; `DeviceErrorDetail` kills empty `[HTTP ]` AND a pre-existing double-prefix. 9 new tests. BRINGUP §0 gains `--help` line (Richard) |
| 11 ⚪ 8px mobile overflow | @dinesh | **RESOLVED** | Savebar negative margins removed; Chromium 375px `scrollWidth === clientWidth` both modes |
| 12 ⚪ touch targets <44px | @dinesh | **RESOLVED** | All disclosure summaries ≥44px at touch breakpoint (were 25/31/31) |
| 13 ⚪ address-save mislabeled | @dinesh | **RESOLVED** | New `pair.err-address`: "Couldn't save the address — try again." — names the failed action |

**Round-1 extras:** three suites green (jsdom 36/36, harness 78/78 zero console, Playwright 22/22 with BigHead's own tooling) + Laurie suite 32/32, §8 125/125, CSS 35/35. Solution 387/387 (Gilfoyle +13). Confessions: (a) old `timeout → search-empty` test ENCODED BigHead's bug — test updated to correct semantics, not the other way; (b) cleanup's deletion of `strings.js.table` was wrong — external §8 diff tool consumes it (grep-proven-dead missed out-of-repo consumers) — restored. Spec gaps #23–25 gap-reported (`cfg.load-failed`, `pair.search-failed` state, `pair.err-address`) + pinned clamp/skew semantics. Gilfoyle doc deltas: `--help` line added to BRINGUP §0 (done); double-prefix fix now matches doc implication; `kind=/ui=` line unchanged.

**Product-owner list (not bounced — spec errata candidates after SHIP):** worksheet-literal "check Comment every __ seconds." labels; "our side" fallback when endpoint doesn't exist; endless 10s 404 polling with no "controller missing" state; success-headline revert timing; harness no-op feedback while gated.

**Next: gauntlet re-run — @jian-yang (round 2) → @thecleaner → @bighead (round 2 verdict).**
