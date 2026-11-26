using System.Text;
using System.Text.Json;
using Codie.Code27.Clients;
using Codie.Code27.Http;
using Codie.Code27.Models;
using Codie.Code27.Retry;
using Codie.Code27.Signing;
using Xunit;

namespace Codie.Code27.Tests;

public class ToolIntegrationTests
{
    private static Code27ClientOptions Options() => new()
    {
        BaseAddress = new Uri("http://device:8081"),
        Credentials = new Code27Credentials { LocalSecret = "secret", UserId = "u", AuthScope = AuthScope.Permanent },
        Clock = new TestClock(),
        NonceSource = new TestNonce(),
        Retry = RetryPolicy.None,
    };

    private static ToolIntegrationClient Client(FakeHttpMessageHandler handler)
        => new(Options(), handler);

    /// <summary>A device-legal object schema: properties declared, extra fields closed.</summary>
    private static JsonElement Schema()
        => JsonDocument.Parse("{\"type\":\"object\",\"properties\":{},\"additionalProperties\":false}").RootElement.Clone();

    private static JsonElement BareObjectSchema()
        => JsonDocument.Parse("{\"type\":\"object\"}").RootElement.Clone();

    private static ToolDefinition Tool(string name) => new()
    {
        Name = name,
        Version = "v1",
        Description = "does a thing",
        Parameters = Schema(),
        ResultSchema = Schema(),
        Risk = ToolRisk.Read,
        Idempotent = true,
    };

    [Fact]
    public void CatalogRegister_WritesProtocolVersion_AndExpectedRevision()
    {
        var catalog = new ToolCatalog { Name = "recall", Tools = new[] { Tool("get_now_watching") } };
        byte[] body = ToolCatalogJson.EncodeRegister(catalog, expectedRevision: 7);
        string json = Encoding.UTF8.GetString(body);

        Assert.Contains("\"protocol_version\":\"v1\"", json);
        Assert.Contains("\"expected_revision\":7", json);
        Assert.Contains("\"name\":\"get_now_watching\"", json);
        Assert.Contains("\"risk\":\"read\"", json);
    }

    [Fact]
    public void CatalogRegister_EnforcesMax16Tools()
    {
        var tools = Enumerable.Range(0, 17).Select(i => Tool("t" + i)).ToArray();
        var catalog = new ToolCatalog { Name = "too-many", Tools = tools };
        Assert.Throws<ArgumentException>(() => ToolCatalogJson.EncodeRegister(catalog, 0));
    }

    [Fact]
    public void EmptyToolList_IsRejectedLocally_TheDeviceWould400()
    {
        // catalog.mjs validateTools: "tools must be a non-empty list". Unchecking every
        // tool and saving must fail at the door — otherwise PUT → device 400 INVALID_
        // ARGUMENT → the executor's backoff loop retries the guaranteed failure forever
        // (bug 3's exact symptom through a different door).
        var catalog = new ToolCatalog { Name = "empty", Tools = Array.Empty<ToolDefinition>() };

        var ex = Assert.Throws<ArgumentException>(() => ToolCatalogJson.EncodeRegister(catalog, 0));

        Assert.Contains("at least one tool", ex.Message);
    }

