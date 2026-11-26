# Slop check — full codebase (reviewer: JIAN-YANG, 2026-11-23)

**VERDICT: not hot dog.**

Calibration: genuinely good food — comments explain *why*, tests assert real behavior, no TODO/console.log debris, error handling everywhere. But the structural sweep found a cluster of dead wiring: methods defined that nothing ever calls, an empty callback, a dead parameter, events with zero subscribers. "Pretty code with disconnected wires is sushi — looks great on the plate, still makes you sick."

State at check: 352/352 green (verified independently), build 0/0, all review findings dispositioned 16/16 (REVIEW-LAURIE.md).

## STRUCTURAL VIOLATIONS — must-fix before @thecleaner's pass

### src\Codie.Code27
- `Http\ApiEnvelope.cs:25` — `HasData()` defined, never called anywhere (dead public API; refs=1).
- `Clients\Code27Client.cs:43` — `SetCredentials()` never called; `ConfirmPairingAsync:129` assigns `_credentials` directly — dead AND redundant.
- `Clients\Code27Client.cs:157` — `_ = imageText;` no-op discard; pattern variable at :154 bound only to be thrown away.
- `Signing\RequestSigner.cs:21-22` — `JsonMode`/`MultipartMode` constants never referenced (only `EmptyMode` at :111) AND duplicate the literals in `Http\PayloadMode.cs:41-45` (`RequestSigningStrings`) — two homes for one vocabulary.
- `Clients\ToolExecutorSession.cs:54` — `DeviceError` event has ZERO subscribers in src/tools/tests; raised at :110; doc comment claims "(non-fatal, logged)" — nothing logs it. The comment lies.
- `Clients\ToolExecutorClient.cs:73,:76` — `Unreachable`/`OnlineChanged` events raised (:96-103/:117/:138) never subscribed by anything, including config-ui (polls /Status over HTTP).
- `Clients\ToolIntegrationClient.cs:61` — `DeleteCatalogAsync()` never called by production or tests (FakeTools impl exists at ToolExecutorClientTests.cs:150, no test invokes it).
- `Clients\MemoryCardClient.cs` + `Clients\ConversationContextClient.cs` (whole files) — zero instantiations, zero tests outside own definitions; structurally unlinked endpoints wearing Wave-3 clothes. Untested network code = landmine for Wave 3.
- `Clients\Code27Client.cs:133` — `_pendingUserId` stranded mid-class (all other fields :29-31).

### src\Codie.Companion.Capture
- `Subtitles\EmbeddedSubtitleCache.cs:17` — dead private `_log`: assigned :24, never read; `SubtitleWindowProvider.cs:47` dutifully passes `log: _log` in for nothing.
- `Subtitles\CaptureSeams.cs:9` — `ICaptureLogger.Info()` never called anywhere; `TestCaptureLogger.Infos` (tests TestDoubles.cs:155) records into a void.
- `CaptureException.cs:24` — `CaptureErrorKind.ExtractionFailed` zero references (provider returns its private `LoadStatus.ExtractionFailed`); doc promises nonexistent behavior.
- `Subtitles\SubtitleCodecs.cs:17` — `SubtitleFormat.Bitmap` zero references (bitmap detection uses bools/`LoadStatus.Bitmap`).
- `FfmpegLocator.cs:124` — `IsExecutable` only checks file existence (`_fileExists`), never executability — name lies about the job.

### src\Codie.Companion.Reactions
- `Seams.cs:7` + tests TestDoubles.cs:85 — `IReactionSink` has NO production implementation and `FakeReactionSink` never used by a single test (definition only). Interface + fake, both orphaned.

