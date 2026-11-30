# FEATURE BRIEF — "Scene-change cadence + calm default + chatty opt-in" (QUEUED — wave 2 of 3)

**Status:** captured 2026-11-26 (owner's decisions). NOT started. Builds as its own wave AFTER the
10.11 fix (`docs/FIX-1011-USERS-SPEC.md`) lands and is verified. This changes *how* Codie comments, so
it must build on working reactions.

## Owner's decisions (settled)

- **Adopt GameBuddy's anti-annoyance model:** comment **only when the scene meaningfully changes**
  (frame diff / dHash-Hamming style), with a **≥1-minute cooldown floor** (GameBuddy's default
  `cooldownMs` = 60000, range 15000–600000). NOT a fixed timer firing over still screens.
- **Calm by default. "Chatty" (non-stop, ignores scene-change) becomes an OPT-IN toggle, default OFF**
  (GameBuddy's `chattyMode` shape). Out of the box = "one remark when something happens, ~1-min floor."
- **Reshape the current 3-preset model** (Chatty / Just right / Only the big moments) toward this calmer
  model. The UI shape (presets vs. a calm/chatty toggle + cooldown number) is **@design's call** — this
  is a UI restructure and needs a design spec for that wave.

## Reference (CodieGameBuddySource-0.1.21, `docs/specs/2026-10-29-game-buddy-design.md`)

- `sampleMs` default 3000 (sample frames every 3s); `changeThreshold` default 12 (Hamming distance for
  "scene changed"); `cooldownMs` default 60000. Send only when change ≥ threshold AND cooldown elapsed.
- `chattyMode` default **false**: when on, skips the change check + cooldown and just keeps talking;
  never interrupts the user's own conversation with Codie (`interrupt:false` / `DEVICE_BUSY` handling).
- Rationale (their G3): "a fixed interval talks over menus and idle screens" — exactly our risk.

## Likely touch points (scoping; @monica maps at that wave's step 3)

- `Codie.Companion.Reactions/CadencePolicy.cs` — from fixed-interval to scene-change-gated + cooldown
  floor + an opt-in chatty bypass.
- Frame-change detection — the Capture layer already grabs frames (`FfmpegFrameExtractor`); add a
  dHash/Hamming diff gate so a still scene doesn't trigger.
- `config-ui` — "How chatty" UI rework (calm default + chatty opt-in). **@design specs the shape.**
  Any new toggle/label copy = §8 gap-report (owner decides; never invent).
- Defaults: calm (scene-change + ~60s floor). Keep `SkipWhenDialogRecent` + `DialogQuietWindowSeconds`
  (don't talk over dialog) and the existing "won't interrupt your conversation" behavior.

## Constraints (carry over)

- §8 no-invented-copy law; empty-set = watch-all (`Enabled*`) untouched; GUID/display-name unchanged;
  release gate `pack.ps1`. In-character personality preserved.
