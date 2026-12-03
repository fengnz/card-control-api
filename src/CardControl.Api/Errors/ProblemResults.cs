using System.Diagnostics;

namespace CardControl.Api.Errors;

/// <summary>
/// Builds every error response the API returns: an RFC 9457 Problem Details object with a
/// machine-readable <c>code</c> and a <c>traceId</c> (design §2). Handlers, the exception handlers and the
/// authentication events share this one helper, so every error has the same shape.
/// </summary>
public static class ProblemResults
{
    /// <summary>
    /// Identifies the request: in the error response and in every security event, so the two can be matched.
    /// </summary>
    public static string TraceId(HttpContext context) => Activity.Current?.Id ?? context.TraceIdentifier;

    public static IResult Create(HttpContext context, int statusCode, string code, string title, string? detail = null) =>
        Results.Problem(
            title: title,
            detail: detail,
            statusCode: statusCode,
            extensions: new Dictionary<string, object?>
            {
                ["code"] = code,
                ["traceId"] = TraceId(context),
            });
}