    [Fact]
    public void SchemaKeywordAndDepthRules_FailLocally_TheDeviceWould400()
    {
        // clt01 schema.go rules catalog.mjs leaves to the device: each of these used to
        // sail past CheckSchemaShape (kind resolved to null → early return) and come back
        // as a device 400 INVALID_ARGUMENT (bug 3: fail at the door, not on the wire).
        static JsonElement Parse(string json) => JsonDocument.Parse(json).RootElement.Clone();

        var union = Tool("get_now_watching") with
        {
            ResultSchema = Parse(
                "{\"type\":\"object\",\"properties\":{\"a\":{\"type\":[\"string\",\"null\"]}},\"additionalProperties\":false}"),
        };
        Assert.Contains("single string", Rejected(union).Message); // type unions

        var reference = Tool("get_now_watching") with
        {
            ResultSchema = Parse(
                "{\"type\":\"object\",\"properties\":{\"a\":{\"$ref\":\"#/definitions/a\"}},\"additionalProperties\":false}"),
        };
        Assert.Contains("$ref", Rejected(reference).Message);

        var pattern = Tool("get_now_watching") with
        {
            ResultSchema = Parse(
                "{\"type\":\"object\",\"properties\":{\"a\":{\"type\":\"string\",\"pattern\":\"^x$\"}},\"additionalProperties\":false}"),
        };
        Assert.Contains("pattern", Rejected(pattern).Message);

        // Depth: root(1) → a(2) → items(3) → b(4) → items(5) → c(6) → items(7) > 6.
        var deep = Tool("get_now_watching") with
        {
            ResultSchema = Parse(
                "{\"type\":\"object\",\"properties\":{\"a\":{\"type\":\"array\",\"items\":{\"type\":\"object\","
                + "\"properties\":{\"b\":{\"type\":\"array\",\"items\":{\"type\":\"object\","
                + "\"properties\":{\"c\":{\"type\":\"array\",\"items\":{\"type\":\"string\"}}},"
                + "\"additionalProperties\":false}}},\"additionalProperties\":false}}},"
                + "\"additionalProperties\":false}"),
        };
        Assert.Contains("depth", Rejected(deep).Message);

        string fat = string.Join(",", Enumerable.Range(0, 65).Select(i => $"\"p{i}\":{{\"type\":\"string\"}}"));
        var manyProperties = Tool("get_now_watching") with
        {
            ResultSchema = Parse($"{{\"type\":\"object\",\"properties\":{{{fat}}},\"additionalProperties\":false}}"),
        };
        Assert.Contains("64", Rejected(manyProperties).Message);

        var oversized = Tool("get_now_watching") with
        {
            ResultSchema = Parse(
                $"{{\"type\":\"object\",\"properties\":{{\"a\":{{\"type\":\"string\",\"description\":\"{new string('x', 9000)}\"}}}},"
                + "\"additionalProperties\":false}"),
        };
        Assert.Contains("8 KiB", Rejected(oversized).Message);

        static ArgumentException Rejected(ToolDefinition tool)
            => Assert.Throws<ArgumentException>(
                () => new ToolCatalog { Name = "rules", Tools = new[] { tool } }.Validate());
    }

    [Fact]
    public void BareObjectResultSchema_ThrowsLocally_WithTheDeviceMessage()
    {
        // The exact shape that got our catalog 400 INVALID_ARGUMENT from the device:
        // {"type":"object"} declares neither properties nor additionalProperties:false.
        var tool = Tool("get_now_watching") with { ResultSchema = BareObjectSchema() };
        var catalog = new ToolCatalog { Name = "recall", Tools = new[] { tool } };

        var ex = Assert.Throws<ArgumentException>(() => ToolCatalogJson.EncodeRegister(catalog, 0));

        Assert.Contains("tools[0].result_schema must declare properties", ex.Message);
    }

    [Fact]
    public void ResultSchemaWithoutAdditionalPropertiesFalse_ThrowsLocally()
    {
        var tool = Tool("get_now_watching") with
        {
            ResultSchema = JsonDocument.Parse("{\"type\":\"object\",\"properties\":{}}").RootElement.Clone(),
        };
        var catalog = new ToolCatalog { Name = "recall", Tools = new[] { tool } };

        var ex = Assert.Throws<ArgumentException>(() => ToolCatalogJson.EncodeRegister(catalog, 0));

        Assert.Contains("tools[0].result_schema must set additionalProperties: false", ex.Message);
    }

    [Fact]
    public void DuplicateToolNames_AreRejectedLocally()
    {
        var catalog = new ToolCatalog { Name = "dup", Tools = new[] { Tool("get_now_watching"), Tool("get_now_watching") } };

        var ex = Assert.Throws<ArgumentException>(() => ToolCatalogJson.EncodeRegister(catalog, 0));

        Assert.Contains("tools[1].name get_now_watching is repeated", ex.Message);
    }

