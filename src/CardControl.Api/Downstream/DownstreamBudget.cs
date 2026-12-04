namespace CardControl.Api.Downstream;

/// <summary>
/// The time all downstream calls of one partner request share, retries included (design §5). It ends when the
/// budget runs out or when the partner goes away, and it says which of the two it was: a partner who left isn't
/// owed a 504, and a budget that ran out is one.
/// </summary>
public sealed class DownstreamBudget : IDisposable
{
    private readonly CancellationToken _callerToken;
    private readonly CancellationTokenSource _source;

    public DownstreamBudget(CancellationToken callerToken, TimeSpan duration)
    {
        _callerToken = callerToken;
        _source = CancellationTokenSource.CreateLinkedTokenSource(callerToken);
        _source.CancelAfter(duration);
    }

    /// <summary>Cancelled when the budget runs out or the caller goes away.</summary>
    public CancellationToken Token => _source.Token;

    /// <summary>The partner went away: the request was aborted.</summary>
    public bool CallerLeft => _callerToken.IsCancellationRequested;

    /// <summary>The time ran out while the partner was still waiting.</summary>
    public bool Expired => _source.IsCancellationRequested && !CallerLeft;

    public void Dispose() => _source.Dispose();
}
