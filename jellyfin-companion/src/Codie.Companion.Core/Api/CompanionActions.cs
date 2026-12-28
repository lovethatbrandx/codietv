using Codie.Companion.Core.Config;
using Codie.Companion.Core.Device;
using Codie.Companion.Core.Playback;
using Codie.Companion.Core.Status;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Codie.Companion.Core.Api
{
    /// <summary>One action's HTTP answer: status code + the JSON-serializable body (§0b contract).</summary>
    public sealed record ApiResult(int StatusCode, object Body);

    /// <summary>
    /// The shared action service behind POST/GET /CodieCompanion/* on EVERY host
    /// (PLEX-ARCHITECTURE §3.4): pairing, unpair, TestReaction, Status and Discover. It
    /// owns ALL try/catch, status-code mapping and logging, so the Jellyfin controller and
    /// the Plex routes are pure translators and answer byte-identically. The §0b
    /// convention is preserved here: pairing expected-failures answer <b>200 { errCode }</b>
    /// (the shipped UI maps bodies, not statuses); TestReaction rejections and Unpair
    /// failures answer <b>non-2xx</b> with a JSON body; Status always answers the full
    /// object and never carries errCode; Discover is manual-only and always 500
    /// { error } (never <c>[]</c>). EVERY non-2xx body is explicit JSON — never MVC
    /// problem-details/HTML, which would throw inside the UI's unguarded
    /// <c>await r.json()</c>. errCode and errKind are two vocabularies and are never
    /// merged.
    /// </summary>
    public sealed class CompanionActions
    {
        private readonly DevicePairingService _pairing;
        private readonly IRuntimeStatusPublisher _status;
        private readonly WatchCoordinator _coordinator;
        private readonly ILogger<CompanionActions> _log;

        /// <param name="config">Part of the shared ctor contract (PLEX-ARCHITECTURE §3.4) so
        /// both hosts wire the same graph; this service's own bodies read no config —
        /// pairing/status config reads flow through <see cref="DevicePairingService"/>,
        /// GET /Options reads it through <c>OptionsService</c>.</param>
        public CompanionActions(
            DevicePairingService pairing,
            IRuntimeStatusPublisher status,
            IConfigSource config,
            WatchCoordinator coordinator,
            ILogger<CompanionActions>? log = null)
        {
            _pairing = pairing ?? throw new ArgumentNullException(nameof(pairing));
            _status = status ?? throw new ArgumentNullException(nameof(status));
            ArgumentNullException.ThrowIfNull(config);
            _coordinator = coordinator ?? throw new ArgumentNullException(nameof(coordinator));
            _log = log ?? NullLogger<CompanionActions>.Instance;
        }

        /// <summary>GET /CodieCompanion/Status — full object always; on throw the UI re-polls (§0b).</summary>
        public async Task<ApiResult> StatusAsync(CancellationToken cancellationToken)
        {
            try
            {
                await _pairing.RefreshStatusAsync(cancellationToken).ConfigureAwait(false);
                return new ApiResult(200, StatusResponse.From(_status.Snapshot()));
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                return new ApiResult(499, new ActionErrorResponse { Error = "request aborted" });
            }
            catch (Exception ex)
            {
                _log.LogWarning(ex, "status refresh failed");
                // JSON, never problem-details, never errCode on Status (§0b) — the UI re-polls.
                return new ApiResult(500, new ActionErrorResponse { Error = "status unavailable" });
            }
        }

        /// <summary>POST /CodieCompanion/Discover — manual-address-only for v1: always 500 { error }.</summary>
        public ApiResult Discover()
            => new(500, new DiscoverErrorResponse
            {
                Error = "discovery is manual-only in this version — type the Codie's address",
            });

        /// <summary>POST /CodieCompanion/Pair/Begin — 200 { ok } | 200 { errCode } (§0b).</summary>
        public async Task<ApiResult> PairBeginAsync(string? baseUrl, CancellationToken cancellationToken)
        {
            try
            {
                PairResult result = await _pairing
                    .BeginAsync(baseUrl, cancellationToken)
                    .ConfigureAwait(false);
                return new ApiResult(200, result.Ok ? PairResponse.Success() : PairResponse.Fail(result.ErrCode ?? "other"));
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                return new ApiResult(499, new ActionErrorResponse { ErrCode = "other" });
            }
            catch (Exception ex)
            {
                _log.LogWarning(ex, "Pair/Begin failed");
                return new ApiResult(500, new ActionErrorResponse { ErrCode = "other" });
            }
        }

        /// <summary>POST /CodieCompanion/Pair/Confirm — 200 { ok } | 200 { errCode }; F18 floor is a hard gate (§0b).</summary>
        public async Task<ApiResult> PairConfirmAsync(string? code, string? authScope, CancellationToken cancellationToken)
        {
            try
            {
                PairResult result = await _pairing
                    .ConfirmAsync(code, authScope, cancellationToken)
                    .ConfigureAwait(false);
                return new ApiResult(200, result.Ok ? PairResponse.Success() : PairResponse.Fail(result.ErrCode ?? "other"));
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                return new ApiResult(499, new ActionErrorResponse { ErrCode = "other" });
            }
            catch (Exception ex)
            {
                _log.LogWarning(ex, "Pair/Confirm failed");
                return new ApiResult(500, new ActionErrorResponse { ErrCode = "other" });
            }
        }

        /// <summary>POST /CodieCompanion/Pair/Cancel — 200 { ok }. The drop is local and synchronous.</summary>
        public ApiResult PairCancel()
        {
            _pairing.CancelAsync().GetAwaiter().GetResult();
            return new ApiResult(200, new OkResponse { Ok = true });
        }

        /// <summary>
        /// POST /CodieCompanion/Unpair — 200 { ok } ONLY after device-side cleanup succeeded
        /// (catalog + memory cards); any failure is non-2xx and keeps the pairing, so the UI
        /// can never report "unpaired" while the F20 catalog survives (§0b).
        /// </summary>
        public async Task<ApiResult> UnpairAsync(CancellationToken cancellationToken)
        {
            try
            {
                PairResult result = await _pairing.UnpairAsync(cancellationToken).ConfigureAwait(false);
                if (!result.Ok)
                {
                    return new ApiResult(502, new ActionErrorResponse { ErrCode = result.ErrCode ?? "other" });
                }

                return new ApiResult(200, new OkResponse { Ok = true });
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                return new ApiResult(499, new ActionErrorResponse { ErrCode = "other" });
            }
            catch (Exception ex)
            {
                _log.LogWarning(ex, "unpair failed");
                return new ApiResult(500, new ActionErrorResponse { ErrCode = "other" });
            }
        }

        /// <summary>
        /// POST /CodieCompanion/TestReaction — accept → 200 { ok } + async Status.lastTest;
        /// immediate rejection → non-2xx { errKind } (a 200-with-error would hang the UI's
        /// pending state until the 180 s deadline — §0b).
        /// </summary>
        public async Task<ApiResult> TestReactionAsync(CancellationToken cancellationToken)
        {
            try
            {
                WatchCoordinator.TestVerdict verdict = await _coordinator
                    .StartTestReactionAsync(DateTimeOffset.UtcNow, cancellationToken)
                    .ConfigureAwait(false);
                if (!verdict.Accepted)
                {
                    return new ApiResult(
                        ErrKindStatus(verdict.ErrKind),
                        new TestRejectionResponse { ErrKind = verdict.ErrKind ?? "other" });
                }

                return new ApiResult(200, new TestAcceptedResponse { Ok = true });
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                return new ApiResult(499, new ActionErrorResponse { Error = "request aborted" });
            }
            catch (Exception ex)
            {
                _log.LogWarning(ex, "TestReaction failed");
                return new ApiResult(500, new TestRejectionResponse { ErrKind = "other" });
            }
        }

        /// <summary>Rejections are non-2xx; the code only shapes HTTP semantics the UI ignores.</summary>
        private static int ErrKindStatus(string? errKind) => errKind switch
        {
            "network" => 502,
            "device-busy" => 409,
            _ => 400,
        };
    }
}
