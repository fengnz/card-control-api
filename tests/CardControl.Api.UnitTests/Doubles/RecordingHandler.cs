using System.Net;

namespace CardControl.Api.UnitTests;

/// <summary>
/// A stand-in for the network under an <see cref="HttpClient"/>: it records what was sent and answers with
/// <see cref="Respond"/>. No socket is opened. Unit tests use it to see the request a client builds.
/// </summary>
internal sealed class RecordingHandler : HttpMessageHandler
{
    internal sealed record Seen(HttpMethod Method, Uri Uri, string? Body);

    /// <summary>The last request. Its body is read when it arrives, because the client disposes the request after sending.</summary>
    public Seen? Last { get; private set; }

    public Func<HttpResponseMessage> Respond { get; set; } = () => new HttpResponseMessage(HttpStatusCode.OK);

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var body = request.Content is null ? null : await request.Content.ReadAsStringAsync(cancellationToken);
        Last = new Seen(request.Method, request.RequestUri!, body);
        return Respond();
    }
}

/// <summary>
/// An answer whose content records whether anything has read it. A client that asked for the response headers only
/// leaves it unread until the caller reads it; one that asked for the whole response has it buffered before it returns.
/// </summary>
internal sealed class TrackingContent : HttpContent
{
    public bool WasRead { get; private set; }

    protected override Task SerializeToStreamAsync(Stream stream, TransportContext? context)
    {
        WasRead = true;
        return stream.WriteAsync("{}"u8.ToArray()).AsTask();
    }

    protected override bool TryComputeLength(out long length)
    {
        length = 2;
        return true;
    }
}
