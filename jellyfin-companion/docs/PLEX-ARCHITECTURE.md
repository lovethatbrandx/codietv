# CodieTV for Plex v1 — Architecture

**Status:** architecture for the settled spec (locked owner decisions A–8, pieces A–E). Builders brief from this document.
**Authority:** this file is derived, not canonical. `STRUCTURE.md` and `docs/WAVE3-SPEC.md` were NOT edited; every wording change or new F-number they would need is listed in §5 as *owner sign-off needed*.
**Baseline rules that do not move:** plugin GUID `7f3c9d21-…` never changes; test baseline 608/608 stays green after mechanical updates; `pack.ps1` stays the fail-closed release gate; no new user-facing copy without an §8 gap report.

---

## 1. Project graph

```
src/
  Codie.Code27/                       leaf (BCL only)                     — unchanged
  Codie.Companion.Capture/            leaf (frames, subtitles)            — unchanged
  Codie.Companion.Reactions/          leaf (engine, watch-log, prompts)   — unchanged
  Codie.Companion.Core/               NEW — the shared Jellyfin-free core
        refs: Codie.Code27, Codie.Companion.Capture, Codie.Companion.Reactions
        refs: (none) — no Jellyfin packages, no PluginGuid, no build.yaml/meta.json knowledge
  Jellyfin.Plugin.CodieCompanion/     shrinks to Jellyfin-touching leaves
        refs: Codie.Companion.Core + the 3 leaves
              + Jellyfin.Controller 10.10.0 + Jellyfin.Model 10.10.0 (as today)
  Codie.Companion.PlexHost/           NEW — standalone console host (Microsoft.NET.Sdk.Web, net8.0)
        refs: Codie.Companion.Core (+ leaves transitively)
              — does NOT reference Jellyfin.Plugin.CodieCompanion, and never will

tests/
  Jellyfin.Plugin.CodieCompanion.Tests/   existing project, mechanical updates (see §6.1)
  Codie.Companion.PlexHost.Tests/         NEW — hermetic (no sockets, no network, canned payloads)
  (other 5 test projects: unchanged)

tools/Codie.BringUp/                 unchanged
```

**Reference rules (no cycles):** Core never references a host project; the two hosts never reference each other; both hosts reference Core only. `Codie.Companion.Core` carries **no** `PluginGuid` property, no GUID string, no meta.json/build.yaml awareness (SpikeContractTests gains a pin for this — §6.2).

**Namespace decision (Piece A, decided): RENAME the moved code to `Codie.Companion.Core.*`.**
Justification:
1. The whole point of Piece A is that the shared assembly has zero Jellyfin references. Keeping `Jellyfin.Plugin.CodieCompanion.*` namespaces in a Jellyfin-free DLL makes every grep-based quarantine check lie — the next engineer (human or AI) greps the namespace, concludes "Jellyfin stuff", and reintroduces `BaseItem`. STRUCTURE §3's quarantine rule is only enforceable if the `Jellyfin.` prefix *means* something.
2. The repo already has a naming convention for Jellyfin-free assemblies: `Codie.Code27`, `Codie.Companion.Capture`, `Codie.Companion.Reactions`. The new project follows it.
3. The churn is mechanical and bounded: namespace declarations in moved files + `using` lines in tests. No behavior, no wire format, no serialization depends on CLR namespaces (DTOs pin `[JsonPropertyName]`; the XML config root is the *type* name, unchanged — §3.3). One `dotnet format --verify-no-changes` pass closes it.
4. Sub-namespace layout is preserved 1:1 (`Playback/`, `Device/`, `Config/`, `Status/`, `Reactions/`, `Api/`) so the mental map carries over.

The plugin keeps `Jellyfin.Plugin.CodieCompanion.*` for its leaves — assembly name, embedded-resource logical names, `meta.json`, and the GUID are untouched by this wave.

**Config-model decision (Piece A, decided): shared POCO + Jellyfin-side delegating wrapper. NOT a `Jellyfin.Model` reference in Core.**
`Jellyfin.Model` 10.10.0 *is* on NuGet (the plugin already uses it), so the technically-cheap option exists — it is rejected: it would put a Jellyfin type (`BasePluginConfiguration`) into the shared assembly (breaks the §3 quarantine), and every Plex zip would then ship a Jellyfin model DLL (a Jellyfin artifact inside a Plex artifact is an acceptance-day face-palm). See §3.3 for the wrapper contract and the byte-compat pins.

---

## 2. Extraction plan (Piece A)

**Ordering — green at every step:** ① capture config byte-compat fixtures from the *current* build (§6.2) → ② create `Codie.Companion.Core`, move files + rename namespaces (compile-only churn, 608 stays green) → ③ apply the signature changes (coordinator, config split, API service extraction) + mechanical test updates → ④ done: plugin is Jellyfin leaves only. Plex work (pieces B–E) starts only after ④ is green.

### 2.1 Moves (from → to)

| From `src\Jellyfin.Plugin.CodieCompanion\…` | To `src\Codie.Companion.Core\…` | Edit required during the move |
|---|---|---|
| `Playback\WatchCoordinator.cs` | `Playback\WatchCoordinator.cs` | **Signature change (§3.1)** — this is the only behavior-touching edit in the wave |
| `Playback\SessionStateSignal.cs` | `Playback\SessionStateSignal.cs` | namespace only |
| `Device\ContextFeedService.cs` | `Device\ContextFeedService.cs` | namespace only |
| `Device\DeviceClientFactory.cs` | `Device\DeviceClientFactory.cs` | namespace only |
| `Device\DevicePairingService.cs` | `Device\DevicePairingService.cs` | namespace only |
| `Device\MemoryCardService.cs` | `Device\MemoryCardService.cs` | namespace only |
| `Device\ToolHandlers.cs` | `Device\ToolHandlers.cs` | namespace only |
| `Device\ToolIntegrationHost.cs` | `Device\ToolIntegrationHost.cs` | namespace only (its `WatchCoordinator`/`SessionStateSignal`/`WatchLogRegistry` refs become intra-Core) |
| `Device\TurnLock.cs` | `Device\TurnLock.cs` | namespace only |
| `Config\OptionSnapshot.cs` | `Config\OptionSnapshot.cs` | `PluginConfiguration` → `CodieSettings` (file also contains `ConfigCadencePolicy`) |
| `Reactions\ReactionSinkImpl.cs` | `Reactions\ReactionSinkImpl.cs` | namespace only |
| `Reactions\WatchLogRegistry.cs` | `Reactions\WatchLogRegistry.cs` | namespace only |
| `Status\RuntimeStatusPublisher.cs` | `Status\RuntimeStatusPublisher.cs` | namespace only (whole file: status records + `IRuntimeStatusPublisher` + impl) |
| `Api\StatusResponse.cs` | `Api\StatusResponse.cs` | namespace only — **deviation from the spec's leaf list, see below** |
| `PluginConfiguration.cs` (properties) | `Config\CodieSettings.cs` | split — §3.3 |
| `Api\CodieUiAssets.cs` (whitelist part) | `Api\UiAssets.cs` | split — §3.4 |
| `Config\PluginConfigSource.cs` (interface only) | `Config\IConfigSource.cs` | split — §3.3 |

