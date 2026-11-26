using System.Text;
using Codie.Code27.Http;
using Codie.Code27.Models;
using Xunit;

namespace Codie.Code27.Tests;

public class ChatTurnJsonTests
{
    private static readonly Guid RequestId = Guid.Parse("2f0e6a4e-9c9e-4b0a-9d4e-1a2b3c4d5e6f");

    private static ChatTurnRequest Text(bool interrupt = true, TurnRetention retention = TurnRetention.Full, TurnTools tools = TurnTools.All)
        => new()
        {
            RequestId = RequestId,
            Slot = 1,
            Input = new TextChatInput("hi"),
            Output = SpeechOutput.Device,
            Interrupt = interrupt,
            Retention = retention,
            Tools = tools,
        };

    [Fact]
    public void DefaultFields_AreOmitted()
    {
        string json = Encoding.UTF8.GetString(ChatTurnJson.EncodeTextTurn(Text()));

        Assert.Equal(
            "{\"request_id\":\"2f0e6a4e-9c9e-4b0a-9d4e-1a2b3c4d5e6f\",\"slot\":1,\"input\":{\"type\":\"text\",\"text\":\"hi\"},\"output\":{\"speech\":\"device\"}}",
            json);
        Assert.DoesNotContain("interrupt", json);
        Assert.DoesNotContain("retention", json);
        Assert.DoesNotContain("tools", json);
    }

    [Fact]
    public void NonDefaultFields_AreIncluded()
    {
        string json = Encoding.UTF8.GetString(ChatTurnJson.EncodeTextTurn(
            Text(interrupt: false, retention: TurnRetention.None, tools: TurnTools.None)));

        Assert.Equal(
            "{\"request_id\":\"2f0e6a4e-9c9e-4b0a-9d4e-1a2b3c4d5e6f\",\"slot\":1,\"input\":{\"type\":\"text\",\"text\":\"hi\"},\"output\":{\"speech\":\"device\"},\"interrupt\":false,\"retention\":\"none\",\"tools\":\"none\"}",
            json);
    }

    [Fact]
    public void InterruptTrue_IsOmitted_EvenWhenOthersSet()
    {
        string json = Encoding.UTF8.GetString(ChatTurnJson.EncodeTextTurn(
            Text(interrupt: true, retention: TurnRetention.Chat)));
        Assert.DoesNotContain("interrupt", json);
        Assert.Contains("\"retention\":\"chat\"", json);
        Assert.DoesNotContain("tools", json);
    }

    [Fact]
    public void ImageText_OmitsEmptyText()
    {
        var request = new ChatTurnRequest
        {
            RequestId = RequestId,
            Slot = 2,
            Input = new ImageTextChatInput(Jpeg(), Text: null),
            Output = SpeechOutput.None,
        };
        string json = Encoding.UTF8.GetString(ChatTurnJson.EncodeRequestPart(request));
        Assert.Equal(
            "{\"request_id\":\"2f0e6a4e-9c9e-4b0a-9d4e-1a2b3c4d5e6f\",\"slot\":2,\"input\":{\"type\":\"image_text\"},\"output\":{\"speech\":\"none\"}}",
            json);
        Assert.DoesNotContain("\"text\"", json);
    }

    [Fact]
    public void Encoding_IsDeterministic_SameInputSameBytes()
    {
        byte[] a = ChatTurnJson.EncodeTextTurn(Text(retention: TurnRetention.None));
        byte[] b = ChatTurnJson.EncodeTextTurn(Text(retention: TurnRetention.None));
        Assert.Equal(a, b);
    }

    [Fact]
    public void WhitespaceOnlyTextTurn_ThrowsInvalidInput()
    {
        var request = new ChatTurnRequest
        {
            RequestId = RequestId,
            Slot = 1,
            Input = new TextChatInput(" \t "),
            Output = SpeechOutput.Device,
        };
        var ex = Assert.Throws<Code27ApiException>(() => ChatTurnJson.EncodeTextTurn(request));
        Assert.Equal("INVALID_INPUT", ex.DeviceErrorCode);
    }

    [Fact]
    public void TextTurn_TrimsOuterWhitespace()
    {
        var request = new ChatTurnRequest
        {
            RequestId = RequestId,
            Slot = 1,
            Input = new TextChatInput("  hi  "),
            Output = SpeechOutput.Device,
        };
        string json = Encoding.UTF8.GetString(ChatTurnJson.EncodeTextTurn(request));
        Assert.Contains("\"text\":\"hi\"", json);
    }

    [Fact]
    public void ImageText_WhitespaceOnly_OmitsTextField()
    {
        var request = new ChatTurnRequest
        {
            RequestId = RequestId,
            Slot = 2,
            Input = new ImageTextChatInput(Jpeg(), "   "),
            Output = SpeechOutput.None,
        };
        string json = Encoding.UTF8.GetString(ChatTurnJson.EncodeRequestPart(request));
        Assert.DoesNotContain("\"text\"", json);
    }

    [Fact]
    public void ImageText_TrimsTextField()
    {
        var request = new ChatTurnRequest
        {
            RequestId = RequestId,
            Slot = 2,
            Input = new ImageTextChatInput(Jpeg(), " look "),
            Output = SpeechOutput.None,
        };
        string json = Encoding.UTF8.GetString(ChatTurnJson.EncodeRequestPart(request));
        Assert.Contains("\"text\":\"look\"", json);
    }

    internal static byte[] Jpeg() => new byte[] { 0xFF, 0xD8, 0xFF, 0xE0, 0x00, 0x10 };

    internal static byte[] Png() => new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0x00 };
}
