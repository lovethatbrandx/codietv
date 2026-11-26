using Codie.Code27;
using Codie.Code27.Clients;
using Codie.Code27.Http;
using Codie.Code27.Models;
using Codie.Companion.Capture;
using Codie.Companion.Capture.Subtitles;
using Codie.Companion.Reactions;
using Jellyfin.Plugin.CodieCompanion.Device;
using Jellyfin.Plugin.CodieCompanion.Status;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Jellyfin.Plugin.CodieCompanion.Reactions
{
    /// <summary>
    /// v1 <see cref="IReactionSink"/> (STRUCTURE §3.5: chat turns only) — and the home of
    /// Wave 3's two trivial boundary conversions (WAVE3-SPEC §2i / §3.6):
    /// <c>FrameGrab ↔ ReactionFrame</c> and <c>SubtitleWindow ↔ DialogWindow</c>.
    /// The Q18 status mapping lives here too (§0b, plugin-side): only a usable
    /// <see cref="SubtitleWindowStatus.Ok"/> window becomes dialog; every other status is
    /// frame-only, with a logged warning for the two failure statuses.
    /// </summary>
    public sealed class ReactionSinkImpl : IReactionSink
    {
        private readonly Device.DeviceClientFactory _clients;
        private readonly IRuntimeStatusPublisher _status;
        private readonly IClock _clock;
        private readonly ILogger<ReactionSinkImpl> _log;

        public ReactionSinkImpl(
            Device.DeviceClientFactory clients,
            IRuntimeStatusPublisher status,
            IClock? clock = null,
            ILogger<ReactionSinkImpl>? log = null)
        {
            _clients = clients ?? throw new ArgumentNullException(nameof(clients));
            _status = status ?? throw new ArgumentNullException(nameof(status));
            _clock = clock ?? SystemClock.Instance;
            _log = log ?? NullLogger<ReactionSinkImpl>.Instance;
        }

        public async Task<ReactionOutcome> SubmitAsync(ReactionRequest request, CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(request);
            try
            {
                DeviceClientSet set = _clients.Get();
                SlotInfo slot = await set.Client.GetSlotAsync(cancellationToken).ConfigureAwait(false);
                var turn = new ChatTurnRequest
                {
                    RequestId = request.RequestId,
                    Slot = slot.SlotNumber,
                    Input = new ImageTextChatInput(request.FrameGrab.Jpeg, request.PromptText),
                    Output = SpeechOutput.Device,
                    Interrupt = request.Interrupt,
                    Retention = request.Retention switch
                    {
                        ReactionRetention.Chat => TurnRetention.Chat,
                        ReactionRetention.Full => TurnRetention.Full,
                        _ => TurnRetention.None,
                    },
                    Tools = request.Tools == ReactionTools.All ? TurnTools.All : TurnTools.None,
                };
                turn.Validate();

                ChatTurnSnapshot snapshot = await set.Client.SubmitChatTurnAsync(turn, cancellationToken).ConfigureAwait(false);
                ChatTurnSnapshot final = await set.Client.WaitForTurnAsync(
                    snapshot.TurnId,
                    timeout: Code27Client.DefaultTurnTimeout,
                    pollInterval: Code27Client.DefaultPollInterval,
                    cancellationToken).ConfigureAwait(false);
                return ToOutcome(request.RequestId, final);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Code27ApiException ex)
            {
                ClockSkewInference.Record(ex, _clock.UtcNow, _status);
                _log.LogWarning(ex, "reaction turn {RequestId} failed: {Code}", request.RequestId, ex.DeviceErrorCode);
                return new ReactionOutcome
                {
                    RequestId = request.RequestId,
                    State = ex.Kind switch
                    {
                        Code27ErrorKind.DeviceBusy => ReactionTurnState.Busy,
                        Code27ErrorKind.InvalidInput or Code27ErrorKind.CapabilityRequired => ReactionTurnState.Rejected,
                        _ => ReactionTurnState.Failed,
                    },
                    ErrorCode = ex.DeviceErrorCode,
                    ErrorMessage = ex.Message,
                };
            }
            catch (Exception ex)
            {
                // The sink never throws into the engine: an unexpected failure is a failed
                // turn (one full cooldown, scene state untouched — trigger.mjs).
                _log.LogError(ex, "reaction turn {RequestId} failed unexpectedly", request.RequestId);
                return new ReactionOutcome
                {
                    RequestId = request.RequestId,
                    State = ReactionTurnState.Failed,
                    ErrorMessage = ex.Message,
                };
            }
        }

        private static ReactionOutcome ToOutcome(Guid requestId, ChatTurnSnapshot snapshot)
        {
            if (snapshot.State == TurnState.Completed)
            {
                return new ReactionOutcome
                {
                    RequestId = requestId,
                    TurnId = snapshot.TurnId,
                    State = ReactionTurnState.Completed,
                    AssistantText = snapshot.AssistantText,
                };
            }

            if (snapshot.State is TurnState.Failed or TurnState.Cancelled)
            {
                var kind = Code27ErrorClassifier.Classify(null, snapshot.Error?.Code);
                return new ReactionOutcome
                {
                    RequestId = requestId,
                    TurnId = snapshot.TurnId,
                    State = kind switch
                    {
                        Code27ErrorKind.DeviceBusy => ReactionTurnState.Busy,
                        Code27ErrorKind.InvalidInput or Code27ErrorKind.CapabilityRequired => ReactionTurnState.Rejected,
                        _ => ReactionTurnState.Failed,
                    },
                    ErrorCode = snapshot.Error?.Code,
                    ErrorMessage = snapshot.Error?.Message ?? snapshot.Error?.Reason,
                };
            }

            // Non-terminal: the 180 s wait budget ran out — TREATED AS HEARD, never resent
            // (STRUCTURE §3.1). The device may still be speaking.
            return new ReactionOutcome
            {
                RequestId = requestId,
                TurnId = snapshot.TurnId,
                State = ReactionTurnState.TimedOut,
                AssistantText = snapshot.AssistantText,
            };
        }

        /* ---------------- boundary conversions (§2i / §3.6) ---------------- */

        /// <summary>Capture → Reactions: one frame at the requested position.</summary>
        public static ReactionFrame ToReactionFrame(FrameGrab grab)
        {
            ArgumentNullException.ThrowIfNull(grab);
            return new ReactionFrame
            {
                Jpeg = grab.Jpeg,
                Width = grab.Width,
                Height = grab.Height,
                Position = grab.Position,
            };
        }

        /// <summary>Reactions → Capture: the sink's frame with its position.</summary>
        public static FrameGrab ToFrameGrab(ReactionFrame frame)
        {
            ArgumentNullException.ThrowIfNull(frame);
            return new FrameGrab
            {
                Jpeg = frame.Jpeg,
                Width = frame.Width,
                Height = frame.Height,
                Position = frame.Position,
            };
        }

        /// <summary>
        /// Q18 conversion (§0b), pinned by plugin tests: only <see cref="SubtitleWindowStatus.Ok"/>
        /// becomes a dialog window. <c>NoSubtitleFound</c> and <c>BitmapSkipped</c> are
        /// frame-only silently (subs-off / PGS users would otherwise get zero reactions);
        /// <c>ExtractionFailed</c> and <c>ParseFailed</c> are frame-only WITH a logged
        /// warning (one bad extraction must not kill the whole movie — empty would mean
        /// NoDialog forever).
        /// </summary>
        public static DialogWindow? ToDialogWindow(SubtitleWindow? window, ICaptureLogger? log = null)
        {
            if (window is null)
            {
                return null; // context off / unavailable → frame-only (filter contract §3.3)
            }

            switch (window.Status)
            {
                case SubtitleWindowStatus.Ok:
                    return new DialogWindow(window.Lines
                        .Select(line => new DialogLine { Start = line.Start, End = line.End, Text = line.Text })
                        .ToList());
                case SubtitleWindowStatus.NoSubtitleFound:
                case SubtitleWindowStatus.BitmapSkipped:
                    return null;
                case SubtitleWindowStatus.ExtractionFailed:
                case SubtitleWindowStatus.ParseFailed:
                    log?.Warn($"subtitle window unavailable ({window.Status}): {window.Detail} — reacting frame-only");
                    return null;
                default:
                    return null;
            }
        }

        /// <summary>Reactions → Capture: ordered lines, no status (a dialog window exists by construction).</summary>
        public static SubtitleWindow? ToSubtitleWindow(DialogWindow? window)
        {
            if (window is null)
            {
                return null;
            }

            return new SubtitleWindow
            {
                Lines = window.Lines
                    .Select(line => new SubtitleLine { Start = line.Start, End = line.End, Text = line.Text })
                    .ToList(),
                Status = SubtitleWindowStatus.Ok,
            };
        }
    }
}
