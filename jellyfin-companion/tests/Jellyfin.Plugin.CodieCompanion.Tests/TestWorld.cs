using System.Net;
using System.Text;
using Codie.Companion.Capture;
using Codie.Companion.Capture.Subtitles;
using Codie.Companion.Reactions;
using Codie.Companion.Core.Config;
using Codie.Companion.Core.Device;
using Jellyfin.Plugin.CodieCompanion.Playback;
using Codie.Companion.Core.Playback;
using Codie.Companion.Core.Reactions;
using Codie.Companion.Core.Status;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Movies;
using MediaBrowser.Controller.Entities.TV;
using MediaBrowser.Controller.Library;
using Microsoft.Extensions.Logging;
using NSubstitute;
using Xunit;

namespace Jellyfin.Plugin.CodieCompanion.Tests;

/// <summary>Mutable IConfigSource double: tests flip fields and raise Changed directly.</summary>
internal sealed class FakeConfigSource : IConfigSource
{
    public CodieSettings Current { get; set; } = new();

    public int SaveCount { get; private set; }

    public void Save(CodieSettings configuration)
    {
        SaveCount++;
        Current = configuration;
        Changed?.Invoke(this, EventArgs.Empty);
    }

    public event EventHandler? Changed;

    public void RaiseChanged() => Changed?.Invoke(this, EventArgs.Empty);
}

/// <summary>
/// Canned HttpMessageHandler for the Code27 transports: route by (method, path fragment),
/// record every request, optionally throw transport failures. No socket ever opens.
/// </summary>
internal sealed class CannedDeviceHandler : HttpMessageHandler
{
    private readonly List<(string Method, string Fragment, Func<HttpRequestMessage, HttpResponseMessage> Responder)> _routes = new();

    // Record/read lock (gate-blocker fix): SendAsync appends from HTTP-client threads
    // while test threads poll Saw/Count/Requests inside EventuallyAsync — a plain
    // List<T> threw "Collection was modified" mid-enumeration under parallel load.
    // Adds serialize on the lock, so a snapshot always contains everything recorded
    // before the read; ordering stays lock-acquisition order (unchanged semantics).
    private readonly object _requestsSync = new();
    private readonly List<(string Method, string Uri, string Body)> _requests = new();

    public IReadOnlyList<(string Method, string Uri, string Body)> Requests
    {
        get
        {
            lock (_requestsSync)
            {
                return _requests.ToArray(); // snapshot-on-read: callers enumerate a stable copy
            }
        }
    }

    public int RequestCount
    {
        get
        {
            lock (_requestsSync)
            {
                return _requests.Count;
            }
        }
    }

    public CannedDeviceHandler Respond(string method, string pathFragment, string json, HttpStatusCode status = HttpStatusCode.OK)
    {
        _routes.Add((method, pathFragment, _ => Json(status, json)));
        return this;
    }

    public CannedDeviceHandler Respond(string method, string pathFragment, Func<HttpRequestMessage, HttpResponseMessage> responder)
    {
        _routes.Add((method, pathFragment, responder));
        return this;
    }

    /// <summary>Throw a transport failure for matching requests (network error simulation).</summary>
    public CannedDeviceHandler Fail(string method, string pathFragment)
    {
        _routes.Add((method, pathFragment, _ => throw new HttpRequestException("canned network failure")));
        return this;
    }

    public bool Saw(string method, string pathFragment)
    {
        lock (_requestsSync)
        {
            return _requests.Any(r => string.Equals(r.Method, method, StringComparison.OrdinalIgnoreCase)
                && r.Uri.Contains(pathFragment, StringComparison.OrdinalIgnoreCase));
        }
    }

    public int Count(string method, string pathFragment)
    {
        lock (_requestsSync)
        {
            return _requests.Count(r => string.Equals(r.Method, method, StringComparison.OrdinalIgnoreCase)
                && r.Uri.Contains(pathFragment, StringComparison.OrdinalIgnoreCase));
        }
    }

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        byte[] bytes = request.Content is null
            ? Array.Empty<byte>()
            : await request.Content.ReadAsByteArrayAsync(cancellationToken);
        string body = Encoding.UTF8.GetString(bytes);
        lock (_requestsSync)
        {
            _requests.Add((request.Method.Method, request.RequestUri!.ToString(), body));
        }

