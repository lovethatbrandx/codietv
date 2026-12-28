# Jellyfin 10.10 platform notes — verified against `release-10.10.z` source

Resolves STRUCTURE.md §4 (integration points to verify before writing glue). Every claim below
was read from the actual `jellyfin/jellyfin` branch `release-10.10.z` source, not memory.
Raw paths cited so Wave 3 can re-verify cheaply. **Exception:** §12–§14 (added at the FIX-1011
docs sync and the 2026-11-29 library-gate capture fix) extend past 10.10 into 10.11.x and are
sourced inline (Jellyfin EF-core refactor jellyfin#15368, live 10.11.8 hardware, and Jellyfin
`LibraryManager`/`LinkedChildEntity` source). **§15** (added for the CodieTV-for-Plex wave) is the
owner-placed cross-process limitation note — it is a product limitation, not a Jellyfin fact.

## 1. Plugin identity & manifest

- GUID comes from an assembly-level `GuidAttribute`; `BasePlugin<T>` ctor reads it via
  `assembly.GetCustomAttributes(typeof(GuidAttribute))` and `SetId(new Guid(value))`.
  → `[assembly: Guid("...")]` in the plugin project; no hand-maintained id field.
- `Version` = `AssemblyName.Version` (also from assembly attrs).
- Plugin data folder: `PluginsPath/<assembly-name>` (or `<assembly-name>_<version>` fallback) —
  `BasePlugin.DataFolderPath`. Natural home for the subtitle extraction cache.
- `build.yaml` + `Directory.Build.props` already scaffolded in Wave 1 — verify the template's
  `Jellyfin.Plugin.Build` targets generate `meta.json` from these (still open; one build to check).

## 2. Configuration page

- Interface: `MediaBrowser.Model.Plugins.IHasWebPages.GetPages()` → `PluginPageInfo { Name,
  DisplayName, EmbeddedResourcePath, EnableInMainMenu, MenuSection, MenuIcon }`.
- Embedded resource path convention: `{AssemblyNamespace}.{Something}.html` — match whatever the
  csproj `EmbeddedResource` logical name resolves to; config-ui's `index.html` lands as-is.
- Config persistence (`MediaBrowser.Common.Plugins.BasePluginOfT`):
  - `ConfigurationFilePath` = `PluginConfigurationsPath / <AssemblyFileName>.xml` (override via
    `virtual ConfigurationFileName`).
  - Save path: `UpdateConfiguration(BasePluginConfiguration)` → casts, serializes to file, then
    fires **`ConfigurationChanged`** event (`EventHandler<BasePluginConfiguration>`).
  - **STRUCTURE.md said `OnConfigurationUpdated` — wrong name. The event is `ConfigurationChanged`.**
  - Save is locked (`_configurationSaveLock`); reads lazy-locked. Config XML contains the
    `local_secret` → file perms are host-admin territory (accepted risk Q11 stands; note the
    `PluginConfigurationsPath` location in docs).

## 3. DI registration

- `MediaBrowser.Controller.Plugins.IPluginServiceRegistrator`:
  `void RegisterServices(IServiceCollection serviceCollection, IServerApplicationHost applicationHost)`.
- **Requires a parameterless constructor** (explicit remark on the interface). No ctor injection
  of Jellyfin services into the registrator itself.
- `IHostedService` is the sanctioned way to run background loops (WatchCoordinator, executor WS,
  context feed). Template notes: the main plugin class **cannot** also be an `IHostedService` —
  separate classes, registered via the registrator.

## 4. Playback lifecycle events

From `MediaBrowser.Controller/Session/ISessionManager`:

| Event | Args |
|---|---|
| `PlaybackStart` | `EventHandler<PlaybackProgressEventArgs>` |
| `PlaybackProgress` | `EventHandler<PlaybackProgressEventArgs>` |
| `PlaybackStopped` | `EventHandler<PlaybackStopEventArgs>` |

