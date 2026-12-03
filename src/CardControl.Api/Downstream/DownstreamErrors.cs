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
    /// except a 404 when the caller says what that means (<paramref name="onNotFound"/>).
    /// </summary>
    public static async Task<T> ReadAsync<T>(
        Func<Task<HttpResponseMessage>> send, CancellationToken cancellationToken, ApiException? onNotFound = null)
        where T : class
    {
        try
        {
            using var response = await send();
            if (response.StatusCode == System.Net.HttpStatusCode.NotFound && onNotFound is not null)
                throw onNotFound;
            if (!response.IsSuccessStatusCode)
                throw Unexpected();

            return await response.Content.ReadFromJsonAsync<T>(cancellationToken) ?? throw Unexpected();
        }
        catch (Exception ex) when (ex is HttpRequestException or JsonException or NotSupportedException)
        {
            throw Unexpected();
        }
    }
}
