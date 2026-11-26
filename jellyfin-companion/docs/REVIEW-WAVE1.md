# Wave 1 code review — Codie.Code27 (reviewer: Gavin, 2026-11-22)

Verdict: **FIX THESE** — 4 🔴 must-fix, 10 🟡 should-fix.
Suite: 41/41 green (reviewer re-ran; golden HMAC vectors independently recomputed offline — signer semantics hold).

## 🔴 MUST-FIX

### 🔴 1. HTTP 2xx + `success:false` is treated as success — `ApiEnvelope.EnsureSuccess` is dead code
- `Code27Transport.cs:59` (`if (response.StatusCode < 300) return response;`) · `ApiEnvelope.cs:31` (never called from any code path) · `Code27Client.cs:85-98`
- The device DOES return HTTP 200 with `{success:false, code, message}`:
  - `clt01.test.mjs:66-72`: real firmware returns `200 {success:false, code:'PAIR_CODE_INVALID'}` for a wrong pairing code.
  - `phase0-feasibility-spike.md:21`: "Failures: non-2xx **or** `success:false` with `message`/`code`."
  - Reference defends it: `device-client.mjs:62` — `if (!res.ok || parsed?.success === false) throw`; `clt01.test.mjs:44` shows the second shape (400 + message, no code).