        string path = request.RequestUri!.AbsolutePath;
        foreach ((string method, string fragment, Func<HttpRequestMessage, HttpResponseMessage> responder) in _routes)
        {
            if (string.Equals(method, request.Method.Method, StringComparison.OrdinalIgnoreCase)
                && path.Contains(fragment, StringComparison.OrdinalIgnoreCase))
            {
                return responder(request);
            }
        }

        // Default: a well-formed success envelope so unscripted calls do not crash flows.
        return Json(HttpStatusCode.OK, "{\"success\":true,\"data\":{}}");
    }

    public static HttpResponseMessage Json(HttpStatusCode status, string json)
        => new(status)
        {
            Content = new StringContent(json, Encoding.UTF8, "application/json"),
        };
}

/// <summary>Frame extractor double: counts extractions, returns per-call marker bytes.</summary>
internal sealed class FakeFrameExtractor : IFrameExtractor
{
    public int ExtractCount { get; private set; }

    public bool ThrowOnNext { get; set; }

    public Task<FrameGrab> ExtractAsync(MediaSourceRef source, TimeSpan position, FrameOptions options, CancellationToken cancellationToken)
    {
        ExtractCount++;
        if (ThrowOnNext)
        {
            ThrowOnNext = false;
            throw new InvalidOperationException("canned ffmpeg failure");
        }

        return Task.FromResult(new FrameGrab
        {
            Jpeg = new byte[] { (byte)ExtractCount, 0xFF, 0xD8, 0xFF },
            Width = 640,
            Height = 360,
            Position = position,
        });
    }
}

/// <summary>Subtitle window double: every query returns the preset window.</summary>
internal sealed class FakeSubtitleProvider : ISubtitleWindowProvider
{
    public int QueryCount { get; private set; }

    /// <summary>The source of the most recent query — pins that a same-session restart
    /// REFRESHED the track's source (§3.1 signature contract).</summary>
    public MediaSourceRef? LastQueriedSource { get; private set; }

    /// <summary>Default: NoSubtitleFound → Q18 maps it to frame-only (null).</summary>
    public SubtitleWindow Window { get; set; } = SubtitleWindow.None;

    public Exception? ThrowOnQuery { get; set; }

    /// <summary>D4 hook: invoked inside the query (before ThrowOnQuery) so a test can
    /// mutate the track mid-await — the stale-position re-read fact.</summary>
    public Action<MediaSourceRef, TimeSpan>? OnQuery { get; set; }

    /// <summary>D3(b): ResetBackoff is a no-op here (no ladder in the fake); the counter
    /// pins that the coordinator calls it on every playback start.</summary>
    public int ResetBackoffCount { get; private set; }

    public Task<SubtitleWindow> GetWindowAsync(MediaSourceRef source, TimeSpan position, SubtitleWindowOptions options, CancellationToken cancellationToken)
    {
        QueryCount++;
        LastQueriedSource = source;
        OnQuery?.Invoke(source, position);
        if (ThrowOnQuery is not null)
        {
            throw ThrowOnQuery;
        }

        return Task.FromResult(Window);
    }

    public void ResetBackoff() => ResetBackoffCount++;
}

/// <summary>Sink double: records every submitted request.</summary>
internal sealed class RecordingSink : IReactionSink
{
    public List<ReactionRequest> Requests { get; } = new();

    public Func<ReactionRequest, ReactionOutcome>? OnSubmit { get; set; }

    public Task<ReactionOutcome> SubmitAsync(ReactionRequest request, CancellationToken cancellationToken)
    {
        Requests.Add(request);
        ReactionOutcome outcome = OnSubmit?.Invoke(request) ?? new ReactionOutcome
        {
            RequestId = request.RequestId,
            State = ReactionTurnState.Completed,
            AssistantText = "test-line",
        };
        return Task.FromResult(outcome);
    }
}

/// <summary>Context-feed double: records PUTs and clears.</summary>
internal sealed class RecordingFeed : IConversationContextFeed
{
    public List<(FrameGrab Frame, string Text, long TtlMs)> Puts { get; } = new();

    public int ClearCount { get; private set; }

    public Exception? ThrowOnPut { get; set; }

    public Task PutAsync(FrameGrab frame, string text, long ttlMs, CancellationToken cancellationToken)
    {
        if (ThrowOnPut is not null)
        {
            throw ThrowOnPut;
        }

        Puts.Add((frame, text, ttlMs));
        return Task.CompletedTask;
    }

    public Task ClearAsync(CancellationToken cancellationToken)
    {
        ClearCount++;
        return Task.CompletedTask;
    }
}

