using CardControl.Api.Errors;

namespace CardControl.Api.Cards;

/// <summary>
/// Records a request this API refused itself (design §4.4). The card platform audits every lock and unlock it
/// receives, but a request refused here never reaches it.
/// </summary>
public interface ISecurityEvents
{
    /// <param name="partner">The authenticated partner.</param>
    /// <param name="reason">Why the request was refused.</param>
    /// <param name="input">What the partner sent, or <c>null</c> when validation itself failed.</param>
    void Rejected(HttpContext context, string partner, ApiException reason, CardActionInput? input);
}
