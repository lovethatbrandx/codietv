# Request signing (LocalHMAC)

Canonical implementation: `../../../local_api.py` → `LocalAPI.headers()` (with the multipart
and WebSocket variants in `../../../media_session.py` and `LocalAPI.websocket_url()`).
**Point at it; do not fork the algorithm into new code** — the point of this section is to
explain what the implementation does so it can be checked, not to re-implement it.

All claims below trace to `../../../local_api.py`, `../../../media_session.py`, or
`codie-openapi-en.json` → `components.securitySchemes.LocalHMAC`.

## The scheme

HMAC-SHA256 over a canonical string, sent as `X-Local-*` headers:

```
canonical = METHOD | PATH | TIMESTAMP | NONCE | PAYLOAD_MODE | BODY_HASH | USER_ID
signature = HMAC-SHA256(key = local_secret.encode()  ← UTF-8 bytes of the RAW string,
                        msg = canonical.encode()).hexdigest()
```

- **Key**: the UTF-8 bytes of the original `local_secret` string. **Do not decode it as
  hexadecimal** (explicit comment in `local_api.py`, `LocalAPI.headers()`).
- **METHOD**: upper-cased HTTP method.
- **PATH**: URL-decoded path **without the query string** (`codie-openapi-en.json`,
  `LocalHMAC.description`; `local_api.py` uses `unquote(urlsplit(path).path)`).
- **TIMESTAMP**: Unix seconds as a string. The device allows **300-second tolerance**
  (`codie-openapi-en.json`, `LocalHMAC.description`).
- **NONCE**: fresh random value per request; `1–128` characters, **no pipe** (`|`)
  character. The contract's own description truncates mid-sentence after "no pipe (" —
  that is all the contract says; `local_api.py` uses `str(uuid.uuid4())`.
- **PAYLOAD_MODE**: `"empty"` when there is no body, `"json"` when a JSON payload is sent
  (`local_api.py`, `LocalAPI.request()`). The multipart variant uses `"multipart"` (below).
- **BODY_HASH**: hex SHA-256 of the raw body bytes (empty body ⇒ hash of `b""`).
  The multipart variant uses the literal `UNSIGNED-PAYLOAD` (below).
- **USER_ID**: from `GET /v1/api/auth/bootstrap` → `data.user_id`, stored in credentials
  (`local_api.py`, `LocalAPI.pair()`). May be empty string.

## Headers sent (`local_api.py`, `LocalAPI.headers()`)

| Header | Value |
| --- | --- |
| `X-Local-Sig` | the hex HMAC signature |
| `X-Local-Timestamp` | Unix seconds |
| `X-Local-Nonce` | per-request nonce |
| `X-Local-Payload-Mode` | `empty` / `json` / `multipart` |
| `X-Local-Body-Hash` | hex SHA-256 of body, or `UNSIGNED-PAYLOAD` |
| `X-Local-User-Id` | bootstrap user id (may be empty) |
| `X-Local-Session-Id` | only when `local_session_id` is in credentials (set at pairing) |

Signing applies to every request except the public pairing endpoints
(`LocalAPI.request(..., public=True)` sends no headers) — see
[`api-surface.md`](api-surface.md#pairing-flow).

## Variant 1: multipart (media session upload)

`../../../media_session.py`, `upload()`: streaming a file means the body cannot be hashed
up front. Instead:

- `X-Local-Payload-Mode: multipart`
- `X-Local-Body-Hash: UNSIGNED-PAYLOAD`
- canonical string uses the literal `multipart` and `UNSIGNED-PAYLOAD` in the
  PAYLOAD_MODE / BODY_HASH slots; signature is recomputed accordingly.
- Body is `multipart/form-data` with two parts: `request` (the JSON options) and `file`
  (`application/octet-stream`), streamed from disk in 64 KiB chunks with an explicit
  `Content-Length` (1 byte – 128 MiB file size limit, `media_session.py`).

## Variant 2: WebSocket transport

`../../../local_api.py`, `LocalAPI.websocket_url()`: compute the headers for `GET` on the
WS path, then pass them as **query parameters**:

| Query param | Header it carries |
| --- | --- |
| `sig` | `X-Local-Sig` |
| `timestamp` | `X-Local-Timestamp` |
| `nonce` | `X-Local-Nonce` |
| `payload_mode` | `X-Local-Payload-Mode` |
| `body_hash` | `X-Local-Body-Hash` |
| `user_id` | `X-Local-User-Id` |
| `session_id` | `X-Local-Session-Id` (when present) |

Scheme flips `http→ws`, `https→wss`. Used by the executor WebSocket and the chat-audio
WebSocket (`external_tools.py`, `local_api.py`).

## Envelope and error conventions

From `local_api.py` (`APIError`, `LocalAPI.request()`) and the `codie-openapi-en.json`
info description:

- Success bodies are JSON; clients read the `data` envelope member.
- Errors raise `APIError(status, payload)`; structured error payloads are preserved.
  A `code` field is a machine identifier; some older endpoints return only
  `message`/`error`; diagnostic text is **not** a stable enum.
- **HTTP 200 may mean read, save, or command-enqueued; 202 means accepted.** Neither alone
  proves playback or rendering completion — poll the resource (e.g. turn/task state).
- **Do not blindly retry writes** (`local_api.py` comment; contract info).
- `missing`, `null`, `0` and `""` are distinct values (contract info).
- Long-running work is polled to a terminal state (`LocalAPI.wait_for_completion()`:
  `completed` | `failed` | `cancelled`).