/// <summary>Device gate double with a settable verdict.</summary>
internal sealed class FakeGate : IDeviceGate
{
    public DeviceGateVerdict Verdict { get; set; } = DeviceGateVerdict.Available;

    public int EvaluateCount { get; private set; }

    public Task<DeviceGateVerdict> EvaluateAsync(CancellationToken cancellationToken)
    {
        EvaluateCount++;
        return Task.FromResult(Verdict);
    }
}

/// <summary>Resolver double with a preset MediaSourceRef. Injected into the OBSERVER
/// (PLEX-ARCHITECTURE §3.1): the coordinator takes the resolved source directly.</summary>
internal sealed class FakeResolver : IMediaSourceResolver
{
    public MediaSourceRef? Source { get; set; } = new()
    {
        Path = "/media/Test Movie.mkv",
        Container = "mkv",
        Duration = TimeSpan.FromMinutes(100),
    };

    public int ResolveCount { get; private set; }

    /// <summary>When set, Resolve throws — the observer must degrade to a null source,
    /// never drop the session (§3.1 failure rule).</summary>
    public bool ThrowOnResolve { get; set; }

    public MediaSourceRef? Resolve(MediaBrowser.Controller.Entities.BaseItem item, string? mediaSourceId)
    {
        ResolveCount++;
        if (ThrowOnResolve)
        {
            throw new InvalidOperationException("canned resolver failure");
        }

        return Source;
    }
}

/// <summary>Deterministic clock: tests advance it explicitly.</summary>
internal sealed class FixedClock : IClock
{
    public DateTimeOffset UtcNow { get; set; } = new(2026, 11, 24, 12, 0, 0, TimeSpan.Zero);

    public void Advance(TimeSpan by) => UtcNow += by;
}

/// <summary>ICaptureLogger double that records warnings (Q18 pins).</summary>
internal sealed class RecordingCaptureLogger : ICaptureLogger
{
    public List<string> Warnings { get; } = new();

    public void Warn(string message) => Warnings.Add(message);
}

/// <summary>
/// ILogger double recording (level, formatted message) — promoted from
/// DevicePairingServiceTests' private copy so log assertions share ONE implementation
/// (D1's WatchCoordinator diagnostics assert levels, hence the level on the entry).
/// </summary>
internal sealed class RecordingLogger<T> : ILogger<T>
{
    public List<(LogLevel Level, string Message)> Entries { get; } = new();

    public List<string> Messages { get; } = new();

    public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

    public bool IsEnabled(LogLevel logLevel) => true;

    public void Log<TState>(
        LogLevel logLevel,
        EventId eventId,
        TState state,
        Exception? exception,
        Func<TState, Exception?, string> formatter)
    {
        string message = formatter(state, exception);
        Entries.Add((logLevel, message));
        Messages.Add(message);
    }
}

/// <summary>
/// REAL Jellyfin library shapes over a fake ILibraryManager (regression base for the
/// GetTopParent capture bug): a library is a CollectionFolder under a UserRootFolder —
/// the shape LibraryManager.GetVirtualFolderInfo exposes as VirtualFolderInfo.ItemId —
/// and items chain up to it (Movie → CollectionFolder; Episode → Season → Series →
/// CollectionFolder → UserRootFolder). Note what this shape is NOT: no member is a top
/// parent (no Channel/BasePluginFolder, no AggregateFolder anywhere), so Jellyfin's real
/// GetTopParent() is NULL for every real library item — the old
/// GetTopParent()?.Id.ToString("N") capture was null for EVERY playback session, and the
/// strict EnabledLibraries gate rejected them all (the silent no-reaction bug).
/// GetItemById resolves ParentId lookups so Jellyfin's own GetParents()/IsTopParent/
/// GetTopParent() code executes for real against this tree, and GetCollectionFolders
/// resolves through that same real chain (multi-library membership needs an explicit
/// MemberOf registration — one ParentId chain contains at most one CollectionFolder).
/// Restored on dispose. The static is process-wide: test classes using it share an xunit
/// collection so they never interleave.
/// </summary>
internal sealed class FakeLibraryParenting : IDisposable
{
    private readonly ILibraryManager? _previous;
    private readonly Dictionary<Guid, BaseItem> _items = new();
    private readonly Dictionary<Guid, List<Guid>> _memberships = new();

