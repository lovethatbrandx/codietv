# FEATURE BRIEF — "Cold-open title greeting" (QUEUED behind FIX-1011-USERS)

**Status:** captured 2026-11-26 (owner's shaping answers). NOT started. Builds as its own wave AFTER
the blank-dropdowns fix (`docs/FIX-1011-USERS-SPEC.md`) lands and passes its user test. Keep these two
waves separate — different concerns, separate review/test tails.

## Owner's decisions (settled)

- **When it fires:** a *new thing* = **one greeting**. A movie, or the **first episode of a show** in a
  sitting. If the owner binges a season, greet once at the top — NOT every episode.
- **What it says:** the Codie's **own in-character opinion on the title** (excited / skeptical /
  curious, whatever fits her existing personality). Not a neutral "here we go." Example tone:
  "Oh, Toy Story 5? They really milked this one, huh."

## Behavior

1. Playback **starts** on a *new thing* → the Codie fires **one** greeting reaction, seeded with the
   item's **title** (and year when known), prompting an in-character **opinion** on that title.
2. Normal cadence commentary resumes exactly as today (frame + subtitle reactions, "how chatty"
   settings). The greeting is an *addition* to the current behavior, not a replacement.

## Open definition to pin in the real spec (step 1 of that wave)

- **What counts as "new thing" vs "continue":** movie = always new. Show = greet on the first episode
  of a series *unless* an episode of that series was watched recently (i.e. continuing a binge).
  Likely derived from the existing **WatchLog** (recently-watched per series). Pin the exact window
  ("recently" = same session? last N minutes?) with the owner.

## Likely touch points (for scoping; @monica maps at that wave's step 3)

- `Codie.Companion.Reactions` — a greeting trigger on playback-start; a PromptBuilder "opinion on
  title" flavor; CadencePolicy must not suppress the greeting.
- `Jellyfin.Plugin.CodieCompanion/Playback` — PlaybackObserver/WatchCoordinator detect "new thing"
  (via WatchLog) and raise the greeting signal.
- Config toggle (on/off) for the greeting — **needs §8 copy (owner decides; gap-report, never
  invent).** Keep minimal.

## Constraints (carry over)

- No invented user-facing copy (CONFIG-UI-SPEC §8). In-character personality preserved.
- GUID/display-name unchanged. Release gate = `pack.ps1`. Empty-set = watch-all semantics untouched.