**Deviation flagged (justified): `Api\StatusResponse.cs` MOVES to Core, it does not stay.** The spec's leaf list puts StatusResponse among the plugin's Jellyfin leaves, but the file has zero Jellyfin references — it is the §11 wire contract (Status/Options/Pair/Ok/Test/Discover/Action DTOs + request bodies) and Piece D requires *identical* route shapes on both hosts. A copy in each host is a guaranteed drift bug. The controller stays in the plugin; its DTOs go to Core.

### 2.2 Splits (one file becomes two)

1. **`PluginConfiguration.cs`** → shared `Core\Config\CodieSettings.cs` (ALL properties + `ScheduleHours` + `[JsonIgnore] IsPaired`) **and** plugin `PluginConfiguration.cs` rewritten as the Jellyfin wrapper (§3.3). Class name `PluginConfiguration` and namespace `Jellyfin.Plugin.CodieCompanion` are KEPT on the wrapper — the XML config root element is the type name, so keeping it makes existing installs' `config.xml` a non-issue.
2. **`Config\PluginConfigSource.cs`** → interface `IConfigSource` to Core; the class `PluginConfigSource` stays in the plugin (it wraps `CodieCompanionPlugin.Instance` / `UpdateConfiguration` / `ConfigurationChanged` — inherently Jellyfin).
3. **`Api\CodieUiAssets.cs`** → `RoutePrefix` + `ContentTypes` whitelist move to Core `Api\UiAssets.cs` (one copy of the test-pinned whitelist); `ResourcePrefix` + `ResourceNameFor` stay in the plugin's `CodieUiAssets` (its embedded-resource logical names are plugin-specific). Two test references update (`GeneratedConfigPageTests.cs:105,125`, `CodieUiAssetEndpointTests.cs:38,89` → `UiAssets.…`).

### 2.3 New files

**Core:** `Config\CodieSettings.cs`, `Config\IConfigSource.cs`, `Api\CompanionActions.cs` (+ `ApiResult`), `Api\OptionsService.cs` (+ `IOptionsCatalog`), `Api\UiAssets.cs`.
**Plugin:** `Api\JellyfinOptionsCatalog.cs` (the three Options leaves moved out of the controller: `BuildLibraries`/`BuildUsers`/`BuildLanguages` + their `ILibraryManager`/`IUserManager`/`ILocalizationManager` deps), rewritten `PluginConfiguration.cs`, rewritten `Config\PluginConfigSource.cs`.

### 2.4 Stays in the plugin (the Jellyfin leaf set, post-extraction)

`CodieCompanionPlugin.cs`, `Registrator.cs`, `PluginConfiguration.cs` (wrapper), `Config\PluginConfigSource.cs`, `Playback\PlaybackObserver.cs` (edited — §3.1), `Playback\JellyfinMediaSourceResolver.cs` (interface `IMediaSourceResolver` + `ToMediaItem` stay here; consumers become observer-only), `Adapters\CaptureAdapters.cs`, `Api\CodieApiController.cs` (thinned to a translator), `Api\CodieUiAssets*.cs`, `Api\UserInfoProbe.cs`, `Api\StatusResponse.cs` → gone (moved), the csproj (embeds/GUID/meta targets unchanged).

### 2.5 Plugin-side rewires

- **`Registrator.cs`:** register `IOptionsCatalog → JellyfinOptionsCatalog`, `CompanionActions` (singleton), drop the `IMediaSourceResolver` arg from the `WatchCoordinator` factory, pass the Jellyfin diagnostic-prompt constant (§3.2). `IMediaSourceResolver` registration itself stays (the observer needs it).
- **`PlaybackObserver.cs`:** gains `IMediaSourceResolver` in its ctor; before calling the coordinator it now computes `MediaItemInfo` (`JellyfinMediaSourceResolver.ToMediaItem`), the item-type string (`ItemTypeName` moves here from the coordinator — same switch: `Movie→"Movies"`, `Episode→"Episodes"`, else kind name), and resolves the `MediaSourceRef?` (§3.1 failure rule).
- **`CodieApiController.cs`:** every action body except the Options leaves becomes a one-liner over `CompanionActions`; `GetOptions` delegates to `OptionsService` + `IOptionsCatalog`. `[Authorize]`/route attributes stay. The shared service owns the try/catch + status-code mapping + logging so both hosts answer identically (§3.4).
- **`CodieCompanionPlugin.cs`:** `OnUninstalling` now reads `configuration.Settings.IsPaired` etc. through the wrapper — otherwise unchanged.

---

## 3. Interface contracts

### 3.1 WatchCoordinator ↔ observers

**Before:**
```csharp
public void OnPlaybackStart(BaseItem item, IReadOnlyCollection<string>? libraryIds,
    string sessionId, string userId, string? userName, string? mediaSourceId, TimeSpan position)
// Track: BaseItem Item; string? MediaSourceId; …
// ctor took IMediaSourceResolver resolver; tick recheck called ItemTypeName(track.Item)
```

