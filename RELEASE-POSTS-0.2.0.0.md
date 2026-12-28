# CodieTV 0.2.0.0 — release announcement posts (paste-ready copy)

Two posts for the owner to paste: one for Discord, one for a website/blog. Both cover the
same four sections — what CodieTV is and how it works, how it was built (with the Game Buddy
credit), how to install it, and what's planned next. Released 2026-11-29.

Every technical claim in these posts is traceable to the repo docs and code. Anything that
couldn't be verified has been left out or softened; see **Notes for editing** at the bottom
before posting.

---

# Discord post

> Paste-ready copy starts here.

**Codie watched the whole thing with you. Now it has opinions.** 📺

## What is CodieTV?

**CodieTV** is a Jellyfin plugin that brings the Codie inside your **CODE27** along for the
show. (Quick gloss: the CODE27 is the little device on your shelf; Codie is the persona that
lives inside it.) When something starts playing on your server, CodieTV grabs a frame from
the video plus the last few lines of subtitles, sends them to the CODE27, and Codie comments
on the show — in character, out loud, as it happens.

- 🎬 Codie chimes in every 90 seconds or so — **and you can tune how chatty it is**: the interval, a cap on comments per hour, and the hours it's allowed to talk
- 💬 Ask Codie about the movie and it remembers: *"what did they say?"* gets an answer from the recent dialog
- 📖 Codie writes **diary entries** about what you watched, kept in its internal memory (a toggle in the config)
- 🧪 **Send a test comment** button — Codie speaks on demand, just to prove it's listening
- ⏸️ Pause, and Codie goes quiet immediately. It waits for you.

**Manners were the priority:**

- Codie only reacts to the **users, libraries, and item types you pick** (movies & episodes by default — pick nothing and Codie says nothing)
- Codie only speaks during the **schedule** you set
- By default Codie **ignores friends' playback** on a shared server — it's your Codie, not everyone's

## How it was built

CodieTV was built against the CODE27's **OpenAPI contract** — the published spec for its
local-network API — with the **Game Buddy source code as a key reference** for how the CODE27
side of things actually behaves. Two things came straight from studying it: the **tool-catalog
validation rules** (Game Buddy's `catalog.mjs` is the device-side ruleset, and the plugin's
own catalog validation mirrors it) and the **tool-integration / executor protocol**.

So yes: **standing on the shoulders of the Game Buddy source** — with real gratitude. 🙏 One
accuracy note so nobody has to wonder: CodieTV is a **from-scratch C#/.NET 8 Jellyfin
plugin**. The Game Buddy source was a *reference* for the device API, treated as third-party
reference only — nothing was copied from it.

