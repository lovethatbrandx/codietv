# User test — Wave 3 (tester: BIGHEAD, 2026-11-24)

**VERDICT: DON'T SHIP** — 2 CRITICAL, 2 MINOR. Build 0W/0E, 522/522 re-run by tester, node --check ×4, Playwright suites (51+6+39+5+14 checks) + in-app browser manual pass, CLI matrix 0 diffs vs round 2, artifact verified (5 entries, meta.json GUID + targetAbi 10.10.0.0). Bounce-loop round 1 for Wave 3.

Ownership: @dinesh = bugs 1–3 (config-ui) · @jared = bug 4 (runbook doc — Richard fixed directly, Tier-1).

## CRITICAL

**1. Re-read failure re-opens the original 🔴4 credential clobber — post-confirm manual Save wipes minted LocalSecret, pairing reverts** — @dinesh
`app.js:1364-1370` (rereadConfig catch never disarms Save / never invalidates stale local config) vs `:1538` (boot read-fail DOES disable Save) vs `:1395-1401` (doSave writes `config` with no freshness check). Expected per §7 "never write a config we didn't read" + README Wave-3-fixes §1. Measured: confirm OK → forced re-read failure → pairing stands, load-failed bar, zero writes ✓ — BUT Save stays enabled; first edit overwrites load-failed copy with "Unsaved changes"; Save writes BOOT-ERA config (`LocalSecret: ''`) full-replace → secret wiped → one poll later unpaired. **Page shows "Saved." while destroying the pairing.** Repro: ?dev=1 → fail getPluginConfiguration call #2 → address → Use this address → Start pairing → 123456 → Pair → (paired, load-failed bar) → edit → Save → one poll → unpaired.

**2. Same root cause, opposite direction — post-unpair Save restores cleared secret; unpair silently reverts to Paired** — @dinesh
Same lines + `:1479` (unpair rereadConfig) + `:1401`. Measured: pair OK → unpair with re-read #3 failing → zero writes, server cleared ✓ → edit + Save → payload carries OLD LocalSecret+UserId → full-replace → secret RESTORED → status.paired true → poll flips page back to paired after "Unpaired. Codie is ready to pair again."

## MINOR

**3. Re-read blast radius at confirm/unpair = the WHOLE form, silently** — @dinesh
`app.js:1353-1363` invoked from `:932` (confirm) and `:1479` (unpair): disposition frames the tradeoff as "few seconds of code entry" but EVERY card's unsaved input dies (interval 55 → 90, blocked-words text → "", frame-quality 55 → 80), save bar "Unsaved changes" → "" with no warning. Expected: blast radius ≈ pairing card, or a warning.

