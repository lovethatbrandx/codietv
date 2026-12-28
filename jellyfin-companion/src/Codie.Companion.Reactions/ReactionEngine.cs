namespace Codie.Companion.Reactions;

public sealed class ReactionEngine : IReactionEngine
{
    private readonly ICadencePolicy _cadence;
    private readonly IFilterPipeline _filter;
    private readonly IPromptBuilder _promptBuilder;
    private readonly IWatchLog _watchLog;
    private readonly IDeviceGate _deviceGate;
    private readonly IReactionFrameSource _frameSource;
    private readonly IClock _clock;
    private readonly ReactionEngineOptions _options;

    public ReactionEngine(
        ICadencePolicy cadence,
        IFilterPipeline filter,
        IPromptBuilder promptBuilder,
        IWatchLog watchLog,
        IDeviceGate deviceGate,
        IReactionFrameSource frameSource,
        IClock? clock = null,
        ReactionEngineOptions? options = null)
    {
        _cadence = cadence ?? throw new ArgumentNullException(nameof(cadence));
        _filter = filter ?? throw new ArgumentNullException(nameof(filter));
        _promptBuilder = promptBuilder ?? throw new ArgumentNullException(nameof(promptBuilder));
        _watchLog = watchLog ?? throw new ArgumentNullException(nameof(watchLog));
        _deviceGate = deviceGate ?? throw new ArgumentNullException(nameof(deviceGate));
        _frameSource = frameSource ?? throw new ArgumentNullException(nameof(frameSource));
        _clock = clock ?? SystemClock.Instance;
        _options = options ?? ReactionEngineOptions.Default;
    }

    public async Task<ReactionDecision> DecideAsync(ReactionInput input, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(input);
        cancellationToken.ThrowIfCancellationRequested();
        PlaybackSignal signal = input.Signal;

        if (signal.State == PlaybackState.Paused)
        {
            return ReactionDecision.Skipped(ReactionSkipReason.Paused);
        }

        if (signal.State == PlaybackState.Stopped)
        {
            return ReactionDecision.Skipped(ReactionSkipReason.Stopped);
        }

        DateTimeOffset now = _clock.UtcNow;

        // Dialog buffers even on ticks that skip: recall tools answer from what was on screen
        // between reactions, not only at reactions. Filter-on-write (F10): only filter-passing
        // text enters the log, so recall paths can never serve blocked words. Filter runs first
        // but cadence skip reasons still win in the returned verdict (unchanged precedence).
        FilterResult filtered = _filter.Filter(input.Window);
        if (filtered.Allowed && filtered.Lines.Count > 0)
        {
            _watchLog.RecordDialog(new DialogWindow(filtered.Lines), signal.Position, now);
        }

        // D1: the cadence verdict's diagnostic rides onto EVERY post-Evaluate decision so a
        // seek event survives later filter/gate/frame skips. Pre-cadence returns (Paused/
        // Stopped above) carry null; non-ambient triggers never evaluate cadence → null.
        CadenceDiagnostic? cadenceDiagnostic = null;
        if (input.Trigger == TriggerKind.AmbientTick)
        {
            CadenceVerdict verdict = _cadence.Evaluate(signal, input.Window, now);
            cadenceDiagnostic = verdict.Diagnostic;
            if (!verdict.Allowed)
            {
                return ReactionDecision.Skipped(verdict.Reason, cadenceDiagnostic);
            }
        }

        if (!filtered.Allowed)
        {
            return ReactionDecision.Skipped(filtered.Reason, cadenceDiagnostic);
        }

        // Device pre-check before the expensive grab: a skipped reaction costs nothing (§3.3).
        DeviceGateVerdict gateVerdict = await _deviceGate.EvaluateAsync(cancellationToken).ConfigureAwait(false);
        if (gateVerdict == DeviceGateVerdict.Busy)
        {
            return ReactionDecision.Skipped(ReactionSkipReason.DeviceBusy, cadenceDiagnostic);
        }

        if (gateVerdict == DeviceGateVerdict.Unavailable)
        {
            return ReactionDecision.Skipped(ReactionSkipReason.DeviceUnavailable, cadenceDiagnostic);
        }

        ReactionFrame frame;
        try
        {
            frame = await _frameSource.ExtractAsync(signal.Position, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception)
        {
            // One-shot grab (Q11): typed capture failures become a skip, never a retry.
            return ReactionDecision.Skipped(ReactionSkipReason.FrameUnavailable, cadenceDiagnostic);
        }

        // Reaction-only feed: seek/trick-play moments cannot displace the quotes or angle
        // blacklist (F17 anti-repetition must survive seek-storms).
        IReadOnlyList<WatchMoment> moments = _watchLog.LatestReactions(Math.Max(1, _options.RecentReactionCount) * 4);
        IReadOnlyList<string> recentReactions = moments
            .Where(m => !string.IsNullOrWhiteSpace(m.CodieLine))
            .Select(m => m.CodieLine!.Trim())
            .Take(_options.RecentReactionCount)
            .ToList();
        IReadOnlyList<ReactionAngle> recentAngles = moments
            .Where(m => m.Angle is not null)
            .Select(m => m.Angle!.Value)
            .Take(_options.RecentReactionCount)
            .ToList();

        PromptResult prompt = _promptBuilder.Build(new PromptRequest
        {
            Signal = signal,
            Dialog = filtered.Lines,
            RecentReactions = recentReactions,
            RecentAngles = recentAngles,
            Locale = _options.Locale, // single source of truth — same value as Context.Language below
        });

        bool diagnostic = input.Trigger != TriggerKind.AmbientTick;
        MediaItemInfo item = signal.Item;
        var request = new ReactionRequest
        {
            RequestId = Guid.NewGuid(),
            FrameGrab = frame,
            PromptText = prompt.Text,
            SubtitleWindow = filtered.Lines.Count > 0 ? new DialogWindow(filtered.Lines) : null,
            Context = new ReactionContext
            {
                Title = item.Title,
                SeriesTitle = item.SeriesTitle,
                Season = item.Season,
                Episode = item.Episode,
                Year = item.Year,
                Language = _options.Locale,
                LastReactions = recentReactions,
            },
            Retention = diagnostic ? _options.DiagnosticRetention : _options.AmbientRetention,
            Interrupt = diagnostic ? _options.DiagnosticInterrupt : _options.AmbientInterrupt,
            Tools = _options.Tools,
            TextBudget = ReactionRequest.TextBudgetChars,
            Angle = prompt.Angle,
            ItemId = item.Id,
            Position = signal.Position,
            Trigger = input.Trigger,
        };

        return ReactionDecision.Built(request, cadenceDiagnostic);
    }

    public DateTimeOffset RecordOutcome(ReactionRequest request, ReactionOutcome outcome)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(outcome);
        DateTimeOffset now = _clock.UtcNow;

        if (outcome.IsSuccess)
        {
            // Success advances scene state: a watch-log moment carries the line, angle and
            // nearby dialog; the next interval is jittered (trigger.mjs semantics: only the
            // cooldown gate moves on failure — the remark/scene records do not).
            _watchLog.RecordMoment(now, request.Position, outcome.AssistantText, request.Angle,
                request.SubtitleWindow?.Lines ?? Array.Empty<DialogLine>());
            return _cadence.RecordAttempt(now, success: true);
        }

        return _cadence.RecordAttempt(now, success: false);
    }

    public void OnResume(DateTimeOffset now, TimeSpan position)
        => _cadence.OnResume(now, position);
}
