using System.Text;
using Codie.Code27.Http;

namespace Codie.Code27.Models;

/// <summary>
/// Multipart body for image_text chat turns (Q2 contract):
///   part `request` (application/json) + part `image` (binary).
/// Byte shape follows media_session.py exactly (CRLF separators, trailing CRLF after the
/// closing boundary); image part naming follows chat-turns.mjs (screen.jpg / screen.png).
/// The boundary is derived from request_id: any rebuild (retry, bring-up probe report)
/// produces byte-identical bodies — F13 idempotent retry across process boundaries.
/// </summary>
public static class MultipartChatTurnBody
{
    public static (byte[] Body, string ContentType) Build(ChatTurnRequest request, string? boundary = null)
    {
        request.Validate();
        if (request.Input is not ImageTextChatInput image)
        {
            throw new ArgumentException("multipart body requires an image_text input", nameof(request));
        }

        // request_id is unique per turn; hex format is boundary-safe (RFC 7578 token).
        boundary ??= "codie-turn-" + request.RequestId.ToString("N");
        bool png = ChatTurnRequest.IsPng(image.Image);
        string fileName = png ? "screen.png" : "screen.jpg";
        string imageType = png ? "image/png" : "image/jpeg";

        byte[] requestJson = ChatTurnJson.EncodeRequestPart(request);
        byte[] head = Encoding.ASCII.GetBytes(
            "--" + boundary + "\r\n" +
            "Content-Disposition: form-data; name=\"request\"\r\n" +
            "Content-Type: application/json\r\n" +
            "\r\n");
        byte[] middle = Encoding.ASCII.GetBytes(
            "\r\n--" + boundary + "\r\n" +
            "Content-Disposition: form-data; name=\"image\"; filename=\"" + fileName + "\"\r\n" +
            "Content-Type: " + imageType + "\r\n" +
            "\r\n");
        byte[] tail = Encoding.ASCII.GetBytes("\r\n--" + boundary + "--\r\n");

        byte[] body = new byte[head.Length + requestJson.Length + middle.Length + image.Image.Length + tail.Length];
        int offset = 0;
        head.CopyTo(body, offset);
        offset += head.Length;
        requestJson.CopyTo(body, offset);
        offset += requestJson.Length;
        middle.CopyTo(body, offset);
        offset += middle.Length;
        image.Image.CopyTo(body, offset);
        offset += image.Image.Length;
        tail.CopyTo(body, offset);

        return (body, "multipart/form-data; boundary=" + boundary);
    }
}