    [Fact]
    public void RequiredNamesMustExistInProperties()
    {
        var tool = Tool("get_now_watching") with
        {
            ResultSchema = JsonDocument.Parse(
                "{\"type\":\"object\",\"properties\":{\"a\":{\"type\":\"string\"}},\"required\":[\"b\"],\"additionalProperties\":false}")
                .RootElement.Clone(),
        };
        var catalog = new ToolCatalog { Name = "recall", Tools = new[] { tool } };

        var ex = Assert.Throws<ArgumentException>(() => ToolCatalogJson.EncodeRegister(catalog, 0));

        Assert.Contains("tools[0].result_schema.required names b, which is not in properties", ex.Message);
    }

    [Fact]
    public void Protocol_ParsesReadyWithErrorProof()
    {
        var ready = ToolExecutorProtocol.ParseInbound("{\"type\":\"ready\",\"data\":{\"revision\":3,\"proof\":\"abc\"}}");
        var r = Assert.IsType<ToolExecutorReady>(ready);
        Assert.Equal(3, r.Revision);
        Assert.Equal("abc", r.Proof);
    }

    [Fact]
    public void Protocol_ParsesInvokeWithArguments()
    {
        var invoke = ToolExecutorProtocol.ParseInbound(
            "{\"type\":\"invoke\",\"data\":{\"invocation_id\":\"i1\",\"integration_id\":\"g1\",\"name\":\"recall_dialog\",\"arguments\":{\"at_seconds\":42}}}");
        var i = Assert.IsType<ToolExecutorInvoke>(invoke);
        Assert.Equal("i1", i.Invocation.InvocationId);
        Assert.Equal("recall_dialog", i.Invocation.Name);
        Assert.Equal(42, i.Invocation.Arguments.GetProperty("at_seconds").GetInt32());
    }

    [Fact]
    public void ResultEncode_ProducesResultFrame()
    {
        var data = JsonDocument.Parse("{\"answer\":\"yes\"}").RootElement.Clone();
        var json = ToolResultJson.Encode(new ToolResult
        {
            InvocationId = "i1",
            Status = ToolResultStatus.Succeeded,
            Data = data,
        });

        Assert.Contains("\"type\":\"result\"", json);
        Assert.Contains("\"invocation_id\":\"i1\"", json);
        Assert.Contains("\"status\":\"succeeded\"", json);
        Assert.Contains("\"answer\":\"yes\"", json);
    }

    [Fact]
    public void ResultEncode_FailedRequiresCode()
    {
        Assert.Throws<ArgumentException>(() => ToolResultJson.Encode(new ToolResult
        {
            InvocationId = "i1",
            Status = ToolResultStatus.Failed,
        }));
    }

    [Fact]
    public async Task Session_RejectsImpostorDevice_OnBadProof()
    {
        var creds = new Code27Credentials { LocalSecret = "secret", UserId = "u", AuthScope = AuthScope.Permanent };
        var socket = new FakeExecutorSocket(
            "{\"type\":\"ready\",\"data\":{\"revision\":1,\"proof\":\"WRONG\"}}");
        var session = new ToolExecutorSession((_, _) => Task.FromResult(new ToolResult { InvocationId = "x", Status = ToolResultStatus.Succeeded }));

        var ex = await Assert.ThrowsAsync<Codie.Code27.Http.Code27ApiException>(() =>
            session.RunAsync(socket, "integ-1", creds, "challenge-1", new DeadPeerWatchdog(), default));

        Assert.Equal("DEVICE_PROOF_MISMATCH", ex.DeviceErrorCode);
    }

