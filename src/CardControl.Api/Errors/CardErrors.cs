namespace CardControl.Api.Errors;

public static class CardErrors
{
    /// <summary>
    /// The one answer for an unknown card, another corporate's card and a card with no corporate, with fixed text
    /// and no detail, so the three can't be told apart. Otherwise the API could be used to find out which card
    /// numbers belong to the bank (design D3).
    /// </summary>
    public static ApiException NotFound() =>
        new(StatusCodes.Status404NotFound, ErrorCodes.CardNotFound, "Card not found", isRejection: true);

    /// <summary>
    /// The one answer for a decrypted value that isn't a card number, whether this API's format check or the
    /// tokenisation API's Luhn check says so. Fixed text and no detail: nothing about the value, not even its
    /// length, and the two checks can't be told apart.
    /// </summary>
    public static ApiException InvalidPan() =>
        new(StatusCodes.Status400BadRequest, ErrorCodes.InvalidPan, "The card number isn't valid", isRejection: true);
}