**After (the ONE shared observer contract):**
```csharp
public void OnPlaybackStart(
    Codie.Companion.Reactions.MediaItemInfo item,   // built by the observer (ToMediaItem / Plex mapper)
    string itemType,                                // "Movies" | "Episodes" | … — observer-computed
    IReadOnlyCollection<string>? libraryIds,        // any-of gate set, observer-captured
    string sessionId,
    string userId,
    string? userName,
    Codie.Companion.Capture.MediaSourceRef? source, // observer-resolved; null ⇒ FrameUnavailable ⇒ silence (decision 4)
    TimeSpan position)
```
- `Track.Item` (`BaseItem`) → `Track.ItemType` (string); `Track.MediaSourceId` dies; `Track.Source` is assigned from the parameter. Tick recheck: `snapshot.Filter_.ItemTypeMatches(track.ItemType)`.
- The coordinator **drops `IMediaSourceResolver` entirely** (ctor param and field removed). `JellyfinMediaSourceResolver.ToMediaItem` and `ItemTypeName` are called by the observer, not the coordinator.
- `OnPlaybackProgress(sessionId, position, isPaused)` and `OnPlaybackStop(sessionId, position)` are unchanged.
- **Observer obligations (both hosts, behavioral contract):**
  1. Resolve the source *before* calling start. A resolver that **throws** must degrade to `source = null` with a log — never drop the session (today a resolver throw aborts the start; the new rule is fail-to-silence, not fail-to-invisible).
  2. Fail-closed captures: unresolvable user → `""`, unresolvable libraries → empty set (FIX-1011 semantics preserved; empty selection = NONE).
  3. Id parity: `userId` must come from the same id source as `GET /Options`' users list, byte-identical (Jellyfin: `UserInfoProbe`; Plex: `IOwnerAccountSource`, §3.6).
  4. Never invent progress for an unknown session (the Jellyfin mid-playback adoption rule stays Jellyfin-local; Plex's poll loop starts every session it sees).
  5. The FIX-1011 regression pins (real-tree library capture, `GetTopParent()==null` pin, user-id format) stay at the Jellyfin observer layer — they already exercise `PlaybackObserver`, and stay there.

### 3.2 Diagnostic prompt (decision 7, ratified)

`WatchCoordinator` ctor gains a **required** `string diagnosticPrompt` (replacing the private `const TextDiagnosticPrompt`). No host-branded string lives in Core.
- Jellyfin: `Registrator` passes `"Test message from your Jellyfin server: reply with one short sentence confirming you received this."` (constant in the plugin — existing behavior, existing test pins keep passing).
- Plex: `Program` passes the ratified `"Test message from your Plex server: reply with one short sentence confirming you received this."`
- Only the **text-only** TestReaction path uses it (no-playback diagnostic); the engine path is unaffected.

### 3.3 Config model + IConfigSource (both hosts)

```csharp
// Core — the schema (STRUCTURE §5 fields, unchanged names/defaults/JSON keys)
public class CodieSettings { /* every property of today's PluginConfiguration,
                               ScheduleHours (with [JsonPropertyName("from"/"to")]),
                               [JsonIgnore] IsPaired */ }

// Plugin — Jellyfin wrapper; name + namespace UNCHANGED (XML root compat)
public class PluginConfiguration : BasePluginConfiguration
{
    [JsonIgnore, XmlIgnore] public CodieSettings Settings { get; set; } = new();
    // ~50 delegating get/set properties → Settings.X   (flat JSON/XML, byte-identical)
    [JsonIgnore] public bool IsPaired => Settings.IsPaired;
}

// Core — the seam (unchanged shape; today's interface, extracted from PluginConfigSource.cs)
public interface IConfigSource
{
    CodieSettings Current { get; }
    void Save(CodieSettings configuration);   // MUST fire Changed on success (§2f next-tick semantics)
    event EventHandler? Changed;
}
```
- **Jellyfin impl** (`plugin Config\PluginConfigSource.cs`, rewritten): `Current => plugin.Configuration.Settings`; `Save(s)` builds `new PluginConfiguration { Settings = s }` → `plugin.UpdateConfiguration(...)` → `ConfigurationChanged` → `Changed` (today's wiring, unchanged).
- **Plex impl** (`PlexHost Config\JsonFileConfigSource.cs`): §3.8.
- **Why delegation, not copy-conversion:** one source of truth; Jellyfin's own config GET/POST deserializes *into the wrapper* (settable delegating props bind normally); the bridge property is ignored by both serializers so the wire stays flat.
- **Byte-compat is pinned, not assumed** (§6.2): golden JSON + golden XML fixtures captured from the *pre-refactor* build; the wrapper must reproduce both byte-for-byte and deserialize them back.

### 3.4 Shared API service + options + assets (Piece D)

```csharp
// Core\Api\CompanionActions.cs — owns ALL try/catch, status mapping, logging (both hosts)
public sealed record ApiResult(int StatusCode, object Body);
public sealed class CompanionActions   // ctor: DevicePairingService, IRuntimeStatusPublisher,
{                                      //        IConfigSource, WatchCoordinator, ILogger<>
    Task<ApiResult> StatusAsync(CancellationToken ct);        // 200 StatusResponse | 499/500 JSON
    ApiResult Discover();                                     // always 500 { error } (never [])
    Task<ApiResult> PairBeginAsync(string? baseUrl, ct);      // 200 {ok}|200 {errCode} | 499 | 500 {errCode}
    Task<ApiResult> PairConfirmAsync(string? code, string? authScope, ct);
    ApiResult PairCancel();                                   // 200 { ok }
    Task<ApiResult> UnpairAsync(ct);                          // 200 {ok} | 502/500/499 {errCode}
    Task<ApiResult> TestReactionAsync(ct);                    // 200 {ok} | 502/409/400 {errKind} | 499/500
}
// ErrKindStatus map moves with it: network→502, device-busy→409, else→400 (§0b vocabulary split preserved)

// Core\Api\OptionsService.cs — fail-loud leaf isolation (FIX-1011 R2) shared by both hosts
public interface IOptionsCatalog
{
    IReadOnlyList<IdNamePair> GetLibraries();
    IReadOnlyList<IdNamePair> GetUsers();
    IReadOnlyList<CodeNamePair> GetLanguages();               // TWO-letter ISO codes only
}
// OptionsService: builds OptionsResponse { libraries, users, languages, integrationId }
//   — each list built in its own leaf, any leaf failure ⇒ 500 { errCode: "options-unavailable" } (never partial 200)
//   — IntegrationId read from IConfigSource.Current, never written by GET
// Jellyfin impl: Api\JellyfinOptionsCatalog.cs (leaves moved out of the controller, UserInfoProbe unchanged)
// Plex impl:     PlexHost\Config\PlexOptionsCatalog.cs (§3.6)

// Core\Api\UiAssets.cs — RoutePrefix ("CodieCompanion/ui") + ContentTypes whitelist (one test-pinned copy)
```
`CodieApiController` and the Plex routes become pure translators: `ApiResult → StatusCode(...)` with **no behavior of their own**, so `ControllerContractTests` keeps pinning the contract through the thin controller.

### 3.5 Route table (Plex exposes IDENTICAL shapes) + security + JSON rules

| Method + path | Served by | Semantics (§0b/§11 contract — unchanged) |
|---|---|---|
| `GET /CodieCompanion/Status` | CompanionActions | full object, never errCode; on throw → 500 JSON `{error}` |
| `POST /CodieCompanion/Discover` | CompanionActions | always 500 `{error}` (manual-only v1) |
| `POST /CodieCompanion/Pair/Begin` · `/Pair/Confirm` | CompanionActions | 200 `{ok}` \| 200 `{errCode}` |
| `POST /CodieCompanion/Pair/Cancel` | CompanionActions | 200 `{ok}` |
| `POST /CodieCompanion/Unpair` | CompanionActions | 200 `{ok}` only after device cleanup; else non-2xx `{errCode}` (never claim unpaired with catalog alive) |
| `POST /CodieCompanion/TestReaction` | CompanionActions | 200 `{ok}` \| non-2xx `{errKind}`; result lands in Status.lastTest |
| `GET /CodieCompanion/Options` | OptionsService + IOptionsCatalog | 200 lists \| 500 `{errCode:"options-unavailable"}` |
| `GET /CodieCompanion/ui/{name}` | host assets controller | exact filename whitelist, content-type map = Core `UiAssets.ContentTypes` |
| `GET /CodieCompanion/Config?id={guid}` | **Plex only** | 200 CodieSettings JSON (PascalCase) \| 500 JSON `{error}` while load-failed |
| `POST /CodieCompanion/Config?id={guid}` | **Plex only** | full replace of the `codie` envelope section → 200 `{ok:true}` \| 500 JSON `{error}`; fires `Changed` |
| Jellyfin production config | Jellyfin's own `/Plugins/Configuration/{guid}` via the real `ApiClient` — the plugin does NOT gain a Config route; on Jellyfin, `/CodieCompanion/Config` exists only inside the mock (`?dev=1`) | |

**The missing route, pinned (Piece D):** the Plex page's `window.ApiClient` (defined by the host's HTML wrapper, BEFORE `app.js` runs) implements `accessToken()` → `null`, `getPluginConfiguration(id)` → `GET /CodieCompanion/Config?id={id}`, `updatePluginConfiguration(id,cfg)` → `POST …?id={id}` (reject on non-2xx, mirroring mock.js:356-374). The id travels as a **query parameter** — pathname stays exactly `/CodieCompanion/Config` so the mock's `handle()` (keyed on pathname, mock.js:329) still matches when `?dev=1`. The host treats the id as **opaque**: validates GUID *format* only, never compares to a local constant — this is deliberate, so no 6th GUID copy exists (shared projects carry no PluginGuid; PlexHost doesn't either). `app.js`'s `PLUGIN_ID` never changes.

