namespace DeepDungeon.Fsd.Core;

/// <summary>
/// 誰負責存檔收尾（刪檔、重開、驗證來源、換槽）。
/// 隊長與單人一定負責：即使是被直接帶進本、沒有走「建立存檔」流程而暫時不知道槽位，
/// 也不能因此把刪檔整段跳過，否則存檔會自己往前推進到下一個層段。
/// 只有跟隨隊長的隊員可能完全沒有自己的槽位，那時才不動存檔。
/// </summary>
public static class PartySaveOwnershipPolicy
{
    public static bool ManagesSave(bool followsLeader, int ownedSlot) => !followsLeader || ownedSlot >= 0;

    /// <summary>需要刪檔但還不知道槽位時，是否值得先把入口選單打開來認回槽位。</summary>
    public static bool ShouldResolveSlotBeforeDelete(bool followsLeader, int ownedSlot, bool deleteRequested) =>
        deleteRequested && ManagesSave(followsLeader, ownedSlot) && ownedSlot < 0;
}