    /// <summary>The substitute wired as BOTH BaseItem.LibraryManager (chain resolution)
    /// and PlaybackObserver's injected ILibraryManager (the capture).</summary>
    public ILibraryManager Library { get; }

    /// <summary>One UserRootFolder, with a CollectionFolder ("library") per folderId under it.</summary>
    public FakeLibraryParenting(Guid folderId, params Guid[] moreFolderIds)
    {
        _previous = BaseItem.LibraryManager;
        var root = new UserRootFolder { Id = Guid.NewGuid(), Name = "Root" };
        _items[root.Id] = root;
        foreach (Guid id in new[] { folderId }.Concat(moreFolderIds))
        {
            _items[id] = new CollectionFolder { Id = id, Name = "Library", ParentId = root.Id };
        }

        var manager = Substitute.For<ILibraryManager>();
        manager.GetItemById(Arg.Any<Guid>()).Returns(call => GetItem(call.Arg<Guid>()));
        manager.GetCollectionFolders(Arg.Any<BaseItem>()).Returns(call => CollectionFoldersOf(call.Arg<BaseItem>()));
        Library = manager;
        BaseItem.LibraryManager = manager;
    }

    /// <summary>A Movie whose parent IS the library folder (movies sit directly in the library).</summary>
    public static Movie MovieIn(Guid folderId)
        => new() { Id = Guid.NewGuid(), Name = "Test Movie", ProductionYear = 1982, ParentId = folderId };

    /// <summary>The deep real chain: Episode → Season → Series → the library folder. The
    /// intermediates register with the fake so GetItemById resolves every link.</summary>
    public Episode EpisodeIn(Guid folderId)
    {
        var series = new Series { Id = Guid.NewGuid(), Name = "Test Series", ParentId = folderId };
        var season = new Season { Id = Guid.NewGuid(), Name = "Season 1", ParentId = series.Id, IndexNumber = 1 };
        var episode = new Episode { Id = Guid.NewGuid(), Name = "Test Episode", ParentId = season.Id, IndexNumber = 1 };
        _items[series.Id] = series;
        _items[season.Id] = season;
        _items[episode.Id] = episode;
        return episode;
    }

    /// <summary>Multi-library membership: the item's GetCollectionFolders resolves to
    /// exactly these library folders (an item reachable from several libraries).</summary>
    public FakeLibraryParenting MemberOf(BaseItem item, params Guid[] folderIds)
    {
        _memberships[item.Id] = folderIds.ToList();
        return this;
    }

    private BaseItem? GetItem(Guid id) => _items.TryGetValue(id, out BaseItem? item) ? item : null;

    private List<Folder> CollectionFoldersOf(BaseItem item)
    {
        if (_memberships.TryGetValue(item.Id, out List<Guid>? ids))
        {
            return ids.Select(id => (Folder)_items[id]).ToList();
        }

        // Real chain resolution: GetParents() runs Jellyfin's own ParentId →
        // GetItemById walk against this fake's tree — the same code production runs.
        return item.GetParents().OfType<CollectionFolder>().Select(f => (Folder)f).ToList();
    }

    public void Dispose() => BaseItem.LibraryManager = _previous;
}

/// <summary>
/// A whole coordinator pipeline over fakes: real registry/status/coordinator/cadence,
/// canned device HTTP, no sockets, no host.
/// </summary>
internal sealed class CoordinatorWorld : IDisposable
{
    public CoordinatorWorld(Action<CodieSettings>? configure = null, bool paired = false, ILogger<WatchCoordinator>? log = null)
    {
        Config = new FakeConfigSource
        {
            Current = new CodieSettings
            {
                DeviceBaseUrl = paired ? "http://127.0.0.1:8081" : string.Empty,
                LocalSecret = paired ? "secret" : string.Empty,
                UserId = paired ? "user-1" : string.Empty,
                LocalSessionId = paired ? "session-1" : string.Empty,
                // Owner-ratified FIX-1011 bounce: empty Enabled* = NONE, so worlds pre-select
                // the default StartSession identity ("user-1"/"lib-1") — sessions register
                // unless a test opts out.
                EnabledUsers = new[] { "user-1" },
                EnabledLibraries = new[] { "lib-1" },
            },
        };
        configure?.Invoke(Config.Current);

        Http = new CannedDeviceHandler();
        Factory = new DeviceClientFactory(Config, Http);
        Registry = new WatchLogRegistry();
        Signal = new SessionStateSignal();
        Status = new RuntimeStatusPublisher();
        Clock = new FixedClock();
        Frames = new FakeFrameExtractor();
        Subtitles = new FakeSubtitleProvider();
        Sink = new RecordingSink();
        Feed = new RecordingFeed();
        Gate = new FakeGate();
        Resolver = new FakeResolver();
        Lock = new TurnLock();
        Cadence = new ConfigCadencePolicy(() => Config.Current);

        Coordinator = new WatchCoordinator(
            Registry,
            Signal,
            Status,
            Config,
            Subtitles,
            Frames,
            Sink,
            Feed,
            Gate,
            Cadence,
            // §3.2: the shared coordinator requires the host's diagnostic prompt — tests
            // pass the REAL plugin constant (Registrator.DiagnosticPrompt), so a text-only
            // TestReaction wire pin also pins the exact Jellyfin sentence.
            Registrator.DiagnosticPrompt,
            Lock,
            Factory,
            Clock,
            log: log);
    }

