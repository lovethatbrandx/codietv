# CodieTV — Jellyfin config page: interaction & visual spec

Deliverable for the frontend dev of `Jellyfin.Plugin.CodieCompanion/Configuration/configPage.html`.
Everything a state can be in is named here. If you find yourself inventing a state, stop and send it back.

Companion to: `STRUCTURE.md` (§5 field list is settled — this spec is the UX over it), F-items, and the
sibling settings UI (`CodieGameBuddySource-…/renderer/settings.*`) whose pairing flow, status dot pattern,
disclosure rhythm, and error-open-the-right-panel behavior are deliberately reused.

Scope: one page. HTML + CSS + vanilla JS, embedded resource, saved through Jellyfin's standard plugin
config mechanism. Jellyfin 10.10 Dashboard, dark theme, desktop-first, mobile-tolerated.

Rev. 2026-11-24 (post-SHIP docs sync): §3.1 gains the `search-failed` state plus the load-failure and
address-save behaviors; §5.1 pins the skew-magnitude rule; §6/§7 pin the gate tooltip, the save in-flight
guard, the load-failure save bar, and empty-field clamps; §8 ratifies the previously gap-reported keys
(config-ui README gap-log entries 22–26, strings unchanged from what shipped). Entry 27 remains an
explicit gap (see §8, *Remaining gaps*).