### config-ui
- `app.js:665` — empty callback `() => {}` (button deliberately disabled per spec §6, but canonical empty-onClick pattern — make `btn()` handler optional).
- `app.js:508` — dead param `extra = {}` on `overlayFor()`: no caller in app.js/mock.js/dev-preview.js passes it → `extra.kind` at :525 always undefined → default branch always `reason('other')`. Dead branch dressed as a feature.
- `config.css:324` — `.checkbox-desc` defined, used nowhere.
- `config.css:133` — `.codie-statusline[data-state="idle"]` — dataset.state only ever ok/wait/error (app.js:926); idle never occurs (base rule at :127 already paints it).
- `config.css:412` — `#save-status[data-tone="warn"]` — saveStatusText only ever gets 'error' or no tone.
- `index.html:285` — dead `<option value="fixed" id="subs-lang-fixed">` empty label; fillLanguageSelect (app.js:1359) replaces all options on boot; id referenced nowhere.
- `index.html:276,279,354` — "seconds" hardcoded ×3 as visible copy while siblings route through strings.js (cfg.minutes-suffix exists).

### tools\Codie.BringUp
- `Program.cs:382,:384` — `Arg()` and `Text()` byte-for-byte identical under two names — synonym pair. Pick one.
- `Program.cs:15` — class doc lists commands but omits `catalog` (exists :49 + PrintUsage) — doc drift.
- `Program.cs:188` — `$"payload_mode   : multipart"` — interpolation with no hole.

### unused usings (5, confirmed vs implicit usings)
- src\Codie.Code27\Clients\ConversationContextClient.cs:2 `System.Text.Json` · src\Codie.Code27\Models\ToolExecutor.cs:4 `System.Text.Json.Nodes` · src\Codie.Companion.Reactions\WornWords.cs:2 `System.Globalization` · tests\Codie.Code27.Tests\Code27ClientTests.cs:2 `System.Text` · tests\Codie.Code27.Tests\TestDoubles.cs:2 `System.Net.Http.Headers`

## SLOP VIOLATIONS — nice-to-have
- `Reactions\CadencePolicy.cs:109` — `(_nextDue ?? now + DrawInterval())`: `_nextDue` guaranteed non-null after :104-107; right side unreachable.
- `Reactions\FilterPipeline.cs:110-113` — re-truncation `if (text.Length > budget)` provably unreachable (while loop + single-line truncate at :103-107 guarantee ≤ budget).
- `Reactions\PromptBuilder.cs:7` vs `IReactionEngine.cs:36` — `LastReactionsQuoted = 5` and `RecentReactionCount = 5`: two knobs for "how many recent reactions get quoted"; engine trims to N, builder silently re-trims to 5 — raise N in config, capped with no trace. One-knob decision needed.
- JSON helper `GetString`/`GetLong` copy-pasted ≥5× with DIVERGENT guards: `Code27Client.cs:273/280` (checks ValueKind==Object), `Models\ChatTurnSnapshot.cs:90/95`, `Models\DeviceModels.cs:54/88`, `Clients\MemoryCardClient.cs:40/43/186`, `Clients\ToolIntegrationClient.cs:80` (no check) — drift already happened; one internal `JsonRead` ends it.
- `Http\ApiEnvelope.cs:94` vs `Http\DeviceErrorEnvelope.cs:58` — identical 512-char `Truncate` in two homes.
- `Capture\JpegDimensions.cs:75` duplicates `Code27\Models\ChatTurnRequest.cs:136` (same `FF D8 FF` magic, two assemblies).
- `Capture\FfmpegFrameExtractor.cs:82/:95` identical timeout exception built twice; `:115-122` catch IOException/UnauthorizedAccessException byte-identical bodies — one `when` clause.
- `Subtitles\SubtitleParsers.cs:43-53` vs `SubtitleCodecs.cs:170-180` — near-identical brace-frame scanning twice (parse vs sniff) — copy-paste drift waiting.
- `config-ui\app.js:221-222,249-251` — `bind(id, null, …)` pushes into `bindings` that `syncForm` skips at :188 (key===null → continue); type-movies/type-episodes binds add only duplicate markDirty alongside readTypes.
- `config-ui\app.js:436` — `renderScheduleSummary()` returns `summary` no caller consumes (4 call sites, all bare).
- `config-ui\strings.js:244` — `table` exported from IIFE, never read.
- `config-ui\index.html` hardcoded English copy not routed through data-i18n/strings.js: :14,114,165,169,183,189,195,212,215,265,306,374 + app.js:1186 ("Your Codie", "What it watches", "How chatty", "Advanced", "Comment language", "Pairing errors"…); app.js:1399 and mock.js:128 sample placeholder `'Comment every __ seconds'`.
- `config-ui\index.html:32,80,378,397` (`width:100%;max-width:360px` ×4), `:256,294,376,395` (`flex-direction:column;align-items:stretch` ×4), `:43` (`text-align:center`) — inline styles duplicated where one class belongs in config.css.
- `tests\Reactions.Tests\TestDoubles.cs:85` — FakeReactionSink test-side dead weight (see structural).