    [Fact]
    public async Task Session_AcceptsDevice_WithValidProof()
    {
        var creds = new Code27Credentials { LocalSecret = "secret", UserId = "u", AuthScope = AuthScope.Permanent };
        string proof = RequestSigner.DeviceProof("secret", "ws:integ-1", "challenge-1");
        var socket = new FakeExecutorSocket(
            $"{{\"type\":\"ready\",\"data\":{{\"revision\":1,\"proof\":\"{proof}\"}}}}");
        long? revision = null;
        var session = new ToolExecutorSession((_, _) => Task.FromResult(new ToolResult { InvocationId = "x", Status = ToolResultStatus.Succeeded }));

        using var cts = new CancellationTokenSource();
        session.Ready += r => { revision = r; cts.Cancel(); }; // exit the loop right after the handshake
        await session.RunAsync(socket, "integ-1", creds, "challenge-1", new DeadPeerWatchdog(), cts.Token);

        Assert.Equal(1, revision);
    }

    [Fact]
    public async Task DeleteCatalog_SendsDelete_ToIntegrationPath_UnpairCleanupF20()
    {
        // Wave 3's unpair cleanup calls this (STRUCTURE.md §3.1 / F20) — pin the shape now.
        var handler = new FakeHttpMessageHandler().Respond(System.Net.HttpStatusCode.OK, "{\"success\":true}");
        using ToolIntegrationClient client = Client(handler);

        await client.DeleteCatalogAsync("integ 1");

        RecordedRequest req = handler.Requests.Single();
        Assert.Equal("DELETE", req.Method);
        Assert.EndsWith("/v1/api/data/user/tool-integrations/integ%201", req.RawUrl);
        Assert.Empty(req.Body);
    }

    [Fact]
    public async Task DeleteCatalog_AlreadyGone_IsSwallowed_IdempotentF20()
    {
        var handler = new FakeHttpMessageHandler().Respond(System.Net.HttpStatusCode.NotFound, "{\"success\":false,\"code\":\"NOT_FOUND\"}");
        using ToolIntegrationClient client = Client(handler);

        await client.DeleteCatalogAsync("integ-1"); // 404 on cleanup must not fail unpair
    }

    [Fact]
    public async Task Session_RaisesDeviceError_OnErrorFrame_WithoutDying()
    {
        var creds = new Code27Credentials { LocalSecret = "secret", UserId = "u", AuthScope = AuthScope.Permanent };
        string proof = RequestSigner.DeviceProof("secret", "ws:integ-1", "challenge-1");
        var socket = new FakeExecutorSocket(
            $"{{\"type\":\"ready\",\"data\":{{\"revision\":1,\"proof\":\"{proof}\"}}}}",
            "{\"type\":\"error\",\"data\":{\"code\":\"TOOL_TIMEOUT\",\"message\":\"handler took too long\"}}");
        var session = new ToolExecutorSession((_, _) => Task.FromResult(new ToolResult { InvocationId = "x", Status = ToolResultStatus.Succeeded }));
        string? code = null;
        string? message = null;
        using var cts = new CancellationTokenSource();
        session.DeviceError += (c, m) => { code = c; message = m; cts.Cancel(); }; // non-fatal: cancel = exit loop cleanly

        await session.RunAsync(socket, "integ-1", creds, "challenge-1", new DeadPeerWatchdog(), cts.Token);

        Assert.Equal("TOOL_TIMEOUT", code);
        Assert.Equal("handler took too long", message);
    }

    private sealed class FakeExecutorSocket : IExecutorSocket
    {
        private readonly Queue<string> _frames = new();

        public FakeExecutorSocket(params string[] frames)
        {
            foreach (var f in frames)
            {
                _frames.Enqueue(f);
            }
        }

        public Task<string> ReceiveAsync(CancellationToken cancellationToken)
        {
            if (_frames.Count > 0)
            {
                return Task.FromResult(_frames.Dequeue());
            }

            cancellationToken.ThrowIfCancellationRequested();
            throw new Codie.Code27.Http.Code27ApiException("socket closed", null, "WS_CLOSED", Codie.Code27.Http.Code27ErrorKind.Network);
        }

        public Task SendAsync(string text, CancellationToken cancellationToken) => Task.CompletedTask;

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