Rev. 2026-11-26 (FIX-1011 SHIP docs sync): the owner ratified the **empty-set semantics FLIP** —
`EnabledLibraries: []`/`EnabledUsers: []` now mean **NONE (react to nothing until explicitly
picked)**, not ALL (the shared-server "never react to a friend's playback by default" rule). §4.1's
longstanding prose ("Codie simply comments on nothing") turns out to have been the product truth all
along; WAVE3-SPEC §2g's "= ALL" sentence is behaviorally superseded (owner-ratified) but its exact
replacement wording is the owner's pen — draft flagged in the FIX-1011 docs-sync report, the §2g
contract text is untouched until signed off. §11 gains the Options failure contract (500
`{ errCode: "options-unavailable" }` → `cfg.load-failed` reuse, degraded-list rendering, `Enabled*`
preserved on Save — the REVIEW-WAVE3 #11 write-back is now complete), the strict library gate, the
friend-gate use case, and the playlist acceptance scenario. No §8 strings added (reuse only).

Rev. 2026-11-25 (Wave 3 SHIP docs sync): §11 writes back what WAVE3-SPEC §0b pinned and the shipped
controller implements — the status-code convention (incl. the MVC auto-400 carve-out, REVIEW-WAVE3
🟢14), `GET /CodieCompanion/Options` with the `EnabledLibraries: []` = ALL empty-set semantics,
Discover's never-`[]` rule, and the Q18 boundary mapping (server-internal — no page state); §7 gains
the deferred-Save semantics for a Save clicked during an in-flight Pair/Confirm/Unpair (config-ui
README gap-log entry 30, verified against shipped behavior); §8 gains an *Open spec decisions* note
for the failed-unpair bar copy (REVIEW-USERTEST-W3-R3 observation — spec owner's call). Known
post-SHIP items (REVIEW-USERTEST-W3-R3, 2 MINOR): (1) the release pack gate flakes on two
wall-clock tests under machine load — install runbook says re-run, never install from an older zip
(WAVE3-SPIKE "The artifact"); (2) an edit typed during an in-flight Save can show "Saved." though
it was never sent — §7 save-bar honesty, fix or gap-log post-SHIP (@dinesh).

---

## 0. The one-paragraph design position

Four questions drive the whole page, in order: **Am I paired? Is it working? How chatty is it? What does it
watch?** Those four answers are on screen without touching anything. Everything else — 30+ knobs — is
advanced disclosure, in plain language, reachable but quiet. The pairing flow is the product's first
handshake and its failure states carry the same design weight as its success: every dead end here has a
named exit. No control on this page exists that doesn't change what the Codie does or tell you what the
Codie is doing.

---

## 1. Information architecture

Page title: **CodieTV** (Jellyfin renders the plugin display name in the dashboard chrome; the page
itself starts at the first card).

Order, top to bottom:

```
1. [CARD]  Your Codie            ← pairing / status / TestReaction. Never collapsed. The page's anchor.
2. [CARD]  What it watches       ← default-visible
3. [CARD]  How chatty            ← default-visible
4. [RULE]  Advanced  (h3 + divider; each body is a collapsed <details> card)
5. [d]     Comment behavior
6. [d]     Subtitles & filters
7. [d]     Questions & memory
8. [d]     Picture Codie sees
9. [BAR]   Save bar (sticky bottom)
```

### Disclosure model (the answer to "40 fields is a form dump")

| Layer | Contents | Rule |
|---|---|---|
| Default surface | pairing + status + test action; `EnabledLibraries`, `EnabledUsers`, `ItemTypes`; `AmbientEnabled`, chattiness preset, `SkipWhenDialogRecent`, `CommentLanguage` | answers the four questions |
| Inline "Fine-tune…" disclosure inside a default card | `AmbientIntervalSeconds`, `AmbientJitterSeconds`, `MaxReactionsPerHour`, `DialogQuietWindowSeconds`; schedule (`EnabledDays/Hours`) inside *What it watches* | raw values behind their friendly control, max one disclosure per card |
| Advanced section | everything else (comment policy, subtitles & filters, tools/context/watch-log/memory, frame capture, device connection details) | collapsed `<details>`, opened automatically when a save error points inside (see §7) |

Friendly-control mapping (writes the settled fields — no field is added or removed):

- **Chattiness preset** (segmented, 3 options + implicit Custom) writes `AmbientIntervalSeconds` +
  `AmbientJitterSeconds` + `MaxReactionsPerHour` together:

  | Preset | Interval | Jitter | Cap/hr |
  |---|---|---|---|
  | Chatty | 60 | 20 | 50 |
  | Just right (default) | 90 | 30 | 40 |
  | Only the big moments | 180 | 60 | 20 |

  If current values match none of the rows, no preset is highlighted and the Fine-tune summary reads
  "Custom timing". Editing any Fine-tune value clears the highlight and sets "Custom timing".
- **"Stay paired"** in the pairing panel writes `AuthScope` (on = `permanent`, off = `session`, with the
  12-hour expiry surfaced — see §3).

Device connection details (`DeviceBaseUrl`, `ReconnectPolicy`, credential state, `AuthScope` post-pairing,
unpair) live in an inline disclosure inside card 1 when paired ("Connection details"), because the URL is a
first-class pairing control when unpaired and an emergency control when paired.

---

## 2. Page skeleton (HTML sketch — structure only, not production code)

```html
<div id="codie-companion">
  <!-- 1. Your Codie -->
  <section class="codie-card" id="status-card">
    <h2>Your Codie</h2>
    <div class="codie-statusline" data-state="ok|wait|idle|error" role="status" aria-live="polite">
      <span class="dot"></span><span class="line">Codie is here — all set.</span>
    </div>
    <ul class="codie-rows">           <!-- status rows, see §5 -->
      <li data-row="reach">…</li>
      <li data-row="qa">…</li>
      <li data-row="watching">…</li>
      <li data-row="last">…</li>
      <li data-row="skew">…</li>
      <li data-row="error">…</li>
    </ul>
    <div class="codie-test">
      <button class="emby-button raised button-submit" id="test-reaction">Send a test comment</button>
      <p class="codie-note" id="test-result" role="status" aria-live="polite"></p>
      <p class="codie-quote" id="test-quote"></p>   <!-- “Codie said: …” -->
    </div>
    <details class="codie-details"><summary>Technical details</summary>…raw codes, timestamps…</details>
    <!-- when unpaired, this whole card body swaps to the pairing panel (§3) -->
  </section>

  <!-- 2. What it watches -->
  <section class="codie-card">
    <h2>What it watches</h2>
    <fieldset class="checkbox-list">Libraries…</fieldset>
    <fieldset class="checkbox-list">Users…  (with "Everyone" master checkbox)</fieldset>
    <fieldset class="checkbox-list">Movies / Episodes</fieldset>
    <details class="codie-fine"><summary>Only at certain times</summary>days + hours</details>
  </section>

  <!-- 3. How chatty -->
  <section class="codie-card">
    <h2>How chatty</h2>
    <label class="emby-checkbox">Ambient comments on/off</label>
    <div class="codie-segmented" role="radiogroup" aria-label="How often Codie comments">3 buttons</div>
    <p class="codie-note" id="chatty-summary"><!-- "Codie will comment about every 2 minutes, up to 40 times an hour." --></p>
    <label class="emby-checkbox">Doesn't talk over dialog</label>
    <label class="codie-field">Comment language: <select>…</select></label>
    <details class="codie-fine"><summary>Fine-tune timing</summary>interval/jitter/cap/quiet window</details>
  </section>

  <!-- 4. Advanced -->
  <h3 class="codie-advanced-head">Advanced</h3>
  <details class="codie-card"><summary>Comment behavior</summary>…</details>
  <details class="codie-card"><summary>Subtitles & filters</summary>…</details>
  <details class="codie-card"><summary>Questions & memory</summary>…</details>
  <details class="codie-card"><summary>Picture Codie sees</summary>…</details>

  <div class="codie-savebar">
    <span id="save-status" role="status" aria-live="polite"></span>
    <button class="emby-button raised button-submit" id="save">Save</button>
  </div>
</div>
```

Reuse Jellyfin's own control classes (`emby-input`, `emby-select`, `emby-checkbox` +
`checkboxContainer-withDescription`, `emby-button`) so theme variables flow through. Verify exact class
names against the 10.10 dashboard CSS at build time. Everything custom is scoped under `#codie-companion`
so it cannot leak and Jellyfin's chrome cannot surprise us.

---

## 3. Card 1 — "Your Codie": pairing & status

One card, two faces. Unpaired it is the pairing panel; paired it is the status panel + proof-of-life. The
swap is a single content crossfade (§9 motion) — never a modal, never a second page.

### 3.1 Pairing state machine

States are exclusive; the UI renders exactly one. `GET /CodieCompanion/Status` is the source of truth on
load and every 10 s (see §5.3). Pairing actions write immediately (credentials bypass the Save button).

| State | Entered when | Panel content | Actions |
|---|---|---|---|
| `unconfigured` | no `DeviceBaseUrl` saved (or settings never loaded — honest variant below) | **Hero:** "Codie isn't set up yet." Body: "Point the plugin at your Codie on this network, then pair with the code shown on its screen." | **Find my Codie** (primary) · address field + **Use this address** |
| `searching` | Discover in flight (max 6 s) | "Looking for your Codie on the network…" + live dot | **Cancel** |
| `search-empty` | Discover returned nothing | "No Codie found nearby. Type its address instead (like http://192.168.1.253:8081)." | address field + **Use this address** (primary now) · **Search again** |
| `search-failed` | Discover failed — transport/HTTP error, `{ error }` body, or the 6 s deadline (a search that never produced a result; never collapsed into `search-empty`) | "Couldn't search the network. Try again." (`pair.search-failed`) | **Search again** (primary) · address field + **Use this address** |
| `search-results` | Discover returned ≥1 | Rows: "{name} · {host}" | per row **Use this one** · address field still visible below ("Type an address instead") |
| `checking` | URL set, reachability/capability probe in flight | "Checking your Codie…" | — (address editable inline via **Change address**) |
| `unreachable` | probe failed (timeout/refused) | "Can't reach Codie at {url}. Make sure it's powered on and on the same network as your Jellyfin server." | **Try again** · **Change address** |
| `firmware-gated` | device firmware below floor (F18 — tool-integrations route absent, i.e. pre-1.6.0) | **"Your Codie needs an update first."** Body: "This plugin needs Codie firmware that supports memory-free comments and question answering. Update your Codie in the Codie app, then press Check again." Meta line: "Found firmware {current} · needs {required}" | **Check again** · **Change address** · disabled **Send a test comment** (tooltip `test.gate-tooltip` — §6). **No code entry is offered — hard gate.** |
| `device-signed-out` | device reports not-signed-in / user missing | "Your Codie isn't signed in. Open the Codie app on the device, sign in, then press Check again." | **Check again** |
| `ready` | device OK, floor met | "Codie found — {name}. Let's pair." + the "Stay paired" toggle (default on) | **Start pairing** (primary) · **Change address** |
| `code-entry` | pair/request accepted; the device is now showing a 6-digit code | "Your Codie is showing a 6-digit code on its screen." + code field (see §3.2) | **Pair** (primary) · **Cancel** |
| `verifying` | pair/confirm in flight | "Pairing…" | buttons disabled |
| `paired` | confirm OK **and** firmware gate passed | → status face (§5) + success moment (§3.3) | see §5 |

Failure overlays on `code-entry` (panel stays, message appears above the buttons, code field keeps focus):

| Condition | Message (key `pair.err.*`) | After |
|---|---|---|
| wrong code | "That code doesn't match. Check your Codie's screen and try again — the code changes now and then." | field contents selected, focus stays |
| code expired | "That code has expired. Press Start pairing again for a fresh one." | action reverts to `ready` |
| device busy | "Your Codie is busy right now. Give it a few seconds and try again." | stays `code-entry` |
| **clock skew** (signature rejected + skew detected) | "Your server's clock is off, so Codie won't trust it. Fix the server's time (NTP), then try again." Meta: "Off by about {n} minutes · Codie tolerates 5." | stays `code-entry`; message is distinct, amber, with its own icon — never folded into generic auth errors (F: diagnostics) |
| any other failure | "Pairing didn't work — {plain reason}." + raw code in Technical details | stays `code-entry` |

**Honest load failure (§7):** if the settings never loaded, `unconfigured` renders `cfg.load-failed`
("Couldn't load the settings — refresh the page to try again.") as the hero instead of "Codie isn't set up
yet." — the page must not claim a fact it never read. **Find my Codie** and the address field still work,
but persisting is refused until a successful load (never write a config never read — §7).

**Address-save failure (`pair.err-address`):** "Use this address" persists immediately (§7), so its failure
is named for what it was — "Couldn't save the address — try again." (error overlay, panel back at
`unconfigured` with the address field shown). The same copy covers the load-failed case above, where
persisting is refused outright.

**Gate placement note (backend decides, UI is identical):** if firmware can be read before pairing, the gate
fires between `checking` and `ready`. If it can only be read with credentials, `verifying` → gate check →
either `paired` or `firmware-gated` ("Paired, but your Codie needs an update." variant of the same panel:
copy above, plus "Pairing is held until the update is installed."). Same strings, same exit.

### 3.2 Code entry control

- One text input, `maxlength="6"`, `inputmode="numeric"`, `pattern="[0-9]*"`,
  `autocomplete="one-time-code"`, font-size 28px, letter-spacing 0.35em, centered, width 11ch.
  A single input (not six boxes) — paste and password-manager autofill both survive; the ritual is in the
  typography, not in six fragile widgets. (Game Buddy precedent: single input, works.)
- Digits-only filter on input (non-numeric keystrokes are swallowed, not rejected with a sound).
- **Pair** disabled until 6 digits; Enter submits.
- The panel shows the device's screen in words — the code physically lives elsewhere. Every message points
  at the device screen as the source of truth.

### 3.3 Success moment (first pairing)

On `paired`:
1. Content crossfade (240 ms) from code entry to the status face.
2. Headline line: "Paired. Codie is ready." Status dot settles green.
3. One-time hint line under the test button (shown while `lastTest == null`, no extra config field needed):
   "Let's hear it — send a test comment."
4. The **Send a test comment** button is the visual anchor of the moment (§6 does the rest).
Restraint: no confetti, no modal, no "Congratulations". The proof of life IS the celebration — the Codie
speaking is the payoff this UI is allowed to point at, and it's better than anything we'd draw.

### 3.4 Unpair

- Lives in **Connection details** disclosure. Label **Unpair** (danger-outline button).
- Confirm dialog: title "Unpair Codie?" Body: "Codie stops commenting and asking questions. The pairing,
  the question tools, and any memory cards are removed from the device." Buttons: **Unpair** (danger,
  filled) / **Keep pairing**. (Dialog, not browser `confirm`.)
