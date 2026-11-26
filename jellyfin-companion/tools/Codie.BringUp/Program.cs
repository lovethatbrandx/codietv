using System.Text;
using System.Text.Json;
using Codie.Code27;
using Codie.Code27.Clients;
using Codie.Code27.Http;
using Codie.Code27.Models;
using Codie.Code27.Signing;

namespace Codie.BringUp;

/// <summary>
/// Device bring-up harness (docs/BRINGUP.md). Env-gated:
///   CODIE_URL         device base URL, e.g. http://192.168.1.253:8081  (required)
///   CODIE_CREDENTIALS path to a credentials JSON (optional; pairs interactively if absent)
/// Commands: pair | sys | turn <text> | imageturn <jpeg> [text] | probe <jpeg> [text] | catalog <id> | wsdial <id>
/// </summary>
public static class Program
{
    public static Task<int> Main(string[] args)
        => RunAsync(
            args,
            Environment.GetEnvironmentVariable("CODIE_URL"),
            Environment.GetEnvironmentVariable("CODIE_CREDENTIALS"));

    /// <summary>
    /// Parse → validate → env → dispatch (REVIEW-USERTEST-R1 #9/#10): usage, help, unknown
    /// command and missing-argument errors are all decided BEFORE the CODIE_URL check, so an
    /// env error can never mask them.
    /// </summary>
    internal static async Task<int> RunAsync(string[] args, string? url, string? credPath)
    {
        if (args.Length == 0)
        {
            PrintUsage();
            return 2;
        }

        string command = args[0];
        if (command is "--help" or "help")
        {
            PrintUsage();
            return 0;
        }

        // Required-argument validation, before credentials and env (exit 2 = usage error).
        switch (command)
        {
            case "pair":
            case "sys":
                break;
            case "turn":
                if (RequiredArg(args, 1) is null)
                {
                    Console.Error.WriteLine("turn requires <text>");
                    return 2;
                }

                break;
            case "imageturn":
                if (RequiredArg(args, 1) is null)
                {
                    Console.Error.WriteLine("imageturn requires <jpeg>");
                    return 2;
                }

                break;
            case "probe":
                if (RequiredArg(args, 1) is null)
                {
                    Console.Error.WriteLine("probe requires <jpeg>");
                    return 2;
                }

                break;
            case "catalog":
                if (RequiredArg(args, 1) is null)
                {
                    Console.Error.WriteLine("catalog requires an integration id (stable lowercase UUID)");
                    return 2;
                }

                break;
            case "wsdial":
                if (RequiredArg(args, 1) is null)
                {
                    Console.Error.WriteLine("wsdial requires an integration id (stable lowercase UUID)");
                    return 2;
                }

                break;
            default:
                Console.Error.WriteLine($"unknown command '{command}'");
                PrintUsage();
                return 2;
        }

        if (string.IsNullOrWhiteSpace(url))
        {
            Console.Error.WriteLine("CODIE_URL is not set (e.g. http://192.168.1.253:8081)");
            return 2;
        }

        string credFile = credPath ?? "credentials.json";
        try
        {
            switch (command)
            {
                case "pair":
                    return await PairAsync(url, credFile);
                case "sys":
                    return await WithClientAsync(url, credFile, SysAsync);
                case "turn":
                    return await WithClientAsync(url, credFile, c => TurnAsync(c, args[1]));
                case "imageturn":
                    return await WithClientAsync(url, credFile, c => ImageTurnAsync(c, args[1], Arg(args, 2)));
                case "probe":
                    {
                        var (jpeg, text, sha256) = ParseProbeArgs(args);
                        return await ProbeAsync(url, credFile, jpeg, text, sha256);
                    }
                case "catalog":
                    return await CatalogAsync(url, credFile, args[1]);
                case "wsdial":
                    return await WsDialAsync(url, credFile, args[1]);
                default:
                    return 2; // unreachable: the validation switch above rejects unknown commands
            }
        }
        catch (Code27ApiException ex)
        {
            Console.Error.WriteLine($"device error {DeviceErrorDetail(ex)}");
            Console.Error.WriteLine($"  kind={ex.Kind} ui={ex.UiErrorKind} clockSkewHint={ex.ClockSkewHint}");
            return 1;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine("harness failure: " + ex.Message);
            return 1;
        }
    }

