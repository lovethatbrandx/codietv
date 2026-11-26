/*
 * Mock backend — implements the §11 page ↔ server contract with scriptable
 * state so every UI state is reachable without a device.
 *
 * Intercepts window.fetch for the /CodieCompanion/* routes and provides a
 * Jellyfin ApiClient shim (getPluginConfiguration / updatePluginConfiguration).
 * Dev harness + tests script it via window.CodieMock.setScript / setStatus.
 */
window.CodieMock = (() => {
  /* DEV-ONLY: never intercept fetch or shim ApiClient outside the
     state-preview mode — a production page must talk to the real controller.
     Only ?dev=1 activates; ?dev=0 or bare ?dev is production. */
  if (new URLSearchParams(location.search).get('dev') !== '1') return undefined;

  /* ---------------- defaults (STRUCTURE.md §5) ---------------- */
  const DEFAULT_CONFIG = {
    DeviceBaseUrl: '',
    /* Credential fields the REAL PluginConfiguration carries (IsPaired =
       LocalSecret && UserId). They exist here so a full-replace save can wipe
       them exactly like the real backend does. */
    LocalSecret: '',
    UserId: '',
    IntegrationId: '',
    AuthScope: 'permanent',
    ReconnectPolicy: 'forever',
    ReconnectGiveUpMinutes: 10,
    EnabledLibraries: ['lib-movies', 'lib-tv'],
    EnabledUsers: ['u-alice', 'u-bob', 'u-kids'],
    ItemTypes: ['Movies', 'Episodes'],
    EnabledDays: ['mon', 'tue', 'wed', 'thu', 'fri', 'sat', 'sun'],
    EnabledHours: { from: '00:00', to: '23:59' },
    AmbientEnabled: true,
    AmbientIntervalSeconds: 90,
    AmbientJitterSeconds: 30,
    MaxReactionsPerHour: 40,
    SkipWhenDialogRecent: true,
    DialogQuietWindowSeconds: 15,
    CommentLanguage: 'auto',
    AmbientRetention: 'none',
    DiagnosticRetention: 'none',
    AmbientInterrupt: false,
    DiagnosticInterrupt: true,
    Tools: 'none',
    ReactionStyleHints: '',
    IncludeSubtitleContext: true,
    SubtitleLookBehindSeconds: 30,
    SubtitleLookAheadSeconds: 5,
    SubtitleLanguagePreference: 'auto',
    SubtitleOffsetSeconds: 0,
    BlockedWords: '',
    MaxContextChars: 4000,
    ToolIntegrationEnabled: true,
    EnabledTools: ['get_now_watching', 'recall_recent_moments', 'recall_dialog'],
    ExecutorReconnectPolicy: 'always',
    ExecutorReconnectMinutes: 10,
    WatchLogLookbackSeconds: 180,
    WatchLogMaxEntries: 50,
    MemoryCardsEnabled: false,
    ContextFeedEnabled: true,
    ContextFeedTtlMs: 20000,
    FFmpegPathOverride: '',
    FrameMaxWidth: 640,
    JpegQuality: 80,
    FrameTimeoutSeconds: 15,
    CacheDirOverride: '',
  };

  const DEFAULT_OPTIONS = {
    libraries: [
      { id: 'lib-movies', name: 'Movies' },
      { id: 'lib-tv', name: 'TV Shows' },
      { id: 'lib-kids', name: 'Kids' },
      { id: 'lib-home', name: 'Home Videos' },
    ],
    users: [
      { id: 'u-alice', name: 'Alice' },
      { id: 'u-bob', name: 'Bob' },
      { id: 'u-kids', name: 'Kids' },
    ],
    languages: [
      { code: 'en', name: 'English' },
      { code: 'es', name: 'Español' },
      { code: 'fr', name: 'Français' },
      { code: 'de', name: 'Deutsch' },
      { code: 'it', name: 'Italiano' },
      { code: 'pt', name: 'Português' },
      { code: 'ja', name: '日本語' },
      { code: 'zh', name: '中文' },
    ],
  };

  /* Server-clock stamp for every record the controller writes (lastTest /
     lastReaction / lastError). clockOffsetMs shifts it away from the browser
     clock so server-behind adoption is reachable in dev —
     the real controller stamps its own clock, never Date.now(). */
  const now = () => new Date(Date.now() + script.clockOffsetMs).toISOString();

  /* ---------------- mutable state ---------------- */
  /* One factory for boot AND reset(): reset re-adopts this shape, so a field
     added here can never drift from the literal reset() used to carry. */
  const initialState = () => ({
    config: { ...DEFAULT_CONFIG },
    device: {
      name: 'Codie Living Room',
      baseUrl: null,
      userId: null,
      sessionIdFragment: null,
      authScope: 'permanent',
      expiresAt: null,
    },
    gate: 'ok',
    firmware: { current: '2.4.1', required: '2.5.0' },
    reachable: true,
    reconnect: 'forever',
    reconnectGaveUp: false,
    executor: 'connected',
    deadPeer: false,
    nowWatching: null,
    lastReaction: null,
    lastTest: null,
    lastError: null,
    clockSkewSeconds: null,   // §11: int | null — null = not measured (production norm)
  });
  const state = initialState();

  /* ---------------- scriptable behavior ---------------- */
  const script = {
    latency: 150,             // base request latency (ms)
    skewSeconds: 420,         // magnitude reported alongside clock-skew outcomes (null = unmeasured)
    discover: 'results',      // results | empty | error
    probe: 'ok',              // ok | unreachable | firmware-too-old | not-signed-in
    beginResult: 'ok',        // ok | unreachable | firmware-too-old | not-signed-in | clock-skew | other
    confirmResult: 'auto',    // auto | wrong-code | code-expired | device-busy | clock-skew | firmware-too-old | not-signed-in | other
    expectedCode: null,       // when set, Pair/Confirm rejects other codes as wrong-code
    testResult: 'success',    // success | busy | timeout | failed | skew
    testText: 'Okay, who let the T-Rex drive? Because that was a choice.',
    testErrKind: 'network',   // for testResult: failed
    testDelayMs: 1500,
    saveResult: 'ok',         // ok | invalid | network
    saveErrors: [{ field: 'interval', label: window.CodieStrings.t('cfg.interval', { n: '__' }) }],
    clockOffsetMs: 0,         // server-clock offset vs the browser (server-behind repro)
  };
  // Pristine script defaults: reset() restores from this snapshot so every key
  // (incl. testText/testErrKind/saveErrors) comes back — a shallow copy plus a
  // cloned array, so mutating script.saveErrors can't poison the snapshot.
  const SCRIPT_DEFAULTS = { ...script, saveErrors: [...script.saveErrors] };

  const devices = [
    { name: 'Codie Living Room', host: '192.168.1.253:8081', deviceId: 'codie-8f2a' },
    { name: 'Codie Bedroom', host: '192.168.1.254:8081', deviceId: 'codie-31b7' },
  ];

  /* ---------------- helpers ---------------- */
  const json = (body, status = 200) =>
    new Response(JSON.stringify(body), { status, headers: { 'Content-Type': 'application/json' } });
  const wait = ms => new Promise(resolve => setTimeout(resolve, ms));
  const guid = () => 'xxxxxxxx-xxxx-4xxx-yxxx-xxxxxxxxxxxx'.replace(/[xy]/g, c => {
    const r = (Math.random() * 16) | 0;
    return (c === 'x' ? r : (r & 0x3) | 0x8).toString(16);
  });

  /* IsPaired exactly as PluginConfiguration computes it (LocalSecret && UserId),
     so a config write that wipes the credential shows up in Status — the real
     backend's revert-within-one-poll. */
  const isPaired = () => Boolean(state.config.LocalSecret && state.config.UserId);
  /* DevicePairingService persists credentials at Pair/Confirm; a scripted
     `setStatus({ paired: true })` has to mean the same thing or Status would
     report unpaired while the harness says paired. */
  function mintCredentials() {
    if (!state.config.LocalSecret) state.config.LocalSecret = `sec_${guid().replace(/-/g, '')}`;
    if (!state.config.UserId) state.config.UserId = 'u-local-8c41';
  }
  function clearCredentials() {
    state.config.LocalSecret = '';
    state.config.UserId = '';
  }

  function statusSnapshot() {
    return {
      paired: isPaired(),
      device: { ...state.device },
      gate: state.gate,
      firmware: { ...state.firmware },
      reachable: state.reachable,
      reconnect: state.reconnect,
      reconnectGaveUp: state.reconnectGaveUp,
      executor: state.executor,
      deadPeer: state.deadPeer,
      nowWatching: state.nowWatching ? { ...state.nowWatching } : null,
      lastReaction: state.lastReaction ? { ...state.lastReaction } : null,
      lastTest: state.lastTest ? { ...state.lastTest } : null,
      lastError: state.lastError ? { ...state.lastError } : null,
      clockSkewSeconds: state.clockSkewSeconds,
    };
  }

  let testTimer = null;
  function runTest() {
    clearTimeout(testTimer);
    state.lastTest = { at: now(), state: 'pending' };
    testTimer = setTimeout(() => {
      const at = now();
      switch (script.testResult) {
        case 'success':
          state.lastTest = { at, state: 'success', text: script.testText };
          state.lastReaction = { at, text: script.testText, turnState: 'done' };
          break;
        case 'busy':
          state.lastTest = { at, state: 'busy' };
          break;
        case 'timeout':
          state.lastTest = { at, state: 'timeout' };
          break;
        case 'skew':
          state.lastTest = { at, state: 'failed', errKind: 'clock-skew' };
          state.lastError = { kind: 'clock-skew', message: 'signature rejected', at };
          state.clockSkewSeconds = script.skewSeconds;
          break;
        default:
          state.lastTest = { at, state: 'failed', errKind: script.testErrKind };
          state.lastError = { kind: script.testErrKind, message: 'turn failed', at };
      }
    }, Math.max(200, script.testDelayMs));
  }

  /* ---------------- routes ---------------- */
  const routes = {
    'GET /CodieCompanion/Status': () => json(statusSnapshot()),

    'POST /CodieCompanion/Discover': async () => {
      if (script.discover === 'error') return json({ error: 'discovery failed' }, 500);
      if (script.discover === 'empty') return json([]);
      return json(devices);
    },

    'POST /CodieCompanion/Pair/Begin': async body => {
      if (script.beginResult !== 'ok') return json({ errCode: script.beginResult });
      if (body && body.baseUrl) state.device.baseUrl = String(body.baseUrl);
      if (body && body.deviceId) {
        const d = devices.find(x => x.deviceId === body.deviceId);
        if (d) state.device.baseUrl = `http://${d.host}`;
      }
      if (!state.device.baseUrl) return json({ errCode: 'unreachable' });
      return json({ ok: true });
    },

    'POST /CodieCompanion/Pair/Confirm': async body => {
      let result = script.confirmResult;
      if (result === 'auto') {
        result = script.expectedCode && body && body.code !== script.expectedCode ? 'wrong-code' : 'ok';
      }
      if (result !== 'ok') {
        if (result === 'clock-skew') state.clockSkewSeconds = script.skewSeconds;
        return json({ errCode: result });
      }
      state.device.userId = 'u-local-8c41';
      state.device.sessionIdFragment = 'f2a9d0';
      state.device.authScope = (body && body.authScope) || 'permanent';
      state.device.expiresAt = state.device.authScope === 'session'
        ? new Date(Date.now() + 12 * 3600 * 1000).toISOString()
        : null;
      // The real DevicePairingService persists BEFORE reporting ok
      // (DevicePairingService.cs:262-277): LocalSecret/UserId minted, AuthScope
      // stored, IntegrationId generated once. Mint here too — otherwise the
      // post-confirm re-read loads nothing and the credential-wipe /
      // empty-Integration-ID fixes stay invisible in dev.
      mintCredentials();
      state.config.AuthScope = state.device.authScope;
      if (!state.config.IntegrationId) state.config.IntegrationId = guid();
      state.gate = script.probe === 'firmware-too-old' ? 'firmware-too-old' : 'ok';
      return json({ ok: true });
    },

    'POST /CodieCompanion/Pair/Cancel': () => json({ ok: true }),

    'POST /CodieCompanion/Unpair': () => {
      state.device.userId = null;
      state.device.sessionIdFragment = null;
      state.device.expiresAt = null;
      state.lastTest = null;
      state.lastReaction = null;
      // Credential cleared server-side, exactly like DevicePairingService.cs:377-380
      // (IntegrationId survives). DeviceBaseUrl is preserved — re-pairing is one
      // button + one code (§3.4).
      clearCredentials();
      return json({ ok: true });
    },

    'POST /CodieCompanion/TestReaction': () => {
      runTest();
      return json({ ok: true });
    },

    'GET /CodieCompanion/Options': () => json({
      libraries: DEFAULT_OPTIONS.libraries,
      users: DEFAULT_OPTIONS.users,
      languages: DEFAULT_OPTIONS.languages,
      // Generated once at Pair/Confirm and served from config, like
      // CodieApiController.GetOptions — a static id here would mask it.
      integrationId: state.config.IntegrationId || '',
    }),

    'GET /CodieCompanion/Config': () => json(state.config),

    'POST /CodieCompanion/Config': async body => {
      if (script.saveResult === 'network') return json({ error: 'connection reset' }, 500);
      if (script.saveResult === 'invalid') {
        return json({ ok: false, errors: script.saveErrors }, 400);
      }
      if (!body || typeof body !== 'object') return json({ error: 'bad request' }, 400);
      // FULL replace, like Jellyfin's BasePlugin.UpdateConfiguration (verified
      // release-10.10.z): a stale write carrying LocalSecret: '' really does
      // wipe the credential here too. Merging is what hid the credential wipe.
      state.config = { ...body };
      if (Object.prototype.hasOwnProperty.call(body, 'DeviceBaseUrl')) {
        // The address is a pairing control: the device state follows it (§3.1).
        state.device.baseUrl = body.DeviceBaseUrl || null;
        state.reachable = script.probe !== 'unreachable';
        state.gate = script.probe === 'firmware-too-old' ? 'firmware-too-old'
          : script.probe === 'not-signed-in' ? 'not-signed-in' : 'ok';
      }
      return json({ ok: true });
    },
  };

  async function handle(input, init) {
    const url = new URL(typeof input === 'string' ? input : input.url, location.href);
    const method = (init && init.method ? init.method : (typeof input === 'object' && input.method) || 'GET').toUpperCase();
    const key = `${method} ${url.pathname}`;
    const handler = routes[key];
    if (!handler) return json({ error: `no mock route for ${key}` }, 404);
    let body = null;
    if (init && init.body) {
      try { body = JSON.parse(init.body); } catch { body = null; }
    }
    await wait(script.latency);
    return handler(body, url);
  }

  /* ---------------- interception + ApiClient shim ---------------- */
  const realFetch = window.fetch ? window.fetch.bind(window) : null;
  window.fetch = (input, init) => {
    const url = typeof input === 'string' ? input : (input && input.url) || '';
    if (url.indexOf('/CodieCompanion/') !== -1) return handle(input, init);
    if (realFetch) return realFetch(input, init);
    return Promise.reject(new TypeError('fetch unavailable'));
  };

  /* Jellyfin addresses plugin configuration by GUID — the shim
     rejects anything else so a wrong id fails loudly in dev too. */
  const assertGuid = id => {
    if (!/^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/i.test(String(id))) {
      throw new Error(`CodieMock: plugin id must be the plugin GUID, got "${id}"`);
    }
  };
  const ApiClient = {
    accessToken: () => 'dev-mock-token',
    getPluginConfiguration: id => {
      assertGuid(id);
      return handle('/CodieCompanion/Config', { method: 'GET' }).then(r => r.json());
    },
    updatePluginConfiguration: (id, config) => {
      assertGuid(id);
      return handle('/CodieCompanion/Config', {
        method: 'POST',
        body: JSON.stringify(config),
      }).then(r => {
        if (!r.ok) {
          return r.json().then(b => { throw Object.assign(new Error('save failed'), { body: b }); });
        }
        return r.json();
      });
    },
  };
  if (!window.ApiClient) window.ApiClient = ApiClient;

  /* ---------------- scripting surface (dev harness) ---------------- */
  function setScript(patch) { Object.assign(script, patch); }
  function setStatus(patch) {
    // Status derives IsPaired from the credential (like the real plugin), so a
    // scripted `paired` has to mint/clear one — and never becomes a field of its
    // own that could later drift from it.
    const { paired, ...rest } = patch;
    if (Object.prototype.hasOwnProperty.call(patch, 'paired')) {
      if (paired) mintCredentials(); else clearCredentials();
    }
    Object.assign(state, rest);
  }
  function setConfig(patch) { Object.assign(state.config, patch); }
  function reset() {
    Object.assign(state, initialState());
    Object.assign(script, SCRIPT_DEFAULTS);
    clearTimeout(testTimer);
  }

  return { setScript, setStatus, setConfig, reset, script, state, routes };
})();
