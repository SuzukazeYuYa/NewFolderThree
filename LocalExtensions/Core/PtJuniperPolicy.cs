using System.Text.Json.Serialization;

namespace DeepDungeon.Fsd.Core;

public sealed partial record FarmingPlan
{
    // Overall target floor for the current run/round. Party orders set this
    // from the requested last floor; solo modes derive it from their range.
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? TargetFloor { get; init; }
}

/// <summary>Rules for 朝圣交错路 杜松香·宿命 (Poisonfruit, stone id 1).</summary>
public static class PtJuniperPolicy
{
    public const uint PtDungeonId = 4;
    public const byte PoisonfruitStoneId = 1;

    public static int GetTargetFloor(FarmingPlan? plan)
    {
        if (plan == null || plan.DungeonId != PtDungeonId) return 0;
        if (plan.TargetFloor is > 0 and var target) return target;
        if (plan.StopAfterFloor is > 0 and var stop) return stop;
        if (plan.FreeExploration)
            return plan.EndFloor is > 0 and var end ? end : 0;
        if (plan.Mode == FarmingMode.Hoard)
            return plan.StartFloor > 0 ? plan.StartFloor + 9 : 0;
        if (plan.Mode is FarmingMode.DeepProgression or FarmingMode.NormalSummit && !plan.PartyHoard)
            return plan.MaxFloor;
        return 0;
    }

    /// <summary>Use one Poisonfruit on this floor only when the stock can
    /// cover every remaining normal floor up to the target. Target floor
    /// itself is the boss/terminal floor and does not count.</summary>
    public static bool ShouldUse(FarmingPlan? plan, int floor, int stock)
    {
        if (plan == null || plan.DungeonId != PtDungeonId || floor <= 0 || stock <= 0) return false;
        int target = GetTargetFloor(plan);
        if (target <= floor) return false;
        int remaining = target - floor;
        return remaining > 0 && stock >= remaining;
    }

    /// <summary>When the no-waste option is active, older automatic
    /// Poisonfruit paths must not spend stones before ShouldUse allows it.</summary>
    public static bool ShouldHoldPoisonfruit(FarmingPlan? plan, int floor, int stock, bool enabled) =>
        enabled && plan is { DungeonId: PtDungeonId } && GetTargetFloor(plan) > 0 &&
        !ShouldUse(plan, floor, stock);
}
