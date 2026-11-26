using System.Net.Http.Headers;
using Codie.Code27.Signing;

namespace Codie.Code27.Http;

/// <summary>
/// Signed HTTP transport for the CODE27 local API.
/// - Never follows redirects (a followed redirect re-sends the signed request to a different path).
/// - Signs every attempt with a fresh nonce/timestamp and resends byte-identical bodies on retry.
/// - Never retries 409; 401-family and INVALID_INPUT are terminal (see <see cref="Code27ErrorClassifier"/>).
/// </summary>
public sealed class Code27Transport : IDisposable
{
    private readonly HttpClient _http;
    private readonly Code27ClientOptions _options;
    private readonly Func<Code27Credentials?> _credentials;

    public Code27Transport(Code27ClientOptions options, HttpMessageHandler? handler = null, Func<Code27Credentials?>? credentialProvider = null)
    {
        options.Validate();
        _options = options;
        // Pairing mints credentials after construction; a provider lets the same transport sign in-place.
        _credentials = credentialProvider ?? (() => options.Credentials);
        if (handler is null)
        {
            _http = new HttpClient(new SocketsHttpHandler { AllowAutoRedirect = false })
            {
                Timeout = Timeout.InfiniteTimeSpan, // per-request timeouts below
            };
        }
        else
        {
            // Signed requests must never follow a redirect (STRUCTURE.md:147): the X-Local-*
            // headers would be re-sent to another path/host. The invariant only holds if the
            // injected handler also refuses redirects — assert it instead of trusting it.
            if (handler is SocketsHttpHandler sockets && sockets.AllowAutoRedirect)
            {
                throw new ArgumentException("injected SocketsHttpHandler must set AllowAutoRedirect = false", nameof(handler));
            }

            if (handler is HttpClientHandler httpHandler && httpHandler.AllowAutoRedirect)
            {
                throw new ArgumentException("injected HttpClientHandler must set AllowAutoRedirect = false", nameof(handler));
            }

            // Caller owns an injected handler (shared SocketsHttpHandler across transports).
            _http = new HttpClient(handler, disposeHandler: false)
            {
                Timeout = Timeout.InfiniteTimeSpan,
            };
        }
    }

    public Code27ClientOptions Options => _options;