- `PlaybackProgressEventArgs` (`MediaBrowser.Controller/Library`): `PlaybackPositionTicks` (long?),
  `Item` (BaseItem), `MediaInfo`, **`MediaSourceId`**, **`IsPaused`**, `IsAutomated`, `DeviceId`,
  `DeviceName`, `ClientName`, `PlaySessionId`, `Session` (SessionInfo), `Users`.
- `PlaybackStopEventArgs` extends it with `PlayedToCompletion`.
- `SessionInfo.UserId` available on `Session` → per-user filtering (F5) reads from here.
- `MediaSourceId` present → resolve `MediaSourceRef` by playback's source id (multi-version /
  ISO / BDMV handling per Q-fix).
- `IsPaused` present on progress args → pause/resume without needing a separate playstate
  subscription; **still verify empirically** how often `PlaybackProgress` fires while paused
  (may be client-driven; WatchCoordinator should not depend on progress ticks while paused —
  cadence suspends on the `IsPaused` flag, resume is event-driven).
- **Still runtime-verify**: event cadence between ticks (STRUCTURE §4.4 note stands — one
  instrumented session will settle it).

## 5. Subtitle streams

`MediaBrowser.Model.Entities.MediaStream` — subtitle enumeration via
`MediaSourceInfo.MediaStreams` (filter `Type == MediaStreamType.Subtitle`):

- Selection fields: `Codec`, `Language`, `Index`, `IsDefault`, `IsForced`, `IsExternal`,
  `Path`, `SupportsExternalStream`, `DeliveryMethod`.
- **Jellyfin already ships the text-vs-bitmap predicates we need** — use, don't reimplement:
  - `IsTextSubtitleStream` (uses `IsTextFormat(Codec)` — note the microdvd exception)
  - `IsPgsSubtitleStream` / `IsPgsFormat`
  - `IsExtractableSubtitleStream` = text **or** PGS (ffmpeg-extractable)
- Our policy: text streams → parse (external `Path` directly; embedded via ffmpeg extraction);
  PGS/VobSub → skip (no OCR in v1). Aligns with the predicates; bitmap decision = `Type==Subtitle
  && !IsTextSubtitleStream`.
- `ASS/SSA` cannot be converted to other formats (`SupportsSubtitleConversionTo` refuses both
  directions) — fine: we parse them in place.
- `MediaBrowser.Controller/MediaEncoding/ISubtitleEncoder` exists (path verified) — possible
  replacement for our own embedded-extraction ffmpeg call; **evaluate in Wave 3** (it may carry
  language/encoding handling Jellyfin already solved). Not yet read in depth.

## 6. ffmpeg location

- `MediaBrowser.Model.Configuration.EncodingOptions`:
  - **`EncoderAppPath`** — user-set ffmpeg path ("as set by the user via the UI")
  - **`EncoderAppPathDisplay`** — resolved path currently in use
  - **STRUCTURE.md §4.6 guessed `EncoderPath` — wrong. It's `EncoderAppPath`/`EncoderAppPathDisplay`.**
- Read via `IConfigurationManager.GetConfiguration<EncodingOptions>("encoding")`.
- `EncodingOptions.TranscodingTempPath` also exists (temp frame output location candidate).
- Containerized path substitution: still verify `PathSubstitution` handling exists in network
  config for media paths (item §4.6 partially open — the ffmpeg half is closed).

## 7. API controller (diagnostics/TestReaction endpoints) + config-page auth

- Template confirms `ControllerBase` works normally in plugins; plugin assembly is auto-discovered
  as an MVC Application Part (10.10). Routes: `[ApiController]` + attribute prefix (`/CodieCompanion/...`).
- **Auth (CORRECTED 2026-11-23 after LAURIE's review traced the chain in release-10.10.z — the
  earlier "config-page calls already carry session cookies" claim was FALSE):** Jellyfin 10.10
  authenticates **only** from `Authorization` header / `X-Emby-Token` / `X-MediaBrowser-Token` /
  `ApiKey` / `api_key` (`CustomAuthenticationHandler → AuthService → AuthorizationContext`; no
  cookie support anywhere). Config-page calls must route through `ApiClient.ajax()` or otherwise
  attach the dashboard's access token. Anonymous controllers are NOT the fix — pairing/unpair
  must never be LAN-exposed.
