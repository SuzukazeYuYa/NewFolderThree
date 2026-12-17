namespace DeepDungeon.Fsd.Core;

/// <summary>
/// 「優先選中有仇恨的目標」：隊友已經開怪的目標先幫打，而不是另外拉一隻新的。
/// 沒有這種目標時完全照原本的選怪邏輯，撤退與過圖期間也不介入。
/// </summary>
public static class EngagedTargetPreference
{
    /// <summary>是否應該先攻擊隊友已經開怪的目標。</summary>
    public static bool ShouldAssist(bool enabled, bool inCombat, bool pullAllowed) =>
        enabled && !inCombat && pullAllowed;
}
