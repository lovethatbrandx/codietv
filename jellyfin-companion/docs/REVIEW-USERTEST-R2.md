# User test — round 2 (tester: BIGHEAD, 2026-11-24)

**VERDICT: SHIP** — build 0W/0E, node --check ×4 clean, 391/391 .NET green (independently re-run by tester). One new MINOR (deferred, see below); all 13 round-1 bugs re-run and confirmed DEAD. Bounce loop CLOSED after cycle 1 (max 3 available — used 1).

## Round-2 result vs round-1 bugs (all DEAD — receipts in report)
1 🔴 checkboxes: all six card-4 boxes flip-once-stick, persist through save + state jumps, 27/27 suite · 2 🔴 dev gate: `?dev=0`/`?dev`/`?dev=false`/`?dev=01`/no-query → no mock/panel/hooks, REAL network egress observed (fetch untouched); `?dev=1` live · 3 🟡 clamps: all 16 numeric inputs audited (empty→min, 0-defaults stay 0, 19 range probes, junk/emoji never lands) · 4 🟡 load-failed: exact `cfg.load-failed` copy in save bar AND pairing hero (byte-identical incl. U+2014), Save disabled + no Config POST on forced clicks, ambient ON, schedule Always, no false "isn't set up yet" · 5 🟡 discover: 404/transport/500/{error}-200/timeout → all four `search-failed`; empty still "No Codie found nearby" · 6 🟡 skew: 8 values × all three call sites identical, no "0 minutes" anywhere · 7 ⚪ quadruple-click/10× mash → exactly 1 write · 8 ⚪ label-less → `cfg.save-error`, labeled variant keeps §7 copy · 9 ⚪ `--help` exit 0 env-free, arg-errors beat env every time · 10 ⚪ 26-case matrix: named messages ×5, exit 2, flags rejected in positionals, no empty `[HTTP ]` · 11 ⚪ `scrollWidth === clientWidth` both modes at 375 · 12 ⚪ all 8 disclosures ≥44px, zero other sub-44 interactive elements · 13 ⚪ "Couldn't save the address — try again." in both paths; "Pairing didn't work" never appears.

## Changed surfaces exercised fresh
- Headings/i18n: every live key resolves both modes, no undefined/key-literal artifacts, 13 gap-26 keys byte-exact (incl. "Only at certain times").
- `skewMinutes()`: 8 values × 3 sites agree; refresh path verified through the REAL Pair→confirm flow.
- BringUp: `probe img.jpg --sha256` validated as flag; arg→env→dispatch ordering proven.
- Mock `reset()`: marker → reset → defaults exact → re-run flows clean; harness reset-reboots fresh.
- README gap log: 1–27 sequential, zero duplicates (grep-verified); README commands verbatim (port 8741 → 200; `file://?dev=1` mock+harness 0 console; `file://` prod honest-load, no harness, no pageerror).

## NEW BUG — round 2
**1. [MINOR] 98th `data-i18n` binding never attaches — live DOM carries 97** — @dinesh
`index.html:284` static `<option value="auto" data-i18n="cfg.subs-lang-auto">` is superseded by `app.js:1441` `fillLanguageSelect(...)` which rebuilds options and drops the attribute. Arithmetic exact: 98 file → 1 replaced → 97 DOM; diff = `cfg.subs-lang-auto`. **User-visible copy unaffected** (rebuilt option renders `t('cfg.subs-lang-auto')` = "Automatic", byte-equal both modes). Vestigial markup, not a text defect. Spec: README entry-26 wiring claim / 98-key accounting. **DEFERRED TO WAVE 3's Dinesh batch** (one-liner: remove the superseded static option OR preserve the attribute in fillLanguageSelect + reconcile the README count). Not a loop-reopen — SHIP stands.

## Confusing but spec-conformant (errata additions — product-owner list, not bounced)
- Skew 30–59s band: meta says "Off by about 1 minutes" (round-half-up, app.js:154) while status headline treats ≤60s as all-good (app.js:970 strict >60) — surfaces disagree only in 30–59s; "1 minutes" grammar is verbatim §8 template.
- CLI precondition asymmetry: `probe nope.jpg` → image-not-found (exit 1) but `imageturn nope.jpg` → credentials-first (exit 1). Both name cause; BRINGUP only pins exit-1 = harness error. Conformant, asymmetric.

## Worked better than expected (regression contract for Wave 3)
78 states + 60 rapid jumps + reset-reload: zero console/pageerror across all suites (32/36/78/boot-check/22 Playwright + tester's own 27/31/37). README real-flow smoke with REAL KEYBOARD TYPING end-to-end incl. full address lifecycle (unpair → field refills from persisted config). Keyboard pass: no focus traps, roving radiogroup, dialog focus discipline. Zero sub-44 targets at 375. Prod idle 13s → only the errata'd 404s.

## Unable to test (unchanged walls)
Real device protocol (`probe --sha256` on-wire verdict, `ParseInbound` hardening) — Richard's hardware run. Real Jellyfin backend (live Config/Options) — Wave 3. Two-tab concurrency vs real backend; screen readers; Wave 3 embed. In-app browser disconnected again → Playwright substitution (pre-approved).

## Environments
dotnet build/test 0W/0E · 391/391 (Reactions 114 + BringUp 23 + Code27 148 + Capture 106) · node --check ×4 · suites: verify 32/32, verify2 36/36, smoke-all 78/78, boot-check 0/0 both modes, pw 22/22; tester's r2: 27/27, 31/31, 37/39 (2 = the MINOR, both modes) · servers 8741 (README verbatim) + 8744/8745 · CLI 26-case env matrix.

## Pipeline position after this verdict
✅ Steps 1–10 complete (spec → structure → docs → build waves 1–3?? — NO: Wave 3 plugin glue is still UNBUILT; this SHIP covers Waves 1–2 + config-ui + BringUp as a completed, tested, cleaned unit). → Step 11 docs-sync (@jared) NEXT → Wave 3 build → hardware probe (Q1/Q2/Q3) → product-owner errata ratification → deploy when there's a plugin to deploy.