    public FakeConfigSource Config { get; }

    public CannedDeviceHandler Http { get; }

    public DeviceClientFactory Factory { get; }

    public WatchLogRegistry Registry { get; }

    public SessionStateSignal Signal { get; }

    public RuntimeStatusPublisher Status { get; }

    public FixedClock Clock { get; }

    public FakeFrameExtractor Frames { get; }

    public FakeSubtitleProvider Subtitles { get; }

    public RecordingSink Sink { get; }

    public RecordingFeed Feed { get; }

    public FakeGate Gate { get; }

    public FakeResolver Resolver { get; }

    public TurnLock Lock { get; }

    public ConfigCadencePolicy Cadence { get; }

    public WatchCoordinator Coordinator { get; }

    public Movie Movie(string title = "Test Movie", int year = 1982)
        => new() { Id = Guid.NewGuid(), Name = title, ProductionYear = year };

    public void StartSession(
        string sessionId,
        TimeSpan position,
        MediaBrowser.Controller.Entities.BaseItem? item = null,
        string userId = "user-1",
        string? userName = "Alex",
        string? libraryId = "lib-1")
        => StartSessionInLibraries(sessionId, position, libraryId is null ? Array.Empty<string>() : new[] { libraryId }, item, userId, userName);

    /// <summary>StartSession for a multi-library item: the gate is any-of over the whole set.</summary>
    public void StartSessionInLibraries(
        string sessionId,
        TimeSpan position,
        IReadOnlyCollection<string> libraryIds,
        MediaBrowser.Controller.Entities.BaseItem? item = null,
        string userId = "user-1",
        string? userName = "Alex")
        // The observer's mapping layer in miniature (§3.1): BaseItem → MediaItemInfo +
        // item-type string + pre-resolved source. The FakeResolver returns its preset
        // Source — exactly what the old in-coordinator resolve produced.
        => StartSessionResolved(sessionId, position, libraryIds, item ?? Movie(), userId, userName, Resolver.Source);

    /// <summary>The §3.1 coordinator contract directly: caller-built item, type and source.</summary>
    public void StartSessionResolved(
        string sessionId,
        TimeSpan position,
        IReadOnlyCollection<string> libraryIds,
        MediaBrowser.Controller.Entities.BaseItem item,
        string userId,
        string? userName,
        Codie.Companion.Capture.MediaSourceRef? source)
        => Coordinator.OnPlaybackStart(
            JellyfinMediaSourceResolver.ToMediaItem(item),
            PlaybackObserver.ItemTypeName(item),
            libraryIds,
            sessionId,
            userId,
            userName,
            source,
            position);

    /// <summary>Poll until the predicate holds (background diagnostic flows) — bounded, no real time waits beyond it.</summary>
    public static async Task EventuallyAsync(Func<bool> predicate, int timeoutMs = 3000)
    {
        DateTimeOffset deadline = DateTimeOffset.UtcNow.AddMilliseconds(timeoutMs);
        while (!predicate())
        {
            if (DateTimeOffset.UtcNow > deadline)
            {
                Assert.Fail($"condition not met within {timeoutMs} ms");
            }

            await Task.Delay(10);
        }
    }

    public void Dispose() => Factory.Dispose();
}

/// <summary>xUnit: the plugin's static Instance is process-wide — keep plugin-touching
/// classes out of parallel collision by isolating them in their own collection.</summary>
[CollectionDefinition("plugin-instance", DisableParallelization = true)]
public class PluginInstanceCollection;
