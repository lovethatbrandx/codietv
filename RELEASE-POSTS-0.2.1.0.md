# CodieTV 0.2.1.0 — release announcement posts (paste-ready copy)

Two posts for the owner to paste: one for Discord, one for a website/blog. Both cover the
same ground — what this release fixes, why it matters, and how to upgrade. Released
2026-12-21 (commit `be75040`, artifact `jellyfin-companion\dist\CodieCompanion-0.2.1.0.zip`).

0.2.1.0 is a bug-fix release: three fixes, no new settings, no UI changes. It installs as
an in-place upgrade — the plugin GUID is unchanged, so existing installs update on reload
and keep their settings and pairing. Quality gate: 628/628 tests, independent code review,
cleanup, and user test all passed; the fixes were additionally verified against real ffmpeg
and live device probes.

Every user-facing claim below is traceable to the shipped code. Anything that couldn't be
phrased within the copy rules has been left to **Notes for editing** at the bottom — read
that section before posting.

---

# Discord post

> Paste-ready copy starts here.

**CodieTV 0.2.1.0 is out — three fixes, and one of them changes what Codie talks about.** 🛠️

## Quick refresher: what is CodieTV?

**CodieTV** is a Jellyfin plugin that brings the Codie inside your **CODE27** along for the
show. (Quick gloss: the CODE27 is the little device on your shelf; Codie is the persona that
lives inside it.) When something starts playing on your server, CodieTV grabs a frame from
the video plus the last few lines of subtitles, sends them to the CODE27, and Codie comments
on the show — in character, out loud, as it happens. This release fixes three bugs in that
pipeline. No new settings, no UI changes — just things that were quietly broken, now working.

## What's fixed

### 🖼️ Codie can keep its eyes on the screen again

CodieTV has a "keep Codie looking at the screen" feed — a steady stream of frames so Codie
can see what's happening while it watches along. The CODE27 rejects any image whose longer
side exceeds **1280 pixels**, and the frames we were sending blew past that limit, so the
feed failed continuously during playback. Frames are now scaled down to fit the device's
limit before they're sent (tall/vertical video included), and a saved **Picture width sent
to Codie (pixels)** value above the device limit is clamped automatically. The held picture
context works reliably again.

### 💬 Comments are about the actual plot again — the big one

This is the fix you'll feel. If your videos have **embedded subtitles** (subtitles living
inside the video file itself, rather than a separate `.srt` next to it), those were failing
to extract on *every* attempt — which meant Codie's recent-dialog window was empty for the
entire session, and every comment degraded into a picture-only guess. You know the mode:
*"that lab coat means doctor's office."* 🧪

Extraction now works, so the dialog window flows again and Codie's comments are back to
referencing what characters are actually saying and doing. A quick note: **sidecar `.srt`
files next to your video were never affected** — if you've been using those, you never saw
this bug. Embedded tracks were always broken, and now they're fixed.

### 📓 Quieter, more honest logging around Codie's memory writing

Small one, but we'd rather be straight with you: the memory write CodieTV performs when a
watch starts **can't succeed on current CODE27 firmware** — the device's API offers no way
to create a new memory record, only to update or delete existing ones. We've reported this
to the CODE27 team. Until firmware addresses it, CodieTV logs **one clear warning per run**
instead of dumping a scary error every time playback starts. When the write does work in
the future, it'll just start working — no action needed from you.

## How to upgrade