What it drives under the hood: **ffmpeg** frame grabs, **LocalHMAC** request signing,
**tool integrations + the executor WebSocket**, and Codie's **internal memory** (which feeds
the diary). (Media sessions are in the contract too — CodieTV doesn't drive those yet.) On
pairing it checks the CODE27's firmware first and tells you if an update is needed.

## How to install

1. Download **`CodieCompanion-0.2.0.0.zip`**
2. **Stop Jellyfin** → extract the zip straight into your Jellyfin **plugins folder** →
   start Jellyfin. The zip already contains the `CodieCompanion/` folder — don't create one
   first, just extract right in.
3. Jellyfin **10.10** and **10.11.x** both work. Later updates install right over the old
   one: the plugin GUID never changes, so your settings and pairing survive.
4. Open **Dashboard → Plugins → CodieTV** and pair your CODE27: its address (e.g.
   `http://192.168.1.42:8081`), then the **6-digit code on its screen**. This step needs a
   human at the CODE27 — plan one trip to the shelf.
5. Pick your users, libraries, and item types, set the hours Codie is allowed to talk, hit
   **Save**.
6. Press **Send a test comment**. Codie talks? You're done.

Then play something. Codie watches the picture, comments as things happen, and goes silent
the second you pause.

## What's planned

- **Cold-open title greeting** — Codie comments on the title as you start it (already spec'd)
- **Local-network-only commenting** — stream away from home and Codie stays quiet
- **Tray/menubar companion app** — a little on/off toggle for CodieTV
- **Plex and Kodi support** — coming soon
- **Netflix / YouTube / Crunchyroll** — *investigating* only. No dates, no promises: there's
  no server-side session to hook into there, so it's genuinely hard.

*v0.2.0.0 also carries a round of stability fixes — including one that could silently keep
Codie from commenting, and the config page now renders properly on Jellyfin 10.11.*

---

# Website post

> Paste-ready copy starts here.

## What is CodieTV?

CodieTV is a small Jellyfin plugin with one job: it brings Codie along for the show. A quick
gloss before we go further: the CODE27 is the little device on your shelf, and Codie is the
persona that lives inside it. When someone starts playing a movie or an episode on your
server, CodieTV grabs a frame from the video and the last few lines of subtitles, and sends
them to the CODE27. Codie looks at what's on screen and says something about it — in
character, out loud, like a friend on the couch who happens to have opinions about the show.
By default Codie chimes in every ninety seconds or so, and you can dial it up or down: how
often it comments, a cap per hour, and the hours it's allowed to talk. Pause the video and
Codie goes quiet immediately, waiting for you to come back.

Codie isn't just chatty, either. Ask Codie a question about the movie — "what did they say
just now?" — and it answers from the recent dialog on screen. Codie writes diary entries
about what you've watched, if you turn that on. And there's a "Send a test comment" button in
the settings that makes Codie speak on demand, which is exactly as satisfying as it sounds.

The part we cared about most, though, is its manners. CodieTV only comments for the users,
libraries, and item types you pick — if you pick nothing, Codie says nothing at all. Codie
only speaks during the schedule you set. And on a shared server Codie ignores your friends'
playback by default: it's your Codie, not everyone's.

## How it was built

CodieTV was built against the CODE27's OpenAPI contract — the published spec for its
local-network API. The contract tells you what the API promises; it doesn't tell you how the
CODE27 actually behaves on a real shelf in a real living room. For that, the Game Buddy
source code was the key reference. Two things in particular came from studying it: the
tool-catalog validation rules — Game Buddy's `catalog.mjs` is the device-side ruleset, and
CodieTV's own catalog validation mirrors it rule for rule — and the tool-integration and
executor protocol, the machinery that lets Codie call back out to the plugin while it's
thinking.

So this is genuinely a case of standing on the shoulders of the Game Buddy source, and we're
grateful for it. In the interest of accuracy, though: CodieTV is a from-scratch C#/.NET 8
Jellyfin plugin. The Game Buddy source was a reference for how the device side behaves —
third-party reference only, nothing copied from it.

Under the hood, ffmpeg (the one your Jellyfin server already knows about) does the frame
grabs; every request is authenticated with the CODE27's LocalHMAC signing; the comments
travel through the CODE27's own chat; and the answers to your questions come back through
tool integrations over the executor WebSocket, alongside the diary entries the plugin writes
to Codie's internal memory. The CODE27's media-session API is part of the contract too,
though CodieTV doesn't drive that yet. When you pair, CodieTV checks the CODE27's firmware
first and tells you if an update is needed.

## Getting started

CodieTV 0.2.0.0 works with Jellyfin 10.10 and 10.11.x. Download
`CodieCompanion-0.2.0.0.zip`, then:

1. Stop your Jellyfin server.
2. Extract the zip directly into your Jellyfin plugins folder and start Jellyfin again. The
   zip already contains a `CodieCompanion/` folder, so don't create one yourself — extract
   straight in and you're done.
3. Open **Dashboard → Plugins → CodieTV**.
4. Pair your CODE27 — type its address (something like `http://192.168.1.42:8081`), press "Use
   this address", then "Start pairing", and enter the 6-digit code that appears on its screen.
   This is the one step that needs a human at the CODE27, so it's worth planning one trip to
   the shelf.
5. Choose the users, libraries, and item types Codie should react to, set the hours Codie is
   allowed to talk, and press Save.
6. Press "Send a test comment". If Codie talks back, everything works.

Then play something and watch Codie find things to say. Updates are painless: the plugin's ID
never changes, so every new version installs right over the old one and keeps your settings
and pairing.

This release also carries a round of stability fixes — including one that could silently keep
Codie from commenting at all, and the settings page now renders properly on Jellyfin 10.11.

## What's next

A few things are planned. The one we're most excited about is the cold-open title greeting:
Codie would comment on the title itself as you start it — that one is already written up as a
spec. We also want local-network-only commenting, so Codie stays quiet when you stream away
from home, and a small tray/menu-bar companion app for switching CodieTV on and off without
opening the dashboard. Plex and Kodi support are coming soon. And we're investigating
Netflix, YouTube, and Crunchyroll — that one is genuinely hard, because unlike Jellyfin
there's no server-side session to hook into, so it's investigation only for now: no dates and
no promises.

---

# Notes for editing (not part of either post)

1. **Media sessions** are named as part of the API contract CodieTV was built against, not as
   something it currently drives — the code treats media sessions as a future surface. If
   that changes in a later release, the parenthetical can come out.
2. **Install mechanics follow the runbook** (`docs/WAVE3-SPIKE.md`): stop Jellyfin, extract
   the zip into the plugins directory, start Jellyfin. The dashboard is where you *configure*
   the plugin, not where you install it.
3. **OS support is not claimed.** The docs don't enumerate Windows/Linux/macOS; the posts say
   only "your Jellyfin server". Add the OS list if you're confident in it.
4. **Download location** is deliberately unspecified — attach the real link (CodieHub or
   wherever the zip is published) before posting.
5. **Diary entries are opt-in** (off by default), so the posts say "Codie writes diary
   entries" with the toggle noted, rather than implying they happen automatically. The
   Q&A/recall tools, in contrast, are on by default — the dialog-recall claim is safe as
   written. (Terminology guardrail: the device memory API's internal feature name is never
   user-facing copy — product language is "diary entries", "Codie's memory", "internal
   memory".)
6. **Example device address** is a generic `192.168.1.42`, not the real one.
7. **Cadence detail** ("every 90 seconds or so") reflects the shipped default (a 90-second
   interval with 30-second jitter) — drop it if you'd rather not promise numbers. The
   adjustable-frequency claim matches real plugin settings: comment interval, a per-hour
   comment cap, and the hours/days it may talk — plain language only in copy, no internal
   setting names. The dialog-quiet window (15 seconds) is deliberately **not advertised** in
   either post: it exists in code, but the owner reports it doesn't work in practice — comment
   latency means CodieTV can speak over dialog that started after the window it looked at.
8. Open hardware-install question not addressed in either post: a second folder can appear in
   the plugins directory (under investigation — likely the subtitle-extraction cache next to
   the install folder). If that's confirmed benign before posting, consider a one-line
   "you may see two folders; both are expected" in Getting started.
9. **Terminology + pronouns (owner rules, 2026-12-01):** **CODE27** = the device — hardware
   concerns attach to it (pairing, firmware, address, on-screen code, the shelf). **Codie** =
   the persona living inside it — comments, opinions, memory, going quiet. **CodieTV** = the
   plugin. Both the CODE27 and Codie take **it/its** or their names — never gendered
   pronouns. Memory-feature vocabulary: **diary entries**, written to **Codie's memory** /
   the device's **internal memory** — the API-internal feature name never appears in copy.
   The user-quote example ("what did they say?") is about characters on screen, not about the
   Codie or the CODE27.
