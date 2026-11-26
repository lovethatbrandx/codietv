# Wave 2 code review — Capture + Reactions (reviewer: Gavin, 2026-11-22)

Verdict: **WAVE 2 FIX THESE** — 1 🔴, 15 🟡 (ship-with list). Reviewed after Wave 1 fix verification (same pass; PART 1 = REVIEW-WAVE1.md).
Suites at review: 287 green (Capture 81, Code27 124, Reactions 82).

## Findings (as reviewed, with resolutions)

### 🔴
1. **`Reactions/WatchLog.cs:24-241` — no synchronization anywhere**, while `IWatchLog.cs:103-107` documents reads by recall tools (executor-WS thread) concurrent with cadence/playback-event writes. `Insert` vs `Where().ToList()` on `List<T>` = torn state / `InvalidOperationException` out of tool handlers / first-wins violated. All 17 WatchLogTests were sequential — "concurrent session" test was temporal, not threaded.
   **RESOLVED**: private `object _sync` on every public method (mutations + enumerations, copies materialized under lock, no nested public→public calls); thread-safety contract documented on `IWatchLog` as Wave 3 requirement. Test: `ConcurrentInsertsQueriesAndSessionContention_NoExceptionsAndFirstWinsHolds` (4× Task.Run behind barrier: 2 writers ×3k inserts + recall loop + foreign-session contenders; asserts no exceptions, no foreign acquisition, owner intact, buffers coherent).

### 🟡
2. **Shared ffmpeg gate unfulfillable** — `SubtitleWindowProvider.cs:24-31` promises "shared with FfmpegFrameExtractor" but `_grabGate` was private with no ctor seam (60s subtitle extraction could run beside 15s frame grab).
   **RESOLVED**: optional `SemaphoreSlim? ffmpegGate` ctor param on `FfmpegFrameExtractor`; both ctor docs state the contract. Tests: `SharedGate_CrossComponent_…NeverOverlap` (MaxConcurrent==1) + negative control `WithoutSharedGate_…Overlaps_DocumentsWhyTheSeamExists` (MaxConcurrent==2).
3. **F10 raw-dialog leak** — `ReactionEngine.cs:54-57` wrote RAW unfiltered dialog to the watch log (moments stored filtered) → `recall_dialog`/`recall_recent_moments` would serve blocked words.
   **RESOLVED**: pick = **filter-on-write** (engine computes filter first; only `filtered.Lines` recorded — blocked windows never enter). Filter-at-read obligation documented on `IWatchLog.RecentMoments`/`RecentDialog` + `IFilterPipeline` as explicit **Wave 3 obligation** (covers Codie-line, config-time filter changes, raw-cache path outside the log). Tests: `BlockedDialog_NeverEntersWatchLog_FilterOnWrite`, `CleanDialog_StillBuffersOnSkippingTicks_AfterFilterOnWrite`.
4. **Anti-repetition erosion under seek-storm** — auto-Seek moments (|moved−wall|≥5s) flood `LatestMoments(20)`; reaction filtering + eviction could leave zero reactions/angles → immediate repeats after trick-play (F17 "requirements, not flavor").
   **RESOLVED**: count-bound eviction evicts oldest Seek first, reactions reserved; char-bound trims reactions only (seeks are zero-char); new `IWatchLog.LatestReactions(count)` feeds the engine reaction-only. Tests: `SeekStorm_Eviction_ReservesReactionMoments`, `LatestReactions_ExcludesSeekMoments`, `CharBound_Eviction_TrimsOnlyReactionChars`, end-to-end `SeekStorm_PromptStillQuotesReactions_AndAngleBlacklistNonEmpty` (20 seeks + 3 reactions → all 3 quoted, angle=World proving last-two blacklist fed).
5. **Skip-reason gap** (`ReactionDecision.cs:20-51`) — no value for F9/Q4 "skip while busy"; `NoDialog` applied to Diagnostic/OnDemand unpinned.
   **RESOLVED**: `ReactionSkipReason.DeviceBusy`; `IDeviceGate.EvaluateAsync` now returns `DeviceGateVerdict { Available, Busy, Unavailable }` (seam supports it — Wave 3 never lies). NoDialog-on-Diagnostic/OnDemand pinned: doc + tests for both triggers (filter runs every trigger; only cadence bypassed).
