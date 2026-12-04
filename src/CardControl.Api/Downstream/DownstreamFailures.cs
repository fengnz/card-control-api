using System.Text.Json;
using CardControl.Api.Errors;

namespace CardControl.Api.Downstream;

/// <summary>
/// The errors a downstream call turns into, with fixed text: nothing from the downstream response is passed on
/// (design §5). The tokenisation API is the one service that receives a PAN, so an error body that echoed it must
/// never reach a partner or a log.
/// </summary>
public static class DownstreamFailures
{
    /// <summary>The most of a downstream response body that is read, for its <c>code</c> or its content.</summary>
    public const int MaxBodyBytes = 64 * 1024;

    /// <summary>502: the answer isn't one this API knows, or it can't be read.</summary>
    public static ApiException Unexpected() =>
        new(StatusCodes.Status502BadGateway, ErrorCodes.DownstreamError, "A downstream service returned an unexpected response");

    /// <summary>503: the service said so, or couldn't be reached.</summary>
    public static ApiException Unavailable() =>
        new(StatusCodes.Status503ServiceUnavailable, ErrorCodes.DownstreamUnavailable, "A downstream service is unavailable");

    /// <summary>
    /// 504: no answer in time. For a lock or unlock the card may have been changed, and the detail says that
    /// repeating the request is safe: it either succeeds or is a 409 (design §2, D8).
    /// </summary>
    public static ApiException Timeout(bool outcomeUnknown) =>
        new(
            StatusCodes.Status504GatewayTimeout,
            ErrorCodes.DownstreamTimeout,
            "A downstream service didn't respond in time",
            outcomeUnknown
                ? "The outcome is unknown: the card may or may not have been changed. Repeating the request is safe, because it either succeeds or returns 409."
                : null);

    /// <summary>Reads at most <see cref="MaxBodyBytes"/>. <c>null</c> when the body is longer than that.</summary>
    public static async Task<byte[]?> ReadBodyAsync(HttpContent content, CancellationToken cancellationToken)
    {
        await using var stream = await content.ReadAsStreamAsync(cancellationToken);
        using var body = new MemoryStream();
        var chunk = new byte[4096];
        int read;
        while ((read = await stream.ReadAsync(chunk, cancellationToken)) > 0)
        {
            if (body.Length + read > MaxBodyBytes)
                return null;
            body.Write(chunk, 0, read);
        }

        return body.ToArray();
    }

    /// <summary>Only a JSON body is read: <c>application/json</c> or a <c>+json</c> type such as problem+json.</summary>
    public static bool IsJson(HttpContent content) =>
        content.Headers.ContentType?.MediaType is { } type
        && (type.Equals("application/json", StringComparison.OrdinalIgnoreCase)
            || type.EndsWith("+json", StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// The machine-readable <c>code</c> of an error body, or <c>null</c> when there is none. Nothing else in the
    /// body is read or kept.
    /// </summary>
    public static string? ErrorCode(byte[] body)
    {
        try
        {
            return JsonSerializer.Deserialize<ErrorBody>(body, JsonSerializerOptions.Web)?.Code;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private sealed record ErrorBody(string? Code);
}