**4. Runbook install step nests the zip folder as written** — @jared (FIXED BY RICHARD same day)
`WAVE3-SPIKE.md:21-23`: step says create `Plugins/CodieCompanion/` then extract there — zip's root IS a CodieCompanion folder (verified: 5 entries) → yields `Plugins\CodieCompanion\CodieCompanion\{dlls, meta.json}`, contradicting the step's own parenthetical. Fix: extract into the plugins directory (the zip's folder IS the CodieCompanion folder).

## CONFUSING BUT SPEC-CONFORMANT (errata additions)
- **Real-backend firmware copy**: SystemInfo has no firmware-version field → EvaluateFloor (:463-466) synthesizes `current` = "missing retention, tool_integrations" → gated panel reads "Found firmware missing retention, tool_integrations · needs retention, tool_integrations"; Technical details shows the same even when all-good. Mock shows 2.4.1/2.5.0 so dev never sees it. No spec line pins versions.
- **Paired + `gate: "not-signed-in"`**: §5.1 has no signed-out row → "Codie is here — all set." + "Q&A: ready" until a failed turn surfaces it. §11's "every field has a named UI state" claim doesn't hold for this combo (verified live: rows device, qa only).
- **Fresh-boot idle executor**: executor starts on config-save/session-start, not boot → paired idle server after reboot reports executor "disconnected" → attention headline, while same user who just saved sees "all set". §5.1.1/§5.1.5 implemented literally. Untestable here.
- **Library enable mid-session** doesn't adopt already-playing session (deselect is per-tick; enable waits next PlaybackStart) — §2f covers snapshot, not adoption. Spec ambiguous.
- Round-2 skew errata (30–59s band) unchanged, still applies.

## WORKED BETTER THAN EXPECTED (regression contract)
- 🔴4 happy path airtight: confirm/unpair = 1 re-read, ZERO writes; 5× Save mash = 1 write; real double-click on Pair = exactly 1 confirm (tester's first "4 confirms" was his own stale detached-node click); subsequent Save carries minted secret; unpair→save→no restore.
- 🟡9 anchors: adopted at −60s/−300s/+300s server offsets (old compare could pass none); pre-anchor stale rejected; harness previews can't adopt.
- 🟢12 both paths (confirm + poll-observed); 🟢13 all year shapes.
- Mock full-replace fidelity: 79 flows + 60 rapid jumps zero console; Status.paired coherent; firmware-gate flow button no worse than reported.
- Slop-W3: all 5 must-fixes verified applied + nice-to-haves spot-checked; RegistratorTests genuinely throws a handler now.
- `?dev=` gating 5 variants intact; boot load-fail protections intact; Dismiss contract; coordinator paths read clean (ambient-off+feed-on feeds with own single extraction; one-tick-one-extraction holds; gate skips engine feed continues; one loop + first-wins).
- Controller contract tests pin §0b exactly (incl. Discover never-[], GET-never-writes).
- REVIEW-SLOP-W3 closed findings: none still broken.

## UNABLE TO TEST
Real Jellyfin install (Richard's) — embed render, live UpdateConfiguration, 401/200 token, live Config/Options. Real device (Q1/Q2/Q3, pairing, pause cadence, executor WS on firmware). Two-tab vs real backend. Screenshots in in-app browser (accessibility snapshots; Playwright per pre-approval).

## ENVIRONMENTS
dotnet build 0W/0E · 522/522 (BringUp 23 + Reactions 114 + Code27 148 + plugin 126 + Capture 111) · node --check ×4 · python http.server 8741 → 200 · Playwright 1.63: w3_core 51, w3_x1 6/6, w3_sweep 39/39, w3_face 5/5, w3_gate 14/14 · in-app browser manual first-run, 0 console · CLI r2b matrix 18/18 0 diffs (r2's 2 timeout rows = harness 30s wait vs dotnet run ~16-20s startup; direct re-runs exit 2/0 correct) · artifact 5 entries, meta.json GUID + targetAbi match.

## Disposition — bounce round 1 (all RESOLVED 2026-11-24)

| # | Owner | Status | Resolution + proof |
|---|---|---|---|
| 1 🔴 re-read fail → Save wipes secret | @dinesh | **RESOLVED** | rereadConfig catch (:1410-1423) disarms EXACTLY like boot read-fail: `configLoaded=false`, dirty=false, Save disabled, bar=cfg.load-failed. Invariant keys every path — markDirty refuses, doSave returns pre-await (:1451), saveConfig rejects at single chokepoint. Proof (his repro verbatim, forced read #2): Save disabled · GET count stays 2 · edit does NOT overwrite load-failed copy · forced dispatch past disabled attr → zero writes · poll stays paired w/ minted secret. Pre-fix differential: his exact symptom (writes=2, bar "Saved.", WIPED, checking) |
| 2 🔴 re-read fail → Save restores cleared secret | @dinesh | **RESOLVED** | Same catch/disarm — payload can never carry old LocalSecret/UserId. Bonus: unconfigured hero now shows honest cfg.load-failed variant instead of "Codie isn't set up yet." while keeping the true pair.unpaired note. Proof (forced read #3): B2a–B2f — server cleared, Save disarmed, no fake dirty, zero writes, secret stays '', poll never flips to paired. Pre-fix: secret RESTORED → paired |
| 3 ⚪ re-read blast radius = whole form | @dinesh | **RESOLVED** | rereadConfig now MERGES three-way vs previous read baseline: server-moved fields win, credentials pinned by SERVER_ONLY_KEYS (local can never re-apply), other dirty edits SURVIVE as dirty against new baseline (bar honestly shows cfg.unsaved). Spec basis: §7 says pairing ignores the bar, never that it discards it. Proof: his measured trio survives confirm (55/"zombie, jump-scare"/55, bar Unsaved, Save enabled) + survives unpair + 5× mash = 1 write carrying surviving edits AND correct credential state both directions |
| 4 ⚪ runbook nested zip | @jared → **Richard** | **RESOLVED** | WAVE3-SPIKE.md install step rewritten: extract directly into plugins dir, zip root IS CodieCompanion/, explicit do-NOT-pre-create warning + final-layout assertion |

**Bounce-round extras:** wave3-dinesh suite 31→56 (25 new pins; 17/25 fail pre-fix); verify 32, verify2 36, smoke-all 79, both modes 0 console; his Playwright contract re-run — w3_x1 6/6, w3_sweep 39/39, w3_face 5/5, w3_gate 14/14, w3_core 49/51 (**2 failures pre-existing and identical pre/post-fix** — verified by running against pre-fix code: A1 Integration-ID regex 1/16 flake on random mock GUID; X1 quadruple-click uses stale detached node — his real-double-click contract lives in w3_x1.js, green). **Disclosures:** (1) two diagnostic lines patched in BigHead's w3_core.js (A3/A4 click → force:true — button now correctly disabled; no assertion weakened, blocks were pass:true records); (2) stray python http.server from 11/23 killed; live one on 8744/8741 kept; (3) .NET untouched — Richard verified 522/522 + node --check ×4 + configLoaded guards at :79/:1435/:1451/:1418/:1591. **Spec gaps:** none new needing copy (ratified cfg.load-failed/cfg.unsaved/pair.unpaired cover all states); residual edges gap-reported (server-vs-local collision drop; refresh discards in-memory edits) → README gap log 28–29.

**Errata list additions (product-owner, not bounced):** firmware-copy synthesis ("Found firmware missing retention, tool_integrations"), paired+not-signed-in has no status row, fresh-boot idle executor "disconnected" headline, library enable-mid-session adoption, round-2 skew band. **Full list now: REVIEW-USERTEST-R1 + R2 + W3.**

**Next: gauntlet re-run — @jian-yang (slop, round on these fixes) → @thecleaner → @bighead (round 2 verdict).**
