# CodieTV — Jellyfin config UI (Wave 1 frontend)

Standalone, no-build-step implementation of `docs/CONFIG-UI-SPEC.md` for
`Jellyfin.Plugin.CodieCompanion/Configuration/configPage.html`. Vanilla JS +
CSS, relative asset paths, Jellyfin Dashboard conventions (`emby-*` vocabulary,
dark tokens, 4px grid). Secrets (`local_secret`) are never rendered — not even
masked.

## Files

| File | Role |
|---|---|
| `index.html` | Page skeleton: card 1 (pairing/status/TestReaction + connection details + technical details), What it watches, How chatty, Advanced (4 `<details>` cards), sticky save bar, unpair dialog |
| `config.css` | All styling scoped under `#codie-companion`: spec §9 tokens, type scale, component vocabulary, §9.4 motion table, §10 responsive + reduced-motion |
| `strings.js` | §8 copy table 1:1 (i18n keys), `{var}` interpolation, human-interval formatter, error-plain-reason mapping. Gap-fill keys clearly marked |
| `app.js` | All behavior: the 13-state pairing machine (12 spec states + shipped `search-failed`) + failure overlays, status face rows (§5.1), TestReaction 8-state machine (§6), chattiness presets, schedule, save model (§7), unpair dialog, 10 s/1 s polling (§5.3) |
| `mock.js` | Mock backend implementing the §11 contract with scriptable state (fetch interception + `ApiClient` shim). **Active only with `?dev=1`** — without it the page talks to the real controller and it self-gates, GUID-validates its config calls, and fakes the auth-token path |
| `dev-preview.js` | DEV-ONLY state-preview panel. Renders nothing unless opened with `?dev=1` |
| `dev-dashboard-shim.html` | DEV-ONLY repro shim for the Jellyfin 10.11 dashboard-CSS collision (see "Fix log" below): loads the real 10.11 `emby-checkbox.scss` rules **before** `config.css` + representative checkbox rows in a 600px panel. Not embedded (csproj whitelist), never ships |

## Run / demo

No build step. Either:

- **Standalone demo**: open `index.html?dev=1` directly (file:// works — the mock
  backend activates only under `?dev=1` and intercepts `window.fetch`, no network
  needed), or
- serve the folder: `python -m http.server 8741` → `http://127.0.0.1:8741/index.html?dev=1`
- **Without `?dev=1` the page is the production page**: real `ApiClient`
  (plugin GUID, token-authenticated §11 calls), real controller, no mock, no
  harness — that is the state to embed in Wave 3.

Add **`?dev=1`** to the URL for the dev state-preview panel (the dashed magenta
striped panel on the right — obviously not the product). It arms after the page
boots and can jump the UI directly to every state, plus run scripted end-to-end
flows against the mock.

If you edit files while testing, hard-reload (Ctrl+Shift+R) or use a fresh
port — a plain reload may serve heuristic-cached JS and look like your edit
didn't apply.

Real-flow smoke test (no harness): **Find my Codie** → **Use this one** →
**Start pairing** → type any 6 digits (e.g. `123456`) → **Pair** (or Enter) →
status face appears with "Paired. Codie is ready." → **Send a test comment** →
quote block. **Connection details** → **Unpair** → dialog → back to pairing with
the address preserved.

## States reachable from the harness

