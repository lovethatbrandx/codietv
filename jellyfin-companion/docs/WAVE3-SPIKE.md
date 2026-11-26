# Wave 3 spike runbook — install and use (Richard)

This is the day-0 live-Jellyfin check (WAVE3-SPEC §0), written as a runbook, not a
checklist. The five original spike proofs are either build-time assertions (they cannot
regress without breaking the build) or the "did it work" moments below.

## The artifact

```
C:\Users\reposed.SU\brandx\codie-stuff\jellyfin-companion\dist\CodieCompanion-0.1.0.0.zip
```

**Produce it with `.\pack.ps1`** (run from `jellyfin-companion\`; full invocation:
`powershell -NoProfile -ExecutionPolicy Bypass -File pack.ps1`). The pack step is the
release gate, in order: **build → test → stage (from this run's build output, never a
previous one) → GUID-verify (staged `meta.json` vs the csproj `PluginGuid`) → pack →
verify (exact five-entry layout; a mismatch removes the zip)**. The zip is deleted before
the run starts, so **a red run leaves NO zip — never a stale one** — and the correct
response to a red run is a re-run after whatever it flagged is fixed, not installing from
an older artifact.

Install checklist (runbook order):

1. Run `.\pack.ps1` **before** install — only ever install from a zip this run just
   produced (exit 0, `pack: OK -> …`).
2. If pack reds on a test run, re-run it: two known timing tests flake on a loaded
   machine — `tests\Codie.Companion.Capture.Tests\FrameExtractorTests.cs:413` (fake
   runner `Task.Delay(400)` vs a 1 s wall budget) and
   `tests\Jellyfin.Plugin.CodieCompanion.Tests\ToolIntegrationHostTests.cs:64` (grace
   race). Isolated reruns are always green; rate is machine-load dependent
   (REVIEW-USERTEST-W3-R3 MINOR 1). Never treat a red pack as an artifact.

Contents (one folder): `Jellyfin.Plugin.CodieCompanion.dll` + `Codie.Code27.dll` +
`Codie.Companion.Capture.dll` + `Codie.Companion.Reactions.dll` + `meta.json`.
Target ABI: Jellyfin **10.10.0.0**. The plugin GUID (`7f3c9d21-5b8e-4a64-9c0f-2d4e8b1a6f37`)
is asserted across all five copies (assembly attribute, plugin class, build.yaml, app.js,
meta.json) by the test suite — if any copy drifted, the build fails before the zip exists
(those assertions run at pack.ps1's Gate 2, `dotnet test`).

## Install

1. Stop Jellyfin.
2. Extract the zip **directly into your Jellyfin plugins directory** — the zip's root is
   already a `CodieCompanion/` folder, so you're done when you have
   `Plugins/CodieCompanion/Jellyfin.Plugin.CodieCompanion.dll` next to
   `Plugins/CodieCompanion/meta.json` (do NOT pre-create a CodieCompanion folder
   first — extracting into it would nest the contents one level too deep).
3. Start Jellyfin.

If the plugin loads, you're through the first host proof (the empty-assembly load, the
generated `meta.json`, and the GUID agreement are also pinned by build-time tests).

## Open the page

Dashboard → **Plugins** → **Codie Jellyfin Companion** (or the plugin's configuration
link). The embedded config page should render — "Your Codie" card first, settings below.
That rendering is proof #2 (the page is a generated, self-contained embedded resource;
the build fails if the embed markers drift).

## Pair

1. Type your Codie's address (e.g. `http://192.168.1.253:8081`) → **Use this address**.
   The page checks reachability; you should see "Codie found" (or the signed-out /
   needs-update panel if the device says so).
2. **Start pairing** → the Codie shows a 6-digit code → type it → **Pair**.
3. A successful pair swaps the card to the status face: "Paired. Codie is ready."

The status card polls every 10 s: reachability, Q&A channel, watching-now, last comment,
and any hiccup row. **Send a test comment** is the proof-of-life: within a couple of
seconds the Codie should say something and the quote appears under the button.

## Use it

Play a movie or episode for an enabled user. While it plays you should see
"Watching now" on the status card, and — after the first cadence interval (default
about 90 s, ±30) — the Codie comments on the picture. Pause: comments stop and the
context feed clears; resume: they continue. Ask the Codie a question about the movie
voice-side ("what just happened?") — with the question tools on, it calls back into the
watch log for the answer.

**Did it work?** — that's the whole spike from here: page rendered, 200-with-token vs
401-without (any page action proves it — a 401 would surface as a failed status poll),
pair completed, test comment spoken, one real reaction during playback. If any of those
misbehaves, the server log under `CodieCompanion.*` categories is where the trail starts.

## Build decisions recorded at sign-off

- **ISubtitleEncoder evaluation (§0b timebox): KEPT Capture's own extraction.**
  Capture's `SubtitleWindowProvider` is shipped and contract-tested (external parse,
  embedded extraction cache, global-index → `-map 0:s:N` ordinal mapping, bad-rip
  warnings); swapping in Jellyfin's `ISubtitleEncoder` would re-plumb that behind Jellyfin
  types Capture is forbidden from seeing (STRUCTURE §3) and re-open 106 green Capture
  tests — with the embedded ASS→SRT conversion flagged as a hardware-probe item either
  way (PLATFORM-NOTES §5). The half-day was spent proving the existing seam wires cleanly
  instead; revisit after the hardware probe, when there is a real device to compare on.
- **Firmware floor probe**: the F18 gate no longer takes its primary signal from `capabilities`
  for `retention`/`tool_integrations` — that map is a feature-policy flag list (`lab.*`,
  `admin.*`, `aquarium.*`, …), so the keys are absent on real firmware, not misnamed (a rename
  in `DevicePairingService.RequiredCapabilities` can never work). The gate now probes unsigned
  `GET /v1/api/data/user/tool-integrations`: 401/403 (or an unexpected 2xx) → route present →
  floor MET; 404 with empty body (router 404 — verified live: unknown route → 404 empty, real
  route → 401) → route absent → pre-1.6.0 → UNMET; network/timeout/5xx → inconclusive → the
  last proven gate/firmware is preserved (never stamp "ok" over an unproven gate). Evidence
  chain: the 1.5.3 device OpenAPI has neither the tool-integrations routes nor `retention`
  on chat/turns — both are firmware 1.6.0+ (Game Buddy guide requires 1.6.0; retention
  landed as clt01 PR #206) — and route presence is the only cheap, side-effect-free
  firmware-floor instrument. If a future firmware's `capabilities` map does carry those keys,
  an explicit false still forces UNMET, and the raw map is still logged when the floor is unmet.
- **Device name**: the local API has no device-name endpoint, so the status row says
  "Codie" — cosmetic, flagged for v1.1 (the character list carries a name we could adopt).
- **Clock-skew magnitude**: inferred only when a `REQUEST_EXPIRED` error body carries a
  device clock sample; until one arrives `clockSkewSeconds` stays null and the UI shows
  no magnitude (the shipped honesty rule). The skew *row* and the clock-skew error copy
  still work — they key off the error kind, not the magnitude.
