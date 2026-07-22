using ClassCall.ClassroomPlugin.Models;

namespace ClassCall.ClassroomPlugin.Services;

/// <summary>
/// 对四位配对码实施设备级全局限流。失败次数与锁定截止时间跟随插件设置持久化，
/// 因此更换来源 IP 或重启 ClassIsland 都不能绕过锁定。
/// </summary>
public sealed class PairingAttemptLimiter(ClassroomSettingsStore settingsStore)
{
    private const int MaximumFailures = 5;
    private static readonly TimeSpan FailureWindow = TimeSpan.FromMinutes(10);
    private static readonly TimeSpan LockDuration = TimeSpan.FromMinutes(15);
    private readonly object _gate = new();

    public bool TryBegin(out DateTimeOffset? lockedUntilUtc)
    {
        lock (_gate)
        {
            var state = settingsStore.GetSnapshot().PairingSecurity;
            var now = DateTimeOffset.UtcNow;
            if (state.LockedUntilUtc is { } lockedUntil && lockedUntil > now)
            {
                lockedUntilUtc = lockedUntil;
                return false;
            }

            if (state.LockedUntilUtc is not null || now - state.WindowStartedUtc > FailureWindow)
            {
                settingsStore.Update(settings => settings.PairingSecurity = new PairingSecurityState
                {
                    WindowStartedUtc = now
                });
            }

            lockedUntilUtc = null;
            return true;
        }
    }

    public DateTimeOffset? RecordFailure()
    {
        lock (_gate)
        {
            var now = DateTimeOffset.UtcNow;
            DateTimeOffset? lockedUntilUtc = null;
            settingsStore.Update(settings =>
            {
                var state = settings.PairingSecurity;
                if (state.LockedUntilUtc is { } existingLock && existingLock > now)
                {
                    lockedUntilUtc = existingLock;
                    return;
                }

                if (now - state.WindowStartedUtc > FailureWindow)
                {
                    state.WindowStartedUtc = now;
                    state.FailedAttempts = 0;
                    state.LockedUntilUtc = null;
                }

                state.FailedAttempts++;
                if (state.FailedAttempts >= MaximumFailures)
                {
                    state.FailedAttempts = MaximumFailures;
                    state.LockedUntilUtc = now.Add(LockDuration);
                    lockedUntilUtc = state.LockedUntilUtc;
                }
            });
            return lockedUntilUtc;
        }
    }

    public void RecordSuccess()
    {
        lock (_gate)
        {
            settingsStore.Update(settings => settings.PairingSecurity = new PairingSecurityState());
        }
    }
}
