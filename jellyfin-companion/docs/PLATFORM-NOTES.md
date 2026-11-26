# Jellyfin 10.10 platform notes — verified against `release-10.10.z` source

Resolves STRUCTURE.md §4 (integration points to verify before writing glue). Every claim below
was read from the actual `jellyfin/jellyfin` branch `release-10.10.z` source, not memory.
Raw paths cited so Wave 3 can re-verify cheaply.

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

## Corrections to send back to STRUCTURE.md

1. §4.6: `EncoderPath` → `EncoderAppPath` / `EncoderAppPathDisplay`.
2. §4.9: event name `OnConfigurationUpdated` → `ConfigurationChanged`.
3. §4.5 addendum: use Jellyfin's `IsTextSubtitleStream`/`IsExtractableSubtitleStream` predicates;
   evaluate `ISubtitleEncoder` before writing our own embedded extraction.
4. §4 addendum: `OnUninstalling()` = the F20 cleanup hook (no invention required).
5. Addendum: `IPluginServiceRegistrator` requires a parameterless ctor; hosted services must be
   separate classes from the plugin class.