    /// <summary>
    /// A required positional argument: missing when absent, blank, or a dash-prefixed flag
    /// (e.g. `probe --sha256` has no jpeg — it must not reach ReadImage).
    /// </summary>
    private static string? RequiredArg(string[] args, int index)
        => args.Length > index && !string.IsNullOrWhiteSpace(args[index]) && !args[index].StartsWith('-')
            ? args[index]
            : null;

    /// <summary>
    /// One proper label for a device failure: the classifier already embeds [CODE] (or the
    /// "HTTP nnn" fallback) in Message — never prefix those again; a bare message gets
    /// [CODE]/[HTTP nnn]; a transport failure (no code, no status) prints as-is — never
    /// the empty "[HTTP ]" bracket (REVIEW-USERTEST-R1 #10).
    /// </summary>
    internal static string DeviceErrorDetail(Code27ApiException ex)
    {
        if (ex.DeviceErrorCode is not null)
        {
            return ex.Message.Contains($"[{ex.DeviceErrorCode}]", StringComparison.Ordinal)
                ? ex.Message
                : $"[{ex.DeviceErrorCode}] {ex.Message}";
        }

        if (ex.StatusCode is not null)
        {
            return ex.Message.Contains($"HTTP {ex.StatusCode}", StringComparison.Ordinal)
                ? ex.Message
                : $"[HTTP {ex.StatusCode}] {ex.Message}";
        }

        return ex.Message;
    }

    private static async Task<int> PairAsync(string url, string credPath)
    {
        if (File.Exists(credPath))
        {
            Console.WriteLine($"credentials already exist at {credPath}; delete it to re-pair");
            return 0;
        }

        var client = MakeClient(url, null);
        Console.WriteLine("requesting pairing challenge...");
        var challenge = await client.BeginPairingAsync();
        Console.WriteLine($"challenge_id={challenge.ChallengeId} user_id={challenge.UserId} expires_ms={challenge.ExpiresAtMs}");
        Console.Write("enter the pairing code shown on the device: ");
        string code = (Console.ReadLine() ?? string.Empty).Trim();
        var creds = await client.ConfirmPairingAsync(challenge.ChallengeId, code, AuthScope.Permanent);
        // FileMode.CreateNew = O_EXCL (local_api.py:428): never overwrite an existing file.
        using (var stream = new FileStream(credPath, FileMode.CreateNew, FileAccess.Write, FileShare.None))
        using (var writer = new StreamWriter(stream, new UTF8Encoding(false)))
        {
            writer.Write(Code27CredentialsJson.Write(creds));
        }

        Console.WriteLine($"paired. scope={creds.AuthScope} user_id={creds.UserId} session_id={creds.LocalSessionId ?? "(none)"}");
        Console.WriteLine($"credentials saved to {credPath}");
        return 0;
    }

    private static async Task<int> SysAsync(Code27Client client)
    {
        var system = await client.GetSystemAsync();
        Console.WriteLine($"user_id={system.UserId} username={system.Username} build={system.BuildType} feature={system.FeatureTag}");
        Console.WriteLine($"machine_id={system.MachineId} ai_language={system.AiLanguage} ip={system.LocalIp}");
        Console.WriteLine("capabilities:");
        foreach (var (key, value) in system.Capabilities.OrderBy(k => k.Key))
        {
            Console.WriteLine($"  {key}={value}");
        }

        var state = await client.GetDeviceStateAsync();
        Console.WriteLine($"device_state: conversation_blocked={state.ConversationBlocked} reason={state.BlockReason} screen_on={state.ScreenOn}");
        var slot = await client.GetSlotAsync();
        Console.WriteLine($"slot={slot.SlotNumber}");
        return 0;
    }

    private static async Task<int> TurnAsync(Code27Client client, string text)
    {
        var slot = await client.GetSlotAsync();
        var request = new ChatTurnRequest
        {
            RequestId = Guid.NewGuid(),
            Slot = slot.SlotNumber,
            Input = new TextChatInput(text),
            Output = SpeechOutput.Device,
            Retention = TurnRetention.None,
        };
        var snapshot = await client.SubmitChatTurnAsync(request);
        Console.WriteLine($"submitted turn_id={snapshot.TurnId} state={snapshot.State.ToWireValue()}");
        var final = await client.WaitForTurnAsync(snapshot.TurnId);
        PrintSnapshot(final);
        return TurnExitCode(final);
    }

