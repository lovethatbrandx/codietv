# Jellyfin 12 Retarget — Handoff Brief (written 2026-12-28)

**Purpose:** standalone brief for a NEW conversation that will run the Jellyfin 12 retarget as its
own wave. Written by the session that ran Wave A (reaction-cadence + subtitle fixes), which did
NOT do the retarget — the owner explicitly moved it to a fresh conversation so truncated context
couldn't degrade it (owner decision, 2026-12-28). Read this first, then the repo.

## Why this wave exists

- One binary cannot serve both Jellyfin lines: Jellyfin 12's `Jellyfin.Controller` 12.0.0 ships
  **net10.0 only** — a net8.0 assembly will not load on a 12.x host, and a net10.0 assembly will
  not load on 10.x. The `targetAbi`-loader question was deliberately deferred earlier (see
  `docs/PLATFORM-NOTES.md`, the deferred-retarget notes) — this wave settles it: **12-only build,
  old manifest entries kept for 10.11 users.**
- Sequencing (owner-ratified in the Wave A session): **Wave A ships on 10.11.x FIRST**, verified
  live, THEN the retarget as a pure ABI change. Two clean waves, each independently verifiable.
  Bundling was rejected: if reactions misbehaved on 12, we couldn't tell which change did it.

## Research findings (established in the Wave A session — do not re-derive)

- Jellyfin 12 released **2026-09-08**; server runs on **.NET 10**.
- `Jellyfin.Controller` **12.0.0** ships **net10.0 only**. Plugins built for 10.11 and older do
  NOT load on 12.
- Direct server upgrade **from 10.10.7+ / 10.11.x is supported**, BUT plugins must be
  **uninstalled before upgrading** the server.
- Upgrade path for the owner: **uninstall plugin → upgrade server → install the new build.**
- Pattern observed in other plugins that already moved: retarget TFM to `net10.0`, build against
  `Jellyfin.Controller` / `Jellyfin.Model` **12.0.0**, `targetAbi` → **12.0.0.0**, version bump,
  keep the old manifest version entry so 10.11 users can still install the previous zip.

## Current repo state (as of end of Wave A — verify with git before trusting)

- TFM: **net8.0** (`Directory.Build.props:4`).
- Package refs: `Jellyfin.Controller` / `Jellyfin.Model` **10.10.0** (plugin csproj).
- `PluginManifestTargetAbi` **10.10.0.0**; `build.yaml` versions entry
  `version: 0.2.2.0 / targetAbi: 10.10.0.0` (Wave A release bump; was 0.2.1.0 pre-wave).
- Plugin GUID **`7f3c9d21-5b8e-4a64-9c0f-2d4e8b1a6f37`** — NEVER changes (installs update in
  place; display name may change, GUID may not).
- Owner's server: **Jellyfin 10.11.8** (unchanged at time of writing — no restart logged since
  2026-11-25). Live device: `http://192.168.1.253:8081`, firmware 1.6.0.
- Test baseline: **608 → 683** facts after Wave A (608 + Wave A's new facts; confirm the exact
  number with a fresh `dotnet test` — Wave A's final gates ran 683/683).
- Release gate: `.\pack.ps1` (build → test → stage → GUID-verify → pack → reopen+set-compare;
  **a red run leaves NO zip**, fail-closed). `dotnet format --verify-no-changes` must exit 0.
  Known flaky tests (re-run before concluding red): `FrameExtractorTests.cs:413`,
  `ToolIntegrationHostTests.cs:64`.
- Docs drift noted: AGENTS.md "Current state" said 0.2.0.0 released while build.yaml was
  0.2.1.0 — reconciled at Wave A docs-sync (Wave A = 0.2.2.0, owner bump decision 2026-12-28);
  confirm AGENTS.md reads correctly before relying on it.

## What the retarget involves (checklist, not a spec)

1. `Directory.Build.props`: `net8.0` → `net10.0`.
2. Plugin csproj: `Jellyfin.Controller` + `Jellyfin.Model` `10.10.0` → `12.0.0`.
3. `PluginManifestTargetAbi` → `12.0.0.0`; `build.yaml`: add/adjust the versions entry
   (`version` bump — suggest 0.3.0.0 — with `targetAbi: 12.0.0.0`), KEEP the 0.2.2.0 /
   10.10.0.0 entry so 10.11 users can still get the old zip.
4. **API breaking-change review 10.11 → 12** (changelog / release notes — the one piece of
   research NOT done in the Wave A session): compile, then audit any API we bind that moved.
   Watch especially: `IUserManager`/user-model surface (the `UserInfoProbe` reflection shim in
   `Api/UserInfoProbe.cs` was built for 10.10↔10.11 user-model drift — evaluate on 12 whether
   reflection is still needed or becomes deletable dead code; do NOT delete blind),
   dashboard/plugin-config API (config-ui must still load), library manager, playback events.
5. Config UI: verify the dashboard page, save path (`ConfigurationChanged`), and the
   `meta.json`/manifest all still work on 12 — no code change expected, but verify.
6. Verify on a real 12.x server before release (the owner's box, after his upgrade), and keep a
   10.11-installable previous zip available for rollback.

## Pipeline (per AGENTS.md — Major wave, every step)

Spec (with owner) → @GAVIN second opinion (spec stage only) → @MONICA architecture →
@JARED docs → build (specialists) → @LAURIE review → @JIAN-YANG slop → @THECLEANER →
@BIGHEAD user test (SHIP gate, max 3 bounce rounds) → docs sync → pack → report.
Agent IDs are CASE-SENSITIVE (`GAVIN`, not `gavin`).

## Open owner decisions that touch this wave

- Whether 10.11 support ends at the last 0.2.x zip (recommended: yes — keep that zip + manifest
  entry as the 10.11 line, everything new is 12-only).
- Any owner preference on version number for the 12 line.
- Server-upgrade timing vs. release timing (plugin must be uninstalled during the server
  upgrade — the owner does this by hand; live pairing needs a human at the device anyway).

## Branch strategy (owner decision, 2026-12-28)

- **`release/10.11`** (at `379fe6d`, tag `v0.2.2-jellyfin10`) = the last 10.11-compatible line.
  **Never merge it with main** — after this retarget the lines are net8.0 vs net10.0 and can
  never reconcile. Open it ONLY for a 10.11 hotfix: fix there → bump 0.2.3.0 → pack with the
  old manifest entry. Do the retarget itself ON MAIN (pack.ps1, agents, and docs all point at
  main; don't invert the setup).
- Manifest side (independent of git): `build.yaml`'s `versions:` list carries BOTH entries —
  `0.2.2.0 / 10.10.0.0` (10.11 users) plus the new `0.3.x / 12.0.0.0`. `dist/` zips are
  gitignored, so `release/10.11` is the only source for rebuilding a 10.11-era fix.

## Non-goals / do not redo

- Wave A (cadence diagnostics, seek fix, subtitle backoff) is a SEPARATE, already-shipped wave —
  do not reopen it here; its contract + ratified rulings live in `docs/FIX-CADENCE-SPEC.md`.
- The mine-with-codie nudge flood is operational-only (different repo) — not part of this wave.
- No inventing user-facing copy (CONFIG-UI-SPEC §8 is the owner's pen); no GUID change ever.
