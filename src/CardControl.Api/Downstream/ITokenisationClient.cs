using CardControl.Api.Cards;

namespace CardControl.Api.Downstream;

/// <summary>The bank's tokenisation API: exchanges a PAN for a card token. The only service that sees a PAN.</summary>
public interface ITokenisationClient
{
    /// <summary>
    /// Exchanges the PAN for a card token. The same PAN always gets the same token, so the call is safe to repeat and
    /// is retried once (design §5). A number the tokeniser refuses is <see cref="Errors.CardErrors.InvalidPan"/>.
    /// </summary>
    Task<string> TokeniseAsync(Pan pan, DownstreamBudget budget);
}