**Pairing (13 + gate variants + overlays)** — `unconfigured`, `searching`,
`search-empty`, `search-failed` (honest Discover failure + Retry), `search-results`,
`checking`, `unreachable`, `firmware-gated`
(pre-pair), `firmware-gated` (post-pair hold, "Paired, but your Codie needs an
update."), `device-signed-out`, `ready`, `code-entry`, `verifying`, `paired`
(success moment). Overlays on code-entry: wrong code (field selected, focus
kept), code expired (reverts to ready), device busy (amber), clock skew (amber +
icon; magnitude line only when the server measured a skew — both variants
harness-jumpable), generic failure. A boot-time load failure renders the honest
load state (see "Gap log round 2" entry 23, `cfg.load-failed`) in both the save bar and the pairing panel.

**Status face** — all good (permanent), session pairing (expires in 11 h),
expiring soon (< 2 h amber), QA connecting, QA down, QA disabled (row absent),
offline keep-trying, offline gave-up, firmware row while paired, watching now,
last comment, "Codie is thinking about a comment…", clock skew warn (2 min),
clock skew blocked (7 min red), last hiccup (+ working Dismiss).

**TestReaction (8)** — idle, pending, thinking, success, success with long
quote (Show all expander), busy (neutral), timeout, skew (amber + meta when
the server measured a skew — plus a no-magnitude variant), failed (plain
reason). While the firmware gate is held the button renders disabled with the
spec's tooltip (status face and both `firmware-gated` panel variants).

**Save bar** — unsaved, saving, saved, failed-check-fields (opens the right
disclosure and focuses the field), failed-generic, tools-updating note.

**Cards 2–3** — ambient off (card greys), preset Just right, custom timing,
schedule "Mon–Fri, evenings", schedule "Always", empty library selection.

**Real scripted flows against the mock** — discover → results / empty / error; pair
end-to-end success; pair → wrong code / expired / busy / clock skew / firmware
gate after verify; test → success / busy / timeout / thinking / failed /
skew; save → validation error / network error; unpair dialog; mock reset.

## Mock scripting (`window.CodieMock`)

`setScript({ discover, probe, beginResult, confirmResult, expectedCode,
testResult, testText, testErrKind, testDelayMs, saveResult, saveErrors,
skewSeconds, clockOffsetMs })`, `setStatus(patch)`, `setConfig(patch)`,
`reset()`. The UI polls `GET /CodieCompanion/Status` per §5.3 (10 s idle, 1 s
during actions), so any mock state change shows up on the next poll.
`skewSeconds` is the magnitude the mock reports alongside clock-skew outcomes
(`null` = unmeasured — the UI then renders the skew sentence without a
fabricated magnitude). `clockOffsetMs` shifts every record stamp (lastTest /
lastReaction / lastError) off the browser clock, so a server clock that lags the
browser — the REVIEW-WAVE3 🟡9 condition — is reachable in dev.

The mock mirrors the real backend where masking hid bugs:

- **Config saves FULL-replace** (`{ ...body }`), like Jellyfin's
  `BasePlugin.UpdateConfiguration` (release-10.10.z) — a stale write carrying
  `LocalSecret: ''` really does wipe the credential here too.
- **Pair/Confirm mints the credential** (`LocalSecret`, `UserId`, and a
  one-time `IntegrationId` GUID) and **Unpair clears it**, exactly like
  `DevicePairingService` (IntegrationId survives unpair, as in production).
- **`Status.paired` derives from `LocalSecret && UserId`** — the plugin's real
  `IsPaired`. A scripted `setStatus({ paired: true })` mints one so the harness
  stays coherent; `setStatus({ paired: false })` clears it.

## Wave 3 review fixes (docs/REVIEW-WAVE3.md, items @dinesh)

1. **🔴4 — post-confirm save clobbered the minted credential.** After
   Pair/Confirm succeeds, and after Unpair, the page now **re-reads** the plugin
   config (`rereadConfig` in app.js) instead of writing its boot-era object
   back: Jellyfin's `UpdateConfiguration` is a full replace, so the old
   `saveConfig(config)` PUT `LocalSecret: ''` over the just-minted secret and
   the pairing reverted within one Status poll. The re-read resets
   `savedConfig`/`dirty` so the save bar returns to a clean state; if the
   re-read itself fails the §8 `cfg.load-failed` copy is shown and **nothing is
   written** (never save a config that was not just read, §7). Same protection
   on a later Save after pairing or unpairing — the payload carries whatever the
   last read returned. The mock's merge is gone (see above), so this bug is now
   visible in dev instead of masked. **Extended by the W3 user-test round (see
   the next section): a failed re-read now also disarms Save exactly like a boot
   read-failure — before that, "nothing is written" held only until the user
   pressed Save.**
2. **🟡9 — `lastTest` adoption compared server time to browser time.**
   `reconcileTest` anchors on server-clock stamps only: the pre-send floor (the
   `at` of the last record observed before the turn) plus this turn's own
   `pending` record as the anchor once seen. A record stamped before the anchor
   belongs to an earlier turn and is never adopted, whatever the two clocks' offset.
3. **🟢12 — Options were fetched only at boot.** The Integration-ID row stays
   empty after an in-session pairing because `integrationId` is generated at
   Pair/Confirm. `setPairState` now re-fetches Options on every transition into
   `paired` (both the confirm path and a pairing observed via a Status poll) and
   re-renders the option-driven UI; if Options is unreachable the row falls back
   to `config.IntegrationId`, the same server-side value the endpoint reads.
4. **🟢13 — `nowWatching` without a year rendered "Title (null)".** The §8
   `st.watching` string is unchanged ("Watching now: {title} ({year})"); the
   composition drops the parenthetical when the server's `int?` year is
   null/undefined (same precedent as the "every a minute" article drop).

## Wave 3 user-test fixes (docs/REVIEW-USERTEST-W3.md, round 1, items @dinesh)

**One invariant, now true everywhere: a config we did not just successfully
read is never written** (§7 "never write a config never read" + the Wave-3
fixes §1 claim above). The flag is `configLoaded`, and every write path keys on
it: `markDirty` refuses (no fake "Unsaved changes"), `doSave` returns before
its first `await`, and `api.saveConfig` rejects at the single chokepoint both
write sites (`doSave`, the address persist) go through.

1. **🔴 bug 1 — post-confirm re-read failure re-opened the credential clobber.**
   `rereadConfig`'s catch showed `cfg.load-failed` but left `configLoaded`
   true, so Save stayed armed and the next manual Save PUT the boot-era config
   (`LocalSecret: ''`) over the just-minted secret → "Saved." while the pairing
   died within one Status poll. The catch now disarms **exactly like the boot
   read-failure**: `configLoaded = false`, `dirty = false`, Save disabled,
   `cfg.load-failed` in the bar. Pairing itself still stands (the server
   persisted first); the headline still says "Paired. Codie is ready." — both
   are true facts, told by different rows. Proof: `wave3-dinesh.cjs` B1a–B1e
   (his repro, forced read failure on call #2), plus his own `w3_core` A3
   record now reads `{saveDisabledAfterFail: true, saved: false, writes: 1,
   mockSecret: <minted>, flippedAfterPoll: false}`.
2. **🔴 bug 2 — mirror direction: post-unpair re-read failure let Save restore
   the cleared secret.** Same catch, same fix — with `configLoaded` false the
   payload can never carry the old `LocalSecret`/`UserId` back, so Unpair can't
   revert to Paired. The `unconfigured` panel also tells the honest §3.1 story
   now (`cfg.load-failed` hero — it previously claimed "Codie isn't set up
   yet.") while the `pair.unpaired` note keeps reporting the action that really
   did succeed. Proof: `wave3-dinesh.cjs` B2a–B2f (forced failure on read #3),
   his `w3_core` A4 record `{saved: false, mockSecret: "cleared",
   pairStateAfterPoll: "unconfigured"}`.
   **Recovery:** the §8 copy already names it — refresh the page (any successful
   read re-arms Save: boot, or a later re-read). While disarmed, edits change
   the form but the bar keeps the load copy instead of claiming unsaved
   changes — the round-1 boot-fail pattern (verify2 BUG4), now also pinned for
   the re-read path (B1c/B2d).
3. **🟡 bug 3 — the re-read's form-sync silently reset the WHOLE form.**
   `rereadConfig` now merges instead of clobbers (three-way, computed against
   the previous read baseline): the re-read is authoritative for the fields the
   **server** moved since that baseline — credentials above all, which are also
   in `SERVER_ONLY_KEYS` and can never be re-applied from local state — while
   edits the user made to any other field during the pairing window **survive
   as dirty edits against the new baseline** and the bar honestly shows
   "Unsaved changes" for them. Spec basis: §7 says pairing/unpair are actions
   that *ignore* the save bar — not that they discard it; §5/§8 give the save
   bar no "your edits were reset" state because the spec never routes one
   through there. BigHead's measured trio (interval 55→90, blocked-words
   →"", frame-quality 55→80) now reads 55 / "zombie, jump-scare" / 55 with the
   bar still "Unsaved changes" — `wave3-dinesh.cjs` B3a–B3l and his `w3_core`
   A5 record both show it.

Differential proof: the 25 new pins in `wave3-dinesh.cjs` (56 total) fail 17/25
against the pre-fix `rereadConfig` with his exact symptoms (`bar="Saved."` →
WIPED → `checking`; secret `RESTORED` → `paired`; 90 / "" / 80) and pass 56/56
post-fix, 0 console errors in dev + production boots.

## Wave 3 user-test round 2 fixes (docs/REVIEW-USERTEST-W3-R2.md, bugs 1–2 @dinesh)

**One invariant, extended from "read" to "read AFTER the move": a write never
lands between a server-side credential move and the re-read that adopted its
result.** Round 1 proved *a config we did not just successfully read is never
written*; round 2's two doors are the same clobber reached through a config
that WAS read — just read before the server moved (another session pairs or
unpairs behind the page's back) or written while the action's own round-trip
is still open. The rule now lives in exactly one place: `credWindow` in the
save-model section. The window opens before the move is requested — or before
a pairing transition observed from a Status poll is adopted — and closes only
after that move's re-read has landed. `api.saveConfig`, the single chokepoint
both write sites (`doSave`, the address persist) go through, refuses while the
window is open; `doSave` defers a click to the window's close, where the
baseline is the post-re-read config; a move waits out a write already in
flight (save-before-move is the order that cannot clobber); and a failed
action owes no re-read — its window closes without flushing, so an
unconfirmed outcome never writes. A re-read failure closes the window
disarmed (`configLoaded` false): round 1's disarm, unchanged.

1. **Bug 1 — a pairing transition observed via a Status poll never re-reads
   config.** `pollStatus` adopts the transition (a second session paired or
   unpaired) but the page config stayed boot-era, so the next Save
   full-replaced the server's credentials with pre-move state — `LocalSecret:''`
   over a minted secret (wipe) or the stale minted secret over a cleared one
   (restore) — bar "Saved.", truth flipped back within one poll. Both
   observed-transition branches now re-read through the window before any
   later write; polls without a transition never re-read. Proof:
   `wave3-dinesh.cjs` R2-1a–e (wipe direction) + R2-2a–d (mirror); his
   r2_attack P1/P2 and r2_verify V2/V3 (×2 each) green, zero console.
2. **Bug 2 — Save was not excluded while Pair/Confirm/Unpair was in flight.**
   `doSave` keyed only on `configLoaded`/`saving`, so a Save issued inside the
   action's round-trip window (0.5–2 s with a real device) carried pre-action
   config, landed after the server's credential write, and full-replaced it —
   "Saved." in both directions. The window now covers the request AND its
   re-read: such a Save is deferred, not dropped — the bar honestly keeps
   `cfg.unsaved` while the action owns the config, then runs
   `cfg.saving` → `cfg.saved` against the post-re-read baseline once the
   action settles — and `saveConfig` refuses any write that slips in. Proof:
   `wave3-dinesh.cjs` R2-3a–e (confirm) + R2-4a–f (unpair); his r2_attack
   P4/P5 and r2_verify V4/V5 green; the P5a control (Save BEFORE Pair) is
   unchanged — ordering-safe stays ordering-safe.

Differential proof: 20 of the 21 new pins in `wave3-dinesh.cjs` (77 total)
fail against the pre-fix page with his exact symptoms (zero mid-window writes
become a premature write, `Unsaved changes` becomes `Saving…`, payloads read
`EMPTY`/`STALE-MINTED`, polls flip back), and the 56 round-1 pins pass both
ways; 77/77 post-fix, 0 console errors in dev + production boots.

## Gap-fill keys (spec prose outside §8)

Copy the spec gives in prose (§1/§3/§4) but omits from the §8 table was added as
marked `GAP-FILL` keys in `strings.js`; nothing in the §8 table was reworded.

1. **Address field label** — `pair.address-label` = "Codie's address"; **"Type
   an address instead"** = `pair.type-instead` (exact §3.1 wording).
2. **Pairing region heading** — `pair.panel-title` = "Pairing" (visually hidden,
   satisfies §10 "one logical region"). State messages render as body/hero copy.
3. **Preset names** — "Chatty" / "Just right" / "Only the big moments". Read
   "Just right (default)" as annotating which preset is the default, not button
   copy. Fine-tune summary uses `cfg.timing-custom` = "Custom timing"; the main
   summary line uses `cfg.chatty-summary-custom` ("Custom timing (set below).").
4. **Fine-tune labels** — §4.2 prose ("Comment every __ seconds", "…give or
   take __ seconds", "…at most __ times an hour", "Stay quiet for __ seconds
   after dialog") became `cfg.interval/jitter/cap/quiet-window`, with the input
   rendered at the `{n}` placeholder (i18n-safe).
5. **Schedule summary rendering** — "Mon–Fri, evenings" implemented literally:
   contiguous day runs ("Mon–Fri", "Sat, Sun", "every day") + a daypart word
   derived from the start hour (5–11 mornings, 11–17 afternoons, 17–24 evenings,
   else overnight). "Always" = all days + full range.
6. **Quiet-rule sentence join** — `cfg.quiet-appended` is appended after
   dropping `cfg.chatty-summary`'s trailing period, so both §8 strings stay
   verbatim while the composed sentence stays grammatical.
7. **Firmware headline in the status face** — `st.gated` = "Your Codie needs an
   update." (exact §5.1 words; `pair.firmware-title` ends in "first." and is
   wrong in that context).
8. **Retention selects** — labels `cfg.retention-ambient` / `cfg.retention-diag`
   ("Comment/Test comment history on the device"), options None/Chat/Full =
   the §5 choice values verbatim.
9. **ReconnectPolicy / ExecutorReconnectPolicy controls** — options use §5
   prose ("Retry forever" / "Give up after {n} minutes", "Always while
   watching" / "Stop trying after" / "Never") + a minutes input; added
   `ReconnectGiveUpMinutes` and `ExecutorReconnectMinutes` value fields (the "N"
   the choices reference; STRUCTURE §5 does not name them).
10. **ContextFeedTtlMs input** — `cfg.context-ttl` = "Seconds at a time",
    edited in seconds, stored in ms (field had no label anywhere).
11. **Save failure without validation errors** — §7 "Couldn't save — {reason}"
    got `cfg.save-error` (§8 only has the `check {fields}` variant).
12. **Relative-time fragments** — "just now", "N minutes ago", "yesterday",
    "in N hours" (§5.1 examples) got `time.*` keys.
13. **Probe semantics** — §11 has no reachability/capability probe endpoint;
    "Use this address" persists `DeviceBaseUrl` immediately (pairing actions
    bypass Save) and `checking` resolves against `GET /CodieCompanion/Status`
    (1 s loop), which carries `reachable` + `gate` + device name. `Pair/Begin`
    errCodes `unreachable`/`firmware-too-old`/`not-signed-in` map to the same
    panels as the probe outcomes.
14. **Options endpoint** — library/user/language lists + `integrationId` come
    from `GET /CodieCompanion/Options` (§11 doesn't cover list data; on the real
    side these are Jellyfin dashboard APIs / plugin config).
15. **Config read side** — load via `ApiClient.getPluginConfiguration` (the
    standard counterpart of §11's `updatePluginConfiguration`).
16. **Defaults without a §5 value** — `AmbientEnabled: true`,
    `SkipWhenDialogRecent: true` (the quiet-window default and summary language
    assume it), `IncludeSubtitleContext: true` (F1 makes dialog context core),
    `ItemTypes: Movies + Episodes`, all days / full hours ("default: always").
17. **Greying semantics** — "greys to 50%" implemented as visual grey only (no
    `inert`/disable), so the §7 "open the disclosure and focus the field" rule
    works even when the target sits in a greyed block. The "Everyone" user list
    is disabled per its explicit "greyed but visible" wording.
18. **Post-dialog focus** — unpair dialog restores focus to its invoker; if the
    invoker is gone (a confirmed unpair removes Connection details), focus lands
    on the pairing panel's primary action instead of falling to `<body>`.
    Restore runs explicitly at the dialog's close sites (idempotent) as well as
    on the `close` event — some embedded browsers are unreliable about `close`.
19. **"every a minute"** — §4.2's humanized interval (60 → "a minute") composed
    into `cfg.chatty-summary` yields the ungrammatical "about every a minute".
    Composition drops the article after "every" ("about every minute"); both
    spec strings stay verbatim.
20. **Unit-adjacent minute inputs** (ReconnectPolicy / ExecutorReconnectPolicy
    "…after [N] minutes") have no spec'd label; their accessible name is
    `cfg.minutes-suffix` ("minutes") — no new copy invented.
21. **lastError clock-skew message** — §8 maps `{message}` → "the skew strings"
    but has no dedicated lastError-flavored skew string. The hiccup row composes
    `pair.err-skew` + `st.skew-tolerance` (both verbatim), so §5.2's contract —
    names the fix (NTP) and the tolerance (5 min) — holds even when
    `clockSkewSeconds` is too small for the dedicated skew row to render.
    `pair.err-skew-meta` was not used here: it carries a `{minutes}` magnitude
    the hiccup row can't always fill (degenerate case renders "1 minutes").
22. **Firmware-gate tooltip** — §6 prescribes the tooltip "Waiting for the
    Codie update" but §8 has no key for it; added as `test.gate-tooltip` with the
    spec's exact words.

## Gap log round 2 (BIGHEAD user-test bounce — needed copy; ratified into CONFIG-UI-SPEC §8 at the post-SHIP docs sync, 2026-11-24)

The §8 table is law; these three strings were **needed copy** the honest states
can't exist without (user-test bugs 4, 5, 13). Exact wording added, minimal,
spec voice — ratified into §8 verbatim at the 2026-11-24 docs sync (strings unchanged):

23. **`cfg.load-failed` = "Couldn't load the settings — refresh the page to
    try again."** — §8 has no load-failure string; the old fallback wrote
    save-error copy ("Couldn't save — …" / "something went wrong on our side")
    into the save bar before any save, vendor-blaming for a load. Load failure
    now renders this (load bar, pairing panel), keeps Save disabled, applies §5
    defaults, and never claims "Codie isn't set up yet." as fact.
24. **`pair.search-failed` = "Couldn't search the network. Try again."** and the
    `search-failed` UI state — §3.1 names no state for a failed Discover and
    §11's `Discover → { error }` branch had no UI mapping (bug 5 collapsed
    error/timeout into the "No Codie found" empty-result copy). Distinct
    outcomes now: empty list → `search-empty`; transport/HTTP/`{error}`/timeout
    → `search-failed` (message + Search again + address field).
25. **`pair.err-address` = "Couldn't save the address — try again."** — the
    "Use this address" action persists immediately (§7), and its failure named
    pairing instead of the address (bug 13). Same copy covers the load-failed
    case, where persisting is refused outright (never write a config never read).

Semantics pinned during these fixes: empty numeric input reads as 0 and clamps
into range per §7's boundary rule (interval→30, cap→1; a cleared 0-default field
like the dialog offset stays 0); a clock-skew magnitude meta renders only when
the measured magnitude rounds to ≥1 minute (0 and sub-minute report the skew
sentence without a fabricated magnitude).
26. **Card/section headings + inline labels wired to data-i18n (REVIEW-SLOP R2
    item 2)** — §8 has no heading keys, but the repo's GAP-FILL precedent
    (entries 1–22: exact spec words outside §8) covers these: 13 keys added
    from the spec's verbatim copy and wired at all 13 index.html spots —
    `head.your-codie` "Your Codie" (§2 card 1), `head.what-it-watches` "What
    it watches" (§2 card 2), `head.how-chatty` "How chatty" (§2 card 3),
    `head.only-certain-times` "Only at certain times" (§2 disclosure summary /
    §9.3), `head.fine-tune-timing` "Fine-tune timing" (§2), `head.advanced`
    "Advanced" (§2 h3), `head.comment-behavior` "Comment behavior",
    `head.subs-filters` "Subtitles & filters", `head.questions-memory`
    "Questions & memory", `head.picture-codie-sees` "Picture Codie sees" (§2
    `<details>` summaries), `cfg.ambient-enabled` "Codie comments while you
    watch" (§4.2 row 1), `cfg.quiet-skip` "Doesn't talk over dialog" (§4.2 row
    3), `cfg.comment-language` "Comment language" (§2 / §4.2 row 4). **Still
    puntered:** "Pairing errors" (app.js:1252, technical-details row) — no §8
    key and no spec prose names it anywhere; needs a spec-owner key (the other
    technical-details rows are raw field names and stay unlocalized by design).
    **Binding accounting (Wave 3):** `index.html` carries **97** `data-i18n`
    bindings and the live DOM carries the same **97** in both modes (`?dev=1` and
    production) — file count == live-DOM count. The former 98th,
    `cfg.subs-lang-auto` on the static `subs-lang` `<option>`, was removed as
    vestigial: `fillLanguageSelect` (app.js) rebuilds that select's options at
    boot — exactly as it always has for `#comment-language`, which ships its
    `<select>` empty — and applies `t('cfg.subs-lang-auto')` itself, so the
    static markup's binding never attached to the live DOM. User-visible copy is
    unchanged ("Automatic", byte-equal in both modes).
27. **Bare "seconds" unit suffix (×3)** — the number inputs next to "See this
    much dialog before / and after" and "Seconds at a time" show a literal
    `seconds` span; §8 has no bare-suffix key (`cfg.minutes-suffix` = "minutes"
    arrived via the GAP-FILL precedent of entry 20). Exact string needed:
    **"seconds"** — suggested sibling key `cfg.seconds-suffix`. Left hardcoded
    until the spec owner confirms; wiring is one `data-i18n` per span.

## Gap log round 3 (W3 user-test bounce, bugs 1–3) — NO new copy needed

All three bugs are served by §8 strings that already exist (ratified):
`cfg.load-failed` for the failed-re-read save bar **and** the post-unpair
`unconfigured` hero, `cfg.unsaved` for edits that legitimately survive a
re-read, `pair.unpaired` for the action that succeeded. No gap-fill key was
added. Two behaviors the spec is silent on, recorded for the spec owner:

28. **Edit survival across a pairing/unpair re-read.** §7 says pairing actions
    "persist immediately and ignore the bar" and "Saving form data never
    re-runs pairing" — it never says they clear unsaved edits, and §5/§8
    define no "your other edits were reset" bar state, so the build treats the
    server's post-action config as authoritative **only for the fields the
    server moved** (credential fields always; nothing else changes at
    Pair/Confirm/Unpair) and keeps every other dirty edit against the new
    baseline. Residual edge, silent by choice: if a field is edited locally
    *and* changed server-side between the last read and the action (possible
    only for `AuthScope` in practice — credentials are server-only and
    server-wins by design), the server value wins and the local edit is
    dropped without a word. Gap if the spec owner wants that collision named.
29. **Disarmed state loses in-memory edits on refresh.** After a failed
    re-read the page refuses to save (invariant above), so edits typed after
    that point exist only in the form; the honest instruction is the ratified
    `cfg.load-failed` ("…refresh the page to try again"), which necessarily
    discards them. Same as boot read-failure since round 2 — recorded so the
    tradeoff is on the record rather than discovered.

## Gap log round 4 (W3 user-test round 2, bugs 1–2) — NO new copy needed

Both bugs are served by §8 strings that already exist: `cfg.unsaved` stays
truthful while a Save waits for a pairing action to settle (the deferred
save), `cfg.saving`/`cfg.saved` run when it lands, `cfg.load-failed` still
covers a failed re-read. No gap-fill key was added.

30. **A Save clicked during Pair/Confirm/Unpair runs when the action
    settles.** §7 says pairing actions "persist immediately and ignore the
    bar" and "Saving form data never re-runs pairing" — it is silent on a Save
    issued *while* an action is in flight. The build defers it rather than
    dropping it or letting it clobber: the bar keeps `cfg.unsaved` (still
    literally true) until the action's re-read resets the baseline, then the
    save runs against that baseline with the usual `cfg.saving` →
    `cfg.saved` copy. If the action fails, the queued save never runs — an
    unconfirmed outcome never writes — and the bar keeps its honest state.
    Recorded for the spec owner.

## Gap log round 5 (FIX-1011 users/model-drift wave) — NO new copy needed

The Options-failure notice and every degraded-list state are served by §8
strings that already exist (ratified `cfg.load-failed` verbatim — entry 23 +
rounds 3–4 reuse precedent). No gap-fill key was added; one follow-up key
remains open for the spec owner (below).

31. **Options-failure notice = `cfg.load-failed` reuse (FIX-1011 R3).** When
    `GET /CodieCompanion/Options` fails (any reason — the server answers
    fail-loud `500 { errCode:"options-unavailable" }`, never a 200 with
    partial/empty lists), the save-bar status slot shows ratified
    `cfg.load-failed` ("Couldn't load the settings — refresh the page to try
    again.") **once per failure event**, covering both the boot fetch and the
    post-pair `refreshOptions()` path (previously silent). Known precision gap
    for the owner: "the settings" under-describes when the settings loaded but
    the lists didn't — the precise "lists unavailable" key
    (`cfg.lists-unavailable`) and its render slot stay open
    (FIX-1011-DOCS-FIRST Part 1 §1.2/§1.4, UNTIL RATIFIED). Contract-violating
    Options bodies are rejected at ingestion (`optionsShapeOk`) on the same
    failure path.
32. **Degraded-list honesty pins (FIX-1011 R4) — behavior decisions, no copy.**
    Over a failed list: `cfg.watch-empty` is **suppressed** (its "you picked
    nothing" claim would lie — the truth is "couldn't load", carried by
    `cfg.load-failed`); "Everyone" is **never auto-asserted** from a
    degraded/empty list (the master derives from a complete selection on a
    loaded list only; `individualEdit` is the user's own mode); a degraded or
    Everyone-greyed row **can never write** a selection however the event
    arrived (hostile-write bar); `EnabledLibraries`/`EnabledUsers` are
    preserved **verbatim on Save**; and `renderIntegrationId()` falls back to
    `config.IntegrationId` so the Integration-ID row survives the degraded
    path.
33. **Empty-set semantics flip (owner-ratified mid-wave): empty picks = "react
    to nothing."** `EnabledLibraries: []`/`EnabledUsers: []` now mean NONE
    (react to nothing until explicitly picked) — the opposite of the old
    WAVE3-SPEC §2g "empty = ALL" pin (§2g's replacement wording is the owner's
    pen). **No copy change:** `cfg.watch-empty` ("Nothing yet — pick at least
    one library.") and `cfg.watch-users-note` ("Codie only comments for the
    people you tick.") are now literally true and stand verbatim; the §4.1
    "Everyone" master is derived (checked ⇔ every listed user is ticked), not
    "default on". Optional open gap: an explicit nobody-ticked note mirroring
    `cfg.watch-empty` (CONFIG-UI-SPEC §8 "FIX-1011 gap reports" item 2).

## Fix log — checkbox rows vs Jellyfin 10.11 dashboard CSS (2026-11-29) — NO new copy, no behavior change

34. **Checkbox row layout collision with 10.11's dashboard CSS.** Class
    collision, not a markup bug: this page uses the legacy Emby pattern
    (`label.emby-checkbox > input + span`), but 10.11's `emby-checkbox.scss`
    repurposes `.emby-checkbox` to be the *hidden native input* of its own
    checkbox markup (1px × 1px, `opacity: 0`, `position: absolute`) and
    `.checkboxContainer-withDescription` to flip a row's flex axis to column.
    Those rules landed on our label rows: checkboxes floating above their
    text, labels wrapping word-by-word ("Adam" over "Bomb"), rows colliding,
    and every standalone toggle (including the "Everyone" master) invisible.
    An earlier working-tree partial reset (`#codie-companion .checkbox-list
    .emby-checkbox`, opacity+position only) was too narrow — it fixed the
    two lists and left everything outside them broken. Fix: the collision resets
    now live on the `#codie-companion .emby-checkbox` base rule (`position:
    static`, `opacity: 1`, `width/height: auto`, `margin: 0`, all
    `!important`), `.checkboxContainer-withDescription` is pinned to
    `flex-direction: row` (those rows carry no description element), and the
    native input is pinned against generic dashboard `input[type=checkbox]`
    rules while `input:disabled` keeps its 0.5 degraded dimming (FIX-1011 R4).
    `#codie-companion` alone is the shield for Jellyfin's own checkboxes —
    narrower scoping was the bug, not the protection. Verified with
    `dev-dashboard-shim.html` (real 10.11 rules + config.css + representative
    rows): before = the reported misalignment, after = single-line rows, input
    and text centers coincident, all toggles visible. Copy and behavior
    untouched (`strings.js` not opened; tick wiring, `dataset.configKey`,
    disabled/degraded/hostile-write semantics verified unchanged).
35. **Long-name overflow clamp (DON'T-SHIP bounce BUG 1).** One unbreakable
    name in a checkbox row (dotted folder-style, the bounce repro used a
    250-char token) kept its min-content width: as flex items the rows' spans
    default to `min-width: auto`, so a single long token grew the row and its
    fieldset past the card and scrolled the **host page** horizontally (the
    page embeds in the Jellyfin dashboard). Fix mirrors `.codie-row-label`
    (config.css ~151): `#codie-companion .emby-checkbox > span` gets
    `min-width: 0` + `overflow-wrap: anywhere`, so long tokens break **inside**
    their row and row width stays container width. Pinned in
    `dev-dashboard-shim.html` by the overflow-pin row ("one unbreakable
    250-char name must break INSIDE its row … Do not remove"): before =
    horizontal page scroll, after = the name wraps within its row. Copy and
    behavior untouched.
