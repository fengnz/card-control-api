using CardControl.Api.Errors;

namespace CardControl.Api.Cards;

/// <summary>
/// Logs a request this API refused itself (design §4.4). The card platform keeps the audit trail of every lock and
/// unlock it receives, but a request refused here never reaches it, so without this there would be no record at all.
/// </summary>
/// <remarks>
/// Logged: the partner, the reason (the error code and, for validation, the rule), the corporate and the initiating
/// user, and the trace ID that is also in the error response. The corporate and the user are logged only once they
/// have passed validation (no control characters, bounded length), so a caller can't forge a log line with them.
/// Never logged: the PAN, the JWE, the token, or any value that failed validation.
/// </remarks>
public sealed class SecurityEvents(ILogger<SecurityEvents> logger)
{
    public static readonly EventId RequestRejected = new(1001, nameof(RequestRejected));

    /// <param name="input">What the partner sent, or <c>null</c> when validation itself failed.</param>
    public void Rejected(HttpContext context, string partner, ApiException reason, CardActionInput? input) =>
        logger.LogWarning(
            RequestRejected,
            "Request rejected: {Reason}{Rule} for partner {Partner}, corporate {CorporateId}, initiating user {InitiatingUser}, trace ID {TraceId}",
            reason.Code,
            reason.Detail is null ? "" : $" ({reason.Detail})",
            partner,
            input?.CorporateId ?? "-",
            input?.InitiatingUser ?? "-",
            ProblemResults.TraceId(context));
}
