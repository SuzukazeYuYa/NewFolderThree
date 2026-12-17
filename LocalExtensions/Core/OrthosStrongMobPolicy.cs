namespace DeepDungeon.Fsd.Core;

/// <summary>
/// 正統優雷卡（U 宮）：非首領樓層血量超過門檻的強力怪，只有在已經有仇恨時才允許主動進攻，
/// 沒有仇恨時不選中、不攻擊、也不拉怪。
/// </summary>
public static class OrthosStrongMobPolicy
{
    public const uint EurekaOrthosDungeonId = 3;

    /// <summary>強力怪血量門檻，超過才算（等於不算）。</summary>
    public const uint StrongMobMaxHpThreshold = 300_000;

    /// <summary>設定開啟、在正統優雷卡、非首領樓層，且血量超過門檻。</summary>
    public static bool IsStrongMonster(bool enabled, uint dungeonId, bool bossFloor, uint maxHp) =>
        enabled && dungeonId == EurekaOrthosDungeonId && !bossFloor && maxHp > StrongMobMaxHpThreshold;

    /// <summary>強力怪沒有仇恨時不可被主動選中或進攻；已經有仇恨（自機或隊友）則照常處理。</summary>
    public static bool BlocksVoluntaryAttack(bool enabled, uint dungeonId, bool bossFloor, uint maxHp, bool hasHate) =>
        IsStrongMonster(enabled, dungeonId, bossFloor, maxHp) && !hasHate;
}
