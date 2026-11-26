# Device bring-up — Codie Jellyfin Companion

How to run the bring-up harness (`tools/Codie.BringUp`) against a real CODE27 device and what each
probe proves. This settles the device-verification risks **Q1** (multipart signing) and **Q2**
(`image_text` multipart shape) from `STRUCTURE.md` §6 on real hardware in minutes.

The harness is env-gated. It never writes outside its credentials file and never talks to anything
but the device URL you give it.

---

## 0. Setup

```powershell
cd jellyfin-companion

# Device base URL — no /v1/api suffix (the client adds it).
$env:CODIE_URL = "http://192.168.1.253:8081"

# Optional: where credentials are stored (default ./credentials.json).
$env:CODIE_CREDENTIALS = "credentials.json"

# Build once.
dotnet build tools/Codie.BringUp/Codie.BringUp.csproj
```

All commands below use `dotnet run --project tools/Codie.BringUp -- <command>`.
`--help` (or `help`) prints the full command list and exits `0` — reachable even without
`CODIE_URL` set; missing required arguments exit `2` before any environment check.

**Order of checks** (tested — `tests/Codie.BringUp.Tests`): parse → required positional arguments →
`CODIE_URL` → dispatch. Usage, help and unknown-command errors are all decided before the environment
check, so an env error can never mask them; a missing `CODIE_URL` is itself exit `2`
(`CODIE_URL is not set …`). A flag in a positional slot counts as missing — `probe --sha256` with no
jpeg exits `2` (`probe requires <jpeg>`), it never reaches the image reader.

Per-command preconditions once past that gate:

- `pair` — none (interactive); if the credentials file already exists it prints
  `credentials already exist at …; delete it to re-pair` and exits `0`.
- `sys` / `turn` / `imageturn` — credentials file must exist (loaded before any request; missing →
  exit `1`, `no credentials at …; run 'pair' first`).
- `probe` — image path first (missing / not JPEG / not PNG → exit `1`), then credentials. (Deliberate
  asymmetry with `imageturn`, which checks credentials first — both name their cause, both exit `1`.)
- `catalog` / `wsdial` — credentials first, then the network call.

**Device-error output shape** (every command): one `device error <detail>` line — the classifier's
`[CODE]` (or `[HTTP nnn]`) label appears exactly once, and transport failures print unbracketed (never
an empty `[HTTP ]`) — followed by `  kind=… ui=… clockSkewHint=…` so the operator can map it to the
`CONFIG-UI-SPEC` §11 error surface. Harness-side failures print `harness failure: <message>`.

---

## 1. Pair

```powershell
dotnet run --project tools/Codie.BringUp -- pair
```

- Prints a `challenge_id`, then prompts: `enter the pairing code shown on the device:`.
- Type the 6-digit code displayed on the Codie.
- **What it proves**: bootstrap → `pair/request` → `pair/confirm` works end-to-end, and the returned
  `local_secret` / `user_id` / `local_session_id` are persisted (`AuthScope.Permanent` by default —
  a headless server cannot re-enter a code every 12 h, Q7).
- **Pass**: `paired. scope=Permanent ... credentials saved to ...`.
- **Fail**: `device error [CODE] …` then `  kind=… ui=… clockSkewHint=…` — `ui` is the classifier's
  `pair.err-*` value (`wrong-code | code-expired | not-signed-in | …`;
  `DEVICE_NOT_SIGNED_IN` = the device has no logged-in user — sign in on the Codie first).

---

## 2. System / capabilities (`sys`)

```powershell
dotnet run --project tools/Codie.BringUp -- sys
```

- **What it proves**: signed reads work (the signature is accepted), and surfaces the device
  `capabilities` map (feature-policy flags — floor diagnostics: logged when the F18 floor
  fails; never the gate on real firmware, though a map that does carry `retention`/
  `tool_integrations` decides — an explicit false still forces UNMET, see WAVE3-SPIKE),
  `conversation_blocked`, and the active slot. The F18 firmware floor is decided separately
  by the tool-integrations route-presence probe at pair time.
