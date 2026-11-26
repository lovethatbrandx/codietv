# User test — Wave 3, round 3 / FINAL (tester: BIGHEAD, 2026-11-25)

**VERDICT: SHIP** — zero CRITICAL, zero MAJOR. 2 MINOR (non-credential, post-SHIP). Bounce loop CLOSED at round 3 of max 3. Build 0W/0E, node --check ×15.

## Round-2 bugs — all 3 re-verified FIXED (exact repros + fresh hostile probes)
1 ✅ poll-observed transition: nested observed-transition-inside-confirm idempotent (loads = boot+2, deferred save lands post-reread w/ minted+edit); rapid double transition l1=l0+1/l2=l1+1, steady polls flat (R2-1e/2d pins hold); zero console. Suites: r2_verify 20/20, r2_attack P1/P2, wave3-dinesh 77/77.
2 ✅ mid-action Save: Save-during-FAILED-confirm → no flush, bar honest before/during/after, zero writes, recovery Save works; deferred-then-failed-unpair → queue DROPPED, follow-up Save is next write; edit-inside-observed-window → payload edit78 + CLEARED creds; gap-30 claims match behavior. V4/V5, P4/P5, P5a control unchanged, R2-3a–e/4a–f.
3 ✅ stale zip: embedded page == this build's obj\configPage.html BYTE-IDENTICAL; markers rereadConfig=5 SERVER_ONLY_KEYS=2 credWindow=16 credReread=3; GUID csproj=zip-meta=app.js=build.yaml; targetAbi 10.10.0.0; 5 entries; zip mtime > app.js; runbook path verbatim. Sabotage (temp copy): GUID drift → exit 1 no zip with receipt SpikeContractTests.BuildYamlGuid_MatchesPluginGuid; syntax error → BUILD FAILED exit 1 no zip. pack ran 5×: structure deterministic; final run exit 0 522/522, repo clean.

## MINOR (post-SHIP, non-credential)
**1. Release gate flakes on two wall-clock tests; each red run deletes the artifact (fail-closed by design)** — @gilloyle (BigHead: "widen slack or mark serial — no product code")
`tests\Codie.Companion.Capture.Tests\FrameExtractorTests.cs:413` (fake runner Task.Delay(400) vs 1s wall budget, FfmpegFrameExtractor.cs:85) + `tests\Jellyfin.Plugin.CodieCompanion.Tests\ToolIntegrationHostTests.cs:64` (grace race). 3 of 6 full-suite runs RED on a loaded machine (isolated reruns always green); pack history 0/1/0/1/0 — red runs remove dist zip (correct: never stale), recovery = rerun. Spec "build fails before the zip exists" holds (loud + safe) but ~50% red on busy machine ≠ release gate. Rate machine-load dependent (Richard's runs historically green). Escalate only if CI-grade determinism wanted pre-install.
**2. Edit typed during in-flight Save claimed "Saved." but never sent** — @dinesh (pre-existing save-model edge, NOT from R1/R2 delta)
`app.js:57` (JSON.stringify at call — payload frozen) + `:1553-1555` (savedConfig/dirty after response). server=79, form=80, bar="Saved." → silent divergence until next Save heals. Window = save RTT (sub-second local; needs keystroke inside it); non-credential (no form binds SERVER_ONLY_KEYS). §7 save-bar honesty. Fix or gap-log post-SHIP.

## Observations (spec owner, not bugs)
- Failed Unpair shows §7 cfg.save-error "Couldn't save — something went wrong on our side" in save bar; §8 has NO unpair-failure key (pairing panel silent). Honest-failure tone, wrong verb — gap-class, needs spec-owner key decision (like entries 23/25).
- jian-yang's pre-window write race VERIFIED with self-heal: converges to server truth within one poll, stays converged across 2 refreshes, no flip-flop (H6b).

## Credit (held)
All suites at R2's exact numbers: wave3-dinesh 77, r2_verify 20, r2_attack 30/31 (known P6), w3_core 49/51 (known A1+X1), x1 6/6, sweep 39/39, face 5/5, gate 14/14, r2_sweep2 13/17 (known prod-404), verify 32, verify2 36, smoke-all 79, boot-check both modes 0 console, i18n 97, hostile r3_attack2 35/35. SHIP non-regression: merge airtight, SERVER_ONLY, A3/A4/A5, recovery re-arms — all hold under defer machinery. CLI 18 rows 0 diffs vs r2b.

## SHIP list (docs-sync + install)
- WAVE3-SPIKE "The artifact" must name pack.ps1 (0 grep hits) → Jared.
- Main README staleness (391, "Wave 3 is a stub", docs index, gap log 1–27) → Jared (known).
- Install checklist: run pack.ps1 BEFORE install; if it reds on the two timing tests, re-run (red pack leaves NO zip — never stale).
- gap-30 deferral semantics: verified vs behavior, no change needed.
- MINOR 2 → dinesh; failed-unpair bar copy → spec owner.

## Unable to test (unchanged walls)
Real Jellyfin install (real confirm/unpair latencies), real device, two-tab vs real backend (code-path-proven against faithful mock), screenshots in-app, dev-reload persistence, MINOR-2 real-world hit rate, flake rate on Richard's machine.

## Environments
Windows/PS 5.1 · dotnet build 0W/0E · dotnet test + pack.ps1 ×6 (3 × 522/522, 3 red = the 2 MINOR-1 tests, isolated green) · pack exit history 0/1/0/1/0 + sabotage A=1/C=1 no-zip · Playwright: r2_attack 30/31, r2_verify 20/20, w3_core 49/51, x1 6/6, sweep 39/39, face 5/5, gate 14/14, r2_sweep2 13/17, r3_attack2 35/35 · JSDOM: 77, 32, 36, 79, boot 0/0, i18n 97 · CLI 0 diffs · node ×15 · zip byte-check IDENTICAL + GUID ×4 + targetAbi · final pack exit 0, repo clean.

## Pipeline position
✅ Steps 1–10 complete for Wave 3 (spec → Gavin → build → LAURIE review → fixes → slop ×2 → cleanup ×2 → user test ×3 with SHIP on round 3).
→ Step 11 docs-sync (@jared) NEXT → Step 12 deploy: N/A (Richard installs) → Step 13 report.
→ Outstanding for Richard's call: 2 MINORs (fix now or post-SHIP), failed-unpair copy key, errata ratification across R1/R2/W3 lists, hardware probe (Q1/Q2/Q3).
