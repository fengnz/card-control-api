using CardControl.Api.Errors;

namespace CardControl.Api.Downstream;

/// <summary>The bank's tokenisation API: exchanges a PAN for a card token. The only service that sees a PAN.</summary>
public sealed class TokenisationClient(HttpClient http)
{
    public async Task<string> TokeniseAsync(string pan, CancellationToken cancellationToken)
    {
        // Relative path, no leading '/': the base address ends with '/' (design §6).
        var response = await DownstreamErrors.ReadAsync<TokeniseResponse>(
            () => http.PostAsJsonAsync("tokens", new TokeniseRequest(pan), cancellationToken),
            cancellationToken);

        return string.IsNullOrWhiteSpace(response.CardToken) ? throw DownstreamErrors.Unexpected() : response.CardToken;
    }

    private sealed record TokeniseRequest(string Pan);

    private sealed record TokeniseResponse(string? CardToken);
}
