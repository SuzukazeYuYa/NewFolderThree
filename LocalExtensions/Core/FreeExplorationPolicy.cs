namespace DeepDungeon.Fsd.Core;

public sealed partial record FarmingPlan
{
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public bool FreeExploration { get; init; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public int? EndFloor { get; init; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public bool FreeAggressiveChestInteraction { get; init; }
}

/// <summary>Range orchestration only. The upstream progression/combat/entry/reward controllers remain in charge.</summary>
public static class FreeExplorationPolicy
{
    public static int[] NewSaveStarts(uint dungeon) => dungeon switch
    {
        1 => [1, 51],
        2 or 3 => [1, 21],
        4 => [1, 21, 31, 51, 71],
        _ => []
    };

    public static bool TryCreate(uint dungeon, int start, int end, int cycles, bool infinite,
        FarmingTargets targets, bool aggressive, bool external, out FarmingPlan? plan, out string error,
        bool blindSearchRangeEnabled = false, int blindSearchStartFloor = 1, int blindSearchEndFloor = 0,
        bool noBlindSearch = false)
    {
        plan = null;
        int max = dungeon == 1 ? 200 : 100;
        if (blindSearchEndFloor == 0) blindSearchEndFloor = max;
        error = dungeon is not (1 or 2 or 3 or 4) ? "不支持此深层迷宫。"
            : start < 1 || start > max - 9 || start % 10 != 1 ? "起点须为可入场的十层组起点。"
            : !external && !NewSaveStarts(dungeon).Contains(start) ? "此楼层不是原版可新建起点；其他起点须选择对应已有存档。"
            : end < start + 9 || end > max || end % 10 != 0 ? $"终点须为起点之后的十层组末，且不超过 {max} 层。"
            : cycles < 1 ? "循环次数必须至少为 1。"
            : blindSearchRangeEnabled && (blindSearchStartFloor < 1 || blindSearchEndFloor < blindSearchStartFloor || blindSearchEndFloor > max)
                ? $"盲踩层数须介于 1–{max} 层，且起始层不可高于最终层。"
            : external && (cycles != 1 || infinite) ? "已有存档只续打一次并保档停止，不能删档循环。"
            : string.Empty;
        if (error.Length > 0) return false;
        plan = new(FarmingMode.DeepProgression, SaveUse.Create, start, cycles, infinite,
            targets.Hoard, targets.Gold, targets.Silver, targets.Bronze)
        {
            DungeonId = dungeon,
            FreeExploration = true,
            EndFloor = end,
            FreeAggressiveChestInteraction = aggressive,
            ExternalSave = external,
            FreeBlindRangeEnabled = blindSearchRangeEnabled,
            FreeRangeNoBlindSearch = blindSearchRangeEnabled && noBlindSearch,
            FreeBlindStartFloor = blindSearchRangeEnabled ? blindSearchStartFloor : 0,
            FreeBlindEndFloor = blindSearchRangeEnabled ? blindSearchEndFloor : 0
        };
        return true;
    }

    public static FarmingSessionDecision Decide(FarmingPlan plan, in FarmingAttemptResult result)
    {
        bool owns = TaskContinuationPolicy.CanDeleteSave(plan);
        if (plan.EndFloor is not { } end || end < plan.StartFloor + 9 || end > plan.MaxFloor || end % 10 != 0 ||
            result.EntryFloor < TaskContinuationPolicy.MinimumFloor(plan) || result.EntryFloor + 9 > end || result.EntryFloor % 10 != 1)
            return new(false, result.EntryFloor, false, false, "自由探索层段不符；保留存档并停止。");
        if (TaskContinuationPolicy.PreserveSave(plan) && (result.DutyFailed || result.Aborted))
            return new(false, result.EntryFloor, false, false, "已有存档未正常完成；保档停止，不自动重开。");
        if (result.Aborted)
            return new(false, plan.StartFloor, false, false, "自由探索已中止；未计完成轮数，保留存档。");
        if (result.DutyFailed)
            return FarmingSessionPolicy.RetriesAfterFailure(plan)
                ? new(false, plan.StartFloor, owns, owns, string.Empty)
                : new(false, result.EntryFloor, false, false, "本次攻略失败，未计完成次数。");
        if (!result.DutyCompleted)
            return new(false, result.EntryFloor, false, false, "未观测到通关；保留存档并停止。");
        return result.EntryFloor + 9 == end
            ? new(true, owns ? plan.StartFloor : result.EntryFloor, owns, false, string.Empty)
            : new(false, result.EntryFloor + 10, false, false, string.Empty);
    }
}
