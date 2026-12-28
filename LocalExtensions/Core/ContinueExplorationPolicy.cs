namespace DeepDungeon.Fsd.Core;

/// <summary>Current-duty attachment needs live duty facts, never a save-slot identity.</summary>
public readonly record struct ContinueExplorationFacts(
    bool InDeepDungeonTerritory, bool Running, bool InDuty, bool ObservationValid,
    bool Transitioning, bool PlayerAlive, ulong Character, uint Job,
    uint DungeonId, uint TerritoryDungeonId, int Floor, int RangeStart, int RangeEnd,
    bool FloorClassified);

public static class ContinueExplorationPolicy
{
    public static bool IsVisible(bool inDeepDungeonTerritory, bool running) =>
        inDeepDungeonTerritory && !running;

    public static bool TryAttach(in ContinueExplorationFacts f, out int groupStart, out string error)
    {
        groupStart = 0;
        int maxFloor = f.DungeonId == 1 ? 200 : 100;
        error = f.Running ? "FSD 已在执行。"
            : !f.InDeepDungeonTerritory || !f.InDuty ? "请进入深层迷宫副本后再继续探索。"
            : f.Transitioning ? "请等待加载或过场结束。"
            : !f.PlayerAlive || f.Character == 0 || f.Job == 0 ? "请等待角色存活且数据加载完成。"
            : !f.ObservationValid || !f.FloorClassified ? "等待可靠的地宫与楼层数据。"
            : f.DungeonId is not (1 or 2 or 3 or 4) ? "此地宫尚未支持 FSD。"
            : f.DungeonId != f.TerritoryDungeonId || f.Floor < 1 || f.Floor > maxFloor ||
                f.RangeStart < 1 || f.RangeEnd > maxFloor || f.RangeEnd - f.RangeStart != 9 ||
                f.RangeStart % 10 != 1 || f.Floor < f.RangeStart || f.Floor > f.RangeEnd
                ? "当前区域与地宫楼层不符，等待有效观测。"
            : f.DungeonId is 1 or 2 && f.Job is not (23 or 31 or 38)
                ? "保留原作者支持范围：死宫／天宫须使用机工士、吟游诗人或舞者。"
            : string.Empty;
        if (error.Length != 0) return false;
        groupStart = (f.Floor - 1) / 10 * 10 + 1;
        return true;
    }
}