## CLEAN (said plainly by reviewer)
- **Reactions** apart from the orphan pair + two unreachable defensive branches: spotless — real comments, real locking rationale, real tests.
- **Jellyfin.Plugin.CodieCompanion** — honest thin stub, no residue.
- **tests\*** — no trivially-true asserts, no commented-out tests, no lying test names. Only the two unused usings + the orphan fake.
- **config-ui strings table** — every defined key referenced, every referenced key defined; zero orphans both directions (incl. dynamic families err.*, cfg.preset-*, st.qa-*).
- docs/spec/root files — out of scope.

## HAND-OFF LIST FOR @thecleaner (with Richard's rulings on judgment calls)
1. Dead API: ApiEnvelope.HasData, Code27Client.SetCredentials, ToolIntegrationClient.DeleteCatalogAsync, ICaptureLogger.Info (+ Infos test list), CaptureErrorKind.ExtractionFailed, SubtitleFormat.Bitmap, RequestSigner.JsonMode/MultipartMode (keep ONE vocabulary — PayloadMode/RequestSigningStrings is canonical), CodieStrings.table export.
2. Dead state: EmbeddedSubtitleCache._log (+ stop passing at SubtitleWindowProvider.cs:47), `_ = imageText;` (Code27Client.cs:157), overlayFor's extra param (app.js:508 + dead branch :525).
3. Orphan surface — RULING: "wire + test" where structurally load-bearing, delete where not:
   - MemoryCardClient, ConversationContextClient → KEEP + unit tests only (Wave 3 wires them; untested network code is the landmine).
   - IReactionSink + FakeReactionSink → KEEP + wire FakeReactionSink into one real test proving the ReactionRequest→sink contract shape (orphan no more).
   - ToolExecutorSession.DeviceError, ToolExecutorClient.Unreachable/OnlineChanged → KEEP (Wave 3 status panel subscribers) but FIX THE DOC LIE: comment becomes "raised for future subscribers (Wave 3 status panel); no in-repo subscriber yet" + a test asserting each event raises on its trigger (proves not-dead-by-accident).
   - DeleteCatalogAsync → KEEP + test (Wave 3 unpair/cleanup F20 obligation — this is the device-side cleanup call; must exist before Wave 3 needs it).
4. Deduplicate: Arg/Text (pick one), the "empty"/"json"/"multipart" constant pair, Truncate ×2, IsJpeg ×2, GetString/GetLong helpers (UNIFY the guards — ValueKind==Object everywhere), FfmpegFrameExtractor timeout message + twin catches (one `when` clause), MicroDVD brace-scan ×2.
5. config-ui: empty () => {} at app.js:665 (make btn handler optional), dead CSS config.css:324/:133/:412, dead option index.html:285, "seconds" ×3 → strings.js (gap-report any missing key per §8 law), null-key bindings.push skips (app.js:188), inline-style classes → config.css, hardcoded headings → data-i18n pipeline (12 spots + app.js:1186 + the two placeholder literals).
6. Trivia: 5 unused usings, _pendingUserId field to top of Code27Client, BringUp doc adds catalog, $"payload_mode" interpolation, IsExecutable → FileExists (name honesty), CadencePolicy.cs:109 + FilterPipeline.cs:110 unreachable fallbacks, LastReactionsQuoted vs RecentReactionCount one-knob decision (pick single source, document in §3.3 if surface changes).