- Failure on the 200-shape: transport returns success → `GetData` yields `data:{}` → `GetString(data,"local_secret")` null → throw `("pair/confirm returned no local_secret", "INVALID_BODY", Unknown)` → device's `PAIR_CODE_INVALID` + "Wrong verification code" DROPPED → `ToUiPairErrCode(Unknown,…)` → `"other"` → UI shows "Pairing didn't work — something went wrong on our side." instead of "That code doesn't match." The 400-shape maps correctly; the 200-shape doesn't.
- Same class on reads: `2xx {success:false}` on `device/state` parses as `conversation_blocked=false` — the gate reads healthy while the device says no.
- **Fix**: call `ApiEnvelope.EnsureSuccess` in the success path before `GetData` (it's already written); classify from the envelope code, not just status.

### 🔴 2. Begin→Confirm pairing mints credentials with empty `user_id` — every signed call then 401s
- `Code27Client.cs:84` (`userId = _pendingUserId`), field set ONLY in `PairAsync` at `:113`; `BeginPairingAsync:45-72` never sets it; `Program.cs:79-83` (BringUp uses the split flow).
- `pair/confirm` does NOT return `user_id` — verified `clt01.test.mjs:33-35`, Go `client_test.go:31`, phase0 doc. Confirm payload = `{local_secret, auth_scope, challenge_id, device_id, name, …}`. That's why `local_api.py:227` takes `user_id` from bootstrap: `self.credentials["user_id"] = bootstrap.get("user_id","")`.
- Our `BeginPairingAsync` fetches it (`:69`, `challenge.UserId`) but discards it unless combined `PairAsync` is used. §11 contract forces the split flow (`CONFIG-UI-SPEC.md:622-623`) — and BringUp's `pair` does exactly that. Result: saved credentials with `user_id:""` → canonical string ends in bare `|` → device rejects EVERY signed request with bare 401 → `CredentialRejection` → BRINGUP.md:57-58 says "re-pair" → re-pair reproduces it. Probe run dead on step two.
- Compounding: `device_logged_in` (`Code27Client.cs:70`) does NOT exist in any reference source (zero hits). Real signed-out signal = bootstrap 200 with no/empty `user_id` (`clt01.test.mjs:98-104`, `deviceAuth` → `DEVICE_NOT_SIGNED_IN`). `DeviceLoggedIn` always false; genuine signed-out signal unhandled; `not-signed-in` pair errCode unreachable → UI `device-signed-out` state likely unreachable while the real condition misreports as `wrong-code`/`other`.
- **Fix**: set `_pendingUserId = challenge.UserId` in `BeginPairingAsync` (one line); derive `DeviceLoggedIn`/`not-signed-in` from empty bootstrap `user_id`; remove fictional `device_logged_in`.

### 🔴 3. Dead-peer watchdog is structurally dead code — mandated 60s half-open detection does not exist
- `ToolExecutorSession.cs:62-76` · `DeadPeerWatchdog.cs:31` · `ClientExecutorSocket.cs:11-12,41`
- 1. `watchdog.IsDead()` only evaluated at top of loop; loop reaches top only right after `RecordActivity()` → `IsDead()` ~always false when checked. Silence → `ReceiveAsync` blocks indefinitely → check never runs at all.
- 2. Comment claims "runtime aborts it within ~60s" if pongs stop. It doesn't: .NET `ClientWebSocket.KeepAliveInterval` only SENDS pings; no pong-deadline enforcement; protocol pings consumed internally, never surface to `ReceiveAsync` → "inbound ping" activity (`DeadPeerWatchdog.cs:26`) can NEVER be recorded.
- 3. Reference does it properly: `tool-link.mjs:150-175` — `ws.on('ping',…)` resets 60s `setTimeout` → `terminate()`. Mandatory per STRUCTURE.md:141 ("after a device reboot the socket can sit half-open and tools silently vanish").
- Net effect: reconnect on silently dead socket depends on OS TCP retransmit give-up — minutes, OS-dependent, sometimes never. Watchdog = decoration.
- **Fix**: receive-with-timeout (`CancelAfter(60s)` linked CTS → timeout = dead → dispose → backoff). WRINKLE: device pings are invisible to us, so naive 60s receive-timeout tears down HEALTHY IDLE sockets (no invokes for 60s). Needs an activity model that doesn't rely on seeing pings — design deliberately, not dead code.

### 🔴 4. Unbounded response/frame reads against untrusted, pre-auth address
- `Code27Transport.cs:154-156` (`ReadAsByteArrayAsync`, no cap) · `ClientExecutorSocket.cs:57-72` (unbounded StringBuilder) · `Code27Transport.cs:188` + `Code27ApiException.cs:44` (comment says "truncated"; it isn't).
- Reference caps for exactly this threat: `device-client.mjs:36-37` — "whatever answers at a device's address is not trusted to keep its body small" → `MAX_RESPONSE_BYTES = 8 MiB`; `tool-link.mjs:13` → `MAX_FRAME_BYTES = 1 MiB`.
- We talk to `bootstrap`/`pair/request` unsigned and pre-trust (user-entered IP). Hostile endpoint streams gigabytes → OOM the Jellyfin server. Device-proof protects executor socket AFTER connect, nothing for HTTP reads.
- **Fix**: cap HTTP reads 8 MiB, WS frames 1 MiB, exception body capture truncated as its comment claims.

## 🟡 SHOULD-FIX

### 🟡 5. UI/backend mismatch: `clock-skew` kind emitted but strings.js can't render it
- `Code27ErrorClassifier.cs:119` emits `"clock-skew"` (REQUEST_EXPIRED) · `strings.js:146-152` has NO `err.clock-skew` key · `strings.js:234-238` comment falsely claims "clock-skew resolves to the skew strings instead" but `reason()` only does table lookup → falls back to `err.other` → `app.js:981` last-hiccup row shows "something went wrong on our side" for the exact case §8/F-diagnostics demands be distinct (`CONFIG-UI-SPEC.md:175,513`).
- Pair-overlay path IS fine (`app.js:500` handles `clock-skew`); the `lastError` path is not. All other `err.*` keys match the classifier's emit set; all 8 pair.err-* codes handled by overlayFor/mapPairError.
- **Fix (owner: config-ui/Dinesh)**: make `reason()` resolve clock-skew to the skew strings as the comment promises (or add the key); align comment with behavior.

### 🟡 6. Transport auto-retries non-idempotent writes
- `Code27Transport.cs:94-101` vs `local_api.py:216-217` ("do not automatically retry writes").
- `pair/confirm` (single-use challenge, one-shot code) + `POST …/cancel` retried up to 3× on Timeout/5xx/Network. Confirm retry after lost success → consumed challenge → user sees code-expired/wrong-code though pairing succeeded (secret minted, discarded). Chat turns + catalog PUT are fine (idempotency). **Fix**: restrict retry to idempotent ops or MaxAttempts=1 for pairing/cancel.

### 🟡 7. Poll budget overshoot + wall-clock deadline
- `Code27Client.cs:195-207` · `Code27ClientOptions.cs:24` · `RetryPolicy.cs:16-21`
- 180s cap checked only BETWEEN polls; each `GetChatTurnAsync` can burn ~93s inside transport retries (3×30s + 1s + 2s) → wall time can double MAX_WAIT_MS. Reference clamps per-poll timeout to remaining budget: `local_api.py:262` `timeout=min(30, remaining)`. Also deadline uses wall clock (`Clock.UtcNow`); `local_api.py:257` uses `time.monotonic()` — NTP step mid-wait extends/collapses budget.

### 🟡 8. Redirect refusal & handler ownership only hold on default path
- `Code27Transport.cs:25-40` — `AllowAutoRedirect=false` set only when `handler is null`. Injected handler with redirects re-sends signed X-Local-* headers to redirect target (the hazard STRUCTURE.md:147 forbids). Also `_ownsHttp = true` in BOTH branches → flag dead; injected handler disposed with transport (footgun for shared SocketsHttpHandler). Assert/document invariant.

### 🟡 9. BringUp probe integrity gaps
- `Program.cs:163` vs `:175`: Q1/Q2 report builds multipart body once FOR PRINTING, `SubmitChatTurnAsync` builds it AGAIN with fresh random boundary (`MultipartChatTurnBody.cs:23`) → in `--sha256` mode printed body_hash is hash of a body NEVER SENT. Report's core promise false in the mode used when Q1 fails.
- `Program.cs:238`: `wsdial` exits 0 even when `proof_verified=False` (`:228`) — fail verdict doesn't affect exit code (BRINGUP.md:151 keys on it).
- No harness command registers the catalog, yet BRINGUP.md:152-153 says "register first via EnsureCatalogAsync" — executor probe un-runnable end-to-end as documented.
- `Program.cs:84`: credentials written with plain `File.WriteAllText`; `local_api.py:428` uses O_EXCL + 0o600.

### 🟡 10. `Code27Credentials` record leaks secret through `ToString()`
- `Code27Credentials.cs:6` — synthesized ToString over all properties incl. LocalSecret. One `LogDebug("{Creds}", creds)` away. Override `PrintMembers`.

### 🟡 11. Executor session abandons in-flight results on receive-throw; `_inFlight` unbounded
- `ToolExecutorSession.cs:24,70,78` — receive throw → `Task.WhenAll` never runs → faulted dispatch tasks unobserved, result frames never sent. `List<Task>` never pruned on long-lived socket. Move WhenAll into finally; prune completed.

### 🟡 12. Whitespace-only text not trimmed
- `ChatTurnJson.cs:65-68` — `" "` passes validation and is written; `chat-turns.mjs:45` trims and omits.

### 🟡 13. `BaseAddress` with path silently stripped
- `Code27ClientOptions.cs:37-40` rejects query/fragment but not path; `local_api.py:170-171` hard-errors. `http://host:8081/jellyfin` → BuildUri drops `/jellyfin` → silent misroute. Reject non-empty path.

### 🟡 14. Test blind spots — all four 🔴s invisible to current 41
- Vectors verified independent (incl. Unicode secret → catches hex-decode regression). BUT nothing asserts exact X-Local-* header set/values as request EXITS THE TRANSPORT (fixed clock+nonce → recompute expected sig from recorded URL+body). Wiring bugs in SendOnceAsync = hardware-only failures.
- Untested: BuildWebSocketUri query construction (typo burns wsdial), success:false at 2xx, Begin/Confirm user_id sourcing (would have caught 🔴2 directly), cancellation → Timeout classification, AllowAutoRedirect, ToUiPairErrCode matrix (one assertion exists).

## Verdict table (attacked targets)

| Target | Verdict |
|---|---|
| Signing byte-for-byte | **Sound** (vectors independently verified). Minor: 🟡13 |
| Multipart | **Sound** (exact media_session.py byte shape, parts request+image, 1 MiB guard, byte-identical retry). Caveats: 🟡9, 🟡12 |
| Concurrency/timeouts | **Flawed** — 🔴3, 🟡7, 🟡11 |
| Error mapping vs §11 | **Flawed** — 🔴1, 🔴2, 🟡5 (rest correct: code-first classification verified) |
| Security | **Flawed** — 🔴4, 🟡8, 🟡10. Device-proof compare honest; no secret in exceptions; TLS untouched |
| Tests | Vectors ✓ green ✓; coverage gaps 🟡14 — every 🔴 is hardware-only failure under current suite |
| config-ui ↔ Code27 consistency | One mismatch: clock-skew (🟡5). Rest agrees both directions |

## Post-verification residuals (from Gavin's fix-verification pass) — ALL RESOLVED

Gavin's two-part gate returned FIXES VERIFIED on 🔴1–4 and 🟡6–14, with four residual 🟡s. Fixed in the follow-up batch (solution 287 green at resolution):

1. **Mid-probe race** (`ToolExecutorSession.cs:186-205`) — probe failure aborted without re-checking `watchdog.SilenceFor()`; a frame arriving during the 5s probe was ignored → healthy session torn down. Fix: re-check silence window after failed probe before `AbortAsync`. Regression: `Watchdog_FrameArrivingDuringFailedProbe_KeepsSessionAlive` (fails with `WS_DEAD_PEER` without the fix).
2. **Wall-clock silence** (`DeadPeerWatchdog.cs`) — NTP steps disabled/fired detection. Fix: `IMonotonicClock`/`StopwatchMonotonicClock`; silence measured only on the monotonic channel. Regression: `Watchdog_SilenceMeasuredOnInjectedMonotonicChannel` (wall implementation fails it).
3. **Per-probe HttpClient churn** (`ToolExecutorClient.cs:118-126`) — fresh handler every 60s. Fix: one long-lived `_probeTransport` (5s budget, Retry=None), disposed with client; non-caller OCE returns false (fail toward reconnect). Regression: `Probe_RidesOneLongLivedTransport_DisposedWithClient`.
4. **Golden body bytes gap** (`TransportHardeningTests.cs:30-43,88-93`) — body hash from local constant, `req.Body` never byte-compared. Fix: three-way pin (fresh expected copy == sent bytes, sha256 == header, sig from expected) + multipart byte-equality under `UNSIGNED-PAYLOAD` + empty/JSON body asserts.

---

## Resolution (Wave 1 fix batch, 2026-11-22)

| Item | Status | Where |
|---|---|---|
| 🔴 1 `success:false` at 2xx | **Addressed** | `ApiEnvelope.EnsureSuccess` rewritten (lenient on empty/non-JSON, throws on `success:false` with envelope-code classification) and wired into the `Code27Transport` 2xx path. Pairing codes (`PAIRING_CODE_INVALID`, `PAIR_CODE_INVALID`, `INVALID_CODE`, `PAIRING_CODE_EXPIRED`, `PAIRING_CODE_USED`, `CHALLENGE_EXPIRED`) added to `Code27ErrorClassifier` so the 200-shape wrong code maps to `wrong-code`/`code-expired`, not `other`. Regression: `TransportHardeningTests.PairConfirm_SuccessFalseAt200…`, `DeviceState_SuccessFalseAt200…`, `ErrorMappingTests` |
| 🔴 2 `user_id` sourcing | **Addressed** | `BeginPairingAsync` stores the bootstrap identity in `_pendingUserId`, throws `DEVICE_NOT_SIGNED_IN` (pair errCode `not-signed-in`) on an empty bootstrap `user_id`, and drops the fictional `device_logged_in` field. `ConfirmPairingAsync` requires the pending identity (loud `InvalidOperationException` instead of minting empty-`user_id` credentials) and never reads `user_id` from confirm. A failed confirm keeps the challenge retryable (§3.1 wrong-code re-entry). Regression: `PairingTests` (split flow, combined, signed-out, confirm-without-begin, retry-same-challenge, stale-identity clear) |
| 🔴 3 dead-peer detection | **Addressed** | `ToolExecutorSession` now runs a watchdog task: silence window (60 s) → **pre-ready abort** / **post-ready HTTP liveness probe** (`ToolExecutorClient.ProbeDeviceAsync`, signed GET `device/state`, 5 s budget); unreachable → dispose socket → `WS_DEAD_PEER` → supervisor backoff. The activity model is documented in `ToolExecutorSession` (device pings are invisible to `ClientWebSocket`; reboot/RST covered by the runtime's 20 s keepalive sends; residual HTTP-alive-but-WS-wedged gap documented). `DeadPeerWatchdog` records frames **or** successful probes (interlocked ticks); false ping/pong comments removed. Regression: `ExecutorDeadPeerTests.Watchdog_*` |
| 🔴 4 unbounded reads | **Addressed** | HTTP responses stream through an 8 MiB cap (`device-client.mjs` `MAX_RESPONSE_BYTES`: Content-Length fast path + chunked loop, `ResponseHeadersRead`). WS frames capped at 1 MiB (`tool-link.mjs` `MAX_FRAME_BYTES`) by `WsMessageAssembler`, which also decodes once at `EndOfMessage` (fixes a latent multi-byte split). `ResponseBody` is truncated to 512 so the exception comment is true. Regression: `TransportHardeningTests.ResponseOverCap_*`, `ErrorResponse_ResponseBody_*`, `ExecutorDeadPeerTests.Assembler_*` |
| 🟡 5 `clock-skew` key | **Not taken — owner: config-ui/Dinesh** (scope split; `strings.js` untouched) | — |
| 🟡 6 non-idempotent retry | **Addressed** | `Code27Request.Idempotent` (default true); `false` on pair/request, pair/confirm, turn cancel → single attempt regardless of `Retry.MaxAttempts` (`local_api.py:216` rule). Regression: `PairConfirm_TransientFailure_IsNeverRetried`, `CancelTurn_TransientFailure_IsNeverRetried` |
| 🟡 7 poll budget | **Addressed** | `WaitForTurnAsync` uses a linked budget CTS (monotonic timer) that cancels in-flight polls, transport retries and backoff delays at `MAX_WAIT_MS`; budget expiry returns the last snapshot (treated as heard). The injected-clock deadline stays for deterministic tests; caller cancellation still propagates as cancellation. Regression: `Code27ClientTests.WaitForTurn_BudgetTimer…`, `WaitForTurn_CallerCancellation…` |
| 🟡 8 redirect refusal / handler ownership | **Addressed** | Injected `SocketsHttpHandler`/`HttpClientHandler` with `AllowAutoRedirect=true` rejected at the ctor; `HttpClient(handler, disposeHandler:false)` keeps the caller's handler alive; dead `_ownsHttp` flag removed. Regression: `TransportHardeningTests.Transport_RejectsRedirectingHandlers`, `Transport_AcceptsNonRedirecting…` |
| 🟡 9 BringUp probe integrity | **Addressed** | Multipart boundary derived from `request_id` → the probe report's `body_hash`/`body_bytes` are byte-identical to what `SubmitChatTurnAsync` sends (any rebuild reproduces them). `wsdial` exits `0` only on a verified `ready`. New `catalog <integration_id>` command (echo tool via `EnsureCatalogAsync`, verify-before-write). Credentials written with `FileMode.CreateNew` (O_EXCL). Docs: `BRINGUP.md` §5/§6/quick-ref. Regression: `MultipartChatTurnBodyTests.Build_WithoutBoundary_IsDeterministic…` |
| 🟡 10 secret in `ToString` | **Addressed** | `Code27Credentials.PrintMembers` redacts `LocalSecret`. Regression: `OptionsAndCredentialsTests.Credentials_ToString_RedactsLocalSecret` |
| 🟡 11 in-flight drain | **Addressed** | `RunAsync` drains `_inFlight` in a `finally` (the receive-side exception wins); `PruneCompleted` observes faulted tasks before dropping them so nothing surfaces as `UnobservedTaskException`. Regression: `ExecutorDeadPeerTests.ReceiveFault_DrainsInFlightDispatch…` |
| 🟡 12 whitespace trim | **Addressed** | Validate + encode trim (`chat-turns.mjs:45` semantics): whitespace-only text → `INVALID_INPUT`; whitespace-only image text omitted; outer whitespace stripped. Regression: `ChatTurnJsonTests` trim cases |
| 🟡 13 base path | **Addressed** | `Code27ClientOptions.Validate` rejects a non-root `BaseAddress` path (`local_api.py:170` parity). Regression: `OptionsAndCredentialsTests.Options_RejectsBaseUrlWithPath` |
| 🟡 14 test blind spots | **Addressed** | New coverage: transport header golden with signature recomputed from the recorded URL+body (empty/json/multipart/session), `success:false` shapes, Begin/Confirm `user_id` sourcing, `BuildWebSocketUri` query construction, timeout classification vs caller-cancel, redirect guard + handler ownership, `ToUiPairErrCode`/`Classify` matrices, watchdog probe paths, response/frame caps, non-retry, budget wait, trim, deterministic boundary, `ToString`, base path. Suite 41 → **120 tests, green** |

Test-infrastructure fixes surfaced while pinning 🔴3: `TestClock` auto-advance now has
millisecond precision (a 100 ms step previously truncated to 0 seconds and froze the watchdog
clock), and `FakeHttpMessageHandler.RespondAlways` serves factories repeatedly (`Respond(Func)`
is one-shot).