- On success: status face swaps to `unconfigured` with the address preserved → "Unpaired. Codie is ready to
  pair again." Re-pairing is therefore one button + one code. Never return the user to square one.

---

## 4. Cards 2–3 — the default settings surface

### 4.1 "What it watches"

- **Libraries**: checkbox list of library names (Jellyfin `checkboxContainer-withDescription` rhythm),
  scroll box max-height 240px. Empty selection = "Nothing yet — pick at least one library." (inline note;
  save allowed but the note persists until chosen — Codie simply comments on nothing). **This prose is
  the ratified product truth (FIX-1011 owner flip): empty = react to NOTHING until picked** — see §11
  for the strict gate, the friend gate, and why playlists don't break the library filter.
- **Users**: "Everyone" master checkbox (checked ⇔ every listed user is ticked — derived on render,
  never asserted from a degraded/empty list; checked = list greyed but visible) + per-user
  checkboxes. Note: "Codie only comments for the people you tick." — with nobody ticked Codie follows
  no one (FIX-1011 empty = NONE). The use case: on a shared server, tick **just yourself** and the
  friend is ignored (§11 friend-gate).
- **What kind**: Movies / Episodes checkboxes. (ItemTypes is a choice set; render as checkboxes for the two
  v1-relevant values, extensible rows for future types.)
- **Fine-tune disclosure "Only at certain times"**: day checkboxes (Mon…Sun) + active-hours range
  (two time inputs, e.g. 18:00–23:30) + "Always" reset. Summary text on the closed disclosure:
  "Always" or "Mon–Fri, evenings" (rendered from values). Default: always.

### 4.2 "How chatty"

- Row 1 — **"Codie comments while you watch"** toggle (`AmbientEnabled`). When off, the rest of the card
  greys to 50% and the summary reads "Codie stays quiet. Test comments still work."
- Row 2 — chattiness segmented control (3 presets, §1). Aria: `radiogroup`.
- Summary line under it (live-updates as values change):
  "Codie will comment about every 1½ minutes, up to 40 times an hour." / with the quiet rule appended:
  "…and stays quiet while people are talking." Format interval humanly (90 → "1½ minutes", 180 → "3 minutes",
  60 → "a minute").
- Row 3 — **"Doesn't talk over dialog"** (`SkipWhenDialogRecent`) toggle, description under it:
  "Codie holds back when there's dialog in the last few seconds."
- Row 4 — **Comment language** select: "Same as the Codie's own language" (auto) / fixed language list.
- **Fine-tune disclosure "Fine-tune timing"**: `AmbientIntervalSeconds` ("Comment every __ seconds"),
  `AmbientJitterSeconds` ("…give or take __ seconds"), `MaxReactionsPerHour` ("…at most __ times an hour"),
  `DialogQuietWindowSeconds` ("Stay quiet for __ seconds after dialog"). Numeric inputs width 72px +
  unit suffix span. Editing any = preset highlight cleared, summary switches to "Custom timing". Out-of-
  range and empty input settle to the boundary on blur (§7).

---

## 5. Status face of card 1 (paired)

### 5.1 Row model

One headline line (the status dot line) + a list of fact rows. A row renders **only when it has something
to say** — absence is information. Rows in fixed order:

1. **Headline** (`aria-live="polite"`): the one-line answer to "is it working?" —
   - all good: "Codie is here — all set."
   - attention (QA channel down, session expiry near, quiet clock skew): "Codie is here, with one thing to
     sort out."
   - broken (offline, gated): "Codie isn't answering." / "Your Codie needs an update."
   - checking: "Checking in with Codie…"
2. **Device row** (always when paired): "Paired to {name} · {host}" + right-aligned scope note
   "remembers this pairing" (permanent) or "this pairing expires {when}" (session, amber when < 2 h).
3. **Reachability row** (only when down): "Codie is offline" + sub-line per `ReconnectPolicy`:
   "We'll keep trying." (forever) / "We stopped trying after {n} minutes. Press Try again when it's back."
   Action: **Try again**.
4. **Firmware row** (only when gated): renders the `firmware-gated` panel content inline (§3.1).
5. **Q&A channel row** (when tools enabled): "Questions & answers: ready" / "…: connecting…" /
   "…: not connected — Codie can still comment, but won't answer questions about the movie."
   (neutral, never red — comments are the core product and they still work. Red is for broken.)
6. **Watching now row** (only during playback): "Watching now: {title} ({year})" +
   "with {user(s)}" + optional "{n} comments so far this session."
7. **Last comment row** (only when one exists): "Last comment {when}: “{text}”" — text truncated at 80
   chars with ellipsis; relative time ("just now", "3 minutes ago", "yesterday"). While a turn is in
   flight: "Codie is thinking about a comment…"
