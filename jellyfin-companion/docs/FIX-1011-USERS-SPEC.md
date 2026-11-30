# FIX SPEC — Jellyfin 10.11 `User`-type drift (reactions + dropdowns)

**Status:** FINAL for this wave (Gavin GO-WITH-CHANGES folded; scope EXPANDED 2026-11-26 after live
watch test revealed the reaction path is also broken). Contract for the build. This is a bug-fix wave;
the tail (review → slop → cleanup → user-test → docs-sync → pack) runs. GUID/display-name and
STRUCTURE.md contracts untouched.

**Outcome (post-ship docs-sync record, 2026-11-26):** DoD met — Big Head **SHIP**. R5 was REVISED
mid-wave (owner-ratified empty-set flip; see R5). R4's copy decision as taken: verbatim reuse of
ratified `cfg.load-failed` in the save-bar slot on both failure paths — **no new §8 strings**; the
precise "lists unavailable" follow-up string stays an open owner gap (FIX-1011-DOCS-FIRST Part 1
§1.4). Built note: `UserInfoProbe` ships **three** entry-points — `ReadIdUsername` + `EnumerateUsers`
(R1's stated two) **plus `FirstUser`** (the event-args "[0] as object" step R0 called for; degrades to
null on an unreadable user source). R1's "two capabilities" wording under-describes the built helper —
owner ratification item (flagged in the docs-sync report). Test count: baseline 567 + FIX-1011
additions (exact total = the pack.ps1 run).

## Problem (confirmed on live hardware + Jellyfin log)

