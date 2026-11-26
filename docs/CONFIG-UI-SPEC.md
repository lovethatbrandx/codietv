# Codie Companion — Jellyfin config page: interaction & visual spec

Deliverable for the frontend dev of `Jellyfin.Plugin.CodieCompanion/Configuration/configPage.html`.
Everything a state can be in is named here. If you find yourself inventing a state, stop and send it back.

Companion to: `STRUCTURE.md` (§5 field list is settled — this spec is the UX over it), F-items, and the
sibling settings UI (`CodieGameBuddySource-…/renderer/settings.*`) whose pairing flow, status dot pattern,
disclosure rhythm, and error-open-the-right-panel behavior are deliberately reused.

Scope: one page. HTML + CSS + vanilla JS, embedded resource, saved through Jellyfin's standard plugin
config mechanism. Jellyfin 10.10 Dashboard, dark theme, desktop-first, mobile-tolerated.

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

Page title: **Codie Companion** (Jellyfin renders the plugin display name in the dashboard chrome; the page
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
| `unconfigured` | no `DeviceBaseUrl` saved | **Hero:** "Codie isn't set up yet." Body: "Point the plugin at your Codie on this network, then pair with the code shown on its screen." | **Find my Codie** (primary) · address field + **Use this address** |
| `searching` | Discover in flight (max 6 s) | "Looking for your Codie on the network…" + live dot | **Cancel** |
| `search-empty` | Discover returned nothing | "No Codie found nearby. Type its address instead (like http://192.168.1.253:8081)." | address field + **Use this address** (primary now) · **Search again** |
| `search-results` | Discover returned ≥1 | Rows: "{name} · {host}" | per row **Use this one** · address field still visible below ("Type an address instead") |
| `checking` | URL set, reachability/capability probe in flight | "Checking your Codie…" | — (address editable inline via **Change address**) |
| `unreachable` | probe failed (timeout/refused) | "Can't reach Codie at {url}. Make sure it's powered on and on the same network as your Jellyfin server." | **Try again** · **Change address** |
| `firmware-gated` | capabilities below floor (F18) | **"Your Codie needs an update first."** Body: "This plugin needs Codie firmware that supports memory-free comments and question answering. Update your Codie in the Codie app, then press Check again." Meta line: "Found firmware {current} · needs {required}" | **Check again** · **Change address**. **No code entry is offered — hard gate.** |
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
  save allowed but the note persists until chosen — Codie simply comments on nothing).
- **Users**: "Everyone" master checkbox (default on, checked = list greyed but visible) + per-user
  checkboxes. Note: "Codie only comments for the people you tick."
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
  unit suffix span. Editing any = preset highlight cleared, summary switches to "Custom timing".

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
  whenever paired (and in `firmware-gated` as disabled with tooltip "Waiting for the Codie update").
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
  left of the button: "Unsaved changes" (after any edit) → "Saving…" → "Saved." / "Couldn't save — {reason}"
  with a **Save again** button on failure (Game Buddy footer pattern).
- Pairing/unpair/TestReaction are actions, not saves — they persist immediately and ignore the bar. Saving
  form data never re-runs pairing.
- On successful save where tool settings changed: transient note in *Questions & memory*:
  "Updating Codie's question tools — changes take effect when Codie starts a new chat." (Q15 surfaced.)
- Validation failure rule (stolen, proven): **every field that can be invalid lives in an advanced
  disclosure — a failed save opens that disclosure and focuses the field**, and the save bar reads
  "Couldn't save — check {field label(s)}." The user is never left hunting for the red thing.
- Range clamps mirror §5 config values; out-of-range input clamps on blur with no drama (the input just
  settles to the boundary value).

---

## 8. Copy table (every action & status string)

i18n keys included — the sibling ships localized strings and this page should not be the reason we can't.
`{…}` = interpolation.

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
POST /CodieCompanion/Discover          → [{ name, host, deviceId }]            | { error }
POST /CodieCompanion/Pair/Begin        { deviceId | baseUrl }   → { ok } | { errCode }
POST /CodieCompanion/Pair/Confirm      { code, authScope }      → { ok } | { errCode }
POST /CodieCompanion/Pair/Cancel       —                        → { ok }
POST /CodieCompanion/Unpair            —                        → { ok }
POST /CodieCompanion/TestReaction      —                        → { ok }   (async; see lastTest)
Save = standard ApiClient.updatePluginConfiguration
```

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
`unreachable` · `other`.

---

## 12. Explicit non-goals for this page

- No dashboard-style graphs, no uptime meters, no log tail (Technical details + Jellyfin's own logs cover
  support). This is a fun product; monitoring chrome would lie about what it is.
- No second trigger surface (F16): TestReaction is the only button that makes Codie speak, and it is
  labeled as a test, not a feature.
- No raw credential editing anywhere, ever.
- No wizard-as-separate-route: the pairing flow lives inside the card so the user never loses the page.