1. Download **`CodieCompanion-0.2.1.0.zip`**
2. **Stop Jellyfin** → extract the zip straight over your existing install in the Jellyfin
   **plugins folder** → start Jellyfin again. (If you're installing fresh, the zip already
   contains the `CodieCompanion/` folder — don't create one first, just extract right in.)
3. **Reload Jellyfin after installing the zip** — that's all an update needs. The plugin ID
   never changes, so your settings and pairing survive.
4. Nothing else to reconfigure — no new settings in this release. Play something and check
   that Codie's comments now track the conversation.

*From all of us: thanks for watching Codie watch things with you. Everything is going to be
okay.* 💚

---

# Website post

> Paste-ready copy starts here.

## CodieTV 0.2.1.0: three fixes, one you'll feel immediately

CodieTV 0.2.1.0 is out. It's a bug-fix release — three fixes, no new settings, no interface
changes — and it installs as an in-place upgrade over any existing version: the plugin's ID
never changes, so your settings and pairing carry over. If you're new here: CodieTV is a
Jellyfin plugin that brings Codie along for the show. The CODE27 is the little device on
your shelf; Codie is the persona that lives inside it. CodieTV grabs a frame from the video
and the last few lines of subtitles, sends them to the CODE27, and Codie comments on what's
happening — in character, out loud, like a friend on the couch who happens to have opinions.
This release fixes three things that were quietly broken underneath that.

## Codie can keep its eyes on the screen again

CodieTV feeds Codie a steady stream of frames so it can see what's on screen while it
watches along. The CODE27 rejects any image whose longer side exceeds 1280 pixels — a
hardware limit on the device — and the frames CodieTV was sending exceeded it, so that feed
failed continuously during playback. Frames are now scaled to fit the device's limit before
they're sent, including unusual tall or vertical video, and a saved *Picture width sent to
Codie (pixels)* setting above the device limit is clamped automatically. The held picture
context now works reliably.

## Comments are about the actual plot again

This is the fix most people will notice. Videos with **embedded subtitles** — subtitles
stored inside the video file rather than in a separate `.srt` beside it — failed to extract
on every single attempt. That left Codie's recent-dialog window empty for the whole session,
so every comment fell back to a picture-only guess: *"that lab coat means doctor's office"*
mode. Subtitle extraction now works, the dialog window flows again, and Codie's comments are
back to referencing what the characters are actually saying. If you've been using separate
`.srt` files next to your videos, you were never affected — that path always worked. Embedded
tracks were always broken, and now they're fixed.

## Quieter, more honest logging around Codie's memory writing

One small honesty note. The memory write CodieTV performs when a watch starts cannot succeed
on current CODE27 firmware: the device's API exposes no way to create a new memory record,
only to update or delete existing ones. This has been reported to the CODE27 team. Until
firmware addresses it, CodieTV logs a single clear warning per run instead of a stack trace
at every playback start. Nothing is required from you; when firmware allows the write, it
will simply start working.

## Upgrading

1. Download `CodieCompanion-0.2.1.0.zip`.
2. Stop your Jellyfin server, extract the zip directly over your existing install in the
   Jellyfin plugins folder, then reload Jellyfin after installing the zip. New installs can
   extract straight in too — the zip already contains a `CodieCompanion/` folder, so don't
   create one yourself.
3. That's it. No new settings to review: your configuration carries over untouched, and
   Codie's comments should now track the actual conversation from the very first playback.

---

# Notes for editing (not part of either post)

1. **Terminology + pronouns (owner rules):** the DEVICE is the CODE27; "Codie" is the
   persona inside it. Both take **it/its** or their names — never gendered pronouns, even
   though the owner colloquially says "she". CODE27 = hardware concerns (pairing, firmware,
   image limits); Codie = persona concerns (comments, memory, dialogue). The words
   **"memory card"** are API-internal vocabulary and must never appear in product or
   community copy — product language is "Codie's memory", "diary entries", "internal
   memory". The phrase "memory write" / "memory record" in Fix 3 describes behavior, not
   the forbidden feature name; if a reviewer objects, rephrase as "writing to Codie's
   memory".
2. **Setting names** are used only where the exact config-ui label was supplied:
   "Picture width sent to Codie (pixels)". The recent-dialog behavior in Fix 2 is described
   rather than labeled; if you want the label, it is exactly **"Give Codie the recent
   dialog"**. "Comment history on the device" was not needed anywhere in these posts.
3. **Left out of community copy on purpose:** the temp-filename/output-format mechanism of
   Fix 1's counterpart in Fix 2 (summarized as "extraction failed every attempt"), any
   ffmpeg exit codes, endpoint paths, internal file names, and the test-pipeline details
   (628/628, review/cleanup/user-test stages, live-device probe methodology). Those live in
   the header of this file and this notes section only.
4. **Fix 3 phrasing is capped at "reported to the CODE27 team"** — no promises about future
   firmware, no dates, no stronger claim (e.g. no "will be fixed in a firmware update").
5. **Roadmap ("what's planned") was deliberately not repeated here.** The 0.2.0.0 posts
   already carry it; a patch post re-stating it risks stale promises. If you want a
   one-liner, point readers back to the 0.2.0.0 announcement instead of re-listing items.
6. **Download location** is deliberately unspecified — attach the real link (CodieHub or
   wherever the zip is published) before posting.
7. **The closing wholesome line in the Discord post** is optional — delete it if it's too
   much. It's the only flourish; the website post has none.
8. **"Reload Jellyfin after installing the zip"** is the upgrade note the owner asked for;
   the fuller stop → extract → start sequence is kept for people installing fresh, matching
   the 0.2.0.0 install instructions.
