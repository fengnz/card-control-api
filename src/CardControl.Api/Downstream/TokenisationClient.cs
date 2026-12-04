using System.Net;
using CardControl.Api.Errors;
using Microsoft.Extensions.Options;

namespace CardControl.Api.Downstream;

/// <summary>The bank's tokenisation API: exchanges a PAN for a card token. The only service that sees a PAN.</summary>
public sealed class TokenisationClient(HttpClient http, IDownstreamCaller caller, IOptions<TokenisationSettings> settings)
    : ITokenisationClient
{
    /// <summary>The tokenisation API's own error code for a number it refuses: not 12–19 digits, or fails the Luhn check.</summary>
    private const string InvalidPanCode = "InvalidPan";

    private static readonly IReadOnlySet<string> RecognisedCodes = new HashSet<string> { InvalidPanCode };

    /// <inheritdoc />
    /// <remarks>
    /// A number the tokeniser refuses (400 <c>InvalidPan</c>, which is where the Luhn check lives) is this API's own
    /// <see cref="CardErrors.InvalidPan"/>.
    /// </remarks>
    public async Task<string> TokeniseAsync(string pan, DownstreamBudget budget)
    {
        var call = new DownstreamCall(
            Service: "tokenisation",
            Operation: "tokenise",
            AttemptTimeout: settings.Value.Timeout,
            Idempotent: true,
            Send: cancellationToken => SendAsync(pan, cancellationToken),
            RecognisedCodes: RecognisedCodes,
            Recognise: (status, code) =>
                status == HttpStatusCode.BadRequest && code == InvalidPanCode ? CardErrors.InvalidPan() : null);

        var response = await caller.SendAsync<TokeniseResponse>(call, budget, r => !string.IsNullOrWhiteSpace(r.CardToken));
        return response.CardToken!;
    }

    private async Task<HttpResponseMessage> SendAsync(string pan, CancellationToken cancellationToken)
    {
        // Relative path, no leading '/': the base address ends with '/' (design §6).
        using var request = new HttpRequestMessage(HttpMethod.Post, "tokens") { Content = JsonContent.Create(new TokeniseRequest(pan)) };
        return await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
    }

    private sealed record TokeniseRequest(string Pan);

    /// <summary>The tokeniser's answer. Public so a test can name the closed generic call to <see cref="IDownstreamCaller"/>.</summary>
    public sealed record TokeniseResponse(string? CardToken);
}
