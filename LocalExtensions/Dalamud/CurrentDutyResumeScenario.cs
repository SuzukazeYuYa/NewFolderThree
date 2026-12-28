using Dalamud.Game.ClientState.Conditions;
using DeepDungeon.Fsd.Core;
using DeepDungeon.Fsd.Dalamud.GameState;
using DeepDungeon.Fsd.Runtime;

namespace DeepDungeon.Fsd.Dalamud.Runtime.Scenarios;

/// <summary>Live duty facts shared by group cooperation and other attach flows.</summary>
internal static class CurrentDutyResumeScenario
{
    internal static ContinueExplorationFacts ReadFacts(DutyState? duty, bool running)
    {
        bool territoryKnown = DungeonCatalog.TryGetByTerritoryId(Service.ClientState.TerritoryType, out var dungeon);
        (int start, int end) = territoryKnown && dungeon.TerritoryFloorRanges.TryGetValue(Service.ClientState.TerritoryType, out var range)
            ? range : (0, 0);
        bool bound = Service.Condition[ConditionFlag.BoundByDuty] || Service.Condition[ConditionFlag.BoundByDuty56] ||
            Service.Condition[ConditionFlag.BoundByDuty95];
        return new(territoryKnown, running, bound && duty?.IsInDuty == true,
            duty != null && !duty.StateReadFailed,
            DutyState.IsClientTransitioning || duty?.IsTransitioning == true ||
                Service.Condition[ConditionFlag.WatchingCutscene] || Service.Condition[ConditionFlag.OccupiedInCutSceneEvent],
            Service.LocalPlayer is { IsDead: false }, Service.PlayerState.ContentId,
            Service.LocalPlayer?.ClassJob.RowId ?? 0, duty?.DungeonId ?? 0,
            territoryKnown ? dungeon.DutyDungeonId : 0, duty?.Floor ?? 0, start, end,
            duty?.CurrentFloorKind is not (null or DeepDungeonFloorKind.Unknown));
    }
}
