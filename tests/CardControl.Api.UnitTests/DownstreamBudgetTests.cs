using CardControl.Api.Downstream;

namespace CardControl.Api.UnitTests;

/// <summary>
/// The time all downstream calls of a request share (design §5, DS-08). It has to tell a budget that ran out, which is
/// a 504, from a partner who went away, which isn't.
/// </summary>
public class DownstreamBudgetTests
{
    private static async Task WaitUntilDoneAsync(DownstreamBudget budget)
    {
        try
        {
            await Task.Delay(TimeSpan.FromSeconds(10), budget.Token);
        }
        catch (OperationCanceledException)
        {
            // This is the point of the wait.
        }
    }

    [Fact]
    [Trait("AC", "DS-08")]
    public void Token_BudgetNotYetUsedUp_IsNotCancelled()
    {
        using var budget = new DownstreamBudget(CancellationToken.None, TimeSpan.FromMinutes(1));

        Assert.False(budget.Token.IsCancellationRequested);
        Assert.False(budget.Expired);
        Assert.False(budget.CallerLeft);
    }

    [Fact]
    [Trait("AC", "DS-08")]
    public async Task Expired_BudgetRunsOut_IsTrueAndTheCallerHasNotLeft()
    {
        using var budget = new DownstreamBudget(CancellationToken.None, TimeSpan.FromMilliseconds(30));

        await WaitUntilDoneAsync(budget);

        Assert.True(budget.Token.IsCancellationRequested);
        Assert.True(budget.Expired);
        Assert.False(budget.CallerLeft);
    }

    [Fact]
    [Trait("AC", "DS-08")]
    public async Task CallerLeft_CallerCancels_IsTrueAndTheBudgetHasNotExpired()
    {
        using var caller = new CancellationTokenSource();
        using var budget = new DownstreamBudget(caller.Token, TimeSpan.FromMinutes(1));

        await caller.CancelAsync();

        Assert.True(budget.Token.IsCancellationRequested);
        Assert.True(budget.CallerLeft);
        Assert.False(budget.Expired);
    }

    [Fact]
    [Trait("AC", "DS-08")]
    public async Task Expired_CallerLeftAndTheTimeRanOutToo_IsFalse()
    {
        // A partner who is gone isn't owed a 504, whichever happened first.
        using var caller = new CancellationTokenSource();
        using var budget = new DownstreamBudget(caller.Token, TimeSpan.FromMilliseconds(30));

        await caller.CancelAsync();
        await Task.Delay(100);

        Assert.True(budget.CallerLeft);
        Assert.False(budget.Expired);
    }
}
