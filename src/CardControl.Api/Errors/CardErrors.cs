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
    /// The same answer as <see cref="NotFound"/> for the card platform saying the card doesn't exist when the change
    /// is sent, after the read said it did (the card was removed in between, design §4.7). Not a rejection: the
    /// platform records the attempt in its audit trail, so it isn't a security event of this API (design §4.4).
    /// </summary>
    public static ApiException NotFoundWhenChanging() =>
        new(StatusCodes.Status404NotFound, ErrorCodes.CardNotFound, "Card not found");

    /// <summary>Lock requested on a card that is locked. The card platform decided this and recorded the attempt.</summary>
    public static ApiException AlreadyLocked() =>
        new(StatusCodes.Status409Conflict, ErrorCodes.CardAlreadyLocked, "The card is already locked");

    /// <summary>Unlock requested on a card that isn't locked. The card platform decided this and recorded the attempt.</summary>
    public static ApiException NotLocked() =>
        new(StatusCodes.Status409Conflict, ErrorCodes.CardNotLocked, "The card isn't locked");

    /// <summary>Any change to a cancelled card. The card platform decided this and recorded the attempt.</summary>
    public static ApiException Cancelled() =>
        new(StatusCodes.Status422UnprocessableEntity, ErrorCodes.CardCancelled, "The card is cancelled");

    /// <summary>
    /// The card platform refused the request as malformed. This API validates everything it sends first, so that is
    /// a bug here and not the partner's mistake: a 500 that says nothing about the cause (the log has the status
    /// and code). The text is the one the handler for unexpected exceptions gives.
    /// </summary>
    public static ApiException Internal() =>
        new(StatusCodes.Status500InternalServerError, ErrorCodes.InternalError, "Internal error");

    /// <summary>
    /// The one answer for a decrypted value that isn't a card number, whether this API's format check or the
    /// tokenisation API's Luhn check says so. Fixed text and no detail: nothing about the value, not even its
    /// length, and the two checks can't be told apart.
    /// </summary>
    public static ApiException InvalidPan() =>
        new(StatusCodes.Status400BadRequest, ErrorCodes.InvalidPan, "The card number isn't valid", isRejection: true);
}
