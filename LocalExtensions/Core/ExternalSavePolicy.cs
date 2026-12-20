namespace DeepDungeon.Fsd.Core;

public static class ExternalSavePolicy
{
    public static bool TryValidate(SaveSlotSnapshot selected, IReadOnlyList<SaveSlotSnapshot> fresh,
        uint dungeonId, out string error)
    {
        int maxFloor = dungeonId == 1 ? 200 : 100;
        if (dungeonId is not (1 or 2 or 3 or 4) || selected.Index is < 0 or > 1 ||
            selected.Empty || !selected.Enterable || selected.RowFingerprint is not { Length: 64 } ||
            string.IsNullOrWhiteSpace(selected.Identity))
        {
            error = "来源、身份或可入场状态未确认；请重新读取原生存档列表。";
            return false;
        }
        if (!PreparedSavePolicy.TryResolve(fresh, null, false, selected.StartFloor,
                out var source, out error, selected.Index, maxFloor)) return false;
        if (source != selected)
        {
            error = "选中的存档已变更；请重新读取并选择，不会改选其他文件。";
            return false;
        }
        return true;
    }

    public static bool MatchesCharacter(FarmingPlan plan, ulong character, uint job) =>
        !plan.ExternalSave || character != 0 && character == plan.ExternalSaveCharacter &&
        job != 0 && job == plan.ExternalSaveJob;
}