6. **CP1252 mojibake** (`Subtitles\SubtitleEncoding.cs:43`) — Latin-1 fallback mapped 0x80–9F to C1 controls; the old test pinned the wrong behavior. BOM-less UTF-16 CJK missed.
   **RESOLVED**: `DecodeLegacy` maps 0x80–9F per CP1252; test renamed `AccentedLegacyBytes_DecodeViaCp1252Fallback_…` + CP1252-specific tests incl. no-C1-controls assert; BOM-less UTF-16 CJK parity heuristic after strict-UTF-8 (UTF-8-first ordering avoids ASCII false positives), LE+BE tests + UTF-8-CJK-not-hijacked test. Residual (near-pure-hiragana with interleaved ASCII) documented in doc comment.
7. **Truncation/matching** (`FilterPipeline.cs:86-96`) — `Text[..budget]` split surrogate pairs, cut mid-word; substring matching over-blocked ('ass' in 'class') and under-blocked (diacritics).
   **RESOLVED**: `TruncateToBudget` rune-safe + word-boundary backoff (hard cap when no whitespace — documented); blocked-word match = Unicode word-boundary + diacritic-folded (FormD, marks stripped, lowercase): `café ≡ cafe`, `'ass'` no longer blocks `'class'`. Tradeoffs documented on `FilterOptions.BlockedWords`. Tests: 6 (surrogate cut, word backoff, hard cap, class/assessment pass, whole-word/punctuation hits, diacritics both spellings + case).
8. **FrameGrab.Position honesty + IO wrap** — `FfmpegFrameExtractor.cs:101` returned requested position while §3.2 said "actual" (input seek clamps to keyframes); `:88` threw raw IOException/UnauthorizedAccessException outside the taxonomy.
   **RESOLVED**: doc rewritten — property is the *requested* seek target, explicitly noting the §3.2 contract deviation (name kept: ReactionFrame boundary mapping unchanged); IO wrapped as `CaptureException(ProcessFailed…)` with inner. Test: `OutputReadFailure_WrapsIOException_InCaptureExceptionTaxonomy`.
