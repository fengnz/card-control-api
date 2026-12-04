using System.Text.Json;
using CardControl.Api.Errors;

namespace CardControl.Api.Downstream;

internal static class DownstreamErrors
{
    /// <summary>
    /// Step 4 stopgap: every downstream failure is the same 502 and nothing from the downstream response is
    /// passed on or logged (the tokenisation API is the one service that receives the PAN). Step 7 maps the
    /// statuses in design §5, and adds timeouts and retries.
    /// </summary>
    public static ApiException Unexpected() =>
        new(StatusCodes.Status502BadGateway, ErrorCodes.DownstreamError, "A downstream service returned an unexpected response");

    /// <summary>
    /// Sends the request and reads a JSON body, turning every downstream failure into <see cref="Unexpected"/>,
    /// except the ones the caller knows the meaning of: <paramref name="onFailure"/> is given an unsuccessful response
    /// and returns the error to throw for it, or <c>null</c> when it doesn't recognise the response.
    /// </summary>
    public static async Task<T> ReadAsync<T>(
        Func<Task<HttpResponseMessage>> send,
        CancellationToken cancellationToken,
        Func<HttpResponseMessage, CancellationToken, Task<ApiException?>>? onFailure = null)
        where T : class
    {
        try
        {
            using var response = await send();
            if (!response.IsSuccessStatusCode)
            {
                if (onFailure is not null && await onFailure(response, cancellationToken) is { } known)
                    throw known;
                throw Unexpected();
            }

            return await response.Content.ReadFromJsonAsync<T>(cancellationToken) ?? throw Unexpected();
        }
        catch (Exception ex) when (ex is HttpRequestException or JsonException or NotSupportedException)
        {
            throw Unexpected();
        }
    }

    /// <summary>
    /// The machine-readable <c>code</c> of a downstream error body, or <c>null</c> when it has none. Nothing else in
    /// the body is read or kept: a downstream error can echo what it was sent, and the tokenisation API is sent a
    /// PAN. The caller compares the code with the ones it knows and never logs or returns it (design §5).
    /// </summary>
    public static async Task<string?> ErrorCodeAsync(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        var body = await response.Content.ReadFromJsonAsync<ErrorBody>(cancellationToken);
        return body?.Code;
    }

    private sealed record ErrorBody(string? Code);
}