    public async Task<Code27Response> SendAsync(Code27Request request, CancellationToken cancellationToken)
    {
        if (request.Signed && _credentials() is null)
        {
            throw new InvalidOperationException("signed request without credentials");
        }

        int maxAttempts = request.Idempotent ? Math.Max(1, _options.Retry.MaxAttempts) : 1;
        for (int attempt = 1; ; attempt++)
        {
            Code27ApiException? failure;
            try
            {
                var response = await SendOnceAsync(request, cancellationToken).ConfigureAwait(false);
                if (response.StatusCode < 300)
                {
                    // 2xx {success:false, code} is a failure (device-client.mjs parse()).
                    ApiEnvelope.EnsureSuccess(response);
                    return response;
                }

                failure = ToApiException(response);
            }
            catch (Code27ApiException ex)
            {
                failure = ex;
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (OperationCanceledException ex)
            {
                // Per-request timeout fired while the caller's token is still live.
                failure = new Code27ApiException(
                    $"request timed out after {_options.RequestTimeout.TotalSeconds:0.#}s: {request.Method} {request.PathAndQuery}",
                    null, null, Code27ErrorKind.Timeout, innerException: ex);
            }
            catch (HttpRequestException ex)
            {
                failure = new Code27ApiException(
                    $"network failure: {request.Method} {request.PathAndQuery}: {ex.Message}",
                    null, null, Code27ErrorKind.Network, innerException: ex);
            }
            catch (IOException ex)
            {
                failure = new Code27ApiException(
                    $"network failure: {request.Method} {request.PathAndQuery}: {ex.Message}",
                    null, null, Code27ErrorKind.Network, innerException: ex);
            }

            bool retry = attempt < maxAttempts && failure.IsRetryable;
            if (!retry)
            {
                throw failure;
            }

            await Task.Delay(_options.Retry.DelayForAttempt(attempt), cancellationToken).ConfigureAwait(false);
        }
    }

    private async Task<Code27Response> SendOnceAsync(Code27Request request, CancellationToken cancellationToken)
    {
        byte[] body = request.Body ?? Array.Empty<byte>();
        string mode = request.Mode.ToWireValue();
        string bodyHash = request.Mode switch
        {
            PayloadMode.Empty => RequestSigner.EmptyBodyHash,
            PayloadMode.Json => RequestSigner.Sha256Hex(body),
            PayloadMode.Multipart => (request.MultipartHashMode ?? _options.MultipartHashMode) switch
            {
                MultipartBodyHashMode.UnsignedPayload => RequestSigner.UnsignedPayload,
                MultipartBodyHashMode.Sha256 => RequestSigner.Sha256Hex(body),
                _ => throw new ArgumentOutOfRangeException(nameof(request)),
            },
            _ => throw new ArgumentOutOfRangeException(nameof(request)),
        };

        using var message = new HttpRequestMessage(request.Method, BuildUri(request.PathAndQuery));
        if (request.Method != HttpMethod.Get)
        {
            // local_api.py sends an explicit empty body (Content-Length: 0) for bodyless writes.
            var content = new ByteArrayContent(body);
            if (request.ContentType is not null)
            {
                content.Headers.ContentType = MediaTypeHeaderValue.Parse(request.ContentType);
            }

            message.Content = content;
        }

        if (request.Signed)
        {
            var credentials = _credentials()!;
            string timestamp = ((DateTimeOffset)_options.Clock.UtcNow).ToUnixTimeSeconds().ToString();
            string nonce = _options.NonceSource.NextNonce();
            var signed = RequestSigner.Sign(request.Method.Method, request.PathAndQuery, mode, bodyHash, credentials, timestamp, nonce);
            message.Headers.TryAddWithoutValidation("X-Local-Sig", signed.Signature);
            message.Headers.TryAddWithoutValidation("X-Local-Timestamp", signed.Timestamp);
            message.Headers.TryAddWithoutValidation("X-Local-Nonce", signed.Nonce);
            message.Headers.TryAddWithoutValidation("X-Local-Payload-Mode", signed.PayloadMode);
            message.Headers.TryAddWithoutValidation("X-Local-Body-Hash", signed.BodyHash);
            message.Headers.TryAddWithoutValidation("X-Local-User-Id", signed.UserId);
            if (signed.SessionId is not null)
            {
                message.Headers.TryAddWithoutValidation("X-Local-Session-Id", signed.SessionId);
            }
        }

        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutCts.CancelAfter(_options.RequestTimeout);
        using var response = await _http.SendAsync(message, HttpCompletionOption.ResponseHeadersRead, timeoutCts.Token)
            .ConfigureAwait(false);
        byte[] responseBytes = await ReadBodyCappedAsync(response, timeoutCts.Token).ConfigureAwait(false);
        return new Code27Response((int)response.StatusCode, responseBytes);
    }

    /// <summary>device-client.mjs MAX_RESPONSE_BYTES: whatever answers at a device's address is not trusted to keep its body small.</summary>
    private const long MaxResponseBytes = 8 * 1024 * 1024;

    private static async Task<byte[]> ReadBodyCappedAsync(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        if (response.Content is null)
        {
            return Array.Empty<byte>();
        }

        if (response.Content.Headers.ContentLength is long declared && declared > MaxResponseBytes)
        {
            throw TooLarge(response);
        }

        await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        using var buffer = new MemoryStream();
        var chunk = new byte[81920];
        long total = 0;
        int read;
        while ((read = await stream.ReadAsync(chunk.AsMemory(), cancellationToken).ConfigureAwait(false)) > 0)
        {
            total += read;
            if (total > MaxResponseBytes)
            {
                throw TooLarge(response);
            }

            buffer.Write(chunk, 0, read);
        }

        return buffer.ToArray();
    }

    private static Code27ApiException TooLarge(HttpResponseMessage response)
        => new(
            $"device response exceeds {MaxResponseBytes / (1024 * 1024)} MiB",
            (int)response.StatusCode,
            "RESPONSE_TOO_LARGE",
            Code27ErrorKind.Unknown);

    private Uri BuildUri(string pathAndQuery)
    {
        var builder = new UriBuilder(_options.BaseAddress)
        {
            Path = string.Empty,
            Query = string.Empty,
        };
        string baseUrl = builder.Uri.ToString().TrimEnd('/');
        return new Uri(baseUrl + pathAndQuery, UriKind.Absolute);
    }

    private static Code27ApiException ToApiException(Code27Response response)
    {
        var envelope = DeviceErrorEnvelope.Parse(response.BodyBytes);
        var kind = Code27ErrorClassifier.Classify(response.StatusCode, envelope.Code);
        string message = envelope.Message ?? envelope.ErrorText ?? $"HTTP {response.StatusCode}";
        if (!string.IsNullOrEmpty(envelope.Code))
        {
            message = $"[{envelope.Code}] {message}";
        }

        return new Code27ApiException(
            message,
            response.StatusCode,
            envelope.Code,
            kind,
            envelope.Reason,
            envelope.Retryable,
            DeviceErrorEnvelope.Truncate(System.Text.Encoding.UTF8.GetString(response.BodyBytes)));
    }

    public void Dispose() => _http.Dispose();
}