- **Pass**: a `capabilities:` list prints; `conversation_blocked=False`.
- **Fail**: `kind=SignatureRejection clockSkewHint=True` → the device clock and ours differ by more
  than ±300 s (fix NTP, then retry). `kind=CredentialRejection` → secret/user mismatch, re-pair.

---

## 3. Text turn (`turn`)

```powershell
dotnet run --project tools/Codie.BringUp -- turn "hello there"
```

- **What it proves**: the JSON text-turn path — `POST /v1/api/data/user/chat/turns` returns
  **HTTP 200 + a turn snapshot** (never 202-then-poll), then `GET` polls every ~300 ms to a terminal
  state (`queued/starting/receiving_input/thinking/responding/cancelling → completed/failed/cancelled`).
- **Pass**: `final: ... state=completed` with `assistant: ...`.
- **Timeout**: if the turn never reaches a terminal state within the wait budget, the harness prints
  `treated as HEARD (never resent)` and exits 0 — a timed-out turn is **not** an error and must never
  be resent (STRUCTURE.md §3.1).

---

## 4. Image turn (`imageturn`) — exercises Q2

```powershell
dotnet run --project tools/Codie.BringUp -- imageturn frame.jpg "what do you see"
```

- **What it proves**: the multipart `image_text` path — one `POST` with parts `request` (JSON) +
  `image` (binary), body-hash `UNSIGNED-PAYLOAD`, then the same 200+snapshot+poll flow. This is the
  exact turn shape the reaction engine will send (F13).
- **Pass**: `final: ... state=completed`.
- **Fail**: see Q2 verdicts below.

---

## 5. Signing probe (`probe`) — settles Q1 and Q2 in ~5 minutes

```powershell
dotnet run --project tools/Codie.BringUp -- probe frame.jpg "probe"
# If Q1 signing is rejected, retry with a real body hash:
dotnet run --project tools/Codie.BringUp -- probe frame.jpg "probe" --sha256
```

- **What it proves**: prints an **explicit multipart signing report** — `payload_mode`,
  `body_hash_mode`, `body_hash`, `body_bytes`, `content_type`, `boundary`, `request_id`, and the part
  manifest — then submits one image turn and reports the device's verdict. The boundary is derived
  from `request_id`, so `SubmitChatTurnAsync` rebuilds **byte-identical** bytes: the printed
  `body_hash` (including `--sha256` mode) is the hash of the body actually sent. Run it once, read
  the two verdict lines, done.
- **The report answers "what exactly did we sign?"** so a rejection is diagnosable without a packet
  capture.

### Q1 — multipart signing (UNSIGNED-PAYLOAD vs. real hash)

`media_session.py` signs multipart bodies as the literal `UNSIGNED-PAYLOAD`; the chat-turn spec does
not restate it. `Codie.Code27` supports both modes so switching is one flag (`--sha256`).

| Verdict | Meaning |
|---------|---------|
| `Q1 multipart signing : PASS` | device accepted the `UNSIGNED-PAYLOAD` body-hash (the default) |
| `Q1 ... FAIL — signature rejected (try --sha256 ...)` | device wants a real hash → run `probe --sha256`; if that passes, set `MultipartHashMode.Sha256` in the client options (one line) |
| `Q1 ... FAIL — PAYLOAD_MODE_MISMATCH` | device disagrees on the `multipart` payload mode itself |
| `Q1 ... INCONCLUSIVE — credential rejected ...` | fix pairing first (the body is never checked) |

**Pass criteria**: `probe` (default) prints `PASS`, **or** `probe --sha256` prints `PASS` (record
which — it becomes the shipped default).

### Q2 — `image_text` multipart exact shape

Parts `request` (JSON: `request_id`, `slot`, `input{type:"image_text",text}`, `output`) +
`image` (binary, ≤ 1 MiB, JPEG/PNG), optional fields omitted unless non-default.