    /// <summary>
    /// BRINGUP.md §3: a wait-budget timeout is non-terminal → treated as HEARD (never resent)
    /// and exits 0 (STRUCTURE.md §3.1 "timed-out = heard"); only a terminal failure/cancel is 1.
    /// </summary>
    internal static int TurnExitCode(ChatTurnSnapshot final)
    {
        if (!final.IsTerminal)
        {
            return 0;
        }

        return final.State == TurnState.Completed ? 0 : 1;
    }

    private static async Task<int> ImageTurnAsync(Code27Client client, string jpegPath, string text)
    {
        byte[] image = ReadImage(jpegPath);
        var slot = await client.GetSlotAsync();
        var request = new ChatTurnRequest
        {
            RequestId = Guid.NewGuid(),
            Slot = slot.SlotNumber,
            Input = new ImageTextChatInput(image, string.IsNullOrWhiteSpace(text) ? null : text),
            Output = SpeechOutput.Device,
            Retention = TurnRetention.None,
        };
        Console.WriteLine($"image={jpegPath} bytes={image.Length} format={(ChatTurnRequest.IsPng(image) ? "png" : "jpeg")}");
        var snapshot = await client.SubmitChatTurnAsync(request);
        Console.WriteLine($"submitted turn_id={snapshot.TurnId} state={snapshot.State.ToWireValue()}");
        var final = await client.WaitForTurnAsync(snapshot.TurnId);
        PrintSnapshot(final);
        return TurnExitCode(final);
    }

    /// <summary>Q1/Q2 probe: one image turn with an explicit payload-mode/body-hash report.</summary>
    private static async Task<int> ProbeAsync(string url, string credPath, string jpegPath, string text, bool useSha256)
    {
        byte[] image = ReadImage(jpegPath);
        var creds = LoadCredentials(credPath);
        var options = MakeOptions(url, creds, useSha256 ? MultipartBodyHashMode.Sha256 : MultipartBodyHashMode.UnsignedPayload);
        using var client = new Code27Client(options);
        var slot = await client.GetSlotAsync();
        var request = new ChatTurnRequest
        {
            RequestId = Guid.NewGuid(),
            Slot = slot.SlotNumber,
            Input = new ImageTextChatInput(image, string.IsNullOrWhiteSpace(text) ? "probe" : text),
            Output = SpeechOutput.Device,
            Retention = TurnRetention.None,
        };

        var (body, contentType) = MultipartChatTurnBody.Build(request);
        Console.WriteLine("=== multipart signing report (Q1/Q2) ===");
        Console.WriteLine("payload_mode   : multipart");
        Console.WriteLine($"body_hash_mode : {(useSha256 ? "sha256(real hash)" : "UNSIGNED-PAYLOAD")}");
        Console.WriteLine($"body_hash      : {(useSha256 ? RequestSigner.Sha256Hex(body) : RequestSigner.UnsignedPayload)}");
        Console.WriteLine($"body_bytes     : {body.Length}");
        Console.WriteLine($"content_type   : {contentType}");
        Console.WriteLine($"boundary       : derived from request_id — SubmitChatTurnAsync rebuilds these exact bytes");
        Console.WriteLine($"request_id     : {request.RequestId}");
        Console.WriteLine("parts          : request(application/json) + image(binary)");
        Console.WriteLine("=== submitting probe turn ===");
        try
        {
            var snapshot = await client.SubmitChatTurnAsync(request);
            Console.WriteLine($"HTTP 200 turn_id={snapshot.TurnId} state={snapshot.State.ToWireValue()}");
            Console.WriteLine("Q1 multipart signing : PASS (device accepted the signed multipart body)");
            Console.WriteLine("Q2 multipart shape   : PASS (device accepted parts request + image)");
            var final = await client.WaitForTurnAsync(snapshot.TurnId);
            PrintSnapshot(final);
            return 0;
        }
        catch (Code27ApiException ex)
        {
            Console.WriteLine($"device rejected: {DeviceErrorDetail(ex)}");
            Console.WriteLine($"classification: kind={ex.Kind} ui={ex.UiErrorKind} clockSkewHint={ex.ClockSkewHint}");
            Console.WriteLine(Q1Verdict(ex));
            Console.WriteLine(Q2Verdict(ex));
            return 1;
        }
    }

