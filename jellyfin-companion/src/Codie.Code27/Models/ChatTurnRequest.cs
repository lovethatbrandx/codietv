using Codie.Code27.Http;

namespace Codie.Code27.Models;

public enum SpeechOutput
{
    None,
    Device,
    Client,
}

public enum TurnRetention
{
    /// <summary>Saves chat and updates conversation state, summaries, memory, diary.</summary>
    Full,

    /// <summary>Saves chat history only.</summary>
    Chat,

    /// <summary>Saves nothing (default for ambient reactions — F8/Q13).</summary>
    None,
}

public enum TurnTools
{
    /// <summary>Device tools + external tools available to the session.</summary>
    All,

    /// <summary>No tools offered for this turn (default for ambient reactions).</summary>
    None,
}

/// <summary>Turn input. Text turns travel as JSON; image+text turns as multipart.</summary>
public abstract record ChatInput;

public sealed record TextChatInput(string Text) : ChatInput;

/// <summary>
/// image_text input (multipart). <paramref name="Image"/> is the raw JPEG/PNG (≤ 1 MiB,
/// clt01 refuses larger with 413 IMAGE_TOO_LARGE). Text is optional and omitted when empty.
/// </summary>
public sealed record ImageTextChatInput(byte[] Image, string? Text = null) : ChatInput;

/// <summary>
/// One chat turn. RequestId is the client-generated idempotency key: a retry reuses the
/// same RequestId with byte-identical content (Q12); conflicting content must never be retried (409).
/// </summary>
public sealed record ChatTurnRequest
{
    public const int MaxTextChars = 16_000;
    public const int MaxImageBytes = 1 << 20;

    public required Guid RequestId { get; init; }

    /// <summary>Device character slot (1..5), fetched at submit time via GET /data/user/slot.</summary>
    public required int Slot { get; init; }

    public required ChatInput Input { get; init; }

    public SpeechOutput Output { get; init; } = SpeechOutput.Device;

    /// <summary>Sent only when false (device default is true — field-omission rule).</summary>
    public bool Interrupt { get; init; } = true;

    /// <summary>Sent only when not <see cref="TurnRetention.Full"/> (device default — field-omission rule).</summary>
    public TurnRetention Retention { get; init; } = TurnRetention.Full;

    /// <summary>Sent only when not <see cref="TurnTools.All"/> (device default — field-omission rule).</summary>
    public TurnTools Tools { get; init; } = TurnTools.All;

    public void Validate()
    {
        if (Slot is < 1 or > 5)
        {
            throw new ArgumentException($"slot must be 1..5, got {Slot}", nameof(Slot));
        }

        switch (Input)
        {
            case TextChatInput text:
                ValidateText(text.Text, required: true);
                break;
            case ImageTextChatInput image:
                ValidateImage(image.Image);
                if (image.Text is not null)
                {
                    ValidateText(image.Text, required: false);
                }

                break;
            default:
                throw new ArgumentException($"unsupported input type {Input.GetType().Name}", nameof(Input));
        }
    }

    private static void ValidateText(string text, bool required)
    {
        // chat-turns.mjs trims before validating: whitespace-only is empty.
        string trimmed = text.Trim();
        int length = 0;
        foreach (var _ in trimmed.EnumerateRunes())
        {
            length++;
        }

        if (required && length < 1)
        {
            throw new Code27ApiException("text must not be empty", 400, "INVALID_INPUT", Code27ErrorKind.InvalidInput);
        }

        if (length > MaxTextChars)
        {
            throw new Code27ApiException(
                $"text must not exceed {MaxTextChars} characters, got {length}",
                400, "INVALID_INPUT", Code27ErrorKind.InvalidInput);
        }
    }

    private static void ValidateImage(byte[] image)
    {
        if (image.Length == 0 || !IsJpeg(image) && !IsPng(image))
        {
            throw new Code27ApiException(
                "image must be a JPEG or PNG (magic bytes FF D8 FF / 89 50 4E 47)",
                400, "INVALID_ARGUMENT", Code27ErrorKind.InvalidInput);
        }

        if (image.Length > MaxImageBytes)
        {
            throw new Code27ApiException(
                $"image must not exceed 1 MiB; got {image.Length} bytes — compress it first",
                413, "IMAGE_TOO_LARGE", Code27ErrorKind.ImageTooLarge);
        }
    }

    // Intentional twin of Codie.Companion.Capture's JpegDimensions.IsJpeg: STRUCTURE.md §3
    // isolates Code27 and Capture (both depend on nothing) — no shared assembly may hold one copy.
    public static bool IsJpeg(ReadOnlySpan<byte> image)
        => image.Length >= 3 && image[0] == 0xFF && image[1] == 0xD8 && image[2] == 0xFF;

    public static bool IsPng(ReadOnlySpan<byte> image)
        => image.Length >= 8
           && image[0] == 0x89 && image[1] == 0x50 && image[2] == 0x4E && image[3] == 0x47
           && image[4] == 0x0D && image[5] == 0x0A && image[6] == 0x1A && image[7] == 0x0A;
}
