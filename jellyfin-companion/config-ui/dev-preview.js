/*
 * DEV-ONLY state-preview harness. Renders nothing unless the page is opened
 * with ?dev=1. Lets the team and QA jump the UI directly to any pairing /
 * status / test / save state and run scripted flows against the mock backend.
 * This panel is not part of the product.
 */
(() => {
  if (new URLSearchParams(location.search).get('dev') !== '1') return;
  const dev = window.__codieDev;
  const mock = window.CodieMock;
  const $ = id => document.getElementById(id);

  function el(tag, cls, text) {
    const node = document.createElement(tag);
    if (cls) node.className = cls;
    if (text !== undefined) node.textContent = text;
    return node;
  }

  /* --- helpers that drive the real UI --- */
  function setCode(value) {
    const code = $('pair-code');
    code.value = value;
    code.dispatchEvent(new Event('input'));
  }
  const clickPrimaryAction = () => {
    const button = $('pair-submit') || document.querySelector('#pair-actions .button-submit');
    if (button) button.click();
  };
  const clickFirstAction = () => {
    const button = document.querySelector('#pair-actions button');
    if (button) button.click();
  };
  function previewPair(state, patch = {}) {
    mock.setStatus({ paired: false });
    dev.setPair(state, patch);
  }
  function previewStatus(patch = {}) {
    const full = {
      paired: true, reachable: true, gate: 'ok', executor: 'connected', deadPeer: false,
      reconnect: 'forever', reconnectGaveUp: false,
      device: { name: 'Codie Living Room', baseUrl: 'http://192.168.1.253:8081', userId: 'u-local-8c41', sessionIdFragment: 'f2a9d0', authScope: 'permanent', expiresAt: null },
      nowWatching: null, lastReaction: null, lastError: null, clockSkewSeconds: 0,
      ...patch,
    };
    mock.setStatus(full);
    dev.setStatus(full);
  }
  function flowPair(confirmResult, beginResult = 'ok') {
    mock.setScript({ confirmResult, beginResult, saveResult: 'ok' });
    mock.setStatus({
      device: {
        name: 'Codie Living Room', baseUrl: 'http://192.168.1.253:8081', userId: null,
        sessionIdFragment: null, authScope: 'permanent', expiresAt: null,
      },
    });
    previewPair('code-entry');
    setCode('123456');
    clickPrimaryAction();
  }
  function flowTest(testResult, extra = {}) {
    mock.setScript({ testResult, testDelayMs: 1200, ...extra });
    dev.setTest('idle');
    $('test-reaction').click();
  }
  function flowSave(saveResult) {
    mock.setScript({ saveResult });
    dev.saveState('unsaved');
    $('save').click();
  }

  const SHORT_QUOTE = 'Okay, who let the T-Rex drive? Because that was a choice.';
  const LONG_QUOTE = `${SHORT_QUOTE} I have seen some questionable parking jobs in this lot, but a two-tonne lizard taking the handicapped spot outside the pizzeria is genuinely a new one on me, and I have been watching this street all evening through the window.`;

  /* --- panel --- */
  const groups = [];
  const group = (title, items) => groups.push({ title, items });

  group('Pairing — 13 states (§3.1)', [
    ['1 · unconfigured', () => previewPair('unconfigured', { note: null, overlay: null, showAddress: false, results: [] })],
    ['2 · searching', () => previewPair('searching', { overlay: null })],
    ['3 · search-empty', () => previewPair('search-empty', { overlay: null })],
    ['3b · search-failed', () => previewPair('search-failed', { overlay: null })],
    ['4 · search-results', () => previewPair('search-results', {
      overlay: null,
      results: [
        { name: 'Codie Living Room', host: '192.168.1.253:8081', deviceId: 'codie-8f2a' },
        { name: 'Codie Bedroom', host: '192.168.1.254:8081', deviceId: 'codie-31b7' },
      ],
    })],
    ['5 · checking', () => previewPair('checking', { overlay: null })],
    ['6 · unreachable', () => {
      dev.applyConfig({ DeviceBaseUrl: 'http://192.168.1.253:8081' });
      previewPair('unreachable', { overlay: null });
    }],
    ['7 · firmware-gated (pre-pair)', () => previewPair('firmware-gated', { overlay: null, gateHold: false })],
    ['7b · firmware-gated (post-pair hold)', () => previewPair('firmware-gated', { overlay: null, gateHold: true })],
    ['8 · device-signed-out', () => previewPair('device-signed-out', { overlay: null })],
    ['9 · ready', () => previewPair('ready', { overlay: null })],
    ['10 · code-entry', () => previewPair('code-entry', { overlay: null })],
    ['11 · verifying', () => previewPair('verifying', { overlay: null })],
    ['12 · paired (success moment)', () => {
      mock.setStatus({ paired: true, lastTest: null });
      dev.setPair('paired', { justPaired: true });
      dev.setTest('idle');
    }],
  ]);

  group('Code-entry failure overlays (§3.1)', [
    ['wrong code', () => previewPair('code-entry', { overlay: { key: 'pair.err-code', tone: 'error' } })],
    ['code expired → reverts to ready', () => previewPair('ready', { overlay: { key: 'pair.err-expired', tone: 'error' } })],
    ['device busy', () => previewPair('code-entry', { overlay: { key: 'pair.err-busy', tone: 'warn' } })],
    ['clock skew (amber + meta)', () => {
      dev.setSkew(420);
      previewPair('code-entry', { overlay: dev.overlayFor('clock-skew') });
    }],
    ['clock skew — no magnitude', () => {
      dev.setSkew(null);
      previewPair('code-entry', { overlay: dev.overlayFor('clock-skew') });
    }],
    ['generic failure', () => previewPair('code-entry', {
      overlay: { key: 'pair.err-generic', tone: 'error', vars: { reason: 'something went wrong on our side' } },
    })],
  ]);

  group('Status face rows (§5)', [
    ['all good · permanent', () => previewStatus({})],
    ['session pairing (expires in 11 h)', () => previewStatus({
      device: { name: 'Codie Living Room', baseUrl: 'http://192.168.1.253:8081', userId: 'u-local-8c41', sessionIdFragment: 'f2a9d0', authScope: 'session', expiresAt: new Date(Date.now() + 11 * 3600e3).toISOString() },
    })],
    ['expiring soon (< 2 h, amber)', () => previewStatus({
      device: { name: 'Codie Living Room', baseUrl: 'http://192.168.1.253:8081', userId: 'u-local-8c41', sessionIdFragment: 'f2a9d0', authScope: 'session', expiresAt: new Date(Date.now() + 40 * 60e3).toISOString() },
    })],
    ['QA connecting', () => previewStatus({ executor: 'connecting' })],
    ['QA down', () => previewStatus({ executor: 'disconnected', deadPeer: true })],
    ['QA disabled (row absent)', () => previewStatus({ executor: 'disabled' })],
    ['offline — keep trying', () => previewStatus({ reachable: false, reconnect: 'forever', reconnectGaveUp: false })],
    ['offline — gave up', () => previewStatus({ reachable: false, reconnect: 'bounded', reconnectGaveUp: true })],
    ['firmware row (gated while paired)', () => previewStatus({ gate: 'firmware-too-old', firmware: { current: '2.4.1', required: '2.5.0' } })],
    ['gated — test button disabled', () => previewStatus({ gate: 'firmware-too-old', firmware: { current: '2.4.1', required: '2.5.0' } })],
    ['watching now', () => previewStatus({
      nowWatching: { title: 'Jurassic Park', year: 1993, users: 'Alice and Bob', count: 12 },
    })],
    ['last comment', () => previewStatus({
      lastReaction: { at: new Date(Date.now() - 3 * 60e3).toISOString(), text: SHORT_QUOTE, turnState: 'done' },
    })],
    ['Codie is thinking (turn pending)', () => previewStatus({
      lastReaction: { at: new Date().toISOString(), text: '', turnState: 'pending' },
    })],
    ['clock skew — warn (2 min)', () => previewStatus({ clockSkewSeconds: 120 })],
    ['clock skew — blocked (7 min, red)', () => previewStatus({ clockSkewSeconds: 420 })],
    ['last hiccup (+ Dismiss)', () => previewStatus({
      lastError: { kind: 'network', message: 'turn failed', at: new Date(Date.now() - 90e3).toISOString() },
    })],
    ['last hiccup — clock skew', () => previewStatus({
      clockSkewSeconds: 120,
      lastError: { kind: 'clock-skew', message: 'signature rejected', at: new Date(Date.now() - 90e3).toISOString() },
    })],
  ]);

  group('TestReaction — 8 states (§6)', [
    ['idle', () => dev.setTest('idle')],
    ['pending', () => dev.setTest('pending')],
    ['thinking', () => dev.setTest('thinking')],
    ['success', () => dev.setTest('success', { quote: SHORT_QUOTE, expanded: false })],
    ['success — long quote (Show all)', () => dev.setTest('success', { quote: LONG_QUOTE, expanded: false })],
    ['busy (neutral)', () => dev.setTest('busy')],
    ['timeout', () => dev.setTest('timeout')],
    ['skew (amber)', () => { dev.setSkew(420); dev.setTest('skew', { errKind: 'clock-skew' }); }],
    ['skew — no magnitude', () => { dev.setSkew(null); dev.setTest('skew', { errKind: 'clock-skew' }); }],
    ['failed', () => dev.setTest('failed', { errKind: 'network' })],
  ]);

  group('Save bar (§7)', [
    ['unsaved changes', () => dev.saveState('unsaved')],
    ['saving…', () => dev.saveState('saving')],
    ['saved', () => dev.saveState('saved')],
    ['failed — check fields (opens + focuses)', () => dev.saveState('failed-fields', { field: 'interval', fields: window.CodieStrings.t('cfg.interval', { n: '__' }) })],
    ['failed — generic', () => dev.saveState('failed-generic')],
    ['tools-updating note', () => { $('tools-updating').hidden = false; $('adv-tools').open = true; }],
  ]);

  group('Cards 2–3 states', [
    ['ambient off (card greys)', () => dev.applyConfig({ AmbientEnabled: false })],
    ['ambient on · preset Just right', () => dev.applyConfig({ AmbientEnabled: true, AmbientIntervalSeconds: 90, AmbientJitterSeconds: 30, MaxReactionsPerHour: 40 })],
    ['custom timing (47 s)', () => dev.applyConfig({ AmbientEnabled: true, AmbientIntervalSeconds: 47, AmbientJitterSeconds: 11, MaxReactionsPerHour: 33 })],
    ['schedule: Mon–Fri, evenings', () => dev.applyConfig({ EnabledDays: ['mon', 'tue', 'wed', 'thu', 'fri'], EnabledHours: { from: '18:00', to: '23:30' } })],
    ['schedule: always', () => dev.applyConfig({ EnabledDays: ['mon', 'tue', 'wed', 'thu', 'fri', 'sat', 'sun'], EnabledHours: { from: '00:00', to: '23:59' } })],
    ['no libraries (empty note)', () => dev.applyConfig({ EnabledLibraries: [] })],
  ]);

  group('Real flows against the mock', [
    ['Discover → results', () => {
      mock.setScript({ discover: 'results' });
      previewPair('unconfigured', { overlay: null });
      clickFirstAction();
    }],
    ['Discover → empty', () => {
      mock.setScript({ discover: 'empty' });
      previewPair('unconfigured', { overlay: null });
      clickFirstAction();
    }],
    ['Pair end-to-end → success', () => flowPair('auto')],
    ['Pair → wrong code', () => flowPair('wrong-code')],
    ['Pair → code expired', () => flowPair('code-expired')],
    ['Pair → device busy', () => flowPair('device-busy')],
    ['Pair → clock skew', () => { mock.setScript({ skewSeconds: 420 }); flowPair('clock-skew'); }],
    ['Pair → clock skew (no magnitude)', () => { mock.setScript({ skewSeconds: null }); flowPair('clock-skew'); }],
    ['Pair → firmware gate after verify', () => flowPair('firmware-too-old')],
    ['Test → success', () => flowTest('success')],
    ['Test → busy', () => flowTest('busy')],
    ['Test → timeout', () => { mock.setScript({ testResult: 'timeout', testDelayMs: 2500 }); dev.setTest('idle'); $('test-reaction').click(); }],
    ['Test → thinking (slow turn)', () => { mock.setScript({ testResult: 'success', testDelayMs: 6000 }); dev.setTest('idle'); $('test-reaction').click(); }],
    ['Test → failed (network)', () => flowTest('failed', { testErrKind: 'network' })],
    ['Test → skew', () => { mock.setScript({ skewSeconds: 420 }); flowTest('skew'); }],
    ['Test → skew (no magnitude)', () => { mock.setScript({ skewSeconds: null }); flowTest('skew'); }],
    ['Save → validation error', () => flowSave('invalid')],
    ['Save → network error', () => flowSave('network')],
    ['Unpair dialog', () => dev.openUnpair()],
    ['Reset mock + reload', () => { mock.reset(); location.reload(); }],
  ]);

  const panel = document.createElement('aside');
  panel.id = 'codie-devpanel';
  panel.setAttribute('aria-label', 'Developer state preview — not part of the product');
  const head = el('div', 'dev-head', 'DEV · STATE PREVIEW');
  panel.append(head);
  panel.append(el('p', null, 'Not part of the product. Open the page without ?dev=1 to hide this panel.'));
  for (const { title, items } of groups) {
    panel.append(el('h3', null, title));
    for (const [label, run] of items) {
      const button = document.createElement('button');
      button.type = 'button';
      button.textContent = label;
      button.addEventListener('click', run);
      panel.append(button);
    }
  }
  document.body.append(panel);

  /* Buttons arm once boot has applied the real state, so a click can't be
     clobbered by boot's first render. */
  const arm = () => {
    for (const button of panel.querySelectorAll('button')) button.disabled = false;
    panel.querySelector('.dev-head').textContent = 'DEV · STATE PREVIEW';
  };
  for (const button of panel.querySelectorAll('button')) button.disabled = true;
  panel.querySelector('.dev-head').textContent = 'DEV · WAITING FOR BOOT…';
  const armTimer = setInterval(() => {
    if (window.__codieDev && window.__codieDev.booted) {
      clearInterval(armTimer);
      arm();
    }
  }, 100);
})();
