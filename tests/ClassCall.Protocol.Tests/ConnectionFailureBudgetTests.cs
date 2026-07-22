using ClassCall.ClassroomPlugin.Services;

namespace ClassCall.Protocol.Tests;

public sealed class ConnectionFailureBudgetTests
{
    [Fact]
    public void FifthConsecutiveFailure_ClosesSession()
    {
        var budget = new ConnectionFailureBudget();

        for (var attempt = 1; attempt < 5; attempt++)
        {
            Assert.True(budget.RecordFailure());
            Assert.Equal(attempt, budget.ConsecutiveFailures);
        }

        Assert.False(budget.RecordFailure());
        Assert.False(budget.CanContinue);
        Assert.Equal(5, budget.ConsecutiveFailures);
        Assert.False(budget.RecordFailure());
        Assert.Equal(5, budget.ConsecutiveFailures);
    }

    [Fact]
    public void SuccessfulAuthentication_ResetsConsecutiveFailures()
    {
        var budget = new ConnectionFailureBudget();
        Assert.True(budget.RecordFailure());
        Assert.True(budget.RecordFailure());

        budget.RecordSuccess();

        Assert.Equal(0, budget.ConsecutiveFailures);
        Assert.True(budget.CanContinue);
        for (var attempt = 1; attempt < 5; attempt++)
        {
            Assert.True(budget.RecordFailure());
        }
        Assert.False(budget.RecordFailure());
    }

    [Fact]
    public void InvalidMaximum_IsRejected()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new ConnectionFailureBudget(0));
    }
}
