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
}
