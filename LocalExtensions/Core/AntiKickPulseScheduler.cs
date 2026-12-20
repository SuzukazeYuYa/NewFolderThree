namespace DeepDungeon.Fsd.Core;

/// <summary>客戶端三個無操作計時器的快照（秒），任一為非有限值即視為不可用。</summary>
public readonly record struct AntiKickInputTimers(float Afk, float Content, float Input)
{
    public bool Valid => float.IsFinite(Afk) && float.IsFinite(Content) && float.IsFinite(Input) &&
        Afk >= 0 && Content >= 0 && Input >= 0;
    public float Maximum => Math.Max(Afk, Math.Max(Content, Input));
    public bool ObservedResetSince(AntiKickInputTimers before) => Valid && before.Valid &&
        before.Maximum >= AntiKickPulseScheduler.IdleSeconds &&
        (before.Afk < AntiKickPulseScheduler.IdleSeconds || Afk < before.Afk) &&
        (before.Content < AntiKickPulseScheduler.IdleSeconds || Content < before.Content) &&
        (before.Input < AntiKickPulseScheduler.IdleSeconds || Input < before.Input);
}

public enum AntiKickPulseCommand { None, Press, Release }

/// <summary>
/// 由幀驅動的短促按鍵脈衝，與角色移動、戰鬥無關。
/// 只有當客戶端自身的無操作計時器超過門檻時才按一次，按鍵在跨幀期間保持按下，
/// 因為同幀的按下/抬起可能被遊戲漏掉。
/// </summary>
public sealed class AntiKickPulseScheduler
{
    public const float IdleSeconds = 60;
    public const long PulseMilliseconds = 200;
    public const long RepeatMilliseconds = 60_000;
    private long _lastTick, _releaseAt, _nextAttempt;
    public bool Holding { get; private set; }

    public AntiKickPulseCommand Update(long now, bool eligible, AntiKickInputTimers timers, bool modifierHeld)
    {
        bool backwards = now < _lastTick;
        _lastTick = now;
        if (Holding && (!eligible || backwards || now >= _releaseAt))
        {
            Holding = false;
            if (!eligible || backwards) _nextAttempt = 0;
            return AntiKickPulseCommand.Release;
        }
        if (!eligible || backwards)
        {
            _nextAttempt = 0;
            return AntiKickPulseCommand.None;
        }
        if (Holding || modifierHeld || !timers.Valid || timers.Maximum < IdleSeconds || now < _nextAttempt)
            return AntiKickPulseCommand.None;
        Holding = true;
        _releaseAt = now + PulseMilliseconds;
        _nextAttempt = now + RepeatMilliseconds;
        return AntiKickPulseCommand.Press;
    }

    // 送出失敗時保留重試退避；主機端仍會釋放可能已被送達的按鍵。
    public void CancelPulse() => Holding = false;
    public void Reset() { Holding = false; _lastTick = _releaseAt = _nextAttempt = 0; }
}