The plugin is built against **Jellyfin 10.10.0**, where the user entity is `Jellyfin.Data.Entities.User`
and `IUserManager.Users` returns `IEnumerable<that>`. Jellyfin **10.11.8** (owner's server) moved the
entity to `Jellyfin.Database.Implementations.Entities.User` (EF-Core refactor, jellyfin#15368);
**10.11.9+** additionally **removed `IUserManager.Users`** (→ `GetUsers()`). The old type no longer
loads, and the old member no longer resolves. This breaks **two** call sites:

| # | Site | Runtime throw | Effect | Severity |
|---|---|---|---|---|
| **R0** | `Playback/PlaybackObserver.cs:100-102` — `Jellyfin.Data.Entities.User? user = e.Users[0]; … user.Id / user.Username` | `TypeLoadException: Could not load type 'Jellyfin.Data.Entities.User'` | HandleStart throws every playback tick → session never registers → `nowWatching` empty → **Codie NEVER reacts to playback.** Direct test messages work (they skip this code). | **CRITICAL — product core** |
| **R1** | `Api/CodieApiController.cs:215` — `_userManager.Users` → `u.Id`/`u.Username` | `MissingMethodException: IUserManager.get_Users()` | GetOptions throws at method-load → generic 500 → config UI silently shows blank libraries/users/languages | cosmetic |

Live log proof (today, 536 occurrences while watching Scrubs on Jellyfin Android TV):
`System.TypeLoadException: Could not load type 'Jellyfin.Data.Entities.User' from assembly
'Jellyfin.Data, Version=10.11.8.0'. at …PlaybackObserver.HandleStart(…)`. `Status.nowWatching` empty.

Only these two sites bind the moved `User` type / the moved `Users` member (grep-verified: everything
else is `string UserId` or stable interfaces `ILibraryManager`/`IMediaSourceManager`, which work on
10.11.8). Both need only **`Id` (→ string)** and **`Username` (→ string)**.

## Scope (owner's decisions)

1. **Probe-only. Keep the 10.10 ABI.** Do NOT retarget the build. Fix via type-agnostic (reflection)
   access at BOTH sites so one binary spans 10.10 / 10.11.8 / 10.11.9+. Defer the full 10.11 retarget
   (and the 10.10-drop / `targetAbi`-loader question) to a later wave with a live reaction regression.
2. **Fail-loud (all-or-nothing)** for the Options error (see R3). Not `200` with partial/empty lists.
3. **Priority: R0 (reactions) first**, then R1 (dropdowns). R0 is the core product; R1 is cosmetic.

## Requirements

- **R0 [backend, @gilfoyle] CRITICAL — fix the reaction path.** In `PlaybackObserver.HandleStart`
  (lines 100-102), replace the compile-time `Jellyfin.Data.Entities.User` binding and its `.Id`/
  `.Username` access with the **type-agnostic helper** (R1) so nothing in the playback path binds the
  moved type. `e.Users` is taken as `IEnumerable`/`object`, `[0]` as `object`, and `Id`/`Username` are
  read reflectively (cached `PropertyInfo`). Must not throw `TypeLoadException`/`MissingMethodException`
  on 10.11.x. This unblocks session registration → `nowWatching` populates → reactions fire. Keep the
  surrounding logic (sessionId, position, library-id capture) unchanged. **[Docs-sync correction
  2026-11-29]** The parenthetical as first written read "library-id via `GetTopParent()?.Id`, which
  works" — the "which works" claim was **false**: `GetTopParent()` is null on every real Jellyfin
  library tree (a library is a `CollectionFolder : Folder` under `UserRootFolder`; no `IsTopParent`
  in the chain), so that capture was null for every session and the strict library gate rejected all
  playback. The shipped capture is `ILibraryManager.GetCollectionFolders(item)` → the containing
  CollectionFolder ids in "N" format (library-gate capture fix, 2026-11-29; PLATFORM-NOTES §14).
- **R1 [backend, @gilfoyle] Shared type-agnostic user helper.** One contained anti-corruption helper
  (e.g. `Api/UserInfoProbe.cs`, `internal static`) serving BOTH R0 and R2 sites. Two capabilities:
  (a) read `Id`/`Username` from a user-ish `object` (property probe, cached `PropertyInfo`) — used by
  R0 (`e.Users[0]`) and R1's enumeration; (b) enumerate users from an `IUserManager` instance
  (`GetMethod("GetUsers")` → fallback `GetProperty("Users")`) — used by R2. **No compile-time ref** to
  `IUserManager.get_Users`/`GetUsers` or `Jellyfin.Data.Entities.User` members anywhere in these paths.
  Public surface takes/returns `object`/strings so the JIT never binds a moved type.
- **R2 [backend, @gilfoyle] GetOptions user list + JIT isolation + fail-loud.** `GetOptions()` calls
  three leaf methods — `BuildUsers()` (uses the helper), `BuildLibraries()` (`GetVirtualFolders()`,
  direct), `BuildLanguages()` (`GetCultures()`, direct) — each invoked from inside the `try` (JIT
  isolation = catch boundary; a `MissingMethodException`/`TypeLoadException` in a leaf throws at that
  leaf's JIT and is catchable, whereas an inline call in `GetOptions`'s body is not). No risky token in
  `GetOptions`'s own body. Fail-loud: any leaf failure ⇒ **HTTP 500 `{ "errCode":"options-unavailable" }`**
  (explicit JSON via `ActionErrorResponse.ErrCode`; Unpair §0b pattern; `errKind` stays TestReaction-only;
  no legacy `error` string; no `integrationId` in the error body). `IntegrationId` survives via the UI's
  `config.IntegrationId` fallback (`renderIntegrationId()` must run on the degraded path). Server log
  names the failing leaf.
- **R3 [frontend, @dinesh] Surface the Options failure.** When `/CodieCompanion/Options` fails (any
  reason), show ONE clear message; never silently render empty lists. Fix `boot()`'s
  `api.options().catch(() => options)` AND `refreshOptions()`'s catch (which keeps stale boot-era lists
  with no notice). **Copy: REUSE `cfg.load-failed`** ("Couldn't load the settings — refresh the page to
  try again.") in the save-bar status slot, once across both failure paths. **No invented copy** (§8);
  follow-up precise string is a gap-report (non-blocking).
- **R4 [frontend, @dinesh] Save preservation + Everyone fix.** A failed/degraded list preserves
  `EnabledLibraries`/`EnabledUsers` verbatim on Save (or the section is disabled). `renderUserList()`'s
  `[].every(...)` must NOT auto-assert "Everyone" from an empty/degraded list (line 414); degraded →
  Everyone unchecked+disabled, per-user boxes disabled; guard the `users-everyone` write (line 432).
  `renderLibraryList()` suppresses the `watch-empty` "pick at least one library" lie in degraded state.
- **R5 [REVISED mid-wave — owner-ratified bounce 2026-11-26] Empty-set semantics: EMPTY = NONE.**
  Empty `EnabledLibraries`/`EnabledUsers` = **react to NOTHING until explicitly picked** (never
  react to a friend's playback by default — shared-server safety). This **flips** the old
  WAVE3-SPEC §2g "empty = ALL" pin. The behavior is owner-ratified; §2g's replacement **wording** is
  the owner's pen — draft flagged in the docs-sync report, the contract text untouched until signed
  off. Code: `OptionSnapshot.cs` `UserMatches`/`LibraryMatches` reject empty sets (enforced
  `WatchCoordinator.cs:148`). Plus the **strict library gate**: when a set IS picked, a
  null/empty/unresolvable library id is REJECTED (the old "unresolvable allowed" allowance is gone) —
  only the exact picked libraries react. Playlist-reached items are SAFE: Jellyfin playlists are
  `LinkedChild` references (never parents — a playlist-reached item keeps its own library parent
  chain), so the library capture (`GetCollectionFolders`, the containing CollectionFolder ids)
  resolves to the media's own library (PLATFORM-NOTES §13) — the owner's blessed use case
  ("share 4 libraries, play via playlists").

## Files

- `src/Jellyfin.Plugin.CodieCompanion/Playback/PlaybackObserver.cs` — R0 (lines 100-102 → helper)
- NEW `src/Jellyfin.Plugin.CodieCompanion/Api/UserInfoProbe.cs` — R1 shared helper
- `src/Jellyfin.Plugin.CodieCompanion/Api/CodieApiController.cs` — R2 (`GetOptions` + 3 leaves + fail-loud)
- `config-ui/app.js` (+ `strings.js`/`index.html` only via existing §8 reuse) — R3, R4
- `tests/Jellyfin.Plugin.CodieCompanion.Tests/` — see Test plan.

## Test plan (prove the bug CLASS, not the happy path)

- **Assembly-metadata guard:** System.Reflection.Metadata test over the compiled plugin asserting **no
  `IUserManager.get_Users`/`GetUsers` member-ref AND no `Jellyfin.Data.Entities.User` type-ref** in the
  users/playback paths (i.e. the probes are used; nothing reintroduced a compile-time bind). This is the
  test that would have caught BOTH sites.
- **Leaf-method convention** for `GetOptions` (users/libraries/languages isolated in their own methods).
- **Probe behavior:** read `Id`/`Username` from `GetUsers()`-shaped AND `Users`-shaped **instance**
  objects; enumerate from an `IUserManager` both ways. (Fakes compile against the same refs and cannot
  simulate a signature mismatch — do not rely on fake-shape tests alone.)
- **R0 live:** HandleStart resolves user id/name from a `Users[0]` object without binding the type;
  session registers; `nowWatching` populates. Live check on 10.11.8 in DoD (watch a show → Codie reacts).
- **R2 fail-loud:** any leaf failure ⇒ 500 `{ errCode:"options-unavailable" }`, never 200-empty.
- **R5:** empty-set = NONE (owner-ratified flip) + strict library gate; playlist-reached items gate
  on the media's own library.
- Baseline **567 + N**. Known-flaky (re-run before concluding red): `FrameExtractorTests.cs:413`,
  `ToolIntegrationHostTests.cs:64`. Frontend R3/R4 half lives in the temp jsdom/Big Head harness.

## Constraints

- Plugin **GUID never changes**. Display name unchanged. **No invented user-facing copy** (§8); missing
  copy = gap report (owner decides). Device credentials never in the repo.
- Release gate = `jellyfin-companion/pack.ps1` (build → test → stage → GUID-verify → pack → reopen+
  set-compare). **A red run leaves NO zip.** `dotnet format --verify-no-changes` exit 0.
- `STRUCTURE.md` and `docs/WAVE3-SPEC.md` are contracts. `docs/REVIEW-*.md` historical — never rewrite.

## Definition of Done

`pack.ps1` green (**567 + N**), format clean, **Codie reacts to a watched show on Jellyfin 10.11.8**
(the real gate — watch something, hear a comment), library/user/language lists populate on the config
page, an Options failure shows one clear error (not silent blanks), `Enabled*` preserved on Save when
degraded, empty-set = NONE per the owner-ratified flip (R5 — never react to a friend's playback by
default), **Big Head SHIP**. (A later wave owns the full 10.11 retarget +
`targetAbi` loader question.)
