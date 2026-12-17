namespace DeepDungeon.Fsd.Core;

/// <summary>Only a matching server action-effect receipt can confirm this watchdog's direct request.</summary>
public sealed class GcdTriggerConfirmation(FeatureTriggerCounters counters)
{
    private sealed record Pending(long At, ulong Actor, uint Action, ulong Target, ushort Sequence);
    private readonly object sync = new();
    private Pending? pending;
    public void Arm(long now, ulong actor, uint action, ulong target, ushort sequence)
    { lock (sync) pending = actor != 0 && action != 0 && target != 0 ? new(now, actor, action, target, sequence) : null; }
    public bool ArmAccepted(long now, bool accepted, bool queued, ushort before, ushort after,
        ulong actor, uint action, ulong target)
    {
        if (!accepted || queued || before == after) { Reset(); return false; }
        Arm(now, actor, action, target, after);
        return actor != 0 && action != 0 && target != 0;
    }
    public bool Observe(long now, ulong actor, uint action, uint sequence, ulong target, bool actionTypeMatches = true)
    {
        lock (sync)
        {
            if (pending is not { } p) return false;
            if (now < p.At || now - p.At > 30000) { pending = null; return false; }
            if (!actionTypeMatches || actor != p.Actor || action != p.Action || sequence != p.Sequence || target != p.Target) return false;
            pending = null;
            counters.Record(FeatureTriggerKind.GcdProtection);
            return true;
        }
    }
    public void Reset() { lock (sync) pending = null; }
}