9. **Wall-clock timeout** (`SystemProcessRunner.cs:46-55`) — `DateTime.UtcNow` deadline; NTP step extends/kills grabs.
   **RESOLVED**: `Stopwatch.GetTimestamp()` in `SystemProcessHandle.WaitForExitAsync`. (NTP immunity not unit-testable without clock seam through Process; covered by existing timeout tests — same treatment as Wave 1's fixed 🟡7.)
10. **Stale `EncodingOptions.EncoderPath`** references — wiring trap for Wave 3.
    **RESOLVED**: only `FfmpegLocator.cs` had them (review line refs for the other two files were stale): `:10` param doc names `EncoderAppPath`/`EncoderAppPathDisplay` per PLATFORM-NOTES §6 + "NOT EncoderPath, which does not exist"; `:30` comment corrected; param name kept (named-arg tests untouched).
11. **PromptBuilder hard cut** (`PromptBuilder.cs:66`) — char-index cut could bisect a tag.
    **RESOLVED**: `CutAtLineBoundary` (last `\n` ≤ max, rune-safe fallback). Tests: exact-line end-to-end + rune fallback + within-budget passthrough.
12. **WornWords port divergences** vs `worn.mjs` — missed Latin Extended Additional (1E00–1EFF), dropped digit-only runs, split astral code points in UTF-16 runs.
    **RESOLVED**: range extended; digit runs kept (reference parity); `PhrasesOf`/`Joins` fully rune-based. Tests: Vietnamese (with explicit escapes), digit-run, astral n-grams well-formed, rune-aligned Joins — each discriminates old vs new.
13. **External `.sub` blanket-bitmap** (`SubtitleCodecs.cs:30,51-60`) — MicroDVD/SubViewer are text.
    **RESOLVED**: `.sup`/`.idx` stay bitmap; `.sub` resolved by content (`IsBitmapBytes`: NUL density, UTF-16-BOM exempt) → VobSub binary still `BitmapSkipped`; `MicroDvd`/`SubViewer` formats + sniff + parsers (fps-declaration honored, default 25fps documented; SubViewer `[SUBTITLE]` headers, blank-separated text). Tests: provider-level + parser + sniff units.
14. **`-map 0:s:N` ordinal trap** (`SubtitleWindowProvider.cs:284`) — Jellyfin `MediaStream.Index` is GLOBAL, not subtitle ordinal; nothing tested it (Wave 3 passing Index would break every embedded extraction on multi-stream files). Embedded ASS→SRT ffmpeg path unverified.
    **RESOLVED**: `SubtitleOrdinal(source, candidate)` ranks global Index against ALL embedded subtitle streams (externals excluded); `EmbeddedStreamIndex` doc states Jellyfin global index + `MediaSourceRef.SubtitleStreams` completeness requirement; `-map` uses ordinal. ASS→SRT marked **Q-item for hardware probe** at request site. Tests: direct multi-stream unit (global 2/5/7 → 0/1/2) + provider-level (`0:s:1` present, `0:s:5` absent).
15. **Test gaps** — no seek-storm anti-repetition test, no raw-vs-filtered pin, ladder oracle never exercised real JPEG structure.
    **RESOLVED**: seek-storm + filter pins (above) + **real-JPEG fixture**: genuinely encoded 96×64 baseline JPEG (generated once via System.Drawing, embedded base64, byte-verified) exercising APP0/DQT/DHT marker-walking incl. ladder rung-advance on real structure. Real encode convergence (quality→size) requires live ffmpeg → **Q-item for hardware probe** documented in `RealJpegFixture` header.

## Areas attacked with no findings (reviewed clean)
`-ss` before `-i` correctness for supported containers (modern ffmpeg accurate_seek); quality-ladder convergence + one-shot semantics; process-tree kill on BOTH timeout and cancellation (+ real hanging-process test); temp hygiene (GUID paths, finally-delete, atomic move); SRT/VTT/ASS parser tolerance (CRLF/BOM, missing index, garbage, SSA Format variance, comma-in-text); bad-rip detector warn-only 5s margin; LRU bounds both count+bytes; cadence jitter bounds inclusive, rolling hourly cap, exact 90s failure cooldown, seek/pause resets; filter-before-prompt + frame-source laziness (asserted via call counts); angle rotation livelock-freedom (banned last-2 over 4 angles ≥2 open); prompt ≤16000 loop termination.

## Test-claim assessment (at review time)
- **Strongest**: FrameExtractorTests (arg order, rungs, qscale, one-shot, serialization, cleanup), ProcessRunnerTests (kill-on-timeout AND kill-on-cancel + real cmd.exe hang), engine ordering via call-count spies, CadencePolicyTests, prompt monster inputs.
- **Weakest (now addressed)**: WatchLogTests 100% sequential (→ threaded barrier test), no seek-storm test (→ added), zero-padded fake JPEG oracle (→ real fixture), no raw-vs-filtered pin (→ added).
- **Hardware-only until probe**: `-ss` seek accuracy per container; real JPEG encode convergence; `-map` ordinal wiring end-to-end; embedded ASS→SRT; real jellyfin-ffmpeg tree-kill with forked helpers; CP1252 real files.

## STRUCTURE.md deviations reported by the fix batch (accepted by Richard; recorded in STRUCTURE.md)
1. §3.3 `IWatchLog` gains `LatestReactions(int count)` + documented thread-safety contract.
2. §3.3 `IDeviceGate.IsAvailableAsync() → bool` replaced by `EvaluateAsync() → DeviceGateVerdict { Available, Busy, Unavailable }`.
3. §3.2 FrameGrab "actual position" → documented *requested seek target* (contract deviation from §3.2 wording, kept property name).
4. §3.2 `SubtitleStreamRef.EmbeddedStreamIndex` = Jellyfin **global** index + completeness requirement on `MediaSourceRef.SubtitleStreams`; `SubtitleFormat` gains `MicroDvd`/`SubViewer`.
