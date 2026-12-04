using System.Net;
using CardControl.Api.Errors;

namespace CardControl.Api.Downstream;

/// <summary>The bank's tokenisation API: exchanges a PAN for a card token. The only service that sees a PAN.</summary>
public sealed class TokenisationClient(HttpClient http)
{
    /// <summary>The tokenisation API's own error code for a number it refuses: not 12–19 digits, or fails the Luhn check.</summary>
    private const string InvalidPanCode = "InvalidPan";

    /// <summary>
    /// Exchanges the PAN for a card token. A number the tokeniser refuses (400 <c>InvalidPan</c>, which is where the
    /// Luhn check lives) is this API's own <see cref="CardErrors.InvalidPan"/>. Any other failure is the stopgap 502
    /// until step 7.
    /// </summary>
    public async Task<string> TokeniseAsync(string pan, CancellationToken cancellationToken)
    {
        // Relative path, no leading '/': the base address ends with '/' (design §6).
        var response = await DownstreamErrors.ReadAsync<TokeniseResponse>(
            () => http.PostAsJsonAsync("tokens", new TokeniseRequest(pan), cancellationToken),
            cancellationToken,
            onFailure: async (failure, ct) =>
                failure.StatusCode == HttpStatusCode.BadRequest && await DownstreamErrors.ErrorCodeAsync(failure, ct) == InvalidPanCode
                    ? CardErrors.InvalidPan()
                    : null);

        return string.IsNullOrWhiteSpace(response.CardToken) ? throw DownstreamErrors.Unexpected() : response.CardToken;
    }

    private sealed record TokeniseRequest(string Pan);

    private sealed record TokeniseResponse(string? CardToken);
}