**Page composition (Piece E):** the Plex host serves its OWN wrapper HTML (built at request time from embedded `config-ui/index.html` body markup — the `BodyMarker`/`ScriptMarker` logic of `GenerateConfigPageTask`, ported to C# in `PlexHost\Api\PlexConfigPage.cs`). `config-ui/*` files are embedded read-only, never modified. Pinned script order: inline `window.ApiClient` definition → `strings.js` → `mock.js` → `app.js` → `dev-preview.js`. Because the wrapper defines `window.ApiClient` first, mock.js:375 (`if (!window.ApiClient)`) never overrides it — config calls still route through mock's fetch interception in dev, exactly like the Jellyfin harness. Inline script in our own page is allowed (the jellyfin-web `${...}` translation constraint is Jellyfin-only).

**JSON casing (one `JsonSerializerOptions` for the whole Plex host):** `PropertyNamingPolicy = null, PropertyNameCaseInsensitive = false`.
- CodieCompanion DTOs: wire names come from their explicit `[JsonPropertyName]` (camelCase) — attributes override the null policy, same bytes as Jellyfin.
- Config route: PascalCase + case-sensitive, matching Jellyfin's plugin-config serialization (app.js reads `cfg.DeviceBaseUrl`).
- **Every non-2xx body from every route is JSON** — no problem-details, no HTML, no empty bodies (app.js awaits `r.json()` unguarded). Do not register an exception handler that emits anything else.

**Security binding (all routes, including pairing + token-bearing config):**
1. Kestrel binds `127.0.0.1` only (default port **5678**, overridable as `plex.httpPort` in config.json). No LAN interface.
2. Host-header check: `Host` must be `127.0.0.1[:port]` or `localhost[:port]` (ordinal-ignore-case) else 403 JSON — blocks DNS rebinding.
3. Origin check: if an `Origin` header is present it must be `http://127.0.0.1[:port]` or `http://localhost[:port]` else 403 JSON — a Host check alone does not stop CSRF (a cross-site form POST *does* carry `Host: 127.0.0.1`). No CORS headers are ever emitted.
4. No session token: loopback + Host + Origin are the auth (owner decision; route set = everything).

### 3.6 Plex observer (Piece B)

**Structure — two classes, so tests never touch a socket:**
- `PlexHost\Playback\PlexSessionClient.cs` — `IPlexSessionClient { Task<PollResult> PollAsync(ct) }`; HTTP GET `{plex}:32400/status/sessions` with `X-Plex-Token`, `HttpClient.Timeout` **strictly less than** the poll interval (default interval **1500 ms**, timeout **1000 ms** — the loop can never serialize behind a hung request). `PollResult = Success(IReadOnlyList<PlexSessionDto>) | TransportFailure`. DTOs pin every field with `[JsonPropertyName]` (Plex mixes camelCase leaves with PascalCase `Session`/`Player`/`Media`/`Part`/`Stream` objects — no naming-policy guessing; golden payload fixtures, §6.3).
- `PlexHost\Playback\PlexSessionTracker.cs` — **pure state machine**: `Ingest(PollResult, now) → IReadOnlyList<CoordinatorCommand>` (Start / Progress / Stop). Holds per-session identity, phase, position estimator, missing-poll counters. Deterministic; the hosted loop (`PlexPollingObserver : IHostedService`) only does HTTP + delay + dispatch. Injected `IClock` (Core's seam).

**Identity table:**

| Rank | Source | Meaning |
|---|---|---|
| 1 (primary) | `Session.id` | Plex playback-session id — the track key |
| 2 | `sessionKey` (payload field, if present) | fallback when `Session.id` absent |
| 3 | `Player.uuid + "|" + ratingKey` | last resort; per-item so an episode change forces stop+start |

`session.key`/`ratingKey` is **item identity, never track identity** — it changes on auto-next and is used only for change detection.

**Auto-next (both branches pinned, tested with mocked payloads):**
- Same track identity + changed `ratingKey` → **track refresh**: second `OnPlaybackStart` with the same `sessionId` (coordinator's existing same-session item-change path refreshes `ItemInfo`/`ItemType`/`LibraryIds`/`Source`).
- Track identity gone/new → debounced `OnPlaybackStop(old)` + immediate `OnPlaybackStart(new)` → the registry's 15 s same-series hold carries the log across (F4), executor WS stays open (WAVE3 §2e).
- Which branch live Plex actually takes is acceptance-check **#2**; both are implemented and pinned regardless.

**State table:**

| Plex `state` | Mapping |
|---|---|
| `playing` | `OnPlaybackProgress(id, estPos, isPaused:false)` |
| `paused` | `OnPlaybackProgress(id, observedPos, isPaused:true)` — estimator freezes at observed |
| `buffering` | **position-only update with the LAST non-buffering phase — never flips phase** (a transcode blip must not clear the F19 feed via a fake pause). First-ever sight in `buffering` → start as playing |
| other (`stopping`, `error`, …) | position-only, last phase; actual termination comes from disappearance |
| session absent | missing-counter += 1 on each *successful* poll; at **2 consecutive** successful misses → `OnPlaybackStop(id, lastKnownPos)`; any poll where the session is present resets the counter |
| **transport failure** (timeout/5xx) | **no state change of any kind**: counters untouched, phase kept, positions kept — a failure never reads as disappearance |

**Position estimator (viewOffset freshness — acceptance-check #1):** anchor-based, because the server reflects the *client's* report cadence (often slower than our poll):
- Keep `anchor = (viewOffset, firstSeenAt)` per session. While `state == playing`: `est = anchor.viewOffset + (now − anchor.at)`.
- On each successful poll: if `viewOffset` changed → new anchor at `now` (re-anchor, no error). If unchanged → anchor stays, elapsed keeps accruing.
- **Seek rule:** `|observed − (anchor.viewOffset + elapsed)| > 3 s` → re-anchor to observed silently (seek, not drift).
- `paused`/`buffering`: freeze at last observed `viewOffset`; elapsed accrues only while the previous state was `playing`.
- Positions feed `OnPlaybackProgress` every successful poll (cheap in-memory work; the coordinator's 1 s active tick is unchanged).

**Item-type map (fail-closed — decided):**

| Plex `type` | Emitted itemType |
|---|---|
| `movie` | `"Movies"` |
| `episode` | `"Episodes"` |
| anything else (`show`, `season`, `clip`, `trailer`, `photo`, `track`, …) | **dropped at the observer — the coordinator is never called** (debug log) |

Rationale: `Filter.ItemTypes` treats an empty list as match-all; Jellyfin's vocabulary is small and its defaults cover Movies/Episodes, but Plex's type zoo would make match-all react to photo slideshows and clips. Dropping unmapped types at the observer neutralizes the quirk for Plex without touching shared `Filter` semantics (which are owner-contract territory). Sign-off item §5.5.

**Options leaves (Plex `PlexOptionsCatalog`):**
- **Libraries:** `GET {plex}:32400/library/sections` → `{ id = section key EXACTLY as `sessions.librarySectionKey` is spelled (byte-match pin, acceptance-check #3), name = title }`. Any endpoint/shape doubt → leaf throws → 500 `options-unavailable` (fail-loud, never partial).
- **Users:** exactly one entry from `IOwnerAccountSource` (decision 6). `record OwnerAccount(string Id, string Name)`. The **same** source stamps `userId`/`userName` on every tracked session, so gate parity is byte-identical *by construction*; the endpoint itself is selected in a builder spike (token-carrying account endpoint) and verified live at acceptance (#3). If the account cannot be resolved → `Id = ""` → fail-closed (reactions off), never a guessed id. Home users: follow-up, not v1.
- **Languages:** host-side hardcoded two-letter ISO list (`{code, name}` array — the UI contract requires the array; three-letter codes silently fall back to English in `PromptBuilder.LanguageCap`). Display names are an §8 gap report (§5.6).

**Poll failures vs Status:** v1 surfaces nothing new — poll failures go to the host log only; the Status body stays byte-identical to Jellyfin's (no new fields, no new UI copy). Wanting UI surfacing later = §8 gap report.

### 3.7 Plex media source resolver (Piece C)

`PlexHost\Playback\PlexMediaSourceResolver.cs` — pure function (no HTTP; the payload already carries everything): `Resolve(PlexSessionDto session, TimeSpan position) → MediaSourceRef?`. The shared side needs **no resolver interface at all** anymore (the coordinator takes `MediaSourceRef?` directly).

- **Part selection:** if one `Part` → it. Multiple parts (stacked files) → the part whose cumulative duration window contains `viewOffset`; undeterminable → first part. `Path = Part.file` — then `File.Exists` once, at resolve time (start only): missing/unreadable → **`null` source → FrameUnavailable → silence** (decision 4; same-machine path premise, acceptance-check #5).
- **Container:** `Part.container ?? Media.container`. **Duration:** `Media.duration ?? Part.duration` (ms → `TimeSpan`), else `Zero`.
- **(a) External subtitle sidecars — pinned derivation:** Plex gives `Stream.key`/URL, not a filesystem path. Derive from `Part.file`:
  1. `dir = dirname(Part.file)`, `base = filename without extension`.
  2. Candidates = files in `dir` whose name starts with `base + "."` and whose extension ∈ `{.srt, .ass, .ssa, .vtt, .sub}`.
  3. Language match: a dot-delimited filename segment equals (ordinal-ignore-case) `Stream.language` or `Stream.languageTag`/`languageCode` (e.g. `eng` or `en`).
  4. **Exactly one match → `Path`** (`IsExternal = true`, `EmbeddedStreamIndex = null`). Zero or ambiguous → **the stream is omitted** (debug log once per source).
  5. No HTTP fetch of `Stream.key` in v1 — the omission case is the **documented parity break**: sidecars must sit next to the video with Plex's usual `<base>.<lang>.<ext>` naming (sign-off §5.8; hit-rate acceptance-check #4).
- **(b) Embedded streams — index contract:** `SubtitleStreamRef.EmbeddedStreamIndex` must rank embedded subtitle streams exactly the way ffmpeg enumerates the container, because `SubtitleWindowProvider.SubtitleOrdinal` (Capture, `SubtitleWindowProvider.cs:393`) counts `other < global` over the *unfiltered* embedded list — completeness and relative order are what matter, not the absolute number.
  - **Primary:** enumerate `Part.Stream[]` in payload order; for each embedded subtitle stream (`streamType == 3`, not external) set `EmbeddedStreamIndex =` its index in that list. This is correct iff Plex lists streams in container order — **verified against ffprobe on a known file at acceptance (#4b)**.
  - **Absent-index fallback:** if a stream has no usable position or the list order is untrusted → **omit all embedded subtitle streams** (reactions become frame-only; `recall_dialog` returns empty for that source). Never assign guessed indexes — a wrong ordinal maps `-map 0:s:N` onto the *wrong language*, which is worse than no subtitle context. Documented parity break.
- `MediaSourceRef.SubtitleStreams` stays **unfiltered** (STRUCTURE §3.2 contract): externals with paths + embedded with indexes, exactly the shape Capture already consumes.

### 3.8 Plex config persistence (Piece E)

`PlexHost\Config\JsonFileConfigSource.cs` implements `IConfigSource`:

- **File:** `<dataDir>/config.json`, envelope format — the `codie` section IS the shared `CodieSettings` schema, the `plex` section is host-only:
  ```json
  { "codie": { …PluginConfiguration schema, byte-compatible keys… },
    "plex":  { "baseUrl": "http://…:32400", "token": "…",
               "httpPort": 5678, "pollIntervalMs": 1500 } }
  ```
  The Config route reads/writes **only `codie`** — a UI full-replace POST (mock.js:314 models Jellyfin's full-replace) can never wipe the Plex token or host settings. Device credentials (`LocalSecret`/`UserId`/`LocalSessionId`) live in `codie`, inside the schema, exactly like today.
- **Atomic write (mandatory):** serialize envelope → write `config.json.tmp` in the same directory → `File.Replace`/atomic move over `config.json`. Never truncate-in-place. A crash mid-save leaves the old file intact.
- **Load-failure story (the pairing-wipe rule):** unreadable/corrupt JSON at load → `LoadFailed = true`, `Current` returns an in-memory default (coordinator runs fail-closed: no device URL → unpaired → silent) and **Save is REFUSED while failed** (throws) — nothing may overwrite a corrupt file that still holds pairing credentials the device remembers.
  - `GET /CodieCompanion/Config` → **500 JSON** while failed → app.js catch → `cfg.load-failed` bar, Save disabled (the existing path, app.js:1575-1587). **Never** silently reset to defaults and re-save. Recovery = operator fixes/deletes `config.json` (documented).
  - `POST` while failed → 500 as well (defense in depth; the UI can't reach it anyway).
- **Changed semantics:** `Save` fires `Changed` after a successful replace → `ConfigCadencePolicy` rebinds on the next tick (WAVE3 §2f preserved on the Plex host without Jellyfin's event).
- **Data dir seam (get this right — the AGENTS "two folders" mystery):** exactly ONE data directory, never written next to the exe:
  - Windows: `%LOCALAPPDATA%\CodieTV\` — Linux: `$XDG_DATA_HOME/CodieTV` or `~/.local/share/CodieTV`.
  - Contents: `config.json`, `subtitle-cache\` (the Registrator-equivalent resolution: `CacheDirOverride` if set, else `<dataDir>/subtitle-cache` — same rule as `Registrator.cs:100-104`).
  - Injected into `JsonFileConfigSource` and the `SubtitleWindowProvider` factory via ctor (tests pass a temp dir). No second mystery folder exists by construction.

---

## 4. Requirement mapping (STRUCTURE.md F-numbers)

| F | What it asks | Served by | Status |
|---|---|---|---|
| F1 | frame + subtitle context while watching | B (poller start), C (source), shared Capture | served as-is |
| F2 | in-character comments | shared core | served as-is |
| F3 | watch-together conversation | shared core + F5 tools | served as-is |
| F4 | rolling watch-log, 15 s series hold | shared registry; B's stop/start paths pin it | served as-is |
| F5 | recall tools over executor WS | shared `ToolIntegrationHost` (moves intact) | served as-is |
| F6 | memory cards at start/stop | shared `MemoryCardService` via `SessionStateSignal` | served as-is; cross-process note §5.3 |
| F7 | user controls via the config page | D (routes), E (config), page serving | **wording sign-off §5.2** ("via the Jellyfin Dashboard plugin config page") |
| F8 | retention defaults, no memory pollution | shared config schema | served as-is |
| F9 | ambient never hijacks the device | shared `TurnLock` | served as-is; cross-process note §5.3 |
| F10 | filters apply to subtitle text | shared + C subtitle streams | served as-is (sidecar/index parity breaks §5.7) |
| F11 | pairing from the config page, credentials persist | D Pair routes, E persistence | served as-is (config page = host page on Plex) |
| F12–F14 | signing, idempotent turns, capability gate | Codie.Code27 + shared services | served as-is |
| F15 | pause/seek/stop handling + FIFO lock | B state table + debounce + estimator | served as-is |
| F16 | TestReaction diagnostic | D + prompt injection (decision 7) | served as-is |
| F17 | anti-repetition machinery | shared Reactions | served as-is |
| F18 | firmware floor hard gate | shared pairing service | served as-is |
| F19 | conversation-context feed, clear on pause/stop | shared; B's buffering rule protects it | served as-is |
| F20 | unpair/startup cleanup | D Unpair + shared startup reconcile | **sign-off §5.3** — no uninstall hook exists on a console host |
| F21 | explicitly out of v1 | unchanged | n/a |

**No behavior change to any F is proposed by pieces A–E.** New F-numbers (if the owner wants Plex in the canonical requirements) are proposed in §5.1 — listed, not edited.

---

## 5. Open items / owner sign-off needed

*(Nothing in this section was written into `STRUCTURE.md` or `docs/WAVE3-SPEC.md` without owner ratification.)*

> **Resolution pass 2026-12-21:** items 1, 2, 3, 4, 5, 6(a), 6(b) and 8 are RESOLVED by the owner —
> F22 added to STRUCTURE.md; F7 reworded to "the plugin config page"; F20 Plex uninstall limitation
> applied; cross-process limitation home = PLATFORM-NOTES §15; item-type fail-closed drop approved;
> language display names = English (list is builder work); poll-failure surfacing = log-only v1;
> both subtitle parity breaks ratified as documented. Items 6(c) and 7 remain open.
> Per-item statuses below and §4's F7/F20 cells close at the post-SHIP docs sync.

**Owner sign-offs:**
1. **Proposed F22 (new F-number — owner decides whether Plex belongs in canonical requirements).** Draft: *"F22 — CodieTV for Plex: a standalone host for Plex Media Server provides the same watch→react experience (F1–F20) over a polled `/status/sessions` playback source; config, pairing, gates, schedule, TestReaction, recall tools, memory cards, context feed and tool integrations are served by the same shared core. Host-specific differences are documented limitations."* Alternative accepted: no new F, owner confirms F1–F20 are host-agnostic by intent.
2. **F7 wording:** "all via the Jellyfin Dashboard plugin config page" → needs errata to cover a host config page (the Plex host serves the identical config-ui page outside Jellyfin). F11's "performed from the config page" reads fine as-is but should be confirmed under the same pass.
3. **F20 wording + limitation:** "the same cleanup is documented and run on uninstall" — the Plex host has no uninstall hook (deleting the folder does nothing device-side). Proposed limitation text: *"On the Plex host there is no uninstall hook; use Unpair for device-side cleanup (tool catalog + managed memory cards). Startup catalog reconcile covers drift; deleting the host folder without unpairing leaves the catalog on the device until the next paired host reconciles it."*
4. **Cross-process limitation (locked decision 5 — placement is the sign-off):** one process per host; the owner watches one server at a time. The limitation section must name **all three** cross-process state surfaces, not just chat turns: (a) `TurnLock` is per-process — two hosts = interleaved device turns; (b) `ToolIntegrationHost` cycle-ownership — a second process's executor cycle can evict the first's; (c) `MemoryCardService` writes are per-process state. Owner picks the home: new STRUCTURE limitation line, `PLATFORM-NOTES`, or this document only.
5. **Plex item-type fail-closed drop** (§3.6): unknown Plex types are never emitted; the empty-`ItemTypes`-matches-all quirk is thereby neutralized on Plex (Movies/Episodes only). Approve or request full type-vocabulary parity (which would require shared `Filter` changes — contract territory).
6. **§8 copy gap reports discovered:**
   - **(a) Plex Options language list display names** — the two-letter code list needs `{code, name}` pairs; the `name` strings are rendered UI copy. Owner must ratify the source (English names vs endonyms) before they ship.
   - **(b) Poll-failure surfacing** — v1 has none (host log only, Status byte-identical). If the owner wants a Status field/UI line for "Plex unreachable", that is new copy → gap report.
   - **(c) Any Plex-host console/README text** beyond decision 7's ratified prompt — builders list candidates in the gap report; nothing invented.
7. **Pre-existing pending, unchanged:** WAVE3-SPEC §2g empty=`NONE` wording sign-off (behavior already ratified; applies to Plex identically); §2g multi-library **any-of** wording ratification (implemented, wording silent).
8. **External-subtitle parity break** (§3.7a): sidecars not matching `<base>.<lang>.<ext>` next to the video are omitted (frame-only reactions, empty `recall_dialog` for that source); embedded-index fallback omits embedded streams (§3.7b). Ratify as documented parity breaks or schedule a `Stream.key` fetch as v1.1.

**Acceptance checks against the live server (not sign-offs — builder checklist):**
1. **viewOffset freshness** — capture a real `/status/sessions` trace while watching: confirm client report cadence vs our poll; validate the anchor estimator's drift bound (acceptance-check #1 from the spec).
2. **Auto-next session identity** — confirm whether `Session.id` persists across an episode transition (branch taken in §3.6). Both branches are pinned in tests either way.
3. **Id-space parity** — `GET /library/sections` key byte-matches `sessions.librarySectionKey`; the owner-account endpoint answers with the token and its id is stable; a non-admin token's `/status/sessions` shows only its own sessions (decision 6 premise); `Options.users[0].id` byte-matches the observer's stamped `userId`.
4. **Subtitle contracts** — (a) external sidecar naming hit-rate on real media against the §3.7a pattern; (b) `Part.Stream[]` order equals ffprobe container order on a known file (validates the primary embedded-index rule).
5. **Same-machine premise** — `Part.file` readable by the host process for direct-play media; a transcode/remote session with no readable path goes silent (decision 4) rather than erroring.

---

## 6. Test plan sketch

### 6.1 Existing tests — mechanical updates only (no behavior change)

| File | Change |
|---|---|
| `TestWorld.cs` | `StartSession`/`StartSessionInLibraries` build `MediaItemInfo` + `itemType` instead of passing `BaseItem` (helper maps `Movie` → `{Title, Year}` + `"Movies"`); `FakeResolver` is re-wired: injected into `PlaybackObserver` (new ctor param), not the coordinator; `FakeConfigSource` retyped to `CodieSettings`; coordinator construction gains `diagnosticPrompt` (Jellyfin string) |
| `WatchCoordinatorTests.cs` | via TestWorld helpers — direct call sites unchanged otherwise (only `TestWorld.cs:448` calls `OnPlaybackStart` today) |
| `PlaybackObserverTests.cs`, `EnabledIdGateTests.cs` | observer ctor + resolver injection; FIX-1011 real-tree pins stay at this layer (re-pointed, not weakened) |
| `ControllerContractTests.cs` | controller now delegates to `CompanionActions` — `ControllerWorld` constructs the shared service; DTO namespaces update; all route/status assertions stay as-is |
| `PluginConfigSourceTests.cs` | wrapper split; **+ byte-compat pins** (§6.2) |
| `OptionsAndFilterTests.cs` | `PluginConfiguration` → `CodieSettings` retyping |
| `RegistratorTests.cs` | new registrations: `IOptionsCatalog`, `CompanionActions`, prompt arg |
| `StatusProjectionTests.cs`, `Q18ConversionTests.cs`, `TestReactionTests.cs` | namespace/using updates; TestReaction pins keep passing because TestWorld passes the Jellyfin prompt |
| `DevicePairingServiceTests.cs`, `MemoryCardServiceTests.cs`, `ToolHandlersTests.cs`, `ToolIntegrationHostTests.cs`, `TurnLockGateTests.cs`, `SessionStateSignalTests.cs`, `WatchLogRegistryTests.cs`, `RuntimeStatusPublisherTests.cs`, `ClockSkewInferenceTests.cs` | namespace/using updates only (files moved, logic untouched) |
| `SpikeContractTests.cs` | unchanged pins + **new pin:** neither `Codie.Companion.Core.csproj` nor `Codie.Companion.PlexHost.csproj` (nor any file under `src\Codie.Companion.Core` / `src\Codie.Companion.PlexHost`) contains the GUID string |
| `GeneratedConfigPageTests.cs`, `CodieUiAssetEndpointTests.cs` | `CodieUiAssets.RoutePrefix/ContentTypes` → `UiAssets.…` (2 lines each) |
| `JellyfinMediaSourceResolverTests.cs`, `UserInfoProbeTests.cs`, `UserTypeDriftGuardTests.cs`, `RegistratorTests.cs` embed/GUID checks | unchanged |

Baseline rule: **608/608 green after this wave's mechanical updates**; `dotnet format --verify-no-changes` exit 0.

### 6.2 New Core pins (added to the existing test project)

- **Config byte-compat:** golden JSON + golden XML fixtures captured from the **pre-refactor** build (populated sample incl. schedule `from`/`to`, credentials, arrays). Post-refactor: wrapper serializes byte-identical under Jellyfin's serializer options (naming policy null, case-sensitive), deserializes back, and `XmlSerializer` round-trips the fixture (root element still `PluginConfiguration`).
- **`CompanionActions` status mapping:** the §0b table (200-errCode vs non-2xx-errKind, 499/502/500 paths) — assert at service level so the Plex routes inherit pins for free.
- **`OptionsService` fail-loud:** any `IOptionsCatalog` leaf throwing ⇒ 500 `options-unavailable`, never a partial 200 (if not already covered by `OptionsAndFilterTests`).
- **Coordinator signature pins:** same-session refresh (second start updates `ItemType`/`LibraryIds`/`Source`), gate-fail start ⇒ full stop, `source == null` ⇒ session tracked and reaction path skips (FrameUnavailable), resolver-throw ⇒ null source not dropped session.

### 6.3 New `tests\Codie.Companion.PlexHost.Tests` — HERMETIC (explicit requirement)

No sockets, no DNS, no plex.tv, no real Plex server. HTTP via canned `HttpMessageHandler` (same pattern as `TestWorld.CannedDeviceHandler`); payloads from golden fixture JSON; config tests use temp dirs; route tests invoke handlers directly or via in-memory `TestServer` (no listener). Laurie reviews for any test that could open a socket.

| New test file | Pins |
|---|---|
| `PlexStateTableTests.cs` | §3.6 state table: playing/paused/buffering/other mappings; buffering never flips phase (F15 feed-clear regression); first-sight buffering starts |
| `PlexDebounceTests.cs` | 2 *successful* zero-session polls ⇒ stop; 1 miss ⇒ no stop; **transport failure at every point ⇒ no stop, no counter move, positions kept** |
| `PlexPositionTests.cs` | anchor estimator: advance while playing, freeze on pause, re-anchor on viewOffset change, seek tolerance (>3 s) re-anchors silently, no accrual during buffering |
| `PlexSessionIdentityTests.cs` | rank order `Session.id` → `sessionKey` → `Player.uuid|ratingKey`; auto-next same-identity ⇒ refresh, identity change ⇒ debounced stop+start (series-hold path) — mocked payloads for both branches |
| `PlexItemTypeMapTests.cs` | movie→Movies, episode→Episodes, all other types dropped before the coordinator; empty-`ItemTypes` can never see an unmapped type |
| `PlexOptionsTests.cs` | library id byte-match against a session fixture; owner-only single user with id parity to the observer's stamped `userId`; two-letter-only languages; leaf failure ⇒ `options-unavailable` |
| `PlexMediaSourceResolverTests.cs` | Part selection (single/multi-part/viewOffset window); missing file ⇒ null source (silence); sidecar derivation: hit, zero-match omission, ambiguous omission, language-segment matching; embedded index = payload order ⇒ correct `SubtitleOrdinal`; absent-index ⇒ omit |
| `PlexConfigStoreTests.cs` | atomic write (kill between tmp and replace leaves old file — simulate by asserting replace semantics); corrupt JSON ⇒ `LoadFailed`, GET 500, **Save refused, no re-save/defaults wipe**; `Changed` fires after successful save; envelope: codie full-replace never touches `plex` section |
| `PlexRouteContractTests.cs` | identical route shapes + §0b status table (mirrors `ControllerContractTests`); JSON casing (camelCase DTOs, PascalCase config, case-sensitive); every non-2xx is JSON; Host/Origin rejection (403 JSON); no CORS headers |
| `PlexPageTests.cs` | wrapper script order (inline ApiClient → strings → mock → app → dev-preview); `window.ApiClient` defined before `app.js`; ApiClient methods target `GET/POST /CodieCompanion/Config?id=…` (pathname exact, mock-compatible); `config-ui/*` resources byte-identical to source files |
| `PlexPromptTests.cs` | text-only TestReaction sends the decision-7 string (canned device handler asserts the body) |

### 6.4 Gate rules

`pack.ps1` runs `dotnet build` + `dotnet test` on `Codie.Companion.sln` — both artifacts are gated by one solution, so a red Plex test leaves no zip of *either* artifact (§7). `dotnet format --verify-no-changes` remains a gate. Temp suites in `%TEMP%\opencode\` are not part of this plan.

---

## 7. Packaging & release gate (`pack.ps1` edits — spec'd)

**1. Shared DLL in the plugin payload (fail-closed five→six entry contract, lines 34-40):**
```powershell
$payload = @(
    'Jellyfin.Plugin.CodieCompanion.dll',
    'Codie.Companion.Core.dll',          # NEW — shared extraction output
    'Codie.Code27.dll',
    'Codie.Companion.Capture.dll',
    'Codie.Companion.Reactions.dll',
    'meta.json'
)
```
Also update: the header comment's entry list (lines 14-23, "exactly the five entries" → six, add `CodieCompanion\Codie.Companion.Core.dll`) and the layout-mismatch message (line 101, "expected 5 entries" → six). Staging source is unchanged (`Core.dll` lands in the plugin's `bin\Debug\net8.0` via `ProjectReference`; the existing "missing build output" check covers it). meta.json GUID check unchanged.

**2. New Plex publish stages (decision 8 — framework-dependent, win-x64 + linux-x64):**
- Gate 0 additionally deletes stale `dist\CodieTV-PlexHost-*.zip` (nothing stale survives a failed pack).
- After Gate 2 (build + test): for each RID in `win-x64`, `linux-x64`:
  `dotnet publish src\Codie.Companion.PlexHost\Codie.Companion.PlexHost.csproj -c Debug -r <rid> --self-contained false -o <staging>` (Debug, consistent with the plugin's existing staging);
  verify staging contains `Codie.Companion.PlexHost.exe` (win) / extensionless `Codie.Companion.PlexHost` apphost (linux) **and** `Codie.Companion.Core.dll` — missing ⇒ Fail;
  zip to `dist\CodieTV-PlexHost-<version>-<rid>.zip` with a single root folder `CodieTV-PlexHost-<rid>\`.
- **Ordering keeps fail-closed:** all publishing/staging happens *before* any zip is written; any failure ⇒ remove ALL zips (plugin + both Plex zips). Verification of both Plex zips (entry presence) runs before the final OK line, same as today's plugin verify.
- `<version>` reuses the plugin csproj `AssemblyVersion` already parsed at line 49 — one version source for all three artifacts.

**3. Solution & project rules:**
- `Codie.Companion.sln` gains `src\Codie.Companion.Core`, `src\Codie.Companion.PlexHost`, `tests\Codie.Companion.PlexHost.Tests` (src/tests solution folders) — that is what makes "one solution gates both artifacts" true.
- `build.yaml` untouched; plugin GUID untouched; **`Codie.Companion.Core` and `Codie.Companion.PlexHost` carry no `PluginGuid`/GUID copy** (SpikeContractTests pin, §6.1).
- **Device credentials + Plex token live only in the host config file** (`config.json`), never the repo, never a test fixture (fixtures use fake values).
- The Plex host requires the .NET 8 ASP.NET Core runtime (framework-dependent) — run manually, no auto-start/tray (decision 8; tray = separate roadmap item). Run docs are docs, not UI copy.
- No new user-facing copy anywhere in this wave without an §8 gap report (§5.6 lists the ones already found).
