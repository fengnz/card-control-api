namespace CardControl.Api.Downstream;

/// <summary>
/// Makes a downstream call under the rules of design §5: a timeout for each attempt, one budget for all the calls of
/// a partner request, one retry for a call that is safe to repeat, and every failure turned into an error with fixed
/// text.
/// </summary>
public interface IDownstreamCaller
{
    /// <summary>
    /// Returns the body of a successful answer, deserialised, once <paramref name="isComplete"/> accepts it. Any other
    /// outcome is an <see cref="Errors.ApiException"/> (503, 504, 502 or what <see cref="DownstreamCall.Recognise"/>
    /// returns). A partner who disconnects is an <see cref="OperationCanceledException"/>, not a timeout.
    /// </summary>
    Task<T> SendAsync<T>(DownstreamCall call, DownstreamBudget budget, Func<T, bool> isComplete)
        where T : class;
}
