/*
 * Codie Companion config page — app logic.
 * Presentation rules come from docs/CONFIG-UI-SPEC.md; fields from STRUCTURE.md §5.
 * Vanilla JS, no build step. Talks to the §11 contract through `api` below.
 */
(() => {
  const t = CodieStrings.t;
  const reason = CodieStrings.reason;
  const $ = id => document.getElementById(id);
  const DEV_MODE = new URLSearchParams(location.search).get('dev') === '1';

  // The plugin GUID from Jellyfin.Plugin.CodieCompanion/CodieCompanionPlugin.cs
  // (PluginGuid). Jellyfin's PluginsController binds the config route as a Guid —
  // the assembly name is NOT a valid id and 400s on every config read/write.
  const PLUGIN_ID = '7f3c9d21-5b8e-4a64-9c0f-2d4e8b1a6f37';

  // STRUCTURE §5 defaults — the honest floor whenever the payload omits a
  // field, and what the form shows if the config never loaded.
  const DEFAULTS = {
    DeviceBaseUrl: '', AuthScope: 'permanent', ReconnectPolicy: 'forever', ReconnectGiveUpMinutes: 10,
    EnabledLibraries: [], EnabledUsers: [], ItemTypes: ['Movies', 'Episodes'],
    EnabledDays: ['mon', 'tue', 'wed', 'thu', 'fri', 'sat', 'sun'], EnabledHours: { from: '00:00', to: '23:59' },
    AmbientEnabled: true, AmbientIntervalSeconds: 90, AmbientJitterSeconds: 30, MaxReactionsPerHour: 40,
    SkipWhenDialogRecent: true, DialogQuietWindowSeconds: 15, CommentLanguage: 'auto',
    AmbientRetention: 'none', DiagnosticRetention: 'none', AmbientInterrupt: false, DiagnosticInterrupt: true,
    Tools: 'none', ReactionStyleHints: '', IncludeSubtitleContext: true,
    SubtitleLookBehindSeconds: 30, SubtitleLookAheadSeconds: 5, SubtitleLanguagePreference: 'auto',
    SubtitleOffsetSeconds: 0, BlockedWords: '', MaxContextChars: 4000,
    ToolIntegrationEnabled: true,
    EnabledTools: ['get_now_watching', 'recall_recent_moments', 'recall_dialog'],
    ExecutorReconnectPolicy: 'always', ExecutorReconnectMinutes: 10,
    WatchLogLookbackSeconds: 180, WatchLogMaxEntries: 50, MemoryCardsEnabled: false,
    ContextFeedEnabled: true, ContextFeedTtlMs: 20000,
    FFmpegPathOverride: '', FrameMaxWidth: 640, JpegQuality: 80, FrameTimeoutSeconds: 15, CacheDirOverride: '',
  };

  /* ================= API layer (§11) ================= */
  /* Jellyfin 10.10 authenticates ONLY from request headers — no cookies
     (PLATFORM-NOTES §7). Every call carries the dashboard's access token. */
  function accessToken() {
    const client = window.ApiClient;
    if (!client) return null;
    const direct = typeof client.accessToken === 'function' ? client.accessToken() : client.accessToken;
    const nested = client.apiClient
      ? (typeof client.apiClient.accessToken === 'function' ? client.apiClient.accessToken() : client.apiClient.accessToken)
      : null;
    return direct || nested || null;
  }

  async function apiRequest(method, path, payload) {
    const headers = { 'Content-Type': 'application/json' };
    const token = accessToken();
    if (token) headers['X-Emby-Token'] = token;
    const r = await fetch(path, {
      method,
      headers,
      body: payload !== undefined ? JSON.stringify(payload) : undefined,
    });
    const body = await r.json();
    if (!r.ok) throw Object.assign(new Error('request failed'), { body, status: r.status });
    return body;
  }
  const apiGet = path => apiRequest('GET', path);
  const apiPost = (path, payload) => apiRequest('POST', path, payload ?? {});

  /* Structural contract for GET /CodieCompanion/Options. The C# controller
     guarantees this shape; a violating body is treated as a failed load
     (FIX-1011 polish) — it must never reach the renderers, whose mid-render
     abort would leave rows vanished and the static HTML "Everyone ✓" standing
     over nothing. */
  function optionsShapeOk(body) {
    if (!body || typeof body !== 'object') return false;
    if (body.integrationId != null && typeof body.integrationId !== 'string') return false;
    const listOk = (list, idKey) => Array.isArray(list)
      && list.every(e => e && typeof e === 'object' && typeof e[idKey] === 'string' && typeof e.name === 'string');
    return listOk(body.libraries, 'id') && listOk(body.users, 'id') && listOk(body.languages, 'code');
  }

  const api = {
    status: () => apiGet('/CodieCompanion/Status'),
    discover: () => apiPost('/CodieCompanion/Discover'),
    pairBegin: p => apiPost('/CodieCompanion/Pair/Begin', p),
    pairConfirm: p => apiPost('/CodieCompanion/Pair/Confirm', p),
    pairCancel: () => apiPost('/CodieCompanion/Pair/Cancel'),
    unpair: () => apiPost('/CodieCompanion/Unpair'),
    testReaction: () => apiPost('/CodieCompanion/TestReaction'),
    options: () => apiGet('/CodieCompanion/Options').then(body => {
      if (!optionsShapeOk(body)) throw new Error('options contract violation');
      return body;
    }),
    loadConfig: () => window.ApiClient.getPluginConfiguration(PLUGIN_ID),
    saveConfig: cfg => {
      // Never write a config we never read — that would clobber the plugin's
      // real settings with defaults.
      if (!configLoaded) {
        return Promise.reject(Object.assign(new Error('settings not loaded'), { body: { loadFailed: true } }));
      }
      // Single chokepoint of the credential-move window (see `credWindow`):
      // a write landing between a credential move and its re-read would
      // full-replace the move with pre-move state — refused, never queued here.
      if (credWindow > 0) {
        return Promise.reject(Object.assign(new Error('credential move in flight'), { body: { credMove: true } }));
      }
      return window.ApiClient.updatePluginConfiguration(PLUGIN_ID, cfg);
    },
  };

  /* ================= state ================= */
  let config = {};
  let savedConfig = {};
  let options = { libraries: [], users: [], languages: [], integrationId: '' };
  let optionsFailed = false; // Options failed to load — its lists are unavailable and never presented as real
  let optionsGen = 0; // fetch generation: only the latest Options fetch may write the shared state
  let status = null;
  let dirty = false;
  let configLoaded = false; // false = settings never loaded; the page must not pretend otherwise
  let saving = false;

  const pair = {
    state: 'unconfigured',   // the 13 named states (§3.1 + shipped search-failed)
    results: [],
    deviceId: null,
    overlay: null,           // { key, vars, tone, metaKey, metaVars }
    gateHold: false,         // firmware gate hit after Pair/Confirm
    note: null,              // e.g. pair.unpaired
    showAddress: false,
  };
  let pairRawErrors = [];

  const test = {
    state: 'idle',           // the 8 named states (§6)
    quote: '',
    expanded: false,
    startedAt: 0,            // guards against adopting a stale lastTest (see reconcileTest)
    /* `lastTest.at` is stamped by the SERVER clock (WatchCoordinator,
       serialized ISO "o") — comparing it to Date.now() false-timed-out every turn whose
       server clock lagged by more than RTT + turn duration. Both anchors are server-clock
       ms, so adoption compares the server to the server:
         atFloor  — `at` of the last record observed before this turn was sent (stale
                    records equal it, so the floor compare is strict);
         atAnchor — `at` of this turn's own pending record, once observed (everything of
                    this turn is stamped at or after it). */
    atFloor: null,
    atAnchor: null,
  };
  let testDeadlineTimer = null;
  let thinkingTimer = null;

  let actionBusy = false;    // discover / pair / test in flight → 1s polls + dot pulse
  let justPaired = false;
  let dismissedErrorAt = null;
  let pollTimer = null;
  let statusRenderQueued = false;

  /* ================= helpers ================= */
  const el = (tag, cls, text) => {
    const n = document.createElement(tag);
    if (cls) n.className = cls;
    if (text !== undefined) n.textContent = text;
    return n;
  };
  const btn = (key, cls, onClick) => {
    const b = el('button', `emby-button${cls ? ` ${cls}` : ''}`, t(key));
    b.type = 'button';
    if (onClick) b.addEventListener('click', onClick); // optional: disabled/informational buttons have no action
    return b;
  };

  function relTime(iso) {
    if (!iso) return '';
    const s = (Date.now() - new Date(iso).getTime()) / 1000;
    if (s < 60) return t('time.just-now');
    if (s < 3600) return t('time.minutes-ago', { n: Math.round(s / 60) });
    if (s < 86400) return t('time.hours-ago', { n: Math.round(s / 3600) });
    if (s < 172800) return t('time.yesterday');
    return new Date(iso).toLocaleDateString();
  }
  function relFuture(iso) {
    const s = (new Date(iso).getTime() - Date.now()) / 1000;
    if (s < 3600) return t('time.in-minutes', { n: Math.max(1, Math.round(s / 60)) });
    if (s < 86400) return t('time.in-hours', { n: Math.round(s / 3600) });
    return t('time.in-days', { n: Math.round(s / 86400) });
  }
  const truncate = (text, max) => (text && text.length > max ? `${text.slice(0, max)}…` : (text || ''));
  const hostOf = baseUrl => String(baseUrl || '').replace(/^https?:\/\//i, '').replace(/\/+$/, '');
  /* §8's st.watching is "Watching now: {title} ({year})" and the server's year is
     int? — with no year there is no parenthetical, so the composition drops it
     instead of interpolating "(null)". */
  const watchingLabel = now => (now.year == null
    ? t('st.watching', { title: now.title, year: '' }).replace(' ()', '')
    : t('st.watching', { title: now.title, year: now.year }));
  /* Whole minutes of measured skew. null / 0 / sub-minute / negative → 0: a meta line may
     only appear for a real measured magnitude (§5.2 honesty) — one rule, one implementation. */
  const skewMinutes = secs => (secs == null ? 0 : Math.round(Math.abs(secs) / 60));

  /* Labels whose string embeds the input at a {var} placeholder (§4.2 / §8). */
  function bindVarLabel(labelId, inputId, key, varName) {
    const label = $(labelId);
    const input = $(inputId);
    const parts = t(key, { [varName]: '\u0000' }).split('\u0000');
    label.removeAttribute('for');
    label.classList.remove('emby-inputlabel');
    label.append(document.createTextNode(`${parts[0]} `), input);
    if (parts[1]) label.append(document.createTextNode(` ${parts[1]}`));
    input.setAttribute('aria-label', t(key, { [varName]: '' }).replace(/\s+/g, ' ').trim());
  }

  function openAndFocusField(field) {
    const input = $(field) || document.querySelector(`[data-config-key="${field}"]`);
    if (!input) return;
    for (let node = input.parentElement; node && node !== document.body; node = node.parentElement) {
      if (node.tagName === 'DETAILS') node.open = true;
    }
    input.focus();
    input.scrollIntoView({ block: 'center' });
  }

  /* ================= static i18n ================= */
  for (const node of document.querySelectorAll('#codie-companion [data-i18n]')) {
    node.textContent = t(node.dataset.i18n);
  }
  bindVarLabel('interval-label', 'interval', 'cfg.interval', 'n');
  bindVarLabel('jitter-label', 'jitter', 'cfg.jitter', 'n');
  bindVarLabel('cap-label', 'cap', 'cfg.cap', 'n');
  bindVarLabel('quiet-window-label', 'quiet-window', 'cfg.quiet-window', 'n');
  bindVarLabel('max-chars-label', 'max-chars', 'cfg.max-chars', 'n');
  bindVarLabel('watchlog-lookback-label', 'watchlog-lookback', 'cfg.watchlog-lookback', 'n');
  bindVarLabel('watchlog-entries-label', 'watchlog-entries', 'cfg.watchlog-entries', 'n');
  bindVarLabel('frame-timeout-label', 'frame-timeout', 'cfg.frame-timeout', 'n');
  /* Unit-adjacent numeric fields: the visible unit span is their only caption. */
  $('conn-reconnect-min').setAttribute('aria-label', t('cfg.minutes-suffix'));
  $('executor-minutes').setAttribute('aria-label', t('cfg.minutes-suffix'));

  /* ================= config ↔ form binding ================= */
  const bindings = [];
  function bind(id, key, type, after, opts = {}) {
    const input = $(id);
    // A bind without a config key owns no state: it must not run listeners that
    // can re-render (and revert) a control mid-change. Composite controls wire
    // their own authoritative listeners instead.
    if (!key) return;
    input.dataset.configKey = key;
    const scale = opts.scale || 1;
    const read = opts.read || (() => {
      if (type === 'check') return input.checked;
      if (type === 'number') return numericValue(input) * scale;
      return input.value;
    });
    const write = opts.write || (value => {
      if (type === 'check') input.checked = Boolean(value);
      else if (scale !== 1) input.value = (value ?? 0) / scale;
      else input.value = value ?? '';
    });
    input.addEventListener(type === 'text' || type === 'textarea' ? 'input' : 'change', () => {
      config[key] = read();
      markDirty();
      if (after) after();
    });
    bindings.push({ input, key, write });
  }

  /* §7: out-of-range input settles to the boundary — including empty, which
     reads as 0 and clamps into range (never serializes a raw Number('') === 0
     past the field's minimum). */
  function numericValue(input) {
    const min = input.min !== '' ? Number(input.min) : -Infinity;
    const max = input.max !== '' ? Number(input.max) : Infinity;
    const n = Number(input.value);
    return Math.min(max, Math.max(min, Number.isFinite(n) ? n : min));
  }

  function syncForm() {
    for (const b of bindings) {
      b.write(config[b.key]);
    }
    $('pair-stay').checked = config.AuthScope === 'permanent';
    $('conn-stay').checked = config.AuthScope === 'permanent';
    $('conn-reconnect-min').disabled = config.ReconnectPolicy !== 'bounded';
    $('executor-minutes').disabled = config.ExecutorReconnectPolicy !== 'bounded';
    renderLibraryList();
    renderUserList();
    renderTypeChecks();
    renderDayChecks();
    renderChatty();
    renderScheduleSummary();
    $('style-count').textContent = t('cfg.style-count', { count: (config.ReactionStyleHints || '').length });
    $('context-feed-hint').textContent = t('cfg.context-feed-hint', { ttl: Math.round((config.ContextFeedTtlMs || 0) / 1000) });
    renderIntegrationId();
  }

  /* Integration-ID row (§2 / §9.3): Options is the source (it carries the id
     generated at Pair/Confirm); config carries the same value and is only the
     fallback when Options is unreachable. */
  function renderIntegrationId() {
    const id = options.integrationId || config.IntegrationId || '';
    $('integration-id').textContent = t('cfg.integration-id', { id });
  }

  function fillLanguageSelect(id, autoKey) {
    const sel = $(id);
    const opts = [Object.assign(document.createElement('option'), { value: 'auto', textContent: t(autoKey) })];
    for (const lang of optionEntries(options.languages, 'code')) {
      opts.push(Object.assign(document.createElement('option'), { value: lang.code, textContent: lang.name }));
    }
    const current = sel.value;
    sel.replaceChildren(...opts);
    if (current) sel.value = current;
  }

  /* --- field bindings (STRUCTURE.md §5 — no field added or removed) --- */
  bind('conn-url', 'DeviceBaseUrl', 'text');
  bind('conn-reconnect', 'ReconnectPolicy', 'change', () => { $('conn-reconnect-min').disabled = config.ReconnectPolicy !== 'bounded'; });
  bind('conn-reconnect-min', 'ReconnectGiveUpMinutes', 'number');
  bind('ambient-enabled', 'AmbientEnabled', 'check', renderChatty);
  bind('dialog-skip', 'SkipWhenDialogRecent', 'check', renderChatty);
  bind('comment-language', 'CommentLanguage', 'change');
  bind('interval', 'AmbientIntervalSeconds', 'number', renderChatty);
  bind('jitter', 'AmbientJitterSeconds', 'number', renderChatty);
  bind('cap', 'MaxReactionsPerHour', 'number', renderChatty);
  bind('quiet-window', 'DialogQuietWindowSeconds', 'number', renderChatty);
  bind('retention-ambient', 'AmbientRetention', 'change');
  bind('retention-diag', 'DiagnosticRetention', 'change');
  bind('ambient-interrupt', 'AmbientInterrupt', 'check');
  bind('diag-interrupt', 'DiagnosticInterrupt', 'check');
  bind('reaction-tools', 'Tools', 'check', null, {
    read: () => ($('reaction-tools').checked ? 'all' : 'none'),
    write: value => { $('reaction-tools').checked = value === 'all'; },
  });
  bind('style-hints', 'ReactionStyleHints', 'textarea', () => {
    $('style-count').textContent = t('cfg.style-count', { count: (config.ReactionStyleHints || '').length });
  });
  bind('subs-context', 'IncludeSubtitleContext', 'check');
  bind('subs-lookbehind', 'SubtitleLookBehindSeconds', 'number');
  bind('subs-lookahead', 'SubtitleLookAheadSeconds', 'number');
  bind('subs-lang', 'SubtitleLanguagePreference', 'change');
  bind('subs-offset', 'SubtitleOffsetSeconds', 'number');
  bind('blocked-words', 'BlockedWords', 'textarea');
  bind('max-chars', 'MaxContextChars', 'number');
  bind('tools-enable', 'ToolIntegrationEnabled', 'check', renderToolState);
  bind('executor-reconnect', 'ExecutorReconnectPolicy', 'change', () => { $('executor-minutes').disabled = config.ExecutorReconnectPolicy !== 'bounded'; });
  bind('executor-minutes', 'ExecutorReconnectMinutes', 'number');
  bind('context-feed', 'ContextFeedEnabled', 'check');
  bind('context-ttl', 'ContextFeedTtlMs', 'number', () => {
    $('context-feed-hint').textContent = t('cfg.context-feed-hint', { ttl: Math.round(config.ContextFeedTtlMs / 1000) });
  }, { scale: 1000 });
  bind('watchlog-lookback', 'WatchLogLookbackSeconds', 'number');
  bind('watchlog-entries', 'WatchLogMaxEntries', 'number');
  bind('memory-cards', 'MemoryCardsEnabled', 'check');
  bind('ffmpeg', 'FFmpegPathOverride', 'text');
  bind('frame-width', 'FrameMaxWidth', 'number');
  bind('frame-quality', 'JpegQuality', 'number');
  bind('frame-timeout', 'FrameTimeoutSeconds', 'number');
  bind('cache-dir', 'CacheDirOverride', 'text');

  /* Tool checkboxes → EnabledTools */
  const TOOL_MAP = { 'tool-now': 'get_now_watching', 'tool-moments': 'recall_recent_moments', 'tool-dialog': 'recall_dialog' };
  function renderToolState() {
    const enabled = config.ToolIntegrationEnabled;
    for (const [id, tool] of Object.entries(TOOL_MAP)) {
      $(id).checked = (config.EnabledTools || []).includes(tool);
    }
    $('tools-fields').classList.toggle('codie-greyed', !enabled);
    $('integration-id').hidden = !enabled;
  }
  for (const id of Object.keys(TOOL_MAP)) {
    $(id).addEventListener('change', event => {
      // The write is authoritative (event state → config), then re-render.
      const set = new Set(config.EnabledTools || []);
      if (event.currentTarget.checked) set.add(TOOL_MAP[id]); else set.delete(TOOL_MAP[id]);
      config.EnabledTools = [...set];
      markDirty();
      renderToolState();
    });
  }
  $('pair-stay').dataset.configKey = 'AuthScope';
  $('conn-stay').dataset.configKey = 'AuthScope';
  const syncAuthScope = () => {
    config.AuthScope = $('conn-stay').checked ? 'permanent' : 'session';
    $('pair-stay').checked = $('conn-stay').checked;
    markDirty();
  };
  $('conn-stay').addEventListener('change', syncAuthScope);
  $('pair-stay').addEventListener('change', () => {
    config.AuthScope = $('pair-stay').checked ? 'permanent' : 'session';
    $('conn-stay').checked = $('pair-stay').checked;
    markDirty();
  });

  /* --- type / users / libraries / days (composite sets) --- */
  function renderTypeChecks() {
    const types = config.ItemTypes || [];
    $('type-movies').checked = types.includes('Movies');
    $('type-episodes').checked = types.includes('Episodes');
    $('type-movies').dataset.configKey = 'ItemTypes';
    $('type-episodes').dataset.configKey = 'ItemTypes';
  }
  function readTypes() {
    const types = [];
    if ($('type-movies').checked) types.push('Movies');
    if ($('type-episodes').checked) types.push('Episodes');
    config.ItemTypes = types;
    markDirty();
  }
  $('type-movies').addEventListener('change', readTypes);
  $('type-episodes').addEventListener('change', readTypes);

  function renderLibraryList() {
    const wrap = $('lib-list');
    const selected = new Set(config.EnabledLibraries || []);
    wrap.replaceChildren(...optionEntries(options.libraries, 'id').map(lib => {
      const label = el('label', 'emby-checkbox checkboxContainer-withDescription');
      const input = el('input');
      input.type = 'checkbox';
      input.checked = selected.has(lib.id);
      input.disabled = optionsFailed; // degraded → read-only: EnabledLibraries survives verbatim on Save (FIX-1011 R4)
      input.dataset.configKey = 'EnabledLibraries';
      input.addEventListener('change', () => {
        if (optionsFailed) return; // a degraded row can never write (hostile-write bar, bounce fix)
        const set = new Set(config.EnabledLibraries || []);
        if (input.checked) set.add(lib.id); else set.delete(lib.id);
        config.EnabledLibraries = [...set];
        $('watch-empty').hidden = config.EnabledLibraries.length > 0;
        markDirty();
      });
      label.append(input, el('span', null, lib.name));
      return label;
    }));
    // The empty hint lies in the degraded state — the truth is "couldn't load",
    // not "you picked nothing" (FIX-1011 R4); the §8 load copy carries it.
    $('watch-empty').hidden = optionsFailed || (config.EnabledLibraries || []).length > 0;
  }

  /* FIX-1011 polish (defensive hardening): contract-violating Options bodies
     are rejected at ingestion (`optionsShapeOk`), but every render read still
     goes through this accessor — a bad array or entry must never throw
     mid-render. Entries without a usable id/code and name are simply absent. */
  const optionEntries = (list, idKey) => (Array.isArray(list) ? list : [])
    .filter(e => e && typeof e === 'object' && typeof e[idKey] === 'string' && typeof e.name === 'string');

  /* Degraded (Options failed) or empty/unusable — neither may assert
     "Everyone" (FIX-1011 R4). */
  const usersDegraded = () => optionsFailed || optionEntries(options.users, 'id').length === 0;

  /* §4.1 "Everyone" model: checked = all ticked and the list greyed; un-checked
     = the list is handed to individual editing ("Codie only comments for the
     people you tick"). The master asserts ONLY from a complete selection on a
     non-empty, loaded list — `[].every(...)` is true on a degraded/empty list
     and would claim Everyone over a selection we cannot see. `individualEdit`
     is the user's own mode: once they un-check the master or edit a row, the
     derive must never grey the list over their editing (bounce fix). */
  let individualEdit = false;

  function everyoneAsserted() {
    return !usersDegraded() && !individualEdit
      && optionEntries(options.users, 'id').every(u => (config.EnabledUsers || []).includes(u.id));
  }

  function renderUserList() {
    const wrap = $('user-list');
    const selected = new Set(config.EnabledUsers || []);
    // Degraded/empty → the master and every per-user box are disabled, so
    // nothing can write a selection (FIX-1011 R4).
    const degraded = usersDegraded();
    const everyone = everyoneAsserted();
    $('users-everyone').checked = everyone;
    $('users-everyone').disabled = degraded;
    wrap.replaceChildren(...optionEntries(options.users, 'id').map(user => {
      const label = el('label', 'emby-checkbox');
      const input = el('input');
      input.type = 'checkbox';
      input.checked = selected.has(user.id);
      input.disabled = everyone || degraded;
      input.addEventListener('change', () => {
        // Hostile-write bar (bounce fix): a degraded or Everyone-greyed row can
        // never write a selection, however the event arrived. Editing a row is
        // individual-editing intent (§4.1) — the derive must respect it.
        if (usersDegraded() || everyoneAsserted()) return;
        individualEdit = true;
        const set = new Set(config.EnabledUsers || []);
        if (input.checked) set.add(user.id); else set.delete(user.id);
        config.EnabledUsers = [...set];
        markDirty();
      });
      label.append(input, el('span', null, user.name));
      return label;
    }));
  }
  $('users-everyone').addEventListener('change', () => {
    // Second lock behind the disabled master (FIX-1011 R4): never assert
    // Everyone from a degraded/empty list — the write would store `[]` over the
    // real selection (`[]` = react to nobody under the current empty-set
    // semantics).
    if (usersDegraded()) return;
    // §4.1: the master is also a mode switch. Checking asserts everyone and
    // greys the rows; unchecking TAKES — it hands the list to individual
    // editing and the derive-on-render must not snap the master back over it.
    const checked = $('users-everyone').checked;
    individualEdit = !checked;
    if (checked) config.EnabledUsers = optionEntries(options.users, 'id').map(u => u.id);
    markDirty();
    renderUserList();
  });

  /* --- schedule (§4.1) --- */
  function renderDayChecks() {
    const wrap = $('schedule-days');
    const selected = new Set(config.EnabledDays || []);
    wrap.replaceChildren(...CodieStrings.DAYS.map(([key, labelKey]) => {
      const label = el('label', 'emby-checkbox');
      const input = el('input');
      input.type = 'checkbox';
      input.checked = selected.has(key);
      input.addEventListener('change', () => {
        const set = new Set(config.EnabledDays || []);
        if (input.checked) set.add(key); else set.delete(key);
        config.EnabledDays = CodieStrings.DAYS.map(d => d[0]).filter(d => set.has(d));
        markDirty();
        renderScheduleSummary();
      });
      label.append(input, el('span', null, t(labelKey)));
      return label;
    }));
    $('hours-from').value = config.EnabledHours?.from || '00:00';
    $('hours-to').value = config.EnabledHours?.to || '23:59';
    $('hours-from').dataset.configKey = 'EnabledHours';
    $('hours-to').dataset.configKey = 'EnabledHours';
  }
  function readHours() {
    config.EnabledHours = { from: $('hours-from').value || '00:00', to: $('hours-to').value || '23:59' };
    markDirty();
    renderScheduleSummary();
  }
  $('hours-from').addEventListener('change', readHours);
  $('hours-to').addEventListener('change', readHours);
  $('schedule-always').addEventListener('click', () => {
    config.EnabledDays = CodieStrings.DAYS.map(d => d[0]);
    config.EnabledHours = { from: '00:00', to: '23:59' };
    markDirty();
    renderDayChecks();
    renderScheduleSummary();
  });

  const daypart = from => {
    const h = Number(String(from).slice(0, 2));
    if (h >= 5 && h < 11) return t('cfg.schedule-mornings');
    if (h >= 11 && h < 17) return t('cfg.schedule-afternoons');
    if (h >= 17 && h < 24) return t('cfg.schedule-evenings');
    return t('cfg.schedule-overnight');
  };
  function daysSummary(days) {
    const order = CodieStrings.DAYS.map(d => d[0]);
    const labels = Object.fromEntries(CodieStrings.DAYS.map(([k, l]) => [k, t(l)]));
    if (days.length === 7) return t('cfg.schedule-every-day');
    const runs = [];
    for (const day of order) {
      if (!days.includes(day)) continue;
      const last = runs[runs.length - 1];
      if (last && order.indexOf(last.end) === order.indexOf(day) - 1) last.end = day;
      else runs.push({ start: day, end: day });
    }
    return runs.map(r => (r.start === r.end ? labels[r.start] : `${labels[r.start]}–${labels[r.end]}`)).join(', ');
  }
  function renderScheduleSummary() {
    const days = config.EnabledDays || [];
    const from = config.EnabledHours?.from || '00:00';
    const to = config.EnabledHours?.to || '23:59';
    const fullHours = from === '00:00' && to === '23:59';
    let summary;
    if (days.length === 7 && fullHours) summary = t('cfg.schedule-summary-always');
    else if (fullHours) summary = daysSummary(days) || daypart(from);
    else summary = daysSummary(days) ? `${daysSummary(days)}, ${daypart(from)}` : daypart(from);
    $('schedule-summary').textContent = ` — ${summary}`;
  }

  /* --- chattiness presets (§1) --- */
  const PRESETS = {
    chatty: { AmbientIntervalSeconds: 60, AmbientJitterSeconds: 20, MaxReactionsPerHour: 50 },
    right: { AmbientIntervalSeconds: 90, AmbientJitterSeconds: 30, MaxReactionsPerHour: 40 },
    big: { AmbientIntervalSeconds: 180, AmbientJitterSeconds: 60, MaxReactionsPerHour: 20 },
  };
  const matchPreset = () => {
    for (const [key, values] of Object.entries(PRESETS)) {
      if (Object.entries(values).every(([field, value]) => config[field] === value)) return key;
    }
    return null;
  };
  function applyPreset(key) {
    Object.assign(config, PRESETS[key]);
    markDirty();
    syncForm();
    renderChatty();
  }
  const segButtons = [...document.querySelectorAll('#chatty-seg button')];
  segButtons.forEach((button, i) => {
    button.addEventListener('click', () => applyPreset(button.dataset.preset));
    button.addEventListener('keydown', event => {
      const step = { ArrowRight: 1, ArrowDown: 1, ArrowLeft: -1, ArrowUp: -1 }[event.key];
      if (!step) return;
      event.preventDefault();
      const next = segButtons[(i + step + segButtons.length) % segButtons.length];
      next.focus();
      applyPreset(next.dataset.preset);
    });
  });

  function renderChatty() {
    const on = Boolean(config.AmbientEnabled);
    $('chatty-body').classList.toggle('codie-greyed', !on);
    const preset = matchPreset();
    segButtons.forEach(button => {
      const selected = on && button.dataset.preset === preset;
      button.setAttribute('aria-checked', String(selected));
      button.tabIndex = selected || (!preset && button === segButtons[0]) ? 0 : -1;
    });
    let summary;
    if (!on) {
      summary = t('cfg.chatty-off');
    } else if (preset) {
      // Spec §4.2: 60 → "a minute"; after "every" the article reads wrong
      // ("every a minute"), so composition drops it. Strings stay verbatim.
      summary = t('cfg.chatty-summary', {
        interval: CodieStrings.humanInterval(config.AmbientIntervalSeconds).replace(/^an? /, ''),
        cap: config.MaxReactionsPerHour,
      });
      if (config.SkipWhenDialogRecent) {
        summary = `${summary.replace(/\.$/, '')} ${t('cfg.quiet-appended')}`;
      }
    } else {
      summary = t('cfg.chatty-summary-custom');
    }
    $('chatty-summary').textContent = summary;
    $('timing-summary').textContent = ` — ${preset ? t(`cfg.preset-${preset}`) : t('cfg.timing-custom')}`;
    $('timing-fine').classList.toggle('codie-greyed', !on);
  }

  /* ================= pairing state machine (§3) ================= */
  function setPairState(next, patch = {}) {
    const enteringPaired = next === 'paired' && pair.state !== 'paired';
    pair.state = next;
    Object.assign(pair, patch);
    renderPairing();
    schedulePoll();
    // integrationId is generated server-side at Pair/Confirm —
    // Options fetched only at boot shows an empty Integration-ID row until a reload.
    if (enteringPaired) refreshOptions();
  }

  /* Options is the only source for the library/user/language lists. When it
     fails they are unavailable: the renderers above go degraded and the §8
     load copy is surfaced here — ONE notice shared by the boot() and
     refreshOptions() failure paths (FIX-1011 R3). `gen` fences stale fetches:
     a slow failure must never degrade lists a newer fetch already restored. */
  function markOptionsLoadFailed(gen) {
    if (gen !== optionsGen) return;
    optionsFailed = true;
    saveStatusText(t('cfg.load-failed'), 'error');
  }

  /* Re-fetch Options on entering the paired state (it carries integrationId).
     On failure the lists stay unavailable (degraded render + notice above) and
     `renderIntegrationId()` falls back to config.IntegrationId — the same
     server-side value the Options endpoint reads. */
  async function refreshOptions() {
    const gen = ++optionsGen;
    try {
      const opts = await api.options();
      if (gen !== optionsGen) return; // stale result — a newer Options fetch owns the shared state
      options = opts;
      if (optionsFailed) {
        optionsFailed = false;
        // The lists are real again — retire OUR load notice, and only ours: the
        // same §8 copy also covers a failed config read, whose notice is still
        // the truth while `configLoaded` is false.
        if (configLoaded && $('save-status').textContent === t('cfg.load-failed')) {
          saveStatusText(dirty ? t('cfg.unsaved') : '');
        }
      }
    } catch {
      markOptionsLoadFailed(gen);
    }
    fillLanguageSelect('comment-language', 'lang.auto');
    fillLanguageSelect('subs-lang', 'cfg.subs-lang-auto');
    renderLibraryList();
    renderUserList();
    renderIntegrationId();
  }

  function overlayFor(errCode) {
    switch (errCode) {
      case 'wrong-code': return { key: 'pair.err-code', tone: 'error' };
      case 'code-expired': return { key: 'pair.err-expired', tone: 'error' };
      case 'device-busy': return { key: 'pair.err-busy', tone: 'warn' };
      case 'clock-skew': {
        // Meta only for a real measured magnitude — 0 (or sub-minute, which
        // rounds to 0) is no magnitude. Never invent one (§5.2 honesty).
        const minutes = skewMinutes(status?.clockSkewSeconds);
        return {
          key: 'pair.err-skew',
          tone: 'warn',
          ...(minutes > 0
            ? { metaKey: 'pair.err-skew-meta', metaVars: { minutes } }
            : {}),
        };
      }
      default: return { key: 'pair.err-generic', tone: 'error', vars: { reason: reason('other') } };
    }
  }

  async function mapPairError(errCode, raw) {
    pairRawErrors.push(raw || errCode);
    if (errCode === 'clock-skew' && skewMinutes(status?.clockSkewSeconds) === 0) {
      // Pull fresh status: if the server measured the skew, the meta gets to say so.
      try {
        status = await api.status();
        renderStatusSafe();
      } catch { /* no measurement → no meta */ }
    }
    switch (errCode) {
      case 'unreachable':
        setPairState('unreachable');
        return;
      case 'firmware-too-old':
        setPairState('firmware-gated', { gateHold: pair.state === 'verifying' });
        return;
      case 'not-signed-in':
        setPairState('device-signed-out');
        return;
      case 'code-expired':
        setPairState('ready', { overlay: overlayFor(errCode) });
        return;
      default:
        if (pair.state === 'verifying' || pair.state === 'code-entry') {
          setPairState('code-entry', { overlay: overlayFor(errCode) });
          if (errCode === 'wrong-code') {
            const code = $('pair-code');
            code.focus();
            code.setSelectionRange(0, code.value.length);
          }
        } else {
          setPairState(pair.state, { overlay: overlayFor(errCode) });
        }
    }
  }

  function renderPairing() {
    const face = $('pairing-panel');
    const statusFace = $('status-face');
    if (pair.state === 'paired') {
      face.hidden = true;
      statusFace.hidden = false;
      $('conn-details').hidden = false;
      renderStatusSafe();
      return;
    }
    statusFace.hidden = true;
    $('conn-details').hidden = true;
    face.hidden = false;

    const hero = $('pair-hero');
    const body = $('pair-body');
    const meta = $('pair-meta');
    const actions = $('pair-actions');
    hero.textContent = '';
    body.textContent = '';
    meta.textContent = pair.note || '';
    actions.replaceChildren();
    $('pair-searching-line').hidden = true;
    $('pair-results').replaceChildren();
    $('pair-type-instead').hidden = true;
    $('pair-address-block').hidden = true;
    $('pair-stay-block').hidden = true;
    $('pair-code-block').hidden = true;

    const overlay = $('pair-overlay');
    overlay.hidden = !pair.overlay;
    overlay.dataset.tone = pair.overlay?.tone || '';
    $('pair-overlay-text').textContent = pair.overlay ? t(pair.overlay.key, pair.overlay.vars) : '';
    $('pair-overlay-meta').textContent = pair.overlay?.metaKey ? t(pair.overlay.metaKey, pair.overlay.metaVars) : '';

    const addressBlock = (primary = false) => {
      $('pair-address-block').hidden = false;
      if (!$('pair-address').value) $('pair-address').value = config.DeviceBaseUrl || '';
      actions.append(btn('act.use-address', primary ? 'button-submit' : '', useTypedAddress));
    };

    switch (pair.state) {
      case 'unconfigured':
        if (configLoaded) {
          hero.textContent = t('pair.hero-title');
          body.textContent = t('pair.hero-body');
        } else {
          // Settings never loaded — claiming "isn't set up yet" would be a lie.
          hero.textContent = t('cfg.load-failed');
        }
        actions.append(btn('act.find', 'button-submit', runDiscover));
        addressBlock();
        break;

      case 'searching':
        $('pair-searching-line').hidden = false;
        actions.append(btn('act.cancel', '', () => setPairState(config.DeviceBaseUrl ? 'checking' : 'unconfigured')));
        break;

      case 'search-empty':
        body.textContent = t('pair.search-empty');
        addressBlock(true);
        actions.append(btn('act.search-again', '', runDiscover));
        break;

      case 'search-failed':
        // The search never produced a result — say so (§3.1 has no state for
        // this; gap-reported). Retry is the primary exit.
        body.textContent = t('pair.search-failed');
        actions.append(btn('act.search-again', 'button-submit', runDiscover));
        addressBlock();
        break;

      case 'search-results':
        $('pair-results').replaceChildren(...pair.results.map(device => {
          const row = el('li');
          row.dataset.row = 'device';
          const main = el('div', 'codie-row-main');
          main.append(el('span', 'codie-row-label', t('pair.device-row', { name: device.name, host: device.host })));
          const use = btn('act.use-this', '', () => useDiscovered(device));
          main.append(use);
          row.append(main);
          return row;
        }));
        $('pair-type-instead').hidden = false;
        addressBlock();
        break;

      case 'checking':
        body.textContent = t('pair.checking');
        actions.append(btn('act.change-address', '', () => setPairState('checking', { showAddress: true })));
        if (pair.showAddress) addressBlock();
        break;

      case 'unreachable':
        body.textContent = t('pair.unreachable', { url: config.DeviceBaseUrl || '' });
        actions.append(btn('act.try-again', 'button-submit', checkAgain));
        actions.append(btn('act.change-address', '', () => setPairState('unreachable', { showAddress: true })));
        if (pair.showAddress) addressBlock();
        break;

      case 'firmware-gated':
        hero.textContent = t('pair.firmware-title');
        body.textContent = t('pair.firmware-body');
        meta.textContent = [
          t('pair.firmware-meta', { current: status?.firmware?.current || '?', required: status?.firmware?.required || '?' }),
          pair.gateHold ? t('pair.firmware-hold') : '',
        ].filter(Boolean).join(' · ');
        actions.append(btn('act.check-again', 'button-submit', checkAgain));
        actions.append(btn('act.change-address', '', () => setPairState('firmware-gated', { showAddress: true })));
        if (pair.showAddress) addressBlock();
        // Spec §6: in the gated state the test action is shown disabled, with a
        // tooltip — a gated device would reject the turn.
        const gatedTest = btn('act.test', 'button-submit');
        gatedTest.disabled = true;
        gatedTest.title = t('test.gate-tooltip');
        actions.append(gatedTest);
        break;

      case 'device-signed-out':
        body.textContent = t('pair.signed-out');
        actions.append(btn('act.check-again', 'button-submit', checkAgain));
        break;

      case 'ready':
        body.textContent = t('pair.ready', { name: status?.device?.name || '' });
        $('pair-stay-block').hidden = false;
        $('pair-stay').checked = config.AuthScope === 'permanent';
        actions.append(btn('act.start-pairing', 'button-submit', startPairing));
        actions.append(btn('act.change-address', '', () => setPairState('ready', { showAddress: true })));
        if (pair.showAddress) addressBlock();
        break;

      case 'code-entry':
      case 'verifying': {
        const verifying = pair.state === 'verifying';
        body.textContent = verifying ? t('pair.verifying') : t('pair.code-prompt');
        $('pair-code-block').hidden = false;
        const code = $('pair-code');
        code.disabled = verifying;
        const submit = btn('act.pair', 'button-submit', confirmPairing);
        submit.id = 'pair-submit';
        submit.disabled = verifying || code.value.length !== 6;
        const cancel = btn('act.cancel', '', cancelPairing);
        cancel.disabled = verifying;
        actions.append(submit, cancel);
        if (!verifying) code.focus();
        break;
      }
    }
    renderTechnical();
  }

  /* --- pairing actions --- */
  const DISCOVER_FAILED = { failed: true };
  const DISCOVER_TIMED_OUT = { timedOut: true };
  async function runDiscover() {
    setPairState('searching', { overlay: null, note: null, showAddress: false });
    actionBusy = true;
    schedulePoll();
    try {
      const DISCOVER_TIMEOUT_MS = 6000; // named: the §3.1/§11 race deadline for one Discover
      const results = await Promise.race([
        // Three distinct outcomes (§3.1/§11): a list, an empty list ("returned
        // nothing"), or a failure — never collapse failure into "found nothing".
        // A late rejection must not escape the race after the timer wins.
        api.discover().then(
          body => (Array.isArray(body) ? body : DISCOVER_FAILED),
          () => DISCOVER_FAILED,
        ),
        new Promise(resolve => setTimeout(() => resolve(DISCOVER_TIMED_OUT), DISCOVER_TIMEOUT_MS)),
      ]);
      if (pair.state !== 'searching') return;
      if (results === DISCOVER_FAILED || results === DISCOVER_TIMED_OUT) {
        setPairState('search-failed');
      } else if (results.length) {
        setPairState('search-results', { results });
      } else {
        setPairState('search-empty');
      }
    } catch {
      if (pair.state === 'searching') setPairState('search-failed');
    } finally {
      actionBusy = false;
      schedulePoll();
    }
  }

  function normalizeUrl(value) {
    let url = String(value || '').trim().replace(/\/+$/, '');
    if (url && !/^https?:\/\//i.test(url)) url = `http://${url}`;
    return url;
  }

  async function useAddress(url) {
    const normalized = normalizeUrl(url);
    if (!normalized) return;
    config.DeviceBaseUrl = normalized;
    $('conn-url').value = normalized;
    setPairState('checking', { overlay: null, note: null, showAddress: false });
    actionBusy = true;
    schedulePoll();
    try {
      // Pairing actions write immediately — the Save bar is bypassed (§7).
      await api.saveConfig(config);
      savedConfig = { ...config };
      dirty = false;
      saveStatusText('');
      await probeDevice();
    } catch {
      // The failed action was persisting the address (§7 pairing actions write
      // immediately) — name that, never "pairing failed".
      setPairState('unconfigured', { overlay: { key: 'pair.err-address', tone: 'error' }, showAddress: true });
    } finally {
      actionBusy = false;
      schedulePoll();
    }
  }
  const useTypedAddress = () => {
    pair.deviceId = null;
    return useAddress($('pair-address').value);
  };
  function useDiscovered(device) {
    pair.deviceId = device.deviceId;
    useAddress(`http://${device.host}`);
  }

  async function probeDevice() {
    try {
      status = await api.status();
      renderStatusSafe();
    } catch { /* stay in checking */ }
    if (pair.state !== 'checking') return;
    if (!status || !status.reachable) { setPairState('unreachable'); return; }
    if (status.gate === 'firmware-too-old') { setPairState('firmware-gated'); return; }
    if (status.gate === 'not-signed-in') { setPairState('device-signed-out'); return; }
    setPairState('ready', { gateHold: false });
  }
  const checkAgain = () => {
    setPairState('checking', { overlay: null, gateHold: false });
    actionBusy = true;
    probeDevice().finally(() => { actionBusy = false; schedulePoll(); });
  };

  async function startPairing() {
    setPairState('checking', { overlay: null });
    actionBusy = true;
    schedulePoll();
    try {
      const result = await api.pairBegin(pair.deviceId
        ? { deviceId: pair.deviceId }
        : { baseUrl: config.DeviceBaseUrl });
      if (result.ok) {
        $('pair-code').value = '';
        setPairState('code-entry', { overlay: null });
      } else {
        await mapPairError(result.errCode, result.errCode);
      }
    } catch (e) {
      // Map from the body regardless of HTTP status; transport failures mean
      // the device is unreachable (§11 named exits, not the generic fallback).
      await mapPairError(e.body?.errCode || 'unreachable', e.body?.errCode || 'transport-failure');
    } finally {
      actionBusy = false;
      schedulePoll();
    }
  }

  async function confirmPairing() {
    const code = $('pair-code').value;
    setPairState('verifying', { overlay: null });
    actionBusy = true;
    schedulePoll();
    credWindowOpen();
    let moveConfirmed = false;
    try {
      await settleInFlightWrite();
      const result = await api.pairConfirm({ code, authScope: $('pair-stay').checked ? 'permanent' : 'session' });
      if (result.ok) {
        config.AuthScope = $('pair-stay').checked ? 'permanent' : 'session';
        /* Pair/Confirm already persisted AuthScope and minted the
           pairing secret server-side (DevicePairingService saves BEFORE reporting ok),
           and Jellyfin's UpdateConfiguration is a FULL replace — writing this boot-era
           `config` (LocalSecret: '') back would wipe the fresh credential and un-pair
           the device within one Status poll. Re-read instead; never write a config we
           didn't just read (§7). */
        await rereadConfig();
        moveConfirmed = true;
        pair.note = null;
        justPaired = true;
        setPairState('paired', { overlay: null, gateHold: false });
      } else {
        await mapPairError(result.errCode, result.errCode);
      }
    } catch (e) {
      // Same contract as Pair/Begin: body's errCode wins over HTTP status;
      // a transport drop is §11 `unreachable`, never the generic fallback.
      await mapPairError(e.body?.errCode || 'unreachable', e.body?.errCode || 'transport-failure');
    } finally {
      await credWindowClose(moveConfirmed);
      actionBusy = false;
      schedulePoll();
    }
  }

  async function cancelPairing() {
    try { await api.pairCancel(); } catch { /* the panel moves on either way */ }
    setPairState('ready', { overlay: null });
    schedulePoll();
  }

  /* --- code entry control (§3.2) --- */
  const codeInput = $('pair-code');
  codeInput.addEventListener('input', () => {
    const clean = codeInput.value.replace(/\D/g, '').slice(0, 6);
    if (clean !== codeInput.value) codeInput.value = clean;
    const submit = $('pair-submit');
    if (submit) submit.disabled = clean.length !== 6;
  });
  codeInput.addEventListener('keydown', event => {
    if (event.key === 'Enter' && codeInput.value.length === 6) {
      event.preventDefault();
      confirmPairing();
    }
  });

  /* ================= status face (§5) ================= */
  function renderStatusSafe() {
    if ($('status-rows').contains(document.activeElement)) {
      statusRenderQueued = true;
      return;
    }
    renderStatus();
  }
  $('status-rows').addEventListener('focusout', () => {
    if (statusRenderQueued) {
      statusRenderQueued = false;
      renderStatus();
    }
  });

  function statusRow(kind, { label, value, sub, tone, action } = {}) {
    const li = el('li');
    li.dataset.row = kind;
    if (tone) li.dataset.tone = tone;
    const main = el('div', 'codie-row-main');
    main.append(el('span', 'codie-row-label', label));
    if (value) main.append(el('span', 'codie-row-value', value));
    li.append(main);
    if (sub) li.append(el('div', 'codie-row-sub', sub));
    if (action) {
      const wrap = el('div', 'codie-row-action');
      wrap.append(action);
      li.append(wrap);
    }
    return li;
  }

  function renderStatus() {
    if (!status || pair.state !== 'paired') return;
    const rowWrap = $('status-rows');
    const rows = [];

    /* Headline (§5.1.1) */
    const skew = status.clockSkewSeconds || 0;
    const expiringSoon = Boolean(status.device?.expiresAt)
      && (new Date(status.device.expiresAt).getTime() - Date.now()) < 2 * 3600 * 1000;
    const toolsOn = status.executor !== 'disabled';
    const attention = (toolsOn && status.executor !== 'connected')
      || expiringSoon || (skew !== 0 && Math.abs(skew) > 60);
    let headline = t('st.ok');
    let dotState = 'ok';
    if (actionBusy) {
      headline = t('st.checking');
      dotState = 'wait';
    } else if (status.gate === 'firmware-too-old') {
      headline = t('st.gated');
      dotState = 'error';
    } else if (!status.reachable) {
      headline = t('st.down');
      dotState = 'error';
    } else if (attention) {
      headline = t('st.attention');
      dotState = 'wait';
    }
    if (justPaired) {
      headline = t('pair.done');
      dotState = 'ok';
    }
    $('headline').textContent = headline;
    $('statusline').dataset.state = dotState;
    $('statusline').classList.toggle('dot-pulse', actionBusy);

    /* 2. device row (always) */
    const deviceText = status.device?.authScope === 'session'
      ? t('st.paired-session', {
          name: status.device.name, host: hostOf(status.device.baseUrl),
          when: status.device.expiresAt ? relFuture(status.device.expiresAt) : '',
        })
      : t('st.paired-permanent', { name: status.device?.name || '', host: hostOf(status.device?.baseUrl) });
    const [deviceLabel, ...rest] = deviceText.split(' — ');
    rows.push(statusRow('device', {
      label: deviceLabel,
      value: rest.join(' — ') || undefined,
      tone: expiringSoon ? 'warn' : undefined,
      sub: expiringSoon ? t('st.expiring-soon') : undefined,
    }));

    /* §9.3 managed-secret facts row (Connection details): the secret is never
       rendered — its state, scope and expiry are. */
    const scopeText = rest.join(' — ');
    $('conn-secret').textContent = scopeText
      ? `${t('pair.secret-stored')} · ${scopeText}`
      : t('pair.secret-stored');
    $('conn-secret').dataset.tone = expiringSoon ? 'warn' : '';

    /* 3. reachability (only when down) */
    if (!status.reachable) {
      rows.push(statusRow('reach', {
        label: t('st.offline'),
        tone: 'error',
        sub: status.reconnect === 'bounded' && status.reconnectGaveUp
          ? t('st.offline-gave-up', { minutes: config.ReconnectGiveUpMinutes })
          : t('st.offline-retry'),
        action: btn('act.try-again', '', checkAgain),
      }));
    }

    /* 4. firmware gate (only when gated) */
    if (status.gate === 'firmware-too-old') {
      const li = el('li');
      li.dataset.row = 'gate';
      li.dataset.tone = 'error';
      li.append(el('div', 'codie-row-label codie-pair-strong', t('pair.firmware-title')));
      li.append(el('div', 'codie-row-sub', t('pair.firmware-body')));
      li.append(el('div', 'codie-row-sub', t('pair.firmware-meta', {
        current: status.firmware?.current || '?', required: status.firmware?.required || '?',
      })));
      if (status.paired) li.append(el('div', 'codie-row-sub', t('pair.firmware-hold')));
      const wrap = el('div', 'codie-row-action');
      wrap.append(btn('act.check-again', '', checkAgain));
      li.append(wrap);
      rows.push(li);
    }

    /* 5. Q&A channel (when tools enabled) */
    if (toolsOn) {
      const qaKey = status.executor === 'connected' ? 'st.qa-ready'
        : status.executor === 'connecting' ? 'st.qa-connecting' : 'st.qa-down';
      rows.push(statusRow('qa', {
        label: t(qaKey),
        tone: status.executor === 'connected' ? undefined : 'warn',
      }));
    }

    /* 6. watching now (only during playback) */
    if (status.nowWatching) {
      rows.push(statusRow('watching', {
        label: watchingLabel(status.nowWatching),
        sub: [
          status.nowWatching.users ? t('st.watching-with', { users: status.nowWatching.users }) : '',
          status.nowWatching.count ? t('st.session-count', { count: status.nowWatching.count }) : '',
        ].filter(Boolean).join(' · '),
      }));
    }

    /* 7. last comment (only when one exists) */
    if (status.lastReaction) {
      if (status.lastReaction.turnState === 'pending') {
        rows.push(statusRow('last', { label: t('st.last-thinking') }));
      } else if (status.lastReaction.text) {
        rows.push(statusRow('last', {
          label: t('st.last', {
            when: relTime(status.lastReaction.at),
            text: truncate(status.lastReaction.text, 80),
          }),
        }));
      }
    }

    /* 8. clock skew (> 60 s amber, > 300 s red) */
    if (Math.abs(skew) > 60) {
      const minutes = Math.round(Math.abs(skew) / 60);
      rows.push(statusRow('skew', {
        label: Math.abs(skew) > 300
          ? t('st.skew-blocked', { minutes })
          : t('st.skew-warn', { minutes }),
        sub: t('st.skew-tolerance'),
        tone: Math.abs(skew) > 300 ? 'error' : 'warn',
      }));
    }

    /* 9. last hiccup (only when lastError exists; dismissible) */
    if (status.lastError && status.lastError.at !== dismissedErrorAt) {
      // §5.2: the clock-skew message names the fix (NTP) and the tolerance.
      const message = status.lastError.kind === 'clock-skew'
        ? `${reason('clock-skew')} ${t('st.skew-tolerance')}`
        : reason(status.lastError.kind);
      rows.push(statusRow('error', {
        label: t('st.error', { when: relTime(status.lastError.at), message }),
        tone: 'error',
        action: btn('act.dismiss', '', () => {
          dismissedErrorAt = status.lastError.at;
          renderStatus();
        }),
      }));
    }

    rowWrap.replaceChildren(...rows);
    $('pair-hint').hidden = Boolean(status.lastTest);
    renderTest();
    renderTechnical();
  }

  /* ================= TestReaction (§6) ================= */
  const TEST_BUTTON = {
    idle: ['act.test', false],
    pending: ['act.test-sending', true],
    thinking: ['act.test-sending', true],
    success: ['act.test-again', false],
    busy: ['act.test', false],
    timeout: ['act.test', false],
    skew: ['act.test', false],
    failed: ['act.test', false],
  };

  function setTest(next, patch = {}) {
    Object.assign(test, patch);
    test.state = next;
    renderTest();
    schedulePoll();
  }

  function renderTest() {
    const button = $('test-reaction');
    const [labelKey, disabled] = TEST_BUTTON[test.state];
    // Spec §6: while the firmware gate is held the button is disabled with a
    // tooltip — a gated device rejects the turn anyway.
    const gated = status?.gate === 'firmware-too-old';
    button.textContent = t(labelKey);
    button.disabled = disabled || gated;
    if (gated) button.title = t('test.gate-tooltip');
    else button.removeAttribute('title');
    const result = $('test-result');
    result.dataset.tone = '';
    const quote = $('test-quote');
    quote.hidden = true;
    $('test-quote-more').hidden = true;

    switch (test.state) {
      case 'pending':
        result.textContent = t('test.pending');
        break;
      case 'thinking':
        result.textContent = t('test.thinking');
        break;
      case 'success':
        result.textContent = t('test.said');
        quote.hidden = false;
        $('test-quote-text').textContent = `“${test.expanded ? test.quote : truncate(test.quote, 140)}”`;
        $('test-quote-more').hidden = test.expanded || (test.quote || '').length <= 140;
        break;
      case 'busy':
        result.textContent = t('test.busy');
        break;
      case 'timeout':
        result.textContent = t('test.timeout');
        break;
      case 'skew':
        result.dataset.tone = 'warn';
        result.textContent = t('pair.err-skew');
        break;
      case 'failed':
        result.dataset.tone = 'error';
        result.textContent = t('test.failed', { reason: reason(test.errKind || 'other') });
        break;
      default:
        result.textContent = '';
    }
    if (test.state === 'skew') {
      const minutes = skewMinutes(status?.clockSkewSeconds);
      if (minutes > 0) {
        // Magnitude only when measured and real — "off by about 0" is a lie.
        const meta = el('span', 'codie-unit', ` ${t('pair.err-skew-meta', { minutes })}`);
        result.append(meta);
      }
    }
    renderTechnical();
  }

  $('test-quote-more').addEventListener('click', () => {
    test.expanded = true;
    renderTest();
  });

  async function sendTest() {
    if (test.state === 'pending' || test.state === 'thinking') return;
    // Anchor on server-clock time: the last record seen before this turn (if any)
    // is the floor this turn must beat — never Date.now().
    const floorAt = status?.lastTest?.at ? Date.parse(status.lastTest.at) : NaN;
    setTest('pending', {
      quote: '', expanded: false, errKind: null, startedAt: Date.now(),
      atFloor: Number.isFinite(floorAt) ? floorAt : null,
      atAnchor: null,
    });
    actionBusy = true;
    schedulePoll();
    clearTimeout(testDeadlineTimer);
    clearTimeout(thinkingTimer);
    thinkingTimer = setTimeout(() => {
      if (test.state === 'pending') setTest('thinking');
    }, 3000);
    /* The 180 s device turn cap is the hard timeout (§6). */
    testDeadlineTimer = setTimeout(() => {
      if (test.state === 'pending' || test.state === 'thinking') {
        setTest('timeout');
        actionBusy = false;
        schedulePoll();
      }
    }, 180000);
    try {
      await api.testReaction();
    } catch (e) {
      setTest('failed', { errKind: e.body?.errKind || 'network' });
      actionBusy = false;
      schedulePoll();
    }
  }
  $('test-reaction').addEventListener('click', sendTest);

  /* Poll-driven reconciliation of the async test turn (§6). */
  function reconcileTest() {
    if (!status?.lastTest) return;
    const lt = status.lastTest;
    // Never adopt a turn older than the one we are waiting on — a stale poll
    // would otherwise show the previous test's quote as the new result. Only a
    // real in-flight sendTest (startedAt > 0) can adopt at all.
    if (!(test.startedAt > 0)) return;
    const atMs = Date.parse(lt.at);
    if (!Number.isFinite(atMs)) return;
    // Server-to-server anchor: first observation of this turn's own pending
    // record fixes the anchor; a record stamped before the anchor (or before the
    // pre-send floor) belongs to an earlier turn and is never adopted — no
    // browser clock is consulted anywhere here.
    if (lt.state === 'pending' && test.atAnchor == null) test.atAnchor = atMs;
    if (test.atAnchor != null) {
      if (atMs < test.atAnchor) return;                 // stamped before this turn's pending record
    } else if (test.atFloor != null && atMs <= test.atFloor) {
      return;                                           // the pre-send record (or older): stale
    }
    if (lt.state === 'pending') return;
    if (test.state !== 'pending' && test.state !== 'thinking') return;
    clearTimeout(thinkingTimer);
    clearTimeout(testDeadlineTimer);
    if (lt.state === 'success') setTest('success', { quote: lt.text || '' });
    else if (lt.state === 'busy') setTest('busy');
    else if (lt.state === 'timeout') setTest('timeout');
    else if (lt.errKind === 'clock-skew') setTest('skew', { errKind: 'clock-skew' });
    else setTest('failed', { errKind: lt.errKind || 'other' });
    actionBusy = false;
    schedulePoll();
  }

  /* ================= technical details (§5.1.10) ================= */
  function techRow(dl, key, value) {
    if (value === undefined || value === null || value === '') return;
    dl.append(el('dt', null, key), el('dd', null, String(value)));
  }
  function renderTechnical() {
    const dl = el('dl');
    if (pairRawErrors.length) techRow(dl, 'Pairing errors', pairRawErrors.join(', '));
    techRow(dl, 'DeviceBaseUrl', config.DeviceBaseUrl || '—');
    techRow(dl, 'AuthScope', config.AuthScope);
    techRow(dl, 'user_id', status?.device?.userId ? `${String(status.device.userId).slice(0, 8)}…` : '—');
    techRow(dl, 'local_session_id', status?.device?.sessionIdFragment ? `${status.device.sessionIdFragment}…` : '—');
    techRow(dl, 'expiresAt', status?.device?.expiresAt || '—');
    techRow(dl, 'Firmware', status ? `${status.firmware?.current || '?'} / needs ${status.firmware?.required || '?'}` : '—');
    techRow(dl, 'Gate', status?.gate);
    techRow(dl, 'Capabilities', status ? `executor=${status.executor}, deadPeer=${status.deadPeer}` : '—');
    techRow(dl, 'Reconnect', status ? `${status.reconnect}, gaveUp=${status.reconnectGaveUp}` : '—');
    techRow(dl, 'clockSkewSeconds', status?.clockSkewSeconds ?? '—');
    techRow(dl, 'lastReaction', status?.lastReaction
      ? `${status.lastReaction.at} · turnState=${status.lastReaction.turnState}` : '—');
    techRow(dl, 'lastTest', status?.lastTest
      ? `${status.lastTest.at} · state=${status.lastTest.state}${status.lastTest.errKind ? ` · errKind=${status.lastTest.errKind}` : ''}` : '—');
    techRow(dl, 'lastError', status?.lastError
      ? `${status.lastError.at} · kind=${status.lastError.kind} · ${status.lastError.message}` : '—');
    if (test.state === 'failed' || test.state === 'skew') {
      techRow(dl, 'Test raw', `state=${test.state}${test.errKind ? ` · errKind=${test.errKind}` : ''}`);
    }
    $('technical-body').replaceChildren(dl);
  }

  /* ================= save model (§7) ================= */
  /* Pairing actions mutate the plugin config SERVER-side (Pair/Confirm mints
     LocalSecret/UserId/IntegrationId; Unpair clears them). The page must take
     the server's word for it: re-read, then reset the save bar to what was
     read. Writing the local object back would full-replace the just-minted
     credential with the boot-era value. */

  /* THE credential-move invariant (§7), one rule for every entry point — our
     Pair/Confirm, our Unpair, a pairing transition observed from a Status
     poll, and a Save racing any of them: Jellyfin's config write is a FULL
     replace, so a config read BEFORE a server-side credential move reverts
     that move whenever its write lands after the move — the bar says "Saved."
     while the next Status poll flips the truth back. Therefore a write never
     lands between a credential move and the re-read that adopted its result.
     `credWindow` opens before the move is requested (or before an observed
     transition is adopted) and closes only after that re-read has landed;
     `api.saveConfig` — the single chokepoint both write sites go through —
     refuses while it is open; `doSave` defers a click to the window's close,
     where the baseline is the post-re-read config; and a move already in
     flight waits out a write that is already in flight, because
     save-before-move is the order that cannot clobber. A failed action owes
     no re-read: its window closes without flushing and the queued save never
     runs — an unconfirmed outcome never writes. A re-read that fails closes
     the window disarmed (configLoaded false), so a deferred save writes
     nothing — a config we did not just successfully read is never written,
     before, during, or after any move. */
  let credWindow = 0;     // >0 while a credential move is in flight or not yet re-read
  let saveQueued = false; // a Save deferred by the window; runs at the window's close
  let saveSettled = null; // the in-flight write, if any — a move waits for it

  function credWindowOpen() { credWindow++; }

  /* Close at depth 0. `flush` is true only when the action confirmed a move
     and its re-read ran: then the deferred save writes the POST-re-read
     baseline. A failed action owes no re-read — the queue is dropped, the bar
     keeps its honest state, and an unconfirmed outcome never writes. */
  async function credWindowClose(flush = false) {
    credWindow--;
    if (credWindow !== 0 || !saveQueued) return;
    saveQueued = false;
    if (!flush) return;
    while (saving && saveSettled) {
      try { await saveSettled; } catch { /* a failed write wrote nothing */ }
    }
    doSave();
  }

  /* A write already in flight carries pre-move config: let it land first —
     save-before-move is the order that cannot clobber. */
  async function settleInFlightWrite() {
    if (saveSettled) {
      try { await saveSettled; } catch { /* a failed write wrote nothing */ }
    }
  }

  /* One shape for every re-read a credential move is owed: the window is open
     for the whole read, so no write can slip in against the pre-read config. */
  async function credReread() {
    credWindowOpen();
    try {
      await settleInFlightWrite();
      await rereadConfig();
    } finally {
      await credWindowClose(true); // the observed transition confirms the move
    }
  }
  /* One loader for boot and rereadConfig (§7): a successful read is adopted
     wholesale — merged over the §5 defaults, snapshotted as the save baseline,
     marked loaded — and the caller re-renders from it. A failed read is never
     written anywhere (zero-write-on-fail). */
  function adoptLoadedConfig(loaded) {
    config = { ...DEFAULTS, ...loaded };
    savedConfig = { ...config };
    configLoaded = true;
  }

  /* Value equality deep enough for config fields: primitives, string arrays,
     small flat objects (EnabledHours). Key order can't matter. */
  function sameValue(a, b) {
    if (a === b) return true;
    if (Array.isArray(a) || Array.isArray(b)) {
      return Array.isArray(a) && Array.isArray(b)
        && a.length === b.length && a.every((v, i) => sameValue(v, b[i]));
    }
    if (a && b && typeof a === 'object' && typeof b === 'object') {
      const ka = Object.keys(a);
      return ka.length === Object.keys(b).length
        && ka.every(k => Object.prototype.hasOwnProperty.call(b, k) && sameValue(a[k], b[k]));
    }
    return false;
  }

  /* Fields only the SERVER ever writes: Pair/Confirm mints them, Unpair clears
     them, no form control binds them. A local value for one of these is stale by
     definition — it can never win a merge back over the re-read. */
  const SERVER_ONLY_KEYS = ['LocalSecret', 'UserId', 'IntegrationId'];

  /* The user's unsaved edits against `baseline` (the last successful read). */
  function userEdits(current, baseline) {
    const edits = [];
    for (const key of Object.keys(current)) {
      if (SERVER_ONLY_KEYS.includes(key)) continue;
      if (!Object.prototype.hasOwnProperty.call(baseline, key)) continue;
      if (!sameValue(current[key], baseline[key])) edits.push({ key, value: current[key] });
    }
    return edits;
  }

  async function rereadConfig() {
    try {
      const loaded = await api.loadConfig();
      const wasLoaded = configLoaded; // captured after the read: boot may land during it
      /* The action just moved credential fields server-side — the re-read is the
         new truth for THOSE. Edits the user made to any other field during the
         flow are still unsaved work: they survive as dirty edits against the
         re-read baseline (§7 — pairing actions ignore the save bar; they don't
         silently discard it). Where the server also moved a field, the server
         wins — never the local value. */
      const prevBaseline = savedConfig;
      const pending = wasLoaded ? userEdits(config, prevBaseline) : [];
      adoptLoadedConfig(loaded);
      let survived = false;
      for (const { key, value } of pending) {
        if (!sameValue(loaded[key], prevBaseline[key])) continue; // server moved it — server wins
        config[key] = value;
        survived = true;
      }
      dirty = survived;
      // While the Options lists are degraded, the load notice owns the bar
      // (FIX-1011 polish): a config re-read must not wipe the only explanation
      // for greyed lists — it retires only when Options itself recovers.
      if (!(optionsFailed && $('save-status').textContent === t('cfg.load-failed'))) {
        saveStatusText(survived ? t('cfg.unsaved') : '');
      }
      if (!wasLoaded) $('save').disabled = false; // a successful read ends the load-failed state
      syncForm();
      renderToolState();
    } catch {
      // Pairing itself stands (the server already persisted it); what fails is
      // our right to claim the form shows the server's settings — and to write
      // anything back. Disarm EXACTLY like a boot read-failure (§7: never write
      // a config we didn't successfully read): Save off, saveConfig refuses, no
      // fake "Unsaved changes" from later edits, §8 load copy in the bar until
      // a page refresh re-reads. The form keeps the last values we really did
      // read — boot shows §5 defaults only because it has nothing real to show.
      configLoaded = false;
      dirty = false;
      $('save').disabled = true;
      saveStatusText(t('cfg.load-failed'), 'error');
    }
  }

  function saveStatusText(text, tone) {
    const node = $('save-status');
    node.dataset.tone = tone || '';
    node.textContent = text;
    node.style.animation = 'none';
    void node.offsetWidth;
    node.style.animation = '';
  }
  function markDirty() {
    if (!configLoaded) return; // Save is off until settings load — no fake "Unsaved changes"
    if (!dirty) {
      dirty = true;
      saveStatusText(t('cfg.unsaved'));
    }
  }

  function toolsChanged() {
    return savedConfig
      && ['Tools', 'ToolIntegrationEnabled', 'ExecutorReconnectPolicy'].some(k => savedConfig[k] !== config[k])
      || JSON.stringify(savedConfig.EnabledTools || []) !== JSON.stringify(config.EnabledTools || []);
  }

  async function doSave() {
    // Invariant (§7): a config we did not just successfully read is never
    // written — boot read-fail and re-read fail both leave configLoaded false.
    if (!configLoaded || saving) return;
    // A credential move owns the config right now: defer, don't drop — the
    // window's close re-runs this save against the post-re-read baseline.
    if (credWindow > 0) {
      saveQueued = true;
      return;
    }
    saving = true;
    saveSettled = doSaveWrite();
    await saveSettled;
    saveSettled = null;
  }
  async function doSaveWrite() {
    $('save').disabled = true;
    saveStatusText(t('cfg.saving'));
    try {
      await api.saveConfig(config);
    } catch (e) {
      $('save').textContent = t('act.save-again');
      const body = e && e.body;
      if (body && Array.isArray(body.errors)) {
        for (const item of body.errors) openAndFocusField(item.field);
        const labels = body.errors.map(x => x.label).filter(Boolean);
        saveStatusText(labels.length
          ? t('cfg.save-failed', { fields: labels.join(', ') })
          : t('cfg.save-error', { reason: reason('other') }), 'error');
      } else {
        saveStatusText(t('cfg.save-error', { reason: reason('other') }), 'error');
      }
      saving = false;
      $('save').disabled = false;
      return;
    }
    const changed = toolsChanged();
    savedConfig = { ...config };
    dirty = false;
    $('save').textContent = t('act.save');
    saveStatusText(t('cfg.saved'));
    saving = false;
    $('save').disabled = false;
    if (changed) {
      const note = $('tools-updating');
      note.hidden = false;
      setTimeout(() => { note.hidden = true; }, 12000);
    }
  }
  $('save').addEventListener('click', doSave);

  /* ================= unpair (§3.4) ================= */
  const dialog = $('unpair-dialog');
  let unpairInvoker = null;
  let focusRestored = true;

  // Restores focus to the invoker; if the invoker went away (a confirmed unpair
  // removes Connection details), land on the pairing panel's primary action.
  function restoreAfterDialog() {
    if (focusRestored) return;
    focusRestored = true;
    const invoker = unpairInvoker;
    unpairInvoker = null;
    if (invoker && invoker.offsetParent !== null) {
      invoker.focus();
      return;
    }
    // The invoker is gone or hidden: land on the pairing panel's next enabled
    // action instead of dropping to body (or a dead disabled button).
    const primary = [...$('pair-actions').querySelectorAll('button')].find(b => !b.disabled);
    if (primary) primary.focus();
  }

  $('unpair').addEventListener('click', event => {
    unpairInvoker = event.currentTarget;
    focusRestored = false;
    dialog.showModal();
    $('unpair-keep').focus();
  });
  $('unpair-keep').addEventListener('click', () => {
    dialog.close();
    restoreAfterDialog();
  });
  $('unpair-confirm').addEventListener('click', async () => {
    focusRestored = true; // suppress the close-event restore; we restore last
    dialog.close();
    credWindowOpen();
    let moveConfirmed = false;
    try {
      await settleInFlightWrite();
      try {
        await api.unpair();
      } catch {
        saveStatusText(t('cfg.save-error', { reason: reason('other') }), 'error');
        focusRestored = false;
        restoreAfterDialog();
        return;
      }
      // Unpair cleared LocalSecret server-side — take the server's word for it.
      // Writing the local object back (or saving it later) would restore the
      // stale credential over a cleared one.
      await rereadConfig();
      moveConfirmed = true;
      dismissedErrorAt = null;
      justPaired = false;
      setPairState('unconfigured', { note: t('pair.unpaired'), overlay: null, showAddress: false });
      focusRestored = false;
      restoreAfterDialog();
    } finally {
      await credWindowClose(moveConfirmed);
    }
  });
  // Also covers Esc-to-close in browsers that fire it; restoreAfterDialog is
  // idempotent, so the explicit calls above can't double-move focus.
  dialog.addEventListener('close', restoreAfterDialog);

  /* ================= polling (§5.3) ================= */
  function schedulePoll() {
    clearTimeout(pollTimer);
    pollTimer = setTimeout(pollStatus, actionBusy ? 1000 : 10000);
  }
  async function pollStatus() {
    try {
      status = await api.status();
    } catch {
      schedulePoll();
      return;
    }
    if (status.paired && pair.state !== 'paired') {
      // Observed transition: another session moved the credential after our
      // last read — adopt it now, so any later write carries the new truth.
      setPairState('paired', { overlay: null });
      await credReread();
    } else if (!status.paired && pair.state === 'paired') {
      setPairState(status.device?.baseUrl || config.DeviceBaseUrl ? 'checking' : 'unconfigured', { note: null });
      await credReread();
    }
    renderStatusSafe();
    reconcileTest();
    justPaired = false;
    schedulePoll();
  }

  /* Range clamps settle to the boundary on blur — no drama (§7). Empty is
     out of range too: it settles to the field's minimum, never to 0. */
  for (const input of document.querySelectorAll('#codie-companion input[type="number"]')) {
    input.addEventListener('blur', () => {
      const before = input.value;
      input.value = String(numericValue(input));
      if (input.value !== before) input.dispatchEvent(new Event('change'));
    });
  }

  /* ================= boot ================= */
  async function boot() {
    try {
      // Options failing is not a boot failure: the config still loads and saves,
      // the lists just render degraded (FIX-1011 R3).
      const gen = ++optionsGen;
      const [loaded, opts] = await Promise.all([
        api.loadConfig(),
        api.options().catch(() => { markOptionsLoadFailed(gen); return options; }),
      ]);
      if (gen === optionsGen) options = opts; // a newer Options fetch owns the lists — never clobber it
      adoptLoadedConfig(loaded);
    } catch {
      // Honest load-failure state: §5 defaults on the form, a LOAD error in the
      // bar (never save copy — nothing was saved), Save off, and no claims
      // about the device being "not set up".
      config = { ...DEFAULTS };
      savedConfig = { ...config };
      configLoaded = false;
      saveStatusText(t('cfg.load-failed'), 'error');
      $('save').disabled = true;
    }
    fillLanguageSelect('comment-language', 'lang.auto');
    fillLanguageSelect('subs-lang', 'cfg.subs-lang-auto');
    syncForm();
    renderToolState();

    try {
      status = await api.status();
    } catch { /* the pairing panel still renders */ }

    if (status?.paired) {
      setPairState('paired');
    } else if (config.DeviceBaseUrl) {
      setPairState('checking');
      actionBusy = true;
      await probeDevice();
      actionBusy = false;
    } else {
      setPairState('unconfigured');
    }
    schedulePoll();
    if (window.__codieDev) window.__codieDev.booted = true;
  }

  /* ================= dev harness hooks (only with ?dev=1) ================= */
  if (DEV_MODE) {
    window.__codieDev = {
      setPair(stateName, patch = {}) {
        if (stateName === 'paired') { justPaired = Boolean(patch.justPaired); setPairState('paired', patch); return; }
        setPairState(stateName, patch);
      },
      setOverlay(spec) { pair.overlay = spec; renderPairing(); },
      setStatus(patch) { status = { ...(status || {}), ...patch }; pair.state = 'paired'; renderPairing(); renderStatus(); },
      setTest(stateName, patch = {}) { setTest(stateName, { startedAt: 0, ...patch }); },
      setSkew(seconds) { status = { ...(status || {}), clockSkewSeconds: seconds }; },
      overlayFor(errCode) { return overlayFor(errCode); },
      applyConfig(patch) { Object.assign(config, patch); syncForm(); renderToolState(); },
      saveState(kind, opts = {}) {
        if (kind === 'unsaved') markDirty();
        if (kind === 'saving') saveStatusText(t('cfg.saving'));
        if (kind === 'saved') saveStatusText(t('cfg.saved'));
        if (kind === 'failed-fields') {
          saveStatusText(t('cfg.save-failed', { fields: opts.fields || t('cfg.interval', { n: '__' }) }), 'error');
          $('save').textContent = t('act.save-again');
          if (opts.field) openAndFocusField(opts.field);
        }
        if (kind === 'failed-generic') {
          saveStatusText(t('cfg.save-error', { reason: reason('other') }), 'error');
          $('save').textContent = t('act.save-again');
        }
      },
      openUnpair() {
        const details = $('conn-details');
        if (details && details.tagName === 'DETAILS') details.open = true;
        $('unpair').click();
      },
      refresh: pollStatus,
      get pairState() { return pair.state; },
      get testState() { return test.state; },
    };
  }

  boot();
})();
