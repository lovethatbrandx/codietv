using System.Buffers;
using System.Text.Encodings.Web;
using System.Text.Json;

namespace Codie.Code27.Models;

/// <summary>One inbound tool invocation from the device executor socket.</summary>
public sealed record ToolInvocation
{
    public required string InvocationId { get; init; }

    public required string IntegrationId { get; init; }

    public required string Name { get; init; }

    public required JsonElement Arguments { get; init; }

    public long? Revision { get; init; }

    public string? SessionId { get; init; }

    public string? TurnId { get; init; }

    public string? RoundId { get; init; }

    public string? CallId { get; init; }

    public string? Version { get; init; }

    public int? TimeoutMs { get; init; }

    public long? DeadlineUnixMs { get; init; }
}

public enum ToolResultStatus
{
    Succeeded,
    Failed,
    NeedsClarification,
}

/// <summary>The result frame the executor sends back for one invocation.</summary>
public sealed record ToolResult
{
    public required string InvocationId { get; init; }

    public required ToolResultStatus Status { get; init; }

    /// <summary>Result data; must match the registered result_schema.</summary>
    public JsonElement? Data { get; init; }

    /// <summary>Device error code; REQUIRED when Status is Failed (openapi failed_result).</summary>
    public string? Code { get; init; }

    public string? Message { get; init; }

    public void Validate()
    {
        if (string.IsNullOrEmpty(InvocationId))
        {
            throw new ArgumentException("result needs an invocation_id", nameof(InvocationId));
        }

        if (Status == ToolResultStatus.Failed && string.IsNullOrEmpty(Code))
        {
            throw new ArgumentException("a failed result requires a code", nameof(Code));
        }
    }
}

/// <summary>Serializes the {"type":"result","data":{invocation_id,status,data,code?,message?}} frame.</summary>
public static class ToolResultJson
{
    private static readonly JsonWriterOptions WriterOptions = new()
    {
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        Indented = false,
    };

    public static string Encode(ToolResult result)
    {
        result.Validate();
        var buffer = new ArrayBufferWriter<byte>();
        using (var writer = new Utf8JsonWriter(buffer, WriterOptions))
        {
            writer.WriteStartObject();
            writer.WriteString("type", "result");
            writer.WritePropertyName("data");
            writer.WriteStartObject();
            writer.WriteString("invocation_id", result.InvocationId);
            writer.WriteString("status", result.Status switch
            {
                ToolResultStatus.Succeeded => "succeeded",
                ToolResultStatus.Failed => "failed",
                ToolResultStatus.NeedsClarification => "needs_clarification",
                _ => throw new ArgumentOutOfRangeException(nameof(result)),
            });
            if (result.Data is not null)
            {
                writer.WritePropertyName("data");
                result.Data.Value.WriteTo(writer);
            }

            if (!string.IsNullOrEmpty(result.Code))
            {
                writer.WriteString("code", result.Code);
            }

            if (!string.IsNullOrEmpty(result.Message))
            {
                writer.WriteString("message", result.Message);
            }

            writer.WriteEndObject();
            writer.WriteEndObject();
        }

        return System.Text.Encoding.UTF8.GetString(buffer.WrittenSpan);
    }
}