8. **Clock skew row** (only when |skew| > 60 s, amber; > 300 s, red): "Your server's clock is off by about
   {n} minutes — Codie will refuse to talk until it's fixed." + "Codie tolerates 5 minutes." The moment the
   skew crosses ±300 s and a signature is rejected, this row is what the user sees instead of "auth error".
   **Skew-magnitude rule (all three call sites — this row, the §3.1 clock-skew overlay meta, the §6 skew
   state):** a minutes meta renders only for a measured magnitude that rounds to ≥ 1 minute; `null`, 0,
   sub-minute and negative values render the skew sentence without a fabricated magnitude (never "off by
   about 0 minutes"). Magnitude is always the absolute value.
9. **Last hiccup row** (only when `lastError` exists): "Last hiccup {when}: {plain message}" + action
   **Dismiss** (clears the row locally; the next real error reappears).
10. **Technical details** (`<details>`, collapsed): raw error codes, turn IDs, firmware/capability map,
    executor connection detail incl. dead-peer detection state, timestamps. This is the support channel —
    present, never loud.

### 5.2 Status language rules (the tone contract)

- State what IS first, what TO DO second. One sentence for the fact, one for the fix. No sentence longer
  than ~16 words in a status row.
- No error codes, no stack traces, no "request failed with status 401" in the headline layer. Raw codes are
  allowed only inside Technical details.
- No blame: "Can't reach Codie", not "Invalid device URL". "That code doesn't match", not "Authentication
  failed".
- Warm competence, not enterprise: "Last hiccup", not "Error log". "Questions & answers", not
  "Tool executor". "Codie is thinking about a comment…", not "Turn state: queued".
- The clock-skew message is the one place we get firm: it names the fix (NTP) and the tolerance (5 min).

### 5.3 Freshness & polling

- On page load: full `GET /CodieCompanion/Status`.
- While the page is open: refresh every 10 s. During any in-flight action (discover, pair, test): refresh
  at 1 s until terminal state, then back to 10 s.
- Rows update in place; never steal focus (Game Buddy's `renderGuideStatus` rule). If a text change would
  move content under a focused control, defer that row's update to blur.
- A `checking` pulse on the dot while refreshing (opacity 1 → 0.5 → 1, 1.2 s, only during actions).

---

## 6. TestReaction — "Send a test comment"

The proof of life. Everything about it is tuned to make "the Codie spoke" land.

- Placement: card 1, bottom of the status face, above Technical details. Primary button style. Visible
  whenever paired — and in every `firmware-gated` render (status face and the §3.1 pairing panel) as
  disabled with tooltip `test.gate-tooltip` ("Waiting for the Codie update", ratified §8): a gated device
  would reject the turn anyway.
- It uses the **diagnostic** turn settings (DiagnosticRetention / DiagnosticInterrupt=true) — it cuts in
  even mid-conversation, because it is an explicit user action.

State machine (states map 1:1 to strings; no state is unnamed):

| State | Button | Result line (`aria-live`) | Quote line |
|---|---|---|---|
| `idle` | "Send a test comment" | — | — |
| `pending` | "Sending…" (disabled) | "Asking Codie to say something…" | — |
| `thinking` | "Sending…" (disabled) | "Codie is thinking…" (after 3 s) | — |
| `success` | "Send another" | "Codie said, just now:" | **“{text}”** quote block |
| `busy` | "Send a test comment" (enabled) | "Codie is busy talking. Try again in a few seconds." | — |
| `timeout` | "Send a test comment" | "Codie heard it but took its time — it might still say something." | — |
| `skew` | "Send a test comment" | the clock-skew message (§3.1, verbatim) | — |
| `failed` | "Send a test comment" | "Didn't work this time — {plain reason}." | — |

Behavior details:
- Click → `pending` immediately (optimistic, no spinner modal); POST `TestReaction`, then poll status at
  1 s for `lastTest` to reach a terminal state. The 180 s device turn cap is the hard timeout.
- Success quote: the actual line the Codie said, in the quote block (§9 motion: fade + 4px rise). Truncate
  at 140 chars with a **Show all** expander. This string is the emotional payload of the whole page —
  render it with weight (17px, italic-ish? no: normal weight, larger size, quote marks only).
- Busy is not an error: neutral grey, no shake, no red.
- `failed` shows the plain reason in the row and the raw error in Technical details. If `lastError.kind ==
  clock-skew`, `skew` state wins over generic `failed`.
- Spam guard: button re-enables only on terminal state; never two concurrent tests (FIFO turn lock
  server-side anyway — the UI must not fight it).

---

## 7. Save model & validation

- Explicit **Save** in a sticky bottom bar (Jellyfin convention — dashboard users expect it). Status text
  left of the button: "Unsaved changes" (`cfg.unsaved`, after any edit) → "Saving…" (`cfg.saving`) →
  "Saved." (`cfg.saved`) / "Couldn't save — {reason}" (`cfg.save-error`) with a **Save again** button on
  failure (Game Buddy footer pattern).
- **In-flight guard:** while a save is in flight the Save button is disabled and re-entry is ignored —
  a click mash is exactly one config write.
- **Save vs an in-flight pairing action — deferred, never clobbering:** a Save clicked while
  Pair/Confirm/Unpair is in flight does not write pre-action config. The bar honestly keeps
  "Unsaved changes" while the action owns the config; when the action settles (its re-read has
  landed) the deferred save runs against the post-re-read baseline with the usual "Saving…" →
  "Saved." If the action fails, the queued save never runs — an unconfirmed outcome never writes.
  A write already in flight lands before the move (save-before-move is the order that cannot
  clobber), and a failed re-read closes the window disarmed, so the deferred save writes nothing
  (the "never write a config we didn't read" rule holds before, during, and after any move).
  (Behavior verified at the Wave 3 SHIP sync — config-ui README gap-log entry 30.)
- **Load failure is not a save failure:** if the settings never loaded, the bar shows `cfg.load-failed`
  ("Couldn't load the settings — refresh the page to try again."), Save stays disabled, the form shows the
  STRUCTURE §5 defaults, and `updatePluginConfiguration` is never called — never write a config never read.
  No "Unsaved changes" state appears until a successful load, and the pairing hero tells the same honest
  story (§3.1) instead of asserting "Codie isn't set up yet."
- Pairing/unpair/TestReaction are actions, not saves — they persist immediately and ignore the bar. Saving
  form data never re-runs pairing. (Exception: an address-save failure reports in the pairing panel as
  `pair.err-address` — §3.1 — because the failed action *was* a persist.)
- On successful save where tool settings changed: transient note in *Questions & memory*:
  "Updating Codie's question tools — changes take effect when Codie starts a new chat." (Q15 surfaced.)
- Validation failure rule (stolen, proven): **every field that can be invalid lives in an advanced
  disclosure — a failed save opens that disclosure and focuses the field**, and the save bar reads
  "Couldn't save — check {field label(s)}." (`cfg.save-failed`). The user is never left hunting for the
  red thing. If the server's validation errors carry no field labels, the bar falls back to
  `cfg.save-error` ("Couldn't save — {reason}") — never a dangling "check .".
- Range clamps mirror §5 config values; out-of-range input clamps on blur with no drama (the input just
  settles to the boundary value). **Empty is out of range too:** an empty numeric field reads as 0 and
  clamps into the field's range on read and on save — it never serializes an illegal 0 (interval → 30,
  cap → 1, frame width → 64; all 16 numeric inputs audited — REVIEW-USERTEST-R2), while a field whose
  minimum is 0 (e.g. dialog offset) stays 0.

---

## 8. Copy table (every action & status string)

i18n keys included — the sibling ships localized strings and this page should not be the reason we can't.
`{…}` = interpolation.

Ratified at the 2026-11-24 docs sync: the keys marked **[ratified]** below were gap-reported by the
config-ui build (README gap log entries 22–26) and are now part of this table; their strings are unchanged
from what shipped. Copy the spec was genuinely silent on stays out — see *Remaining gaps* and *Open
spec decisions* at the end of this section.

### Actions (button/link labels)
| Key | String |
|---|---|
| `act.find` | Find my Codie |
| `act.use-address` | Use this address |
| `act.use-this` | Use this one |
| `act.search-again` | Search again |
| `act.start-pairing` | Start pairing |
| `act.pair` | Pair |
| `act.cancel` | Cancel |
| `act.try-again` | Try again |
| `act.check-again` | Check again |
| `act.change-address` | Change address |
| `act.test` | Send a test comment |
| `act.test-again` | Send another |
| `act.test-sending` | Sending… |
| `act.unpair` | Unpair |
| `act.keep-pairing` | Keep pairing |
| `act.dismiss` | Dismiss |
| `act.save` | Save |
| `act.save-again` | Save again |
| `act.show-all` | Show all |
| `act.technical` | Technical details |

### Pairing flow
| Key | String |
|---|---|
| `pair.hero-title` | Codie isn't set up yet. |
| `pair.hero-body` | Point the plugin at your Codie on this network, then pair with the code shown on its screen. |
| `pair.searching` | Looking for your Codie on the network… |
| `pair.search-empty` | No Codie found nearby. Type its address instead (like http://192.168.1.253:8081). |
| `pair.search-failed` | Couldn't search the network. Try again. **[ratified]** |
| `pair.device-row` | {name} · {host} |
| `pair.checking` | Checking your Codie… |
| `pair.unreachable` | Can't reach Codie at {url}. Make sure it's powered on and on the same network as your Jellyfin server. |
| `pair.firmware-title` | Your Codie needs an update first. |
| `pair.firmware-body` | This plugin needs Codie firmware that supports memory-free comments and question answering. Update your Codie in the Codie app, then press Check again. |
| `pair.firmware-meta` | Found firmware {current} · needs {required} |
| `pair.firmware-hold` | Paired, but your Codie needs an update. Pairing is held until the update is installed. |
| `pair.signed-out` | Your Codie isn't signed in. Open the Codie app on the device, sign in, then press Check again. |
| `pair.ready` | Codie found — {name}. Let's pair. |
| `pair.stay-paired` | Stay paired |
| `pair.stay-paired-hint` | Off: the pairing expires in 12 hours and asks for a code again. |
| `pair.code-prompt` | Your Codie is showing a 6-digit code on its screen. |
| `pair.code-label` | Pairing code |
| `pair.verifying` | Pairing… |
| `pair.err-code` | That code doesn't match. Check your Codie's screen and try again — the code changes now and then. |
| `pair.err-expired` | That code has expired. Press Start pairing again for a fresh one. |
| `pair.err-busy` | Your Codie is busy right now. Give it a few seconds and try again. |
| `pair.err-skew` | Your server's clock is off, so Codie won't trust it. Fix the server's time (NTP), then try again. |
| `pair.err-skew-meta` | Off by about {minutes} minutes · Codie tolerates 5. |
| `pair.err-generic` | Pairing didn't work — {reason}. Try again. |
| `pair.err-address` | Couldn't save the address — try again. **[ratified]** |
| `pair.done` | Paired. Codie is ready. |
| `pair.done-hint` | Let's hear it — send a test comment. |
| `pair.unpair-title` | Unpair Codie? |
| `pair.unpair-body` | Codie stops commenting and asking questions. The pairing, the question tools, and any memory cards are removed from the device. |
| `pair.unpaired` | Unpaired. Codie is ready to pair again. |

### Status rows
| Key | String |
|---|---|
| `st.ok` | Codie is here — all set. |
| `st.attention` | Codie is here, with one thing to sort out. |
| `st.down` | Codie isn't answering. |
| `st.checking` | Checking in with Codie… |
| `st.paired-permanent` | Paired to {name} · {host} — remembers this pairing |
| `st.paired-session` | Paired to {name} · {host} — this pairing expires {when} |
| `st.expiring-soon` | This pairing expires soon — pair again to keep Codie commenting. |
| `st.offline` | Codie is offline |
| `st.offline-retry` | We'll keep trying. |
| `st.offline-gave-up` | We stopped trying after {minutes} minutes. Press Try again when it's back. |
| `st.qa-ready` | Questions & answers: ready |
| `st.qa-connecting` | Questions & answers: connecting… |
| `st.qa-down` | Questions & answers: not connected — Codie can still comment, but won't answer questions about the movie. |
| `st.watching` | Watching now: {title} ({year}) |
| `st.watching-with` | with {users} |
| `st.session-count` | {count} comments so far this session |
| `st.last` | Last comment {when}: “{text}” |
| `st.last-thinking` | Codie is thinking about a comment… |
| `st.skew-warn` | Your server's clock is off by about {minutes} minutes. |
| `st.skew-blocked` | Your server's clock is off by about {minutes} minutes — Codie will refuse to talk until it's fixed. |
| `st.skew-tolerance` | Codie tolerates 5 minutes. |
| `st.error` | Last hiccup {when}: {message} |

### Test reaction
| Key | String |
|---|---|
| `test.pending` | Asking Codie to say something… |
| `test.thinking` | Codie is thinking… |
| `test.said` | Codie said, just now: |
| `test.busy` | Codie is busy talking. Try again in a few seconds. |
| `test.timeout` | Codie heard it but took its time — it might still say something. |
| `test.failed` | Didn't work this time — {reason}. |
| `test.gate-tooltip` | Waiting for the Codie update **[ratified]** |

### Settings labels & notes (selected — the full field labels are self-evident from §4; these are the notes that carry voice)
| Key | String |
|---|---|
| `cfg.watch-empty` | Nothing yet — pick at least one library. |
| `cfg.watch-users-note` | Codie only comments for the people you tick. |
| `cfg.schedule-summary-always` | Always |
| `cfg.chatty-off` | Codie stays quiet. Test comments still work. |
| `cfg.chatty-summary` | Codie will comment about every {interval}, up to {cap} times an hour. |
| `cfg.chatty-summary-custom` | Custom timing (set below). |
| `cfg.quiet-appended` | and stays quiet while people are talking. |
| `cfg.dialog-note` | Codie holds back when there's dialog in the last few seconds. |
| `cfg.retention-warning` | By default Codie's comments leave no trace on the device — no diary entries, no chat history. Chat or Full means comments pile up in Codie's conversation memory and can push out your own chat. |
| `cfg.ambient-interrupt` | Let comments cut Codie off mid-sentence |
| `cfg.ambient-interrupt-hint` | Off is politer and safer — if Codie is busy, the comment is simply skipped. |
| `cfg.diag-interrupt` | Test comments cut in immediately |
| `cfg.reaction-tools` | Let Codie use its question tools while commenting (experimental) |
| `cfg.reaction-tools-hint` | Off is safer — with this on, Codie occasionally calls tools mid-reaction. |
| `cfg.style-hints` | Anything Codie should keep in mind when commenting (optional) |
| `cfg.style-count` | {count} / 500 |
| `cfg.subs-context` | Give Codie the recent dialog |
| `cfg.subs-lookbehind` | See this much dialog before |
| `cfg.subs-lookahead` | and after |
| `cfg.subs-offset` | Dialog timing fix (seconds) |
| `cfg.subs-offset-hint` | Jellyfin's per-player subtitle delay is invisible to this plugin. If Codie comments out of step with the dialog, nudge this. |
| `cfg.blocked-words` | Words Codie shouldn't read out (one per line) |
| `cfg.blocked-note` | This filters the dialog text we send. The picture we send is not filtered — burned-in subtitles and on-screen text reach Codie as they are. |
| `cfg.max-chars` | Send at most {n} characters of dialog |
| `cfg.tools-enable` | Let Codie answer questions about what you're watching |
| `cfg.tool-now` | What's playing now |
| `cfg.tool-moments` | What just happened (the last few minutes) |
| `cfg.tool-dialog` | What was said a minute ago |
| `cfg.tools-freeze` | Tool changes take effect when Codie starts a new chat. |
| `cfg.integration-id` | This plugin's ID on the device: {id} |
| `cfg.context-feed` | Keep Codie looking at the screen |
| `cfg.context-feed-hint` | While you watch, Codie sees the current picture for about {ttl} seconds at a time — so it can answer even when it forgets to ask. |
| `cfg.watchlog-lookback` | Remember dialog for {n} seconds |
| `cfg.watchlog-entries` | Keep up to {n} moments |
| `cfg.memory-cards` | Let Codie remember what you watched together |
| `cfg.memory-cards-hint` | A little more personal, a little more clutter — written to Codie's memory. |
| `cfg.ffmpeg` | ffmpeg location |
| `cfg.ffmpeg-hint` | Leave empty to use Jellyfin's own ffmpeg. |
| `cfg.frame-width` | Picture width sent to Codie (pixels) |
| `cfg.frame-quality` | Picture quality |
| `cfg.frame-quality-hint` | Starting point — if the picture is too big to send, the plugin quietly steps down from here. |
| `cfg.frame-timeout` | Give up after {n} seconds |
| `cfg.cache-dir` | Temporary files folder |
| `cfg.load-failed` | Couldn't load the settings — refresh the page to try again. **[ratified]** |
| `cfg.save-failed` | Couldn't save — check {fields}. |
| `cfg.saved` | Saved. |
| `cfg.saving` | Saving… |
| `cfg.unsaved` | Unsaved changes |
| `cfg.tools-updating` | Updating Codie's question tools — changes take effect when Codie starts a new chat. |

Error-plain-reason mapping (`{reason}` / `{message}` placeholders fill from `lastError.kind`):
`network` → "Codie didn't answer" · `signature` → "Codie didn't trust the request" · `clock-skew` → the
skew strings · `device-busy` → "Codie was busy" · `ffmpeg` → "couldn't grab a picture from the file" ·
`timeout` → "it took too long" · `409` → "Codie remembered an older attempt" · fallback → "something went
wrong on our side". Raw detail always appended to Technical details.

### Headings & inline labels (ratified gap keys — all **[ratified]**, entry 26)

Wired via `data-i18n` at every spot the §2 skeleton / §4.2 / §9.3 prescribe the words.

| Key | String | Source |
|---|---|---|
| `head.your-codie` | Your Codie | §2 card 1 h2 |
| `head.what-it-watches` | What it watches | §2 card 2 h2 |
| `head.how-chatty` | How chatty | §2 card 3 h2 |
| `head.only-certain-times` | Only at certain times | §2 disclosure summary / §9.3 |
| `head.fine-tune-timing` | Fine-tune timing | §2 fine-tune disclosure |
| `head.advanced` | Advanced | §2 h3 |
| `head.comment-behavior` | Comment behavior | §2 details summary |
| `head.subs-filters` | Subtitles & filters | §2 details summary |
| `head.questions-memory` | Questions & memory | §2 details summary |
| `head.picture-codie-sees` | Picture Codie sees | §2 details summary |
| `cfg.ambient-enabled` | Codie comments while you watch | §4.2 row 1 (`AmbientEnabled`) |
| `cfg.quiet-skip` | Doesn't talk over dialog | §4.2 row 3 (`SkipWhenDialogRecent`) |
| `cfg.comment-language` | Comment language | §2 / §4.2 row 4 (`CommentLanguage`) |

**Remaining gaps (explicitly noted, not ratified):** the bare unit suffix **"seconds"** next to *See this
much dialog before/after* and *Seconds at a time* — suggested key `cfg.seconds-suffix`, still hardcoded in
the markup (config-ui README entry 27); and the Technical details row label **"Pairing errors"** — no key
and no source anywhere in this spec (entry 26's punter). Both need a spec-owner key before i18n wiring.

### FIX-1011 gap reports (open — spec owner's pen; **no new strings shipped this wave**)

1. **Precise "lists unavailable" string** — the Options-failure notice ships as a **verbatim reuse**
   of ratified `cfg.load-failed` (§11; the ratified purpose — "a server read failed, the page cannot
   show real state, refresh is the retry" — matches the failure class). The known precision gap:
   "Couldn't load the settings" under-describes when the settings loaded but the lists didn't.
   Follow-up key `cfg.lists-unavailable` (or `cfg.options-unavailable`) with three candidate strings
   and the render-slot sub-decision: **FIX-1011-DOCS-FIRST Part 1 §1.2/§1.4 — UNTIL RATIFIED**
   (nothing there is law). Interim slot = the save bar, once per failure event, both failure paths.
2. **Empty-user-set state note (optional)** — post-flip, a list with nobody ticked means "follow no
   one" and reactions are silently dead until a user is picked. `cfg.watch-users-note` ("Codie only
   comments for the people you tick.") arguably covers it; if the owner wants an explicit
   nobody-ticked note (mirroring `cfg.watch-empty` for libraries), that is a **new key = gap**,
   owner's pen. Not blocking; behavior is correct either way (§11).

### Open spec decisions (post-Wave-3 user test — spec owner's call, NOT yet ratified)

**Failed-Unpair copy (REVIEW-USERTEST-W3-R3 observation, gap-class like entries 23/25).** A failed
Unpair renders §7's `cfg.save-error` — "Couldn't save — something went wrong on our side" — in the save
bar (`app.js:1610`, unpair catch), while §8 has **no unpair-failure key** and the pairing panel stays
silent. Honest-failure tone, wrong verb: nothing was saved, and the fact worth telling is that **the
pairing was kept** (Unpair answers non-2xx on cleanup failure; the server does not clear credentials —
§11). Two sub-deisions: which key/copy, and where it renders — §7 says pairing/unpair actions "ignore
the bar", so an action failure landing in the bar is itself part of the question. Candidate strings,
**UNTIL RATIFIED** (gap-report style — nothing below is law):

| Candidate | Key | String (composes with the §8 error-plain-reason map) |
|---|---|---|
| A — current slot, verb-corrected | `pair.err-unpair` | "Couldn't unpair — {reason}." → "Couldn't unpair — something went wrong on our side." |
| B — pairing panel, `pair.err-*` pattern | `pair.err-unpair` | "Couldn't unpair — {reason}. Codie is still paired — try again." |
| C — names the device-side residue | `pair.err-unpair` | "Couldn't finish removing Codie's question tools — {reason}. Codie is still paired; try again." |

Whoever ratifies also decides: the render slot (save bar, pairing panel, or both), and whether
`{reason}` reuses the §8 error-plain-reason mapping as-is (fallback "something went wrong on our
side") or wants an unpair-flavored fallback. Until then the shipped behavior stands as observed,
not as spec.

---

## 9. Visual direction (Jellyfin 10.10 Dashboard dark)

Principle: this page is a tenant of the Jellyfin dashboard, not a visitor. It borrows the dashboard's
gravity — dark, dense, quiet — and spends its expressiveness on exactly three moments: the pairing
handshake, the status dot, and the test quote. Everything else is furniture, and good furniture doesn't
announce itself.

### 9.1 Color tokens (scoped under `#codie-companion`)

| Token | Value | Use |
|---|---|---|
| `--codie-surface` | `#202020` | card background (one step above the dashboard's `#101010` canvas — the step IS the elevation; no drop shadows in dark chrome) |
| `--codie-surface-2` | `#292929` | nested surfaces: quote block, disclosure bodies, code field |
| `--codie-border` | `rgba(255,255,255,0.08)` | hairline card borders |
| `--codie-text` | `rgba(255,255,255,0.92)` | primary text |
| `--codie-muted` | `rgba(255,255,255,0.7)` | notes, secondary rows (70% — keeps 4.5:1 on `#202020`; never go below this) |
| `--codie-accent` | Jellyfin primary `#00A4DC` (theme-driven where the dashboard exposes it) | primary buttons, focus rings, selected preset |
| `--codie-ok` | `#66bb6a` | status dot ok |
| `--codie-warn` | `#ffb300` | attention: skew-warn, session expiry, busy |
| `--codie-error` | `#ef5350` | broken: offline-hard, gate, skew-blocked, save failure |
| `--codie-idle` | `rgba(255,255,255,0.4)` | dot neutral / disabled |

Status dot = the sibling's dot pattern: 10px circle before the headline line, color per state, 150 ms
color crossfade. It is the only "tray icon" this product has in Jellyfin — it must read at a glance.

### 9.2 Type & spacing

- Font: whatever the dashboard loads (Roboto in stock Jellyfin) — inherit, never override family.
- Scale: page card h2 17px/600 · headline status line 15px/500 · body & labels 14px · notes 13px ·
  quote block 17px/400 · code input 28px · Technical details 12px.
- Spacing grid: 4px base. Card padding 20px 24px · card gap 16px · row gap 8px · label→control 6px ·
  section (Advanced h3) top margin 32px.
- Radii: cards 8px · nested surfaces & inputs 4px (inherit Jellyfin input styling where used) · dot 50%.
- Width: page content `max-width: 860px`, left-aligned within the dashboard's content area (matches
  dashboard settings pages' measure; don't stretch rows across a 27" monitor).

### 9.3 Component vocabulary

- **Card**: `--codie-surface`, 1px `--codie-border`, radius 8. No shadow. (A shadow here would claim
  elevation it doesn't have — the dashboard has no light source, so depth is surface steps only.)
- **Disclosure (`<details>`)**: summary with a 7px chevron that rotates 90° (150 ms) when open — the
  sibling's summary pattern. Fine-tune disclosures show their live summary value next to the label
  ("Only at certain times — Always").
- **Segmented control**: 3 equal buttons in a bordered strip; selected = accent-tinted background
  (`rgba(0,164,220,0.18)`) + accent text + 2px bottom accent bar. Radio semantics + keyboard arrows.
- **Toggle**: Jellyfin's `emby-checkbox` switch styling. Descriptions under the label, `--codie-muted`.
- **Checkbox lists** (libraries/users/types): `checkboxContainer-withDescription`, scroll box with 1px
  border on `--codie-surface-2`, 240px max-height.
- **Buttons**: Jellyfin `emby-button`; primary = accent fill (white text), secondary = outline, danger =
  red outline (filled red only inside the unpair dialog). Min height 36px desktop / 44px touch.
- **Managed/secret fields**: never inputs. A facts row: "Pairing secret — stored" + scope + expiry +
  **Unpair** action. `local_secret` is never rendered, not even masked — a masked value is still a field,
  and a field implies editing. `user_id`/session id may show truncated in Technical details only.
- **Quote block** (test result): `--codie-surface-2`, left accent bar 3px, radius 4, padding 12 16.
  This is the one object on the page allowed to feel like a thing — it has a left edge that carries weight.

### 9.4 Motion (every animation must explain something)

| Moment | Motion | Curve / duration |
|---|---|---|
| dot state change | color crossfade | 150 ms linear |
| dot checking | opacity pulse 1→0.5→1 | 1.2 s ease-in-out, loop only during actions |
| pairing step change | outgoing fades -8px, incoming arrives from +8px (forward) / −8px (back) | 200 ms `cubic-bezier(0.2,0,0,1)` |
| test quote arrival | opacity 0→1, translateY 4→0 | 240 ms `cubic-bezier(0.2,0,0,1)` |
| disclosure chevron | rotate 90° | 150 ms ease-out |
| save status text | crossfade in place (no slide — it's not traveling) | 150 ms |
| row add/remove (status) | height/opacity | 180 ms ease-out |

Nothing over 300 ms. No bounce, no shake on error (an error is information, not an assault). Reduced
motion: all of the above collapse to instant state swaps (`prefers-reduced-motion: reduce`).

---

## 10. Responsive & accessibility

- **Desktop-first**: single column at all widths (the page is one column by design — two columns would
  split the four questions). ≥1280px may let status rows lay out label/value pairs on one line; below
  that, value wraps under label.
- **Mobile-tolerant** (< 600px): cards go full-bleed with 16px padding; segmented control stacks to three
  full-width buttons; code input stays 28px and centers; buttons/inputs min-height 44px; save bar sticks
  to the bottom with `env(safe-area-inset-bottom)` padding; checkbox lists cap at 40vh scroll.
- **A11y**:
  - All status/result lines `role="status" aria-live="polite"`; the test result is the announcement that
    matters and must read the full quote (screen reader reads the quote block once).
  - Status dot `aria-hidden` — the headline line carries the state in words.
  - Focus ring: 2px accent outline, 2px offset, on every interactive element (Jellyfin's own or ours).
  - The pairing panel is one logical region (`aria-labelledby` its heading) so "pairing failed" makes sense
    when read linearly; code field has a real `<label>`.
  - Keyboard: segmented control arrow-keys; dialogs trap focus and restore it to the invoker (unpair).
  - Contrast floor 4.5:1 for all text (tokens above are chosen to hold it on `#202020`).
  - Touch targets ≥ 44px on touch breakpoints; ≥ 36px desktop.

---

## 11. Page ↔ server contract (what the page needs from `CodieApiController`)

Design-level; shapes may be renamed in implementation but states may not be added or dropped without
sending them back here.

```
GET  /CodieCompanion/Status            → Status (below)
GET  /CodieCompanion/Options           → { libraries: [{ id, name }], users: [{ id, name }],
                                           languages: [{ code, name }], integrationId }
                                    | 500 { errCode: "options-unavailable" }  (FIX-1011 fail-loud:
                                           never a 200 with partial/empty lists — see below)
POST /CodieCompanion/Discover          → { error }   (Wave 3 v1: manual-address-only — the shipped
                                           controller always answers non-2xx { error }; it never
                                           returns a list and NEVER [] — see Discover below)
POST /CodieCompanion/Pair/Begin        { deviceId | baseUrl }   → { ok } | { errCode }
POST /CodieCompanion/Pair/Confirm      { code, authScope }      → { ok } | { errCode }
POST /CodieCompanion/Pair/Cancel       —                        → { ok }
POST /CodieCompanion/Unpair            —                        → { ok } | non-2xx (device-side
                                           cleanup failed; the pairing is kept)
POST /CodieCompanion/TestReaction      —                        → { ok }   (async; see lastTest)
                                                    | non-2xx { errKind } (immediate rejection)
Save = standard ApiClient.updatePluginConfiguration
```

The page sends `{ deviceId }` to Pair/Begin only when a Discover result was picked — reachable in
v1 only through the dev mock, since the shipped controller's Discover never returns a list; the
shipped controller reads `baseUrl` (its `PairBeginRequest` carries `baseUrl` only).

**`GET /Options` (Wave 3).** Library/user/language lists for the "What it watches" section plus
this plugin's `integrationId` (generated once at Pair/Confirm; GET never writes config — a read
must not race a save). Language codes are two-letter ISO (what the reaction prompt and subtitle
matching consume).

**Empty-set semantics (owner-ratified FIX-1011 flip; WAVE3-SPEC §2g's old "= ALL" sentence is
behaviorally superseded — its replacement wording is pending the owner's pen, see the FIX-1011
docs-sync report).** `EnabledLibraries: []` and `EnabledUsers: []` = **NONE** — the plugin reacts
to **nothing** until the owner explicitly picks (a shared server must never react to a friend's
playback by default). This is the opposite of the pre-FIX-1011 "empty = ALL" pin; §4.1's prose
("Codie simply comments on nothing" / "Codie only comments for the people you tick") already
describes the ratified truth and is normative here. `ItemTypes: []` is unchanged — still all item
types. Empty is a valid (if quiet) selection, not an error: the §4.1 `cfg.watch-empty` note
("Nothing yet — pick at least one library.") is now literally accurate.

**Filter semantics ("What it watches" gate), as shipped (FIX-1011):**

- **Friend-gate / per-user filter.** `EnabledUsers` selects **who to follow**. On a shared server,
  pick just yourself and the friend is ignored; empty = follow no one (even the owner). The gate is
  byte-ordinal on ids produced by the server on **both** sides (the Options list and the playback
  capture share one canonical id format), so a listed user and the same user playing can never miss
  on a format mismatch.
- **Strict library gate.** Only the **exact picked libraries** react. A null/empty/unresolvable
  library id is **rejected** when a set is picked (the old "unresolvable allowed" allowance is
  gone). Same id-format guarantee as the user gate.
- **Playlists are SAFE (verified — the owner's blessed use case: "share 4 libraries, play via
  playlists").** Playlist playback resolves to the media's underlying **library**: Jellyfin
  playlists hold `LinkedChild` references (playlists are references, not parents — items keep their
  own library parent chain), so the library capture (`GetCollectionFolders`, the containing
  CollectionFolder ids) resolves to the media's own library and an item from an enabled library
  reacts no matter that it was reached through a playlist. An item from a
  **disabled** library stays filtered even mid-playlist. Expected behavior, pinned by
  `EnabledIdGateTests.PlaylistItem_InAnEnabledLibrary_ReactionAllowed` /
  `..._InADisabledLibrary_ReactionFiltered`.
- **Blessed acceptance scenario (owner's use case, live):** on the shared server, enable the 4
  shared libraries and your own user only → start playback of an item from any of those libraries
  **via a playlist** → Codie comments; the friend plays anything → Codie stays silent (even from an
  enabled library); anything played with no user picked → silent ("react to nothing").

**Options failure (FIX-1011 fail-loud — the REVIEW-WAVE3 #11 write-back, as shipped).** Any leaf
failure (users/libraries/languages) answers **500 `{ errCode: "options-unavailable" }`** (explicit
JSON, §0b pattern) — **never** a 200 with partial/empty lists (a 200 `users:[]` is
indistinguishable from genuinely-empty and would misread under the empty=NONE semantics). The page:

- shows the §8 **`cfg.load-failed`** notice ("Couldn't load the settings — refresh the page to try
  again." — **ratified copy reused verbatim**, no new string) in the save-bar status slot, once per
  failure event, on **both** the boot fetch and the post-pair `refreshOptions()` paths (the
  precise "lists unavailable" follow-up string remains an open §8 gap — FIX-1011-DOCS-FIRST Part 1
  §1.4, UNTIL RATIFIED);
- renders the degraded lists **empty and read-only** — "Everyone" is unchecked and disabled (never
  auto-asserted from a degraded/empty list), per-user and per-library boxes are disabled, and the
  `cfg.watch-empty` hint is **suppressed** (in the degraded state its "you picked nothing" claim
  would lie — the truth is "couldn't load", carried by `cfg.load-failed`; an empty-looking degraded
  list renders as "react to nothing" but is **not** a statement about the saved picks);
- preserves `EnabledLibraries`/`EnabledUsers` **verbatim on Save** (a degraded row can never write,
  however the event arrived);
- keeps `integrationId` visible: the UI falls back to `config.IntegrationId` and still renders the
  Integration-ID row on the degraded path (`renderIntegrationId()`); it is never in the error body
  (§0b).

**Status-code convention (PINNED — WAVE3-SPEC §0b; the shipped controller implements it; must be
written back here per §11's own header).** The page maps response **bodies**, not statuses:

- **Pair/Begin, Pair/Confirm, Pair/Cancel**: expected failures answer **200 `{ errCode }`**
  (matches the shipped body-first UI mapping); success → 200 `{ ok: true }`. Pair/Cancel has no
  failure path today.
- **TestReaction**: accepted → **200 `{ ok: true }`**, with the result arriving async in
  `Status.lastTest`; immediate rejection → **non-2xx `{ errKind }`** (a 200-with-error would
  resolve normally and hang `pending` until the 180 s deadline — the page reads `errKind` from
  its catch only). **`errKind` and `errCode` are two vocabularies — never merged.**
- **Unpair**: 200 `{ ok: true }` ONLY after device-side cleanup succeeded (catalog + memory
  cards); any failure → **non-2xx** (the page has no `result.ok` check — a 200-with-error would
  report "unpaired" while the F20 catalog survives) and the server keeps the pairing.
- **Status**: full object always, **never `errCode`**; on throw the page re-polls.
- **Every non-2xx body from the controller is explicitly JSON** `{ errCode }` (or `{ errKind }`
  for TestReaction) — per-action try/catch, never MVC's default problem-details/HTML (the page's
  `await r.json()` is unguarded: a non-JSON body throws before status/body attach and Pair
  silently maps to `unreachable`). **Carve-out (REVIEW-WAVE3 🟢14): MVC's automatic model-binding
  400 for a malformed `[FromBody]` on Pair/Begin|Pair/Confirm still answers
  ValidationProblemDetails with no `errCode` — the client always sends typed bodies, and a missing
  `errCode` maps to `unreachable`; the class-doc "EVERY non-2xx" claim carries this one
  exception.** Jellyfin's own 401 body lacks `errCode` — acceptable, named so nobody "fixes" it
  later.

**Q18 mapping (server-internal — no page state; recorded here because WAVE3-SPEC §4 folds it into
this sync).** Capture's `SubtitleWindow.Status` converts at the plugin boundary (Reactions never
sees the enum; `DialogWindow` is not widened): `Ok` → dialog window; `NoSubtitleFound` → null
(frame-only); `BitmapSkipped` → null (frame-only); `ExtractionFailed` → frame-only **+ logged
warning**; `ParseFailed` → frame-only **+ logged warning**. Null window → frame-only reaction;
empty window → `NoDialog` skip (the Reactions filter contract). The page renders none of this —
it exists so nobody re-derives the mapping from the UI's silence.

`Status` (every field has a named UI state above):

```
{ paired: bool,
  device: { name, baseUrl, userId, sessionIdFragment, authScope, expiresAt? },
  gate: "ok" | "firmware-too-old" | "not-signed-in",  firmware: { current?, required? },
  reachable: bool, reconnect: "forever" | "bounded", reconnectGaveUp: bool,
  executor: "connected" | "connecting" | "disconnected" | "disabled", deadPeer: bool,
  nowWatching: { title, year, users, count } | null,
  lastReaction: { at, text, turnState: "pending"|"done"|"failed" } | null,
  lastTest:    { at, state: "pending"|"success"|"busy"|"timeout"|"failed", text?, errKind? } | null,
  lastError:   { kind: "network"|"signature"|"clock-skew"|"device-busy"|"ffmpeg"|"timeout"|"conflict"|"other",
                 message, at } | null,
  clockSkewSeconds: int | null }
```

`errCode` values for Pair/Begin & Pair/Confirm map 1:1 to the `pair.err-*` strings:
`wrong-code` · `code-expired` · `device-busy` · `clock-skew` · `firmware-too-old` · `not-signed-in` ·
`unreachable` · `other`. **`options-unavailable`** is the Options endpoint's sole `errCode`
(FIX-1011) — the page maps it to the §8 `cfg.load-failed` notice regardless of slot; it has no
`pair.*`/`st.*` vocabulary entry and never carries `errKind` (TestReaction-only) or `integrationId`.

`Discover` outcomes map to §3.1 states: a non-empty list → `search-results`; an empty list →
`search-empty`; `{ error }`, an HTTP failure, or a timeout (6 s deadline) → `search-failed`. The
`{ error }` branch has a UI; a failed search is never rendered as "No Codie found nearby".
**v1 production truth (WAVE3-SPEC §0b): the shipped controller is manual-address-only and always
answers non-2xx `{ error }` → `search-failed` — it never returns a list and never `[]`.** The
list/empty branches stay in this contract for a future mDNS version (v1.1) and are exercised by
the dev mock only.

**Dev harness (implementation, not part of the contract).** The mock backend and the state-preview panel
activate only when the page URL carries `?dev=1` — exact match on the value `1`; any other value
(`?dev=0`, `?dev=01`, bare `?dev`, `?dev=false`) or no query leaves the page production: real `ApiClient`,
no fetch interception, no harness hooks, no dev panel. Production embeds must not add the query.

---

## 12. Explicit non-goals for this page

- No dashboard-style graphs, no uptime meters, no log tail (Technical details + Jellyfin's own logs cover
  support). This is a fun product; monitoring chrome would lie about what it is.
- No second trigger surface (F16): TestReaction is the only button that makes Codie speak, and it is
  labeled as a test, not a feature.
- No raw credential editing anywhere, ever.
- No wizard-as-separate-route: the pairing flow lives inside the card so the user never loses the page.
