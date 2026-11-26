using System.Text;
using Codie.Code27.Models;
using Xunit;

namespace Codie.Code27.Tests;

public class MultipartChatTurnBodyTests
{
    private static readonly Guid RequestId = Guid.Parse("2f0e6a4e-9c9e-4b0a-9d4e-1a2b3c4d5e6f");

    private static ChatTurnRequest ImageTurn(byte[] image, string? text = "look")
        => new()
        {
            RequestId = RequestId,
            Slot = 1,
            Input = new ImageTextChatInput(image, text),
            Output = SpeechOutput.Device,
        };

    [Fact]
    public void Body_HasRequestAndImageParts_WithCrlfSeparators()
    {
        var image = ChatTurnJsonTests.Jpeg();
        var (body, contentType) = MultipartChatTurnBody.Build(ImageTurn(image), boundary: "BOUNDARY");

        Assert.Equal("multipart/form-data; boundary=BOUNDARY", contentType);
        string text = Encoding.UTF8.GetString(body);

        // Media_session.py shape: --B\r\n headers \r\n\r\n payload \r\n--B\r\n ... \r\n--B--\r\n
        Assert.StartsWith("--BOUNDARY\r\n", text);
        Assert.Contains("Content-Disposition: form-data; name=\"request\"\r\nContent-Type: application/json\r\n\r\n", text);
        Assert.Contains("Content-Disposition: form-data; name=\"image\"; filename=\"screen.jpg\"\r\nContent-Type: image/jpeg\r\n\r\n", text);
        Assert.EndsWith("\r\n--BOUNDARY--\r\n", text);
    }

    [Fact]
    public void Body_IsExactByteShape_AroundJsonPart()
    {
        var image = ChatTurnJsonTests.Jpeg(); // FF D8 FF E0 00 10
        var (body, _) = MultipartChatTurnBody.Build(ImageTurn(image, text: "hi"), boundary: "B");

        string expectedJson = "{\"request_id\":\"2f0e6a4e-9c9e-4b0a-9d4e-1a2b3c4d5e6f\",\"slot\":1,\"input\":{\"type\":\"image_text\",\"text\":\"hi\"},\"output\":{\"speech\":\"device\"}}";
        byte[] expectedBytes = Concat(
            Encoding.ASCII.GetBytes("--B\r\nContent-Disposition: form-data; name=\"request\"\r\nContent-Type: application/json\r\n\r\n"),
            Encoding.UTF8.GetBytes(expectedJson),
            Encoding.ASCII.GetBytes("\r\n--B\r\nContent-Disposition: form-data; name=\"image\"; filename=\"screen.jpg\"\r\nContent-Type: image/jpeg\r\n\r\n"),
            image,
            Encoding.ASCII.GetBytes("\r\n--B--\r\n"));

        Assert.Equal(expectedBytes, body);
    }

    [Fact]
    public void Png_UsesPngFileNameAndContentType()
    {
        var (body, _) = MultipartChatTurnBody.Build(ImageTurn(ChatTurnJsonTests.Png()), boundary: "B");
        string text = Encoding.UTF8.GetString(body);
        Assert.Contains("filename=\"screen.png\"\r\nContent-Type: image/png", text);
    }

    [Fact]
    public void Body_IsByteIdentical_OnRebuild_WithSameBoundary()
    {
        var turn = ImageTurn(ChatTurnJsonTests.Jpeg());
        var (a, _) = MultipartChatTurnBody.Build(turn, boundary: "SAME");
        var (b, _) = MultipartChatTurnBody.Build(turn, boundary: "SAME");
        Assert.Equal(a, b);
    }

    [Fact]
    public void Build_WithoutBoundary_IsDeterministic_BoundToRequestId()
    {
        // BringUp's probe prints a body hash that must match what SubmitChatTurnAsync sends;
        // any rebuild (probe report, retry, process restart) must reproduce the same bytes.
        var turn = ImageTurn(ChatTurnJsonTests.Jpeg());
        var (a, contentTypeA) = MultipartChatTurnBody.Build(turn);
        var (b, contentTypeB) = MultipartChatTurnBody.Build(turn);

        Assert.Equal(a, b);
        Assert.Equal(contentTypeA, contentTypeB);
        Assert.Contains(RequestId.ToString("N"), contentTypeA);
    }

    private static byte[] Concat(params byte[][] parts)
    {
        int len = 0;
        foreach (var p in parts)
        {
            len += p.Length;
        }

        byte[] result = new byte[len];
        int offset = 0;
        foreach (var p in parts)
        {
            p.CopyTo(result, offset);
            offset += p.Length;
        }

        return result;
    }
}