- **Plugin addressing (LAURIE 🔴1):** `PluginsController.GetPluginConfiguration([FromRoute] Guid
  pluginId)` binds a **Guid** — the config UI must address the plugin by its GUID
  (`CodieCompanionPlugin.cs`), never by assembly name. Config GET/PUT = `ApiClient.getPluginConfiguration/
  updatePluginConfiguration(guid)`.

## 8. Scheduled task (diagnostic trigger)

- `IScheduledTask` is listed by the template as supported → Dashboard "Run" button works for the
  TestReaction diagnostic path (diagnostics only; "look now" feature was cut — F16).

## 9. Uninstall / cleanup hook (F20)

- **`BasePlugin.OnUninstalling()` is `virtual`** — override in the plugin class to DELETE the
  device-side tool catalog + memory cards before the DLL disappears. This is the native hook the
  cleanup requirement wanted; no hack needed.

## 10. Config-change & lifecycle summary for Wave 3

- `IPluginServiceRegistrator` (parameterless) → register `IHostedService`s + singletons.
- `BasePlugin<PluginConfiguration>.ConfigurationChanged` → react to mid-session reconfiguration
  (device URL change, cadence changes) — re-read config through the plugin instance, don't cache.
- `OnUninstalling()` → device-side cleanup.
- `IHasWebPages` + `EmbeddedResourcePath` → the config-ui build.

## 11. Licensing (from jellyfin-plugin-template README)

- Jellyfin server packages are **GPLv3**; a plugin linking them **must be GPLv3 or a
  permissive license linkable against GPLv3** to be distributed. Proprietary/source-unavailable
  distribution is not permitted. Decision needed before any public release (repo is private
  today — no code change, just a release-time decision to record).

## 12. Version compatibility: Jellyfin 10.11.x (FIX-1011 — one binary spans 10.10 / 10.11.8 / 10.11.9+)

The plugin is **built against Jellyfin 10.10.0 and keeps the 10.10 ABI** (`targetAbi` unchanged).
It runs on Jellyfin 10.11.x via a contained reflection probe — **no retarget**.

