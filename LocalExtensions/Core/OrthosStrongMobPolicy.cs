namespace DeepDungeon.Fsd.Core;

/// <summary>
/// 正統優雷卡（U 宮）：非首領樓層血量超過門檻的強力怪，只有在已經有仇恨時才允許主動進攻，
/// 沒有仇恨時不選中、不攻擊、也不拉怪。
/// 血量門檻可由使用者調整，因為後續樓層可能出現血量超過預設值的一般小怪。
/// </summary>
public static class OrthosStrongMobPolicy
{
    public const uint EurekaOrthosDungeonId = 3;

    /// <summary>強力怪血量門檻的預設值，超過才算（等於不算）。</summary>
    public const uint DefaultStrongMobMaxHpThreshold = 300_000;

    /// <summary>沿用舊名稱的預設門檻，供既有呼叫端與契約測試比對。</summary>
    public const uint StrongMobMaxHpThreshold = DefaultStrongMobMaxHpThreshold;

    public const uint MinStrongMobMaxHpThreshold = 10_000;
    public const uint MaxStrongMobMaxHpThreshold = 50_000_000;

    /// <summary>把設定值夾回合法範圍；0 或未設定時回到預設門檻。</summary>
    public static uint NormalizeMaxHp(uint threshold) =>
        threshold == 0
            ? DefaultStrongMobMaxHpThreshold
            : Math.Clamp(threshold, MinStrongMobMaxHpThreshold, MaxStrongMobMaxHpThreshold);

    /// <summary>設定開啟、在正統優雷卡、非首領樓層，且血量超過門檻。</summary>
    public static bool IsStrongMonster(bool enabled, uint dungeonId, bool bossFloor, uint maxHp,
        uint threshold = DefaultStrongMobMaxHpThreshold) =>
        enabled && dungeonId == EurekaOrthosDungeonId && !bossFloor && maxHp > NormalizeMaxHp(threshold);

    /// <summary>
    /// 血量還沒讀到（<c>MaxHp</c> 為 0）：無法分類，視為未知而延後決策，
    /// 不當成一般小怪放行，避免門檻在資料補齊之後才生效。
    /// </summary>
    public static bool IsUnknownMaxHp(bool enabled, uint dungeonId, bool bossFloor, uint maxHp) =>
        enabled && dungeonId == EurekaOrthosDungeonId && !bossFloor && maxHp == 0;

    /// <summary>強力怪（或血量未知）沒有仇恨時不可被主動選中或進攻；已經有仇恨（自機或隊友）則照常處理。</summary>
    public static bool BlocksVoluntaryAttack(bool enabled, uint dungeonId, bool bossFloor, uint maxHp, bool hasHate,
        uint threshold = DefaultStrongMobMaxHpThreshold) =>
        !hasHate &&
        (IsStrongMonster(enabled, dungeonId, bossFloor, maxHp, threshold) ||
         IsUnknownMaxHp(enabled, dungeonId, bossFloor, maxHp));
}
