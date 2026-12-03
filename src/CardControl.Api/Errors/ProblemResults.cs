using System.Diagnostics;

namespace CardControl.Api.Errors;

/// <summary>
/// Builds every error response the API returns: an RFC 9457 Problem Details object with a
/// machine-readable <c>code</c> and a <c>traceId</c> (design §2). Handlers and the authentication events
/// share this one helper, so every error has the same shape.
/// </summary>
public static class ProblemResults
{
    public static IResult Create(HttpContext context, int statusCode, string code, string title) =>
        Results.Problem(
            title: title,
            statusCode: statusCode,
            extensions: new Dictionary<string, object?>
            {
                ["code"] = code,
                ["traceId"] = Activity.Current?.Id ?? context.TraceIdentifier,
            });
}
