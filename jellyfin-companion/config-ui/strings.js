/*
 * §8 copy table — strings are law: they map 1:1 to the error codes the backend
 * returns. Do not reword anything in `table`.
 *
 * Keys marked "GAP-FILL" cover copy the spec states in prose (§1, §3, §4) but
 * omits from the §8 table. Each one is reported in README.md.
 */
window.CodieStrings = (() => {
  const table = {
    /* ---- Actions (§8) ---- */
    'act.find': 'Find my Codie',
    'act.use-address': 'Use this address',
    'act.use-this': 'Use this one',
    'act.search-again': 'Search again',
    'act.start-pairing': 'Start pairing',
    'act.pair': 'Pair',
    'act.cancel': 'Cancel',
    'act.try-again': 'Try again',
    'act.check-again': 'Check again',
    'act.change-address': 'Change address',
    'act.test': 'Send a test comment',
    'act.test-again': 'Send another',
    'act.test-sending': 'Sending…',
    'act.unpair': 'Unpair',
    'act.keep-pairing': 'Keep pairing',
    'act.dismiss': 'Dismiss',
    'act.save': 'Save',
    'act.save-again': 'Save again',
    'act.show-all': 'Show all',
    'act.technical': 'Technical details',

    /* ---- Pairing flow (§8) ---- */
    'pair.hero-title': 'Codie isn\'t set up yet.',
    'pair.hero-body': 'Point the plugin at your Codie on this network, then pair with the code shown on its screen.',
    'pair.searching': 'Looking for your Codie on the network…',
    'pair.search-empty': 'No Codie found nearby. Type its address instead (like http://192.168.1.253:8081).',
    'pair.device-row': '{name} · {host}',
    'pair.checking': 'Checking your Codie…',
    'pair.unreachable': 'Can\'t reach Codie at {url}. Make sure it\'s powered on and on the same network as your Jellyfin server.',
    'pair.firmware-title': 'Your Codie needs an update first.',
    'pair.firmware-body': 'This plugin needs Codie firmware that supports memory-free comments and question answering. Update your Codie in the Codie app, then press Check again.',
    'pair.firmware-meta': 'Found firmware {current} · needs {required}',
    'pair.firmware-hold': 'Paired, but your Codie needs an update. Pairing is held until the update is installed.',
    'pair.signed-out': 'Your Codie isn\'t signed in. Open the Codie app on the device, sign in, then press Check again.',
    'pair.ready': 'Codie found — {name}. Let\'s pair.',
    'pair.stay-paired': 'Stay paired',
    'pair.stay-paired-hint': 'Off: the pairing expires in 12 hours and asks for a code again.',
    'pair.code-prompt': 'Your Codie is showing a 6-digit code on its screen.',
    'pair.code-label': 'Pairing code',
    'pair.verifying': 'Pairing…',
    'pair.err-code': 'That code doesn\'t match. Check your Codie\'s screen and try again — the code changes now and then.',
    'pair.err-expired': 'That code has expired. Press Start pairing again for a fresh one.',
    'pair.err-busy': 'Your Codie is busy right now. Give it a few seconds and try again.',
    'pair.err-skew': 'Your server\'s clock is off, so Codie won\'t trust it. Fix the server\'s time (NTP), then try again.',
    'pair.err-skew-meta': 'Off by about {minutes} minutes · Codie tolerates 5.',
    'pair.err-generic': 'Pairing didn\'t work — {reason}. Try again.',
    'pair.done': 'Paired. Codie is ready.',
    'pair.done-hint': 'Let\'s hear it — send a test comment.',
    'pair.unpair-title': 'Unpair Codie?',
    'pair.unpair-body': 'Codie stops commenting and asking questions. The pairing, the question tools, and any memory cards are removed from the device.',
    'pair.unpaired': 'Unpaired. Codie is ready to pair again.',

    /* ---- Status rows (§8) ---- */
    'st.ok': 'Codie is here — all set.',
    'st.attention': 'Codie is here, with one thing to sort out.',
    'st.down': 'Codie isn\'t answering.',
    'st.checking': 'Checking in with Codie…',
    'st.paired-permanent': 'Paired to {name} · {host} — remembers this pairing',
    'st.paired-session': 'Paired to {name} · {host} — this pairing expires {when}',
    'st.expiring-soon': 'This pairing expires soon — pair again to keep Codie commenting.',
    'st.offline': 'Codie is offline',
    'st.offline-retry': 'We\'ll keep trying.',
    'st.offline-gave-up': 'We stopped trying after {minutes} minutes. Press Try again when it\'s back.',
    'st.qa-ready': 'Questions & answers: ready',
    'st.qa-connecting': 'Questions & answers: connecting…',
    'st.qa-down': 'Questions & answers: not connected — Codie can still comment, but won\'t answer questions about the movie.',
    'st.watching': 'Watching now: {title} ({year})',
    'st.watching-with': 'with {users}',
    'st.session-count': '{count} comments so far this session',
    'st.last': 'Last comment {when}: “{text}”',
    'st.last-thinking': 'Codie is thinking about a comment…',
    'st.skew-warn': 'Your server\'s clock is off by about {minutes} minutes.',
    'st.skew-blocked': 'Your server\'s clock is off by about {minutes} minutes — Codie will refuse to talk until it\'s fixed.',
    'st.skew-tolerance': 'Codie tolerates 5 minutes.',
    'st.error': 'Last hiccup {when}: {message}',

    /* ---- Test reaction (§8) ---- */
    'test.pending': 'Asking Codie to say something…',
    'test.thinking': 'Codie is thinking…',
    'test.said': 'Codie said, just now:',
    'test.busy': 'Codie is busy talking. Try again in a few seconds.',
    'test.timeout': 'Codie heard it but took its time — it might still say something.',
    'test.failed': 'Didn\'t work this time — {reason}.',

    /* ---- Settings labels & notes (§8) ---- */
    'cfg.watch-empty': 'Nothing yet — pick at least one library.',
    'cfg.watch-users-note': 'Codie only comments for the people you tick.',
    'cfg.schedule-summary-always': 'Always',
    'cfg.chatty-off': 'Codie stays quiet. Test comments still work.',
    'cfg.chatty-summary': 'Codie will comment about every {interval}, up to {cap} times an hour.',
    'cfg.chatty-summary-custom': 'Custom timing (set below).',
    'cfg.quiet-appended': 'and stays quiet while people are talking.',
    'cfg.dialog-note': 'Codie holds back when there\'s dialog in the last few seconds.',
    'cfg.retention-warning': 'By default Codie\'s comments leave no trace on the device — no diary entries, no chat history. Chat or Full means comments pile up in Codie\'s conversation memory and can push out your own chat.',
    'cfg.ambient-interrupt': 'Let comments cut Codie off mid-sentence',
    'cfg.ambient-interrupt-hint': 'Off is politer and safer — if Codie is busy, the comment is simply skipped.',
    'cfg.diag-interrupt': 'Test comments cut in immediately',
    'cfg.reaction-tools': 'Let Codie use its question tools while commenting (experimental)',
    'cfg.reaction-tools-hint': 'Off is safer — with this on, Codie occasionally calls tools mid-reaction.',
    'cfg.style-hints': 'Anything Codie should keep in mind when commenting (optional)',
    'cfg.style-count': '{count} / 500',
    'cfg.subs-context': 'Give Codie the recent dialog',
    'cfg.subs-lookbehind': 'See this much dialog before',
    'cfg.subs-lookahead': 'and after',
    'cfg.subs-offset': 'Dialog timing fix (seconds)',
    'cfg.subs-offset-hint': 'Jellyfin\'s per-player subtitle delay is invisible to this plugin. If Codie comments out of step with the dialog, nudge this.',
    'cfg.blocked-words': 'Words Codie shouldn\'t read out (one per line)',
    'cfg.blocked-note': 'This filters the dialog text we send. The picture we send is not filtered — burned-in subtitles and on-screen text reach Codie as they are.',
    'cfg.max-chars': 'Send at most {n} characters of dialog',
    'cfg.tools-enable': 'Let Codie answer questions about what you\'re watching',
    'cfg.tool-now': 'What\'s playing now',
    'cfg.tool-moments': 'What just happened (the last few minutes)',
    'cfg.tool-dialog': 'What was said a minute ago',
    'cfg.tools-freeze': 'Tool changes take effect when Codie starts a new chat.',
    'cfg.integration-id': 'This plugin\'s ID on the device: {id}',
    'cfg.context-feed': 'Keep Codie looking at the screen',
    'cfg.context-feed-hint': 'While you watch, Codie sees the current picture for about {ttl} seconds at a time — so it can answer even when it forgets to ask.',
    'cfg.watchlog-lookback': 'Remember dialog for {n} seconds',
    'cfg.watchlog-entries': 'Keep up to {n} moments',
    'cfg.memory-cards': 'Let Codie remember what you watched together',
    'cfg.memory-cards-hint': 'A little more personal, a little more clutter — written to Codie\'s memory.',
    'cfg.ffmpeg': 'ffmpeg location',
    'cfg.ffmpeg-hint': 'Leave empty to use Jellyfin\'s own ffmpeg.',
    'cfg.frame-width': 'Picture width sent to Codie (pixels)',
    'cfg.frame-quality': 'Picture quality',
    'cfg.frame-quality-hint': 'Starting point — if the picture is too big to send, the plugin quietly steps down from here.',
    'cfg.frame-timeout': 'Give up after {n} seconds',
    'cfg.cache-dir': 'Temporary files folder',
    'cfg.save-failed': 'Couldn\'t save — check {fields}.',
    'cfg.saved': 'Saved.',
    'cfg.saving': 'Saving…',
    'cfg.unsaved': 'Unsaved changes',
    'cfg.tools-updating': 'Updating Codie\'s question tools — changes take effect when Codie starts a new chat.',

    /* ---- Error-plain-reason mapping (§8) ---- */
    'err.network': 'Codie didn\'t answer',
    'err.signature': 'Codie didn\'t trust the request',
    'err.device-busy': 'Codie was busy',
    'err.ffmpeg': 'couldn\'t grab a picture from the file',
    'err.timeout': 'it took too long',
    'err.conflict': 'Codie remembered an older attempt',
    'err.other': 'something went wrong on our side',

    /* ---- GAP-FILL (copy spec'd in prose, missing from §8) ---- */
    'pair.panel-title': 'Pairing',                       // §3.1 region heading
    'pair.type-instead': 'Type an address instead',      // §3.1 search-results panel
    'pair.address-label': 'Codie\'s address',            // §3.1 "address field"
    'pair.secret-stored': 'Pairing secret — stored',     // §9.3 managed/secret fields row
    'st.gated': 'Your Codie needs an update.',           // §5.1 broken headline
    'cfg.preset-chatty': 'Chatty',                       // §1 preset names
    'cfg.preset-right': 'Just right',
    'cfg.preset-big': 'Only the big moments',
    'cfg.timing-custom': 'Custom timing',                // §1 fine-tune summary
    'cfg.interval': 'Comment every {n} seconds',         // §4.2 fine-tune labels
    'cfg.jitter': '…give or take {n} seconds',
    'cfg.cap': '…at most {n} times an hour',
    'cfg.quiet-window': 'Stay quiet for {n} seconds after dialog',
    'cfg.schedule-from': 'From',                         // §4.1 schedule range
    'cfg.schedule-to': 'To',
    'cfg.schedule-mornings': 'mornings',                 // §4.1 "Mon–Fri, evenings" rendering
    'cfg.schedule-afternoons': 'afternoons',
    'cfg.schedule-evenings': 'evenings',
    'cfg.schedule-overnight': 'overnight',
    'cfg.schedule-every-day': 'every day',
    'cfg.retention-ambient': 'Comment history on the device',   // §5 AmbientRetention select
    'cfg.retention-diag': 'Test comment history on the device', // §5 DiagnosticRetention select
    'cfg.retention-none': 'None',
    'cfg.retention-chat': 'Chat',
    'cfg.retention-full': 'Full',
    'cfg.subs-lang': 'Subtitle language',                // §5 SubtitleLanguagePreference
    'cfg.subs-lang-auto': 'Automatic',
    'cfg.executor-reconnect': 'Question tool connection',// §5 ExecutorReconnectPolicy
    'cfg.executor-always': 'Always while watching',
    'cfg.executor-bounded': 'Stop trying after',
    'cfg.executor-never': 'Never',
    'cfg.context-ttl': 'Seconds at a time',              // §5 ContextFeedTtlMs
    'cfg.reconnect': 'If the connection drops',          // §5 ReconnectPolicy
    'cfg.reconnect-forever': 'Retry forever',
    'cfg.reconnect-bounded': 'Give up after',
    'cfg.minutes-suffix': 'minutes',
    'conn.title': 'Connection details',                  // §1 disclosure name
    'cfg.save-error': 'Couldn\'t save — {reason}',       // §7 non-validation failure
    'test.gate-tooltip': 'Waiting for the Codie update', // §6 tooltip (prose; not in the §8 table)

    /* ---- GAP-FILL round 2 (BIGHEAD user-test copy the §8 table lacks) ---- */
    'cfg.load-failed': 'Couldn\'t load the settings — refresh the page to try again.',
    'pair.search-failed': 'Couldn\'t search the network. Try again.',
    'pair.err-address': 'Couldn\'t save the address — try again.',
    'time.just-now': 'just now',                         // §5.1 relative-time formats
    'time.minutes-ago': '{n} minutes ago',
    'time.hours-ago': '{n} hours ago',
    'time.yesterday': 'yesterday',
    'time.in-minutes': 'in {n} minutes',
    'time.in-hours': 'in {n} hours',
    'time.in-days': 'in {n} days',
    'day.mon': 'Mon', 'day.tue': 'Tue', 'day.wed': 'Wed', 'day.thu': 'Thu',
    'day.fri': 'Fri', 'day.sat': 'Sat', 'day.sun': 'Sun',
    'item.movies': 'Movies',
    'item.episodes': 'Episodes',
    'lib.legend': 'Libraries',
    'users.legend': 'Users',
    'users.everyone': 'Everyone',
    'types.legend': 'What kind',
    'lang.auto': 'Same as the Codie\'s own language',

    /* ---- GAP-FILL round 3 (REVIEW-SLOP R2 item 2): card/section headings + labels —
       exact words from spec §2 skeleton / §4.2 / §9.3, wired via data-i18n ---- */
    'head.your-codie': 'Your Codie',                          // §2 card 1 h2
    'head.what-it-watches': 'What it watches',                // §2 card 2 h2
    'head.how-chatty': 'How chatty',                          // §2 card 3 h2
    'head.only-certain-times': 'Only at certain times',       // §2 disclosure summary / §9.3
    'head.fine-tune-timing': 'Fine-tune timing',              // §2 fine-tune disclosure
    'head.advanced': 'Advanced',                              // §2 h3
    'head.comment-behavior': 'Comment behavior',              // §2 details summary
    'head.subs-filters': 'Subtitles & filters',               // §2 details summary
    'head.questions-memory': 'Questions & memory',            // §2 details summary
    'head.picture-codie-sees': 'Picture Codie sees',          // §2 details summary
    'cfg.ambient-enabled': 'Codie comments while you watch',  // §4.2 row 1 (AmbientEnabled)
    'cfg.quiet-skip': 'Doesn\'t talk over dialog',            // §4.2 row 3 (SkipWhenDialogRecent)
    'cfg.comment-language': 'Comment language',               // §2 / §4.2 row 4 (CommentLanguage)
  };

  const DAYS = [
    ['mon', 'day.mon'], ['tue', 'day.tue'], ['wed', 'day.wed'], ['thu', 'day.thu'],
    ['fri', 'day.fri'], ['sat', 'day.sat'], ['sun', 'day.sun'],
  ];

  // "90" → "1½ minutes"; "60" → "a minute"; "180" → "3 minutes" (§4.2).
  function humanInterval(sec) {
    if (sec < 60) return `${sec} seconds`;
    const m = Math.floor(sec / 60);
    const rest = sec % 60;
    if (rest === 0) return m === 1 ? 'a minute' : `${m} minutes`;
    if (rest === 30) return `${m}½ minutes`;
    return `${sec} seconds`;
  }

  function t(key, vars) {
    let s = Object.prototype.hasOwnProperty.call(table, key) ? table[key] : key;
    if (vars) {
      for (const [k, v] of Object.entries(vars)) s = s.split(`{${k}}`).join(String(v));
    }
    return s;
  }

  // §8 plain-reason mapping (`{reason}` / `{message}` fill from lastError.kind).
  // `clock-skew` resolves to the §3.1 skew message (pair.err-skew) instead of a
  // generic reason — §8 maps it to "the skew strings" and never to the fallback.
  function reason(kind) {
    if (kind === 'clock-skew') return t('pair.err-skew');
    const key = `err.${kind}`;
    return Object.prototype.hasOwnProperty.call(table, key) ? t(key) : t('err.other');
  }

  return { table, t, reason, humanInterval, DAYS };
})();