| Jellyfin | `IUserManager.Users` | `User` entity namespace |
|---|---|---|
| 10.10.x (compile target) | `Users` → `IEnumerable<Jellyfin.Data.Entities.User>` | `Jellyfin.Data.Entities.User` |
| 10.11.8 | `Users` present, returns the **moved** entity (EF-Core refactor, jellyfin#15368) | `Jellyfin.Database.Implementations.Entities.User` |
| 10.11.9+ | `Users` **removed** (→ `GetUsers()` / `GetUsersIds()`) | moved (as above) |

**The failure class (why one compile-time mention is fatal).** A reference to a moved type or a
removed member breaks the **containing method at its JIT** (`TypeLoadException` /
`MissingMethodException`) — this happens at method-load time, *before the method body runs*, so a
`try/catch` inside that same method never sees it (the throw escapes to Jellyfin's
`ExceptionMiddleware` → generic "Error processing request."). This is what blanked the Options
lists (R1) and killed the reaction path (R0) on 10.11.x.

**The FIX-1011 pattern (kept for any future drifting surface):**

- **Reflection anti-corruption probe** — `src/Jellyfin.Plugin.CodieCompanion/Api/UserInfoProbe.cs`
  (`internal static`). Members are resolved **by NAME** on the runtime type (cached `PropertyInfo`/
  `MethodInfo` per type); every value travels as `object`/`string`. Nothing in the users/playback
  paths binds `Jellyfin.Data.Entities.User` or `IUserManager.get_Users`/`GetUsers` at compile time —
  pinned by an assembly-metadata guard test (`UserTypeDriftGuardTests`) that would catch any
  reintroduced compile-time bind.
- **Leaf-method JIT isolation** — `CodieApiController.GetOptions` builds each list in its own leaf
  (`BuildUsers`/`BuildLibraries`/`BuildLanguages`), each *invoked from inside* the endpoint's
  `try`: a moved-member throw happens at the **leaf's** method load and is catchable there →
  fail-loud `500 { errCode: "options-unavailable" }` (CONFIG-UI-SPEC §11). A risky inline call in
  the endpoint's own body would fail at the *endpoint's* load and escape every catch. Reusable for
  any static-token API surface.
- **Stable across 10.10→10.11 (no probe needed, grep-verified):** `string UserId` call sites and
  the `ILibraryManager` / `IMediaSourceManager` surfaces (e.g. `GetVirtualFolders()`).

**DEFERRED (owner's later wave):** the full 10.11 retarget, and the 10.10-drop / `targetAbi`
loader question — whether Jellyfin 10.11.9+ loads a `targetAbi 10.10.0.0` plugin at all. That wave
carries a live reaction-path regression. Until it lands, the probe is the compatibility story, and
"a plugin that does not load at all on 10.11.9+" is a known escalation case (not a corruption of
the user's settings).

## 13. Playlists and library resolution (verified — FIX-1011; capture wording corrected by the
library-gate capture fix, 2026-11-29)

- **Playlists are references, not parents.** Jellyfin playlist items are `LinkedChild` references
  (`LinkedChildEntity`, "Playlist to tracks"); `LibraryManager` never populates `AncestorIds` for
  those items — a playlist-reached item keeps its **own** library parent chain.
- **Consequence for the watch filter (expected behavior).** Because a playlist-reached item keeps
  its own parent chain, `ILibraryManager.GetCollectionFolders` resolves it to the media's
  **underlying library** — the capture in `PlaybackObserver.HandleStart` (the containing
  CollectionFolder ids, `folder.Id.ToString("N")`; never `GetTopParent()` — see §14) therefore
  gates on the media's library however the item was reached (playlist, search, next-up). Enabling
  a library covers its items played **via playlists**; items from disabled libraries stay filtered
  even mid-playlist. This is the owner's blessed use case ("share 4 libraries, play via playlists").
- **Id formats agree by construction (both sides pinned by `EnabledIdGateTests`).** Library ids:
  `VirtualFolderInfo.ItemId` is the folder id in **"N"** format (`LibraryManager.GetVirtualFolderInfo`,
  verified v10.10.7 → master) and the capture side formats the CollectionFolder id with
  `ToString("N")` (byte-equal to `VirtualFolderInfo.ItemId`). User ids: both producers (the Options
  list and the playback capture) run through `UserInfoProbe`'s one canonical format ("D", dashed) —
  the byte-ordinal gate can never miss on a format mismatch.
- **Blessed acceptance scenario (live, the owner's own):** enable the 4 shared libraries + your own
  user only → play an item from any enabled library **via a playlist** → Codie comments; the friend
  plays anything → Codie stays silent. Automated pins:
  `EnabledIdGateTests.PlaylistItem_InAnEnabledLibrary_ReactionAllowed` /
  `PlaylistItem_InADisabledLibrary_ReactionFiltered` + `TheFriendOnASharedServer_NeverRegistersASession`.

## 14. Library identity (permanent lesson — library-gate capture fix, 2026-11-29)

**`GetTopParent()` is null on real trees — NEVER use it for library identity.** A real Jellyfin
library is a `CollectionFolder : Folder` under the `UserRootFolder`; that chain contains no
`IsTopParent` node, so `BaseItem.GetTopParent()` returns **null for every real library item** (it
only resolves in synthetic trees). The original capture `e.Item.GetTopParent()?.Id` was therefore
null for EVERY playback session, and the strict library gate rejected all playback. Pinned by
`EnabledIdGateTests.RealLibraryShape_GetTopParentIsNull_TheChainResolvesToTheCollectionFolder`
(Jellyfin's real `GetParents`/`IsTopParent`/`GetTopParent` code driven against a real-shape tree:
the old expression is null while the chain resolves to the CollectionFolder). If a future wave
needs library identity, this section is the answer — do not re-derive it from
`GetTopParent()`/`IsTopParent`.

**The library-membership API is `ILibraryManager.GetCollectionFolders(BaseItem)`** — the ids of
the containing `CollectionFolder`s. The used signature is declared **identically in the 10.10 and
10.11 branches** (checked member-by-member for the used surface only), so the capture calls it
directly, with no reflection probe (same stability posture as `JellyfinMediaSourceResolver`'s
members). **Do not blanket-trust the interface:** `ILibraryManager` as a whole drifted
10.10→10.11 — `GetPeople`/`GetPeopleNames`/`GetItemIds` `List<T>`→`IReadOnlyList<T>`,
`GetSeasonNumberFromPath`, and the `User` namespace move (the §12 refactor family) — verify each
member before binding it directly.

**Multi-library items: the gate is ANY-OF.** An item can live in several collection folders. The
capture stores the **whole set** (`Track.LibraryIds` — refreshed on every start, including a
same-session item change), and a session passes when **any** of its collection-folder ids is picked
(`OptionSnapshot.LibraryMatches`); the per-tick recheck is any-of as well. A null/empty/unresolvable
capture degrades to **no ids** and is REJECTED (fail-closed), and a gate-rejected re-start runs the
full stop transition on the old track (no zombie session). Pinned by
`EnabledIdGateTests.MultiLibraryItem_RegistersWhenAnyOfItsLibrariesIsPicked` /
`MultiLibraryItem_RejectedWhenNoneOfItsLibrariesArePicked` /
`MultiLibraryItem_TheTickRecheckIsAnyOf_AliveWhileAnyLibraryStaysPicked` /
`SameSessionItemChange_RefreshesTheCapturedLibraries_TheTickRecheckFollowsTheNewItem` /
`SameSessionReStart_RejectedByTheGate_EndsTheOldTrack`. **WORDING NOTE:** the §2g gate wording
("react only to picked libraries" — STRUCTURE.md / docs/WAVE3-SPEC.md) is silent on multi-library
items; the implementation is any-of and the §2g sentence itself is an **OWNER RATIFICATION
PENDING** item — those two files are contracts and stay untouched until the owner rules.

## 15. Cross-process state surfaces — one companion process per CODE27 at a time (CodieTV for Plex)

**Not Jellyfin-sourced.** Owner chose this file as the home for the documented cross-process
limitation (PLEX-ARCHITECTURE §5, sign-off 4). This is a documented limitation, not a bug: no
cross-process mutex exists, and none is planned for v1.

The companion's device-side state lives in three in-process surfaces, none of which coordinate
across OS processes. All three live in the shared core (`Codie.Companion.Core`) after the Plex
extraction, but each host process holds its own instances — so running two companion hosts against
the same CODE27 at once breaks in three independent ways:

1. **`TurnLock` is per-process** — the FIFO turn lock (F9 / Q4) only serializes turns issued by
   its own process. Two hosts running at once get **interleaved device turns**; the "one turn at a
   time, ambient reactions skip while busy" guarantee stops holding.
2. **`ToolIntegrationHost` executor cycle-ownership** — the executor WebSocket is governed by the
   cycle-ownership scheme (cycleId + LiveCycle registry); **a second process's cycle can evict the
   first process's**, leaving the older host without tool service.
3. **`MemoryCardService` writes are per-process** — start/stop memory-card writes from two
   processes interleave with no cross-process ordering.

**Rule (owner-ratified): one companion process per CODE27 at a time** — the owner watches through
one server at a time (the Jellyfin plugin *or* the Plex host, never both simultaneously against
the same device).

## Corrections to send back to STRUCTURE.md

1. §4.6: `EncoderPath` → `EncoderAppPath` / `EncoderAppPathDisplay`.
2. §4.9: event name `OnConfigurationUpdated` → `ConfigurationChanged`.
3. §4.5 addendum: use Jellyfin's `IsTextSubtitleStream`/`IsExtractableSubtitleStream` predicates;
   evaluate `ISubtitleEncoder` before writing our own embedded extraction.
4. §4 addendum: `OnUninstalling()` = the F20 cleanup hook (no invention required).
5. Addendum: `IPluginServiceRegistrator` requires a parameterless ctor; hosted services must be
   separate classes from the plugin class.