| Verdict | Meaning |
|---------|---------|
| `Q2 multipart shape : PASS` | device accepted the `request` + `image` parts and the turn ran |
| `Q2 ... FAIL — INVALID_INPUT` | part/field shape rejected → the report's part manifest + `request_id` pin down the diff |
| `Q2 ... FAIL — image too large ...` | the file exceeds the device's 1 MiB cap (F13) — downscale first |
| `Q2 ... INCONCLUSIVE ...` | a Q1/pairing failure masked the shape check; fix that first |

**Pass criteria**: `probe` prints `Q2 multipart shape : PASS` and the turn reaches `completed`.

---

## 6. Executor WebSocket dial (`wsdial`) — the recall channel

Register the catalog first (one command: it reads the device's current catalog revision first and
registers against it as the optimistic-lock `expectedRevision`, so a concurrent change is never
clobbered — the harness keeps no revision of its own, so it re-registers on every run):

```powershell
dotnet run --project tools/Codie.BringUp -- catalog <integration_id>
dotnet run --project tools/Codie.BringUp -- wsdial <integration_id>
```

- **What it proves**: the signed GET query-URL upgrade to
  `/v1/ws/tool-integrations/{integration_id}/executor`, the `ready` handshake, and — critically —
  the **device-proof** check (the device must answer the `challenge` with
  `HMAC(secret, codie-device-proof|v1|ws:<id>|<challenge>)` before anything on the socket is
  believed, sign.mjs). Prints every frame for 30 s.
- **Pass**: `ready: revision=N proof_verified=True` (exit code `0`), then any `invoke` frames when
  you talk to the Codie.
- **Fail** (exit code `1`): `proof_verified=False` → the address answered but did not prove it
  holds the credential (wrong device / impostor) — do not trust that address. No `ready` frame in
  30 s → the catalog isn't registered (run `catalog <integration_id>` first).

---

## Q3 — subtitle format coverage (NOT settled by this harness)

Honest scope note: **Q3** (`STRUCTURE.md` §6) is a `Codie.Companion.Capture` risk — subtitle format
coverage (SRT/VTT/ASS text in scope; PGS/VobSub bitmap excluded because they have no text). It is a
**file-parsing** risk, not a device-protocol risk, so the device harness cannot settle it.

- **How it is settled instead**: the `Codie.Companion.Capture.Tests` suite, against real subtitle
  fixtures (one per format), asserting the `ISubtitleWindowProvider` returns ordered
  `{start,end,text}` lines for each. Bitmap codecs must be logged-and-skipped (Q3), never crash.
- **Pass criteria**: every text format (SRT/VTT/ASS) parses to the expected window; PGS/VobSub are
  skipped with a warning. These tests shipped with the Capture wave (`Codie.Companion.Capture.Tests`) —
  they are listed here so Q3 is not silently dropped from the bring-up checklist.

---

## Quick reference

| Command | Proves | Risk |
|---------|--------|------|
| `pair` | pairing flow + credential persistence | — |
| `sys` | signed reads, capabilities (feature-policy flags; floor diagnostics) | F18 |
| `turn <text>` | JSON turn, 200+snapshot+~300 ms poll | §3.1 lifecycle |
| `imageturn <jpeg> [text]` | multipart `image_text` turn | Q2 |
| `probe <jpeg> [text] [--sha256]` | explicit signing report + verdict | **Q1 + Q2** |
| `catalog <id>` | echo catalog registered (revision read first, optimistic-lock PUT) | §3.4 |
| `wsdial <id>` | executor WS + device-proof handshake (exit 0 only on verified `ready`) | §3.4 / Q14 |

Every command exits `0` on pass, `1` on a device or harness error (device errors carry a
`kind=... ui=... clockSkewHint=...` line for mapping to the `CONFIG-UI-SPEC` §11 error surface — see §0),
`2` on usage errors (including a missing `CODIE_URL`).
