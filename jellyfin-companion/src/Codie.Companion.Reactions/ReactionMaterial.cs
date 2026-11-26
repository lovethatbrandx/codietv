namespace Codie.Companion.Reactions;

/// <summary>One subtitle line as the reaction engine sees it (mapped from Capture's window at the boundary).</summary>
public sealed record DialogLine
{
    public required TimeSpan Start { get; init; }

    public required TimeSpan End { get; init; }

    public required string Text { get; init; }
}

/// <summary>Ordered dialog lines around the current position.</summary>
public sealed record DialogWindow
{
    public static DialogWindow Empty { get; } = new(Array.Empty<DialogLine>());

    public DialogWindow(IReadOnlyList<DialogLine> lines)
    {
        Lines = lines ?? Array.Empty<DialogLine>();
    }

    public IReadOnlyList<DialogLine> Lines { get; }
}

/// <summary>The extracted frame carried to the sink (mapped from Capture's FrameGrab at the boundary).</summary>
public sealed record ReactionFrame
{
    public required byte[] Jpeg { get; init; }

    public required int Width { get; init; }

    public required int Height { get; init; }

    public required TimeSpan Position { get; init; }
}
