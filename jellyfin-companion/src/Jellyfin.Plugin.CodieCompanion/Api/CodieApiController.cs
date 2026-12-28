using Codie.Companion.Core.Api;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Jellyfin.Plugin.CodieCompanion.Api
{
    /// <summary>
    /// The §11 page ↔ server contract, served through the SHARED services
    /// (PLEX-ARCHITECTURE §3.4): every action body delegates to
    /// <see cref="CompanionActions"/> (and GET /Options to <see cref="OptionsService"/>),
    /// so this controller is a pure translator — <c>ApiResult</c> to MVC results — with no
    /// behavior of its own. The Jellyfin host and the Plex host therefore answer
    /// byte-identically, and <c>ControllerContractTests</c> keeps pinning the contract
    /// through this thin layer. Status-code convention is PINNED in WAVE3-SPEC §0b:
    /// pairing expected-failures answer <b>200 { errCode }</b> (the shipped UI maps
    /// bodies, not statuses); TestReaction rejections and Unpair failures answer
    /// <b>non-2xx</b> with a JSON body; Status always answers the full object and never
    /// carries errCode; Discover is manual-only and always 500 { error } (never
    /// <c>[]</c>). EVERY non-2xx body is explicit JSON — MVC problem-details/HTML would
    /// throw inside the UI's unguarded <c>await r.json()</c> and silently map Pair to
    /// unreachable (§0b). errCode and errKind are two vocabularies and are never merged.
    /// </summary>
    [ApiController]
    [Authorize]
    [Route("CodieCompanion")]
    public class CodieApiController : ControllerBase
    {
        private readonly CompanionActions _actions;
        private readonly OptionsService _options;

        public CodieApiController(CompanionActions actions, OptionsService options)
        {
            _actions = actions ?? throw new ArgumentNullException(nameof(actions));
            _options = options ?? throw new ArgumentNullException(nameof(options));
        }

        /// <summary>GET /CodieCompanion/Status — full object always; on throw the UI re-polls (§0b).</summary>
        [HttpGet("Status")]
        public async Task<IActionResult> GetStatus(CancellationToken cancellationToken)
            => Translate(await _actions.StatusAsync(cancellationToken).ConfigureAwait(false));

        /// <summary>POST /CodieCompanion/Discover — manual-address-only for v1: always 500 { error }.</summary>
        [HttpPost("Discover")]
        public IActionResult Discover()
            => Translate(_actions.Discover());

        /// <summary>POST /CodieCompanion/Pair/Begin — 200 { ok } | 200 { errCode } (§0b).</summary>
        [HttpPost("Pair/Begin")]
        public async Task<IActionResult> PairBegin(
            [FromBody] PairBeginRequest? request,
            CancellationToken cancellationToken)
            => Translate(await _actions.PairBeginAsync(request?.BaseUrl, cancellationToken).ConfigureAwait(false));

        /// <summary>POST /CodieCompanion/Pair/Confirm — 200 { ok } | 200 { errCode }; F18 floor is a hard gate (§0b).</summary>
        [HttpPost("Pair/Confirm")]
        public async Task<IActionResult> PairConfirm(
            [FromBody] PairConfirmRequest? request,
            CancellationToken cancellationToken)
            => Translate(await _actions.PairConfirmAsync(request?.Code, request?.AuthScope, cancellationToken).ConfigureAwait(false));

        /// <summary>POST /CodieCompanion/Pair/Cancel — 200 { ok }.</summary>
        [HttpPost("Pair/Cancel")]
        public Task<IActionResult> PairCancel(CancellationToken cancellationToken)
            => Task.FromResult(Translate(_actions.PairCancel()));

        /// <summary>
        /// POST /CodieCompanion/Unpair — 200 { ok } ONLY after device-side cleanup succeeded
        /// (catalog + memory cards); any failure is non-2xx and keeps the pairing, so the UI
        /// can never report "unpaired" while the F20 catalog survives (§0b).
        /// </summary>
        [HttpPost("Unpair")]
        public async Task<IActionResult> Unpair(CancellationToken cancellationToken)
            => Translate(await _actions.UnpairAsync(cancellationToken).ConfigureAwait(false));

        /// <summary>
        /// POST /CodieCompanion/TestReaction — accept → 200 { ok } + async Status.lastTest;
        /// immediate rejection → non-2xx { errKind } (a 200-with-error would hang the UI's
        /// pending state until the 180 s deadline — §0b).
        /// </summary>
        [HttpPost("TestReaction")]
        public async Task<IActionResult> TestReaction(CancellationToken cancellationToken)
            => Translate(await _actions.TestReactionAsync(cancellationToken).ConfigureAwait(false));

        /// <summary>
        /// GET /CodieCompanion/Options — library/user/language lists for "What it watches" (§2g).
        /// Fail-loud (FIX-1011 R2): any leaf failure is 500 { errCode:"options-unavailable" },
        /// never a 200 with partial/empty lists — the UI then preserves the configured
        /// EnabledLibraries/EnabledUsers instead of silently re-reading blanks.
        /// </summary>
        [HttpGet("Options")]
        public IActionResult GetOptions()
            => Translate(_options.Get());

        /// <summary>ApiResult → MVC: 200 keeps the OkObjectResult the UI contract pins; everything else its exact status.</summary>
        private IActionResult Translate(ApiResult result)
            => result.StatusCode == 200 ? Ok(result.Body) : StatusCode(result.StatusCode, result.Body);
    }
}
