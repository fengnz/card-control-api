using System.Net;
using CardControl.Api.Errors;

namespace CardControl.Api.Downstream;

/// <summary>
/// One call to a downstream service, described for <see cref="DownstreamCaller"/>: which call it is (for the log),
/// how long an attempt may take, whether it is safe to repeat, and which error answers this API knows the meaning of.
/// </summary>
/// <param name="Service">Which service, for the log: <c>tokenisation</c> or <c>card platform</c>.</param>
/// <param name="Operation">Which call, for the log: <c>tokenise</c>, <c>get card</c>, <c>lock card</c>.</param>
/// <param name="AttemptTimeout">How long one attempt may take.</param>
/// <param name="Idempotent">
/// True when repeating the call is harmless, so it may be retried once. A lock or unlock is never retried: the
/// API can't tell whether a timed-out attempt was applied, and every attempt adds an audit entry (design D8).
/// </param>
/// <param name="Send">
/// Sends the request and returns as soon as the headers are in (<c>ResponseHeadersRead</c>), so that the body is read
/// here, with a limit. It builds a new request each time it is called, because a request can't be sent twice.
/// </param>
/// <param name="RecognisedCodes">
/// The error codes this service is known to send. Any other code is treated as absent and logged as
/// <c>Unrecognised</c>, never as it was sent: an error body can echo what it was given.
/// </param>
/// <param name="Recognise">
/// Maps an error answer that isn't a 503 to the error to throw, or <c>null</c> when the answer isn't one this
/// API knows (it becomes a 502). <c>code</c> is a recognised code or <c>null</c>.
/// </param>
/// <param name="OutcomeUnknownOnTimeout">
/// True for a call that changes something, so that a 504 says the change may or may not have been made.
/// </param>
public sealed record DownstreamCall(
    string Service,
    string Operation,
    TimeSpan AttemptTimeout,
    bool Idempotent,
    Func<CancellationToken, Task<HttpResponseMessage>> Send,
    IReadOnlySet<string> RecognisedCodes,
    Func<HttpStatusCode, string?, ApiException?> Recognise,
    bool OutcomeUnknownOnTimeout = false);