    private static string Q1Verdict(Code27ApiException ex) => ex.Kind switch
    {
        Code27ErrorKind.SignatureRejection => "Q1 multipart signing : FAIL — signature rejected (try --sha256 for a real body hash)",
        Code27ErrorKind.PayloadModeMismatch => "Q1 multipart signing : FAIL — PAYLOAD_MODE_MISMATCH (device disagrees on multipart mode)",
        Code27ErrorKind.CredentialRejection => "Q1 multipart signing : INCONCLUSIVE — credential rejected before the body was checked",
        _ => "Q1 multipart signing : INCONCLUSIVE — see error above",
    };

    private static string Q2Verdict(Code27ApiException ex) => ex.Kind switch
    {
        Code27ErrorKind.InvalidInput => "Q2 multipart shape   : FAIL — INVALID_INPUT (parts/field shape rejected)",
        Code27ErrorKind.ImageTooLarge => "Q2 multipart shape   : FAIL — image too large for the device",
        _ => "Q2 multipart shape   : INCONCLUSIVE — see error above",
    };

    private static async Task<int> WsDialAsync(string url, string credPath, string integrationId)
    {
        var creds = LoadCredentials(credPath);
        var options = MakeOptions(url, creds, MultipartBodyHashMode.UnsignedPayload);
        string challenge = ClientExecutorSocket.NewChallenge();
        Console.WriteLine($"dialing executor ws for integration {integrationId} (challenge {challenge})");
        await using var socket = await ClientExecutorSocket.ConnectAsync(options, integrationId, challenge, default);
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        int frames = 0;
        bool verifiedReady = false;
        try
        {
            while (!cts.IsCancellationRequested)
            {
                string frame = await socket.ReceiveAsync(cts.Token);
                frames++;
                Console.WriteLine($"[{DateTime.UtcNow:HH:mm:ss}] frame {frames}: {frame}");
                var inbound = ToolExecutorProtocol.ParseInbound(frame);
                if (inbound is ToolExecutorReady ready)
                {
                    bool verified = ToolExecutorProtocol.VerifyReadyProof(creds, integrationId, challenge, ready.Proof);
                    Console.WriteLine($"  ready: revision={ready.Revision} proof_verified={verified}");
                    verifiedReady |= verified;
                }
            }
        }
        catch (OperationCanceledException)
        {
            // 30s window elapsed — expected.
        }

        Console.WriteLine($"done. {frames} frame(s) received in 30s.");
        if (!verifiedReady)
        {
            Console.WriteLine("FAIL: no `ready` frame with a verified device proof — see docs/BRINGUP.md §6.");
            return 1;
        }

        return 0;
    }

    /// <summary>Registers (or reconciles) the bring-up echo catalog so wsdial has something to invoke.</summary>
    private static async Task<int> CatalogAsync(string url, string credPath, string integrationId)
    {
        var creds = LoadCredentials(credPath);
        using var tools = new ToolIntegrationClient(MakeOptions(url, creds, MultipartBodyHashMode.UnsignedPayload));
        var catalog = new ToolCatalog
        {
            Name = "Codie bring-up echo",
            Tools = new[] { EchoTool() },
        };
        long revision = await tools.EnsureCatalogAsync(integrationId, catalog, lastWrittenRevision: null);
        Console.WriteLine($"catalog ready: integration={integrationId} revision={revision} tools=echo_text");
        Console.WriteLine("run `wsdial` next — ask the Codie a question to see an invoke frame.");
        return 0;
    }

    private static ToolDefinition EchoTool()
    {
        // external_tools.py echo schema, used for both parameters and result_schema.
        const string schema =
            "{\"type\":\"object\",\"properties\":{\"text\":{\"type\":\"string\",\"maxLength\":256}},\"required\":[\"text\"],\"additionalProperties\":false}";
        return new ToolDefinition
        {
            Name = "echo_text",
            Version = "v1",
            Description = "Echo a short text back through the connected bring-up application.",
            Parameters = Schema(schema),
            ResultSchema = Schema(schema),
            Risk = ToolRisk.Read,
            Idempotent = true,
            TimeoutMs = 5000,
        };
    }

