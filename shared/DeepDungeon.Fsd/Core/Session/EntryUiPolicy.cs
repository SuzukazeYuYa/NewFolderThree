namespace DeepDungeon.Fsd.Core;

public enum EntryUiKind
{
    None, Incomplete, Unknown, EntranceMenu, ReadSaves, PartyChoice,
    FixedPartyConfirmation, SoloExplanation, SoloConfirmation, FloorChoice, DutyConfirmation
}

public enum EntryAction
{
    Wait, InteractNpc, OpenSaves, SelectSave, SelectFixedParty, Confirm,
    AdvanceExplanation, SelectFloor, Commence, Complete, Conflict
}

public readonly record struct EntryDecision(EntryAction Action, string Reason);

/// <summary>Only facts belong here. Dispatch history never substitutes for duty or source facts.</summary>
/// <param name="StartsDuty">本機是否負責送出最後的入場申請（單人或隊長為 true，多人時的隊員為 false）。</param>
public readonly record struct EntryFacts(
    bool Transitioning, bool InDuty, uint DungeonId, int Floor,
    EntryUiKind Ui, bool SourceSelected,
    bool QueuePending, bool QueueMatches, bool SoloParty, bool StartsDuty = true);

public static class EntryUiPolicy
{
    public static EntryDecision Decide(in EntryFacts facts, uint dungeonId, int floor, bool creating)
    {
        if (facts.Transitioning) return Wait("等待过图或角色加载。");
        if (facts.InDuty)
        {
            if (facts.Floor == 0) return Wait("等待副本楼层数据。");
            if (facts.DungeonId != dungeonId || facts.Floor != floor)
                return Conflict("实际入场深层迷宫／楼层与目标不符。");
            if (!facts.SourceSelected) return Conflict("已入场，但无法确认实际来源存档。");
            return new(EntryAction.Complete, "已确认副本、楼层与入场来源。");
        }
        if (facts.Ui is EntryUiKind.Unknown or EntryUiKind.Incomplete)
            return Wait("目前窗口内容未知或尚未完整加载；不操作。");
        if (facts.QueuePending && !facts.QueueMatches)
            return Wait("目前任务申请与入场目标不符；不操作。");
        if (facts.Ui == EntryUiKind.DutyConfirmation)
        {
            if (!facts.SourceSelected) return Wait("任务已就绪，但来源存档尚未确认。");
            if (!facts.QueueMatches) return Wait("任务确认尚未与目标深层迷宫／楼层匹配。");
            // 多人入場只由隊長送出申請：隊員保留存檔確認等操作，原地等隊長帶隊。
            if (!facts.StartsDuty) return Wait(PartyEntryWaitPolicy.MemberWaitingStatus);
            return new(EntryAction.Commence, "确认符合目标的任务入场。");
        }
        if (facts.QueuePending)
            return Wait(facts.StartsDuty ? "等待已提交的入场申请。" : PartyEntryWaitPolicy.MemberWaitingStatus);
        // 隊員確認完存檔後不再重複開入口對話，只等隊長帶隊入場。
        if (!facts.StartsDuty && facts.SourceSelected && facts.Ui == EntryUiKind.None)
            return Wait(PartyEntryWaitPolicy.MemberWaitingStatus);
        if (facts.Ui == EntryUiKind.None) return new(EntryAction.InteractNpc, "寻找入口 NPC。");
        if (facts.Ui == EntryUiKind.EntranceMenu) return new(EntryAction.OpenSaves, "开启读取存档列表。");
        if (facts.Ui == EntryUiKind.ReadSaves) return new(EntryAction.SelectSave, "核对来源后选槽。");
        if (!facts.SourceSelected) return Wait("此入场对话缺少可确认的来源；不操作。");
        if (!creating) return Conflict("既有存档入场出现新建存档对话。");
        return facts.Ui switch
        {
            EntryUiKind.PartyChoice => new(EntryAction.SelectFixedParty, "选择固定队伍。"),
            EntryUiKind.FixedPartyConfirmation => new(EntryAction.Confirm, "确认固定队伍入场。"),
            EntryUiKind.SoloExplanation when facts.SoloParty => new(EntryAction.AdvanceExplanation, "继续已知单人入场说明。"),
            EntryUiKind.SoloConfirmation when facts.SoloParty => new(EntryAction.Confirm, "确认单人入场。"),
            EntryUiKind.FloorChoice => new(EntryAction.SelectFloor, "选择完整匹配的起始层。"),
            _ => Wait("窗口与队伍／入场目标不符；不操作。")
        };
    }

    private static EntryDecision Wait(string reason) => new(EntryAction.Wait, reason);
    private static EntryDecision Conflict(string reason) => new(EntryAction.Conflict, reason);
}

public readonly record struct EntryDispatchReceipt(string Action, string Expected, string? Scope = null, string? Prompt = null);

/// <summary>Debounces a live UI revision and remembers the operation sent to it.
/// Uses monotonic elapsed milliseconds.</summary>
public sealed class EntryDispatchGate
{
    private readonly int _retryMilliseconds;
    private string _revision = string.Empty;
    private long _seenAt;
    private long _lastDispatchAt = long.MinValue;
    public EntryDispatchReceipt? Pending { get; private set; }
    private bool _controlWasDisabled;

    public EntryDispatchGate(int? retryMilliseconds = null) =>
        _retryMilliseconds = Math.Max(0, retryMilliseconds ?? InteractionTiming.GetRetryMilliseconds());

    public void ObserveDisabledControl(string revision)
    {
        if (Pending != null && revision == _revision) _controlWasDisabled = true;
    }

    public void Observe(string revision, long now, bool preservePending = false)
    {
        if (revision == _revision && !_controlWasDisabled) return;
        _revision = revision;
        _controlWasDisabled = false;
        _seenAt = now;
        if (!preservePending)
        {
            _lastDispatchAt = long.MinValue;
            Pending = null;
        }
    }

    public bool ResultStillUnconfirmed(long now) => Pending != null &&
        now - _lastDispatchAt >= _retryMilliseconds;

    /// <summary>距離上一次送出原生操作的時間；還沒送出過時回傳最大值。</summary>
    public long SinceDispatch(long now) => _lastDispatchAt == long.MinValue ? long.MaxValue : now - _lastDispatchAt;

    public void ClearReceipt() => Pending = null;

    public bool IsStable(long now) => now - _seenAt >= 150;

    public bool CanDispatch(long now, bool sameActionStillOffered = false) => (Pending == null || sameActionStillOffered) && IsStable(now) &&
        (_lastDispatchAt == long.MinValue || now - _lastDispatchAt >= _retryMilliseconds);

    public void RecordDispatch(long now, EntryDispatchReceipt? receipt = null)
    {
        _lastDispatchAt = now;
        if (receipt.HasValue) Pending = receipt;
    }
}

public static class EntryMenuChoice
{
    /// <summary>Ordinal comes from current labels, never unlock-dependent menu order.</summary>
    public static int FindUnique(IReadOnlyList<string> labels, string expected)
    {
        if (string.IsNullOrWhiteSpace(expected)) return -1;
        int match = -1;
        for (int i = 0; i < labels.Count; i++)
            if (labels[i] == expected) { if (match >= 0) return -1; match = i; }
        return match;
    }
}
