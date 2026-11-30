using System.Text.Json;
using Jellyfin.Plugin.CodieCompanion.Config;
using Jellyfin.Plugin.CodieCompanion.Device;
using Jellyfin.Plugin.CodieCompanion.Playback;
using Jellyfin.Plugin.CodieCompanion.Status;
using MediaBrowser.Controller.Library;
using MediaBrowser.Model.Globalization;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.CodieCompanion.Api
{
    /// <summary>
    /// The §11 page ↔ server contract. Status-code convention is PINNED in WAVE3-SPEC §0b:
    /// pairing expected-failures answer <b>200 { errCode }</b> (the shipped UI maps bodies,
    /// not statuses); TestReaction rejections and Unpair failures answer <b>non-2xx</b> with
    /// a JSON body; Status always answers the full object and never carries errCode;
    /// Discover is manual-only and always 500 { error } (never <c>[]</c> — an empty list
    /// would render "No Codie found nearby", a lie §11 forbids). EVERY non-2xx body from
    /// this controller is explicit JSON — MVC problem-details/HTML would throw inside the
    /// UI's unguarded <c>await r.json()</c> and silently map Pair to unreachable (§0b).
    /// errCode and errKind are two vocabularies and are never merged.
    /// </summary>
    [ApiController]
    [Authorize]
    [Route("CodieCompanion")]
    public class CodieApiController : ControllerBase
    {
        private readonly DevicePairingService _pairing;
        private readonly IRuntimeStatusPublisher _status;
        private readonly IConfigSource _config;
        private readonly WatchCoordinator _coordinator;
        private readonly ILibraryManager _libraryManager;
        private readonly IUserManager _userManager;
        private readonly ILocalizationManager _localizationManager;
        private readonly ILogger<CodieApiController> _log;

        public CodieApiController(
            DevicePairingService pairing,
            IRuntimeStatusPublisher status,
            IConfigSource config,
            WatchCoordinator coordinator,
            ILibraryManager libraryManager,
            IUserManager userManager,
            ILocalizationManager localizationManager,
            ILogger<CodieApiController> log)
        {
            _pairing = pairing ?? throw new ArgumentNullException(nameof(pairing));
            _status = status ?? throw new ArgumentNullException(nameof(status));
            _config = config ?? throw new ArgumentNullException(nameof(config));
            _coordinator = coordinator ?? throw new ArgumentNullException(nameof(coordinator));
            _libraryManager = libraryManager ?? throw new ArgumentNullException(nameof(libraryManager));
            _userManager = userManager ?? throw new ArgumentNullException(nameof(userManager));
            _localizationManager = localizationManager ?? throw new ArgumentNullException(nameof(localizationManager));
            _log = log ?? throw new ArgumentNullException(nameof(log));
        }

        /// <summary>GET /CodieCompanion/Status — full object always; on throw the UI re-polls (§0b).</summary>
        [HttpGet("Status")]
        public async Task<IActionResult> GetStatus(CancellationToken cancellationToken)
        {
            try
            {
                await _pairing.RefreshStatusAsync(cancellationToken).ConfigureAwait(false);
                return Ok(StatusResponse.From(_status.Snapshot()));
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                return StatusCode(499, new ActionErrorResponse { Error = "request aborted" });
            }
            catch (Exception ex)
            {
                _log.LogWarning(ex, "status refresh failed");
                // JSON, never problem-details, never errCode on Status (§0b) — the UI re-polls.
                return StatusCode(500, new ActionErrorResponse { Error = "status unavailable" });
            }
        }

        /// <summary>POST /CodieCompanion/Discover — manual-address-only for v1: always 500 { error }.</summary>
        [HttpPost("Discover")]
        public IActionResult Discover()
            => StatusCode(500, new DiscoverErrorResponse
            {
                Error = "discovery is manual-only in this version — type the Codie's address",
            });

        /// <summary>POST /CodieCompanion/Pair/Begin — 200 { ok } | 200 { errCode } (§0b).</summary>
        [HttpPost("Pair/Begin")]
        public async Task<IActionResult> PairBegin(
            [FromBody] PairBeginRequest? request,
            CancellationToken cancellationToken)
        {
            try
            {
                PairResult result = await _pairing
                    .BeginAsync(request?.BaseUrl, cancellationToken)
                    .ConfigureAwait(false);
                return Ok(result.Ok ? PairResponse.Success() : PairResponse.Fail(result.ErrCode ?? "other"));
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                return StatusCode(499, new ActionErrorResponse { ErrCode = "other" });
            }
            catch (Exception ex)
            {
                _log.LogWarning(ex, "Pair/Begin failed");
                return StatusCode(500, new ActionErrorResponse { ErrCode = "other" });
            }
        }

        /// <summary>POST /CodieCompanion/Pair/Confirm — 200 { ok } | 200 { errCode }; F18 floor is a hard gate (§0b).</summary>
        [HttpPost("Pair/Confirm")]
        public async Task<IActionResult> PairConfirm(
            [FromBody] PairConfirmRequest? request,
            CancellationToken cancellationToken)
        {
            try
            {
                PairResult result = await _pairing
                    .ConfirmAsync(request?.Code, request?.AuthScope, cancellationToken)
                    .ConfigureAwait(false);
                return Ok(result.Ok ? PairResponse.Success() : PairResponse.Fail(result.ErrCode ?? "other"));
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                return StatusCode(499, new ActionErrorResponse { ErrCode = "other" });
            }
            catch (Exception ex)
            {
                _log.LogWarning(ex, "Pair/Confirm failed");
                return StatusCode(500, new ActionErrorResponse { ErrCode = "other" });
            }
        }

        /// <summary>POST /CodieCompanion/Pair/Cancel — 200 { ok }.</summary>
        [HttpPost("Pair/Cancel")]
        public async Task<IActionResult> PairCancel(CancellationToken cancellationToken)
        {
            await _pairing.CancelAsync().ConfigureAwait(false);
            return Ok(new OkResponse { Ok = true });
        }

        /// <summary>
        /// POST /CodieCompanion/Unpair — 200 { ok } ONLY after device-side cleanup succeeded
        /// (catalog + memory cards); any failure is non-2xx and keeps the pairing, so the UI
        /// can never report "unpaired" while the F20 catalog survives (§0b).
        /// </summary>
        [HttpPost("Unpair")]
        public async Task<IActionResult> Unpair(CancellationToken cancellationToken)
        {
            try
            {
                PairResult result = await _pairing.UnpairAsync(cancellationToken).ConfigureAwait(false);
                if (!result.Ok)
                {
                    return StatusCode(502, new ActionErrorResponse { ErrCode = result.ErrCode ?? "other" });
                }

                return Ok(new OkResponse { Ok = true });
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                return StatusCode(499, new ActionErrorResponse { ErrCode = "other" });
            }
            catch (Exception ex)
            {
                _log.LogWarning(ex, "unpair failed");
                return StatusCode(500, new ActionErrorResponse { ErrCode = "other" });
            }
        }

        /// <summary>
        /// POST /CodieCompanion/TestReaction — accept → 200 { ok } + async Status.lastTest;
        /// immediate rejection → non-2xx { errKind } (a 200-with-error would hang the UI's
        /// pending state until the 180 s deadline — §0b).
        /// </summary>
        [HttpPost("TestReaction")]
        public async Task<IActionResult> TestReaction(CancellationToken cancellationToken)
        {
            try
            {
                WatchCoordinator.TestVerdict verdict = await _coordinator
                    .StartTestReactionAsync(DateTimeOffset.UtcNow, cancellationToken)
                    .ConfigureAwait(false);
                if (!verdict.Accepted)
                {
                    return StatusCode(ErrKindStatus(verdict.ErrKind), new TestRejectionResponse { ErrKind = verdict.ErrKind ?? "other" });
                }

                return Ok(new TestAcceptedResponse { Ok = true });
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                return StatusCode(499, new ActionErrorResponse { Error = "request aborted" });
            }
            catch (Exception ex)
            {
                _log.LogWarning(ex, "TestReaction failed");
                return StatusCode(500, new TestRejectionResponse { ErrKind = "other" });
            }
        }

        /// <summary>
        /// GET /CodieCompanion/Options — library/user/language lists for "What it watches" (§2g).
        /// Fail-loud (FIX-1011 R2): any leaf failure is 500 { errCode:"options-unavailable" },
        /// never a 200 with partial/empty lists — the UI then preserves the configured
        /// EnabledLibraries/EnabledUsers instead of silently re-reading blanks.
        /// </summary>
        [HttpGet("Options")]
        public IActionResult GetOptions()
        {
            try
            {
                // Each list is built in its own leaf, invoked from inside this try (FIX-1011):
                // a MissingMethodException/TypeLoadException from a moved Jellyfin member
                // throws at the LEAF's method load and is catchable here, whereas a risky call
                // in GetOptions' own body fails at GetOptions' load and escapes the catch.
                List<IdNamePair> libraries = BuildLeaf(nameof(BuildLibraries), BuildLibraries);
                List<IdNamePair> users = BuildLeaf(nameof(BuildUsers), BuildUsers);
                List<CodeNamePair> languages = BuildLeaf(nameof(BuildLanguages), BuildLanguages);

                return Ok(new OptionsResponse
                {
                    Libraries = libraries,
                    Users = users,
                    Languages = languages,
                    // Generated once at Pair/Confirm (setup); GET never writes config — a
                    // read must not race a user's save. Survives on the error path via the
                    // UI's config.IntegrationId fallback — never in the error body (§0b).
                    IntegrationId = _config.Current.IntegrationId ?? string.Empty,
                });
            }
            catch (Exception ex)
            {
                _log.LogWarning(ex, "options listing failed");
                return StatusCode(500, new ActionErrorResponse { ErrCode = "options-unavailable" });
            }
        }

        /// <summary>Users leaf (FIX-1011 R2): the user model moved in Jellyfin 10.11 — the
        /// probe reads Id/Username without binding the moved type, in the ONE canonical id
        /// format shared with PlaybackObserver's capture path (the per-user gate depends
        /// on the two being byte-identical).</summary>
        private List<IdNamePair> BuildUsers()
            => UserInfoProbe.EnumerateUsers(_userManager)
                .Select(u => new IdNamePair { Id = u.Id, Name = u.Username ?? string.Empty })
                .Where(u => u.Name.Length > 0)
                .ToList();

        /// <summary>Libraries leaf (FIX-1011 R2): ILibraryManager is stable across 10.10/10.11.</summary>
        private List<IdNamePair> BuildLibraries()
            => _libraryManager.GetVirtualFolders()
                .Where(v => !string.IsNullOrEmpty(v.ItemId))
                .Select(v => new IdNamePair { Id = v.ItemId!, Name = v.Name ?? string.Empty })
                .ToList();

        /// <summary>
        /// Languages leaf (FIX-1011 R2). One entry per language code: GetCultures() returns
        /// per-locale rows (en-us, en-gb …) and the select binds one option per code.
        /// TWO-letter ISO codes only: PromptBuilder's LanguageCap ("ja"/"zh") and the
        /// subtitle language preference both match on them — three-letter codes ("eng")
        /// silently fall back to English on every reaction.
        /// </summary>
        private List<CodeNamePair> BuildLanguages()
            => _localizationManager.GetCultures()
                .Select(c => new CodeNamePair
                {
                    Code = !string.IsNullOrEmpty(c.TwoLetterISOLanguageName)
                        ? c.TwoLetterISOLanguageName
                        : c.ThreeLetterISOLanguageName ?? c.Name ?? string.Empty,
                    Name = c.DisplayName ?? c.Name ?? string.Empty,
                })
                .GroupBy(c => c.Code, StringComparer.OrdinalIgnoreCase)
                .Select(g => g.First())
                .OrderBy(c => c.Name, StringComparer.OrdinalIgnoreCase)
                .ToList();

        /// <summary>Runs one options leaf and names it in the server log when it fails (R2).</summary>
        private T BuildLeaf<T>(string leaf, Func<T> build)
        {
            try
            {
                return build();
            }
            catch (Exception ex)
            {
                _log.LogWarning(ex, "options leaf {Leaf} failed", leaf);
                throw;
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
