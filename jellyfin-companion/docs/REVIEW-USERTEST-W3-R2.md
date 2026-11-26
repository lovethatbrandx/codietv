# User test — Wave 3, round 2 (tester: BIGHEAD, 2026-11-25)

**VERDICT: DON'T SHIP** — 3 MAJOR, all new. Round-1's 4 bugs re-run and confirmed FIXED (exact repros, receipts incl. prefix/postfix JSON discrimination and verification that Dinesh's w3_core.js patch weakened no assertion). Bounce loop round 2 of max 3.

Ownership: @dinesh = bugs 1–2 (config-ui) · @gilfoyle = bug 3 (pack step).

## MAJOR

**1. Poll-observed pairing/unpair never re-reads config → next Save wipes or restores the minted secret, bar says "Saved."** — @dinesh
`app.js:1555-1560` (pollStatus adopts observed transition) vs `:565-574` (setPairState re-fetches Options — 🟢12 — but not config) vs `:1446-1454` (doSave full-replaces last-read `config`). A transition OBSERVED via poll (second session paired/unpaired) leaves page config boot-era; Save writes `LocalSecret:''` (pair dir) or stale minted secret (unpair dir); full-replace applies it; bar "Saved."; flips within one poll. Same invariant as round-1 bugs 1–2: the server moved credentials AFTER the read and nothing re-reads. Spec: §7 + README "a config we did not just successfully read is never written".
Repro (mock faithful: full-replace, Status.paired derives from creds): wipe = `CodieMock.setStatus({paired:true})` → refresh → Paired → edit → Save → `LocalSecret:''` → WIPED → poll → unconfigured (3/3). Mirror = pair → `setConfig({LocalSecret:'',UserId:''})` → refresh → leaves Paired → edit → Save → STALE-MINTED → RESTORED → poll flips back to Paired after "Unpaired…" (3/3).

**2. Save not excluded while Pair/Confirm/Unpair in flight → save-vs-action race corrupts credentials both directions, "Saved." every time** — @dinesh
`doSave` keys only on `configLoaded`/`saving` (:1446-1454); confirm pipeline :919-944 (reread :932), unpair :1518-1538 (reread :1532); `actionBusy` (:125) gates poll cadence only. A Save inside the action's round-trip window carries pre-action config and lands after the server's credential write → full-replace clobbers → subsequent re-read adopts corrupted state. §7 in-flight guard covers save-vs-save only; "pairing ignores the bar" ≠ concurrent with the bar. Repro with `setScript({latency:600})` (real confirm includes device round-trip → 0.5–2s window): unpair dir — Unpair t0, Save t+150, unpair clears t+600, save restores t+750 → "Unpaired…" + "Saved." → poll → paired (2/2); confirm dir — Pair t0, Save t+150 → WIPED (2/2). Control: identical Save BEFORE Pair is ordering-safe — it's a race, not a mock artifact.

**3. Runbook artifact predates every fix of both bounce rounds — install would ship the original credential-wipe** — @gilfoyle
`dist\CodieCompanion-0.1.0.0.zip` (packed 11/24 12:15) + `WAVE3-SPIKE.md:10`. Byte-check of embedded page inside `dist\CodieCompanion\Jellyfin.Plugin.CodieCompanion.dll`: NO `rereadConfig`, NO `SERVER_ONLY_KEYS` (fresh bin/obj DLLs have both). The zip embeds the pre-REVIEW-WAVE3 page = the original 🔴4. Root cause: **no pack step exists** — `dotnet build` regenerates bin/obj but never dist; runbook claims "the build fails before the zip exists". Fix: rebuild + re-pack before install (or add a pack step); runbook must not point at a stale build.

## ERRATA ADDITIONS (not bounce blockers)
- Main jellyfin-companion/README.md (mtime 11/24, pre-W3): "Not yet built: Wave 3… is a stub", "391/391" (actual 522), docs index missing W3 user tests, gap log "1–27" (now 1–29) → post-SHIP docs-sync (Jared).
- Production standalone logs one `404 /CodieCompanion/Status` (named via prod404 diagnostic) — known erratum, real controller serves the route.
- Observed-paired headline reads "Codie is here — all set." rather than §3.3 success moment — spec-conformant (justPaired is for this page's own pairing).

## CREDIT (regression contract)
All 4 round-1 fixes re-verified under exact repros (A3 disabled+bar-holds+forced-click-zero-writes+no-flip; A4 no restore; A5 trio survives confirm AND unpair, exactly 3 writes; post-unpair hero cfg.load-failed + pair.unpaired). Dinesh's w3_core patch non-weakening verified: 51/51 identical result names; prefix.json still shows pre-fix symptoms. Merge design single-session airtight (9 edits survive both transitions; SERVER_ONLY: no single-session path writes credentials — boot-fail refused, disarmed mash = 0 writes, recovery re-arms, collision server-wins only that field = gap-28 exactly). Suites: dotnet 522/522 · config-ui 32/36/79/56 · w3_core 49/51 (2 known) · x1 6/6 · sweep 39/39 · face 5/5 · gate 14/14 · node ×5 · CLI 18 rows 0 product diffs · README gap log coherent 1–22/23–27/28–29 · rereadConfig returns: no consumer anywhere. Runbook independent pass: zip root, real dll, meta.json, GUID ×5, cadence 90±30, log categories, every button label verbatim incl. "Pair (or Enter)" — all true except freshness (bug 3). Sweep: keyboard/focus, 375 zero-overflow, README smoke verbatim, file://, gating 5 variants, 79 rapid click-through 0 broken, 60 rapid jumps — all green.

## UNABLE TO TEST
Real Jellyfin install (incl. whether real confirm/unpair latencies widen bug 2's window). Real device. Two-tab vs real backend (bugs 1–2 code-path-proven against faithful mock; real two-tab is Richard's). Screenshots in in-app browser. Dev-reload persistence (mock per-page by design).

## ENVIRONMENTS
dotnet build 0W/0E · 522/522 · node --check ×5 (+6 harnesses) · python http.server 8741/8744 → 200 · Playwright: w3_core 51, x1 6/6, sweep 39/39, face 5/5, gate 14/14, r2_attack 31 (5 = findings), r2_verify 20 (6 = findings), r2_sweep2 17 (4 = known prod erratum) · config-ui 32/36/79/56 · CLI r3 vs r2b: 0 product diffs.

## Disposition — bounce round 2 (all RESOLVED 2026-11-25)

| # | Owner | Status | Resolution + proof |
|---|---|---|---|
| 1 🔴 poll-observed transition never re-reads | @dinesh | **RESOLVED** | `pollStatus` observed-transition branches now run `credReread()` — only on paired-state CHANGE (steady-state polls pinned flat by R2-1e/R2-2d); failed read → round-1 ratified disarm. His repros: wipe R2-1a–e (pre-fix 5/5 fail: EMPTY/WIPED/flip), mirror R2-2a–d (pre-fix 4/4 fail: STALE-MINTED/RESTORED/→Paired); his suites P1/P2 ✓, V2×2/V3×2 ✓ |
| 2 🔴 Save not excluded mid-action | @dinesh | **RESOLVED** | `credWindow` — SINGLE chokepoint for the invariant (one present-tense comment, no tags): opens before the move request, closes after re-read lands. Three layers: saveConfig refuses while open; doSave DEFERS the click (bar honestly keeps Unsaved changes, then Saving→Saved against post-re-read baseline — his V4/P4 assert saved:true); moves wait out in-flight writes (save-before-move = ordering-safe, control P5a unchanged). Failed action ⇒ window closes WITHOUT flushing. His repros latency:600: confirm R2-3a–e + unpair R2-4a–f (pre-fix 11/11 fail); P4/P5 ✓, V4/V5 ✓ |
| 3 🔴 stale dist zip | @gilfoyle | **RESOLVED** | `pack.ps1` added (repo root, plain PowerShell, ASCII-only — PS 5.1 BOM gotcha): gate order = delete old zip → build → **test** → stage from this run's output → GUID-verify staged meta.json vs csproj → pack (version parsed from csproj) → reopen+set-compare entries (drift → zip removed, exit 1). Runbook's "build fails before the zip exists" now literally true. **Richard re-packed after BOTH batches landed**: pack exit 0, full test gate green, zip 08:06 > app.js 07:38, embedded page grep = `rereadConfig` ✓ `SERVER_ONLY_KEYS` ✓ `credWindow` ✓, 5 entries one folder, GUID 4/4 file agreement |

**Round-2 extras:** wave3-dinesh 56→**77** (21 new pins, 20/21 fail pre-fix; 21st = repro premise) · verify 32/36/79 unchanged · BigHead's matrices: r2_verify **20/20**, r2_attack 30/31 (P6 = byte-identical pre-fix, mis-targeted #headline superseded by V1) · credit suites all held (w3_core 49/51 same-2-known, x1/sweep/face/gate green) · dotnet **522/522** 0W/0E (run twice: his suite + pack gate) · node ×5 · i18n 97 · zero console both modes. Disclosures: Dinesh touched only config-ui (app.js + README gap-30, no new copy keys) and his own harness — **no w3_core.js changes needed this round**; Gilfoyle touched only pack.ps1 + dist/ (no source/docs). **Residual (documented, out of matrix):** transport drop AFTER server applied a move leaves it unconfirmed — no re-read owed (round-1 ratified); next observed transition re-reads through the window. Gap 30 records deferral semantics for spec owner. **Doc deltas:** WAVE3-SPIKE "The artifact" should name pack.ps1 (Jared's sync); README stale errata already on Jared's list.

**Errata additions (product-owner list):** main README pre-W3 staleness (391, "Wave 3 is a stub", docs index) → Jared; prod standalone 404 erratum (known); observed-paired headline spec-conformant.

**Next: gauntlet re-run — @jian-yang (slop) → @thecleaner → @bighead (round 3 — MAX ROUND; if DON'T SHIP, we stop and report what's broken).**
