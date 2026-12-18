namespace DeepDungeon.Fsd.Core;

/// <summary>
/// 怪物黑名單：名單內的怪沒有仇恨時不主動選中、不攻擊、也不拉怪；
/// 已經被牠或隊友打進戰鬥（有仇恨）時照常還手。
/// 首領樓層例外，避免把必打的目標擋掉而卡住整層。
/// </summary>
public static class AutoAttackBlacklistPolicy
{
    public static bool BlocksVoluntaryAttack(bool enabled, bool bossFloor, bool listed, bool hasHate) =>
        enabled && !bossFloor && listed && !hasHate;
}
