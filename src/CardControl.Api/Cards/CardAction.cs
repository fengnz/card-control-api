namespace CardControl.Api.Cards;

public enum CardAction
{
    Lock,
    Unlock,
}

/// <summary>What the partner is told after a successful lock or unlock (design §2).</summary>
/// <remarks>The card token and the cardholder name are deliberately not returned: the token is an internal identifier.</remarks>
public sealed record CardSummary(string Status, string MaskedPan, DateTimeOffset UpdatedAt);
