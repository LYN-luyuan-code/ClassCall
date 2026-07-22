namespace ClassCall.ClassroomPlugin.Services;

/// <summary>
/// 单条 TCP 会话的连续失败预算。调用方应先发出本次错误回执，再根据
/// <see cref="RecordFailure"/> 的返回值决定是否继续读取该连接。
/// </summary>
public sealed class ConnectionFailureBudget(int maximumFailures = 5)
{
    private readonly int _maximumFailures = maximumFailures > 0
        ? maximumFailures
        : throw new ArgumentOutOfRangeException(nameof(maximumFailures));

    public int ConsecutiveFailures { get; private set; }

    public bool CanContinue => ConsecutiveFailures < _maximumFailures;

    public bool RecordFailure()
    {
        if (ConsecutiveFailures < _maximumFailures)
        {
            ConsecutiveFailures++;
        }

        return CanContinue;
    }

    public void RecordSuccess() => ConsecutiveFailures = 0;
}
