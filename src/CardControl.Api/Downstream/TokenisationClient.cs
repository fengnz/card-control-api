using System.Net;
using System.Text.Json;
using System.Text.Json.Serialization;
using CardControl.Api.Cards;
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

    private static readonly JsonSerializerOptions RequestOptions = new(JsonSerializerDefaults.Web) { Converters = { new PanWriter() } };

    /// <inheritdoc />
    /// <remarks>
    /// A number the tokeniser refuses (400 <c>InvalidPan</c>, which is where the Luhn check lives) is this API's own
    /// <see cref="CardErrors.InvalidPan"/>. This is the one place in the API that takes the number out of its
    /// <see cref="Pan"/>: <see cref="PanWriter"/>, for the body of this request.
    /// </remarks>
    public async Task<string> TokeniseAsync(Pan pan, DownstreamBudget budget)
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

    private async Task<HttpResponseMessage> SendAsync(Pan pan, CancellationToken cancellationToken)
    {
        // Relative path, no leading '/': the base address ends with '/' (design §6).
        using var request = new HttpRequestMessage(HttpMethod.Post, "tokens") { Content = JsonContent.Create(new TokeniseRequest(pan), options: RequestOptions) };
        return await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
    }

    /// <summary>Holds the <see cref="Pan"/>, not its digits, so printing the request can't show them.</summary>
    private sealed record TokeniseRequest(Pan Pan);

    /// <summary>
    /// Writes the number into the request body. Private to this client and not an attribute on <see cref="Pan"/>, so
    /// that serialising a <see cref="Pan"/> anywhere else writes nothing.
    /// </summary>
    private sealed class PanWriter : JsonConverter<Pan>
    {
        public override Pan Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) =>
            throw new NotSupportedException();

        public override void Write(Utf8JsonWriter writer, Pan value, JsonSerializerOptions options) =>
            writer.WriteStringValue(value.Reveal());
    }

    /// <summary>The tokeniser's answer. Public so a test can name the closed generic call to <see cref="IDownstreamCaller"/>.</summary>
    public sealed record TokeniseResponse(string? CardToken);
}