    private static JsonElement Schema(string json)
    {
        using var doc = JsonDocument.Parse(json);
        return doc.RootElement.Clone();
    }

    private static void PrintSnapshot(ChatTurnSnapshot snap)
    {
        Console.WriteLine($"final: turn_id={snap.TurnId} state={snap.State.ToWireValue()} terminal={snap.IsTerminal}");
        if (!string.IsNullOrEmpty(snap.AssistantText))
        {
            Console.WriteLine("assistant: " + snap.AssistantText);
        }

        if (snap.Error is not null)
        {
            Console.WriteLine($"error: [{snap.Error.Code}] {snap.Error.Message}");
        }

        if (!snap.IsTerminal)
        {
            Console.WriteLine("note: turn did not reach a terminal state before the wait budget; treated as HEARD (never resent).");
        }
    }

    private static async Task<int> WithClientAsync(string url, string credPath, Func<Code27Client, Task<int>> action)
    {
        var creds = LoadCredentials(credPath);
        using var client = MakeClient(url, creds);
        return await action(client);
    }

    private static Code27Client MakeClient(string url, Code27Credentials? creds)
        => new(MakeOptions(url, creds, MultipartBodyHashMode.UnsignedPayload));

    private static Code27ClientOptions MakeOptions(string url, Code27Credentials? creds, MultipartBodyHashMode hashMode)
        => new()
        {
            BaseAddress = new Uri(url),
            Credentials = creds,
            MultipartHashMode = hashMode,
        };

    private static Code27Credentials LoadCredentials(string credPath)
    {
        if (!File.Exists(credPath))
        {
            throw new InvalidOperationException($"no credentials at {credPath}; run 'pair' first");
        }

        return Code27CredentialsJson.Read(File.ReadAllText(credPath));
    }

    private static byte[] ReadImage(string path)
    {
        if (!File.Exists(path))
        {
            throw new FileNotFoundException("image not found: " + path);
        }

        byte[] bytes = File.ReadAllBytes(path);
        if (!ChatTurnRequest.IsJpeg(bytes) && !ChatTurnRequest.IsPng(bytes))
        {
            throw new InvalidOperationException($"{path} is not a JPEG or PNG");
        }

        return bytes;
    }

    /// <summary>
    /// Positional argument at <paramref name="index"/>: missing when absent — and it skips
    /// <c>--flag</c> tokens, so flags (parsed by <see cref="HasFlag"/>) are never swallowed
    /// as a value (REVIEW-SLOP R2 item 4: `probe photo.jpg --sha256` sent the flag as probe text).
    /// </summary>
    private static string Arg(string[] args, int index)
    {
        for (int i = index; i < args.Length; i++)
        {
            if (!args[i].StartsWith("--", StringComparison.Ordinal))
            {
                return args[i];
            }
        }

        return string.Empty;
    }

    private static bool HasFlag(string[] args, string flag) => args.Any(a => string.Equals(a, flag, StringComparison.OrdinalIgnoreCase));

    /// <summary>probe's three inputs, parsed once: jpeg, optional text (flags excluded), --sha256.</summary>
    internal static (string Jpeg, string Text, bool Sha256) ParseProbeArgs(string[] args)
        => (args[1], Arg(args, 2), HasFlag(args, "--sha256"));

    private static void PrintUsage()
    {
        Console.WriteLine("Codie device bring-up harness (docs/BRINGUP.md)");
        Console.WriteLine("env: CODIE_URL (required), CODIE_CREDENTIALS (optional path)");
        Console.WriteLine("commands:");
        Console.WriteLine("  pair                        pair with the device (saves credentials)");
        Console.WriteLine("  sys                         GET system capabilities + device state + slot");
        Console.WriteLine("  turn <text>                 one JSON text turn, poll to terminal");
        Console.WriteLine("  imageturn <jpeg> [text]     one multipart image_text turn, poll to terminal");
        Console.WriteLine("  probe <jpeg> [text]         Q1/Q2 multipart signing probe (add --sha256 to hash the body)");
        Console.WriteLine("  catalog <integration_id>    register/reconcile the echo tool catalog (verify-before-write)");
        Console.WriteLine("  wsdial <integration_id>     open executor WS, print frames for 30s (exit 0 only on verified ready)");
        Console.WriteLine("  --help, help                show this usage (exit 0)");
    }
}
