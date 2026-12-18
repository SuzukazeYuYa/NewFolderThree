namespace DeepDungeon.Fsd.Core;

/// <summary>停手方式：取消目標，或把目標移到自己身上（旋轉器就不會再打敵人）。</summary>
public enum AutoStopTargetMode
{
    ClearTarget = 0,
    SelectSelf = 1
}

/// <summary>使用者輸入的名稱清單：逗號、頓號、分號、直線或換行分隔，忽略大小寫與空白。</summary>
public static class AutoStopNames
{
    private static readonly char[] Separators = ['\n', '\r', ',', '，', '、', ';', '；', '|'];

    public static string[] Split(string? raw) =>
        string.IsNullOrWhiteSpace(raw)
            ? Array.Empty<string>()
            : raw.Split(Separators, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToArray();
}

/// <summary>
/// 自動停手狀態機：偵測到指定技能讀條立刻停手；讀條結束後改等指定 buff 消失。
/// 讀條結束但對應 buff 一直沒出現時，只多等一小段確認時間就恢復，
/// 並用「最長等待秒數」兜底，避免因為名稱填錯或 buff 不存在而永久停手。
/// </summary>
public sealed class AutoStopWatchdog
{
    public const int DefaultHoldSeconds = 30;
    public const int MinHoldSeconds = 3;
    public const int MaxHoldSeconds = 300;

    /// <summary>讀條結束後，等待 buff 實際落地（通常同一幀或下一幀）的確認時間。</summary>
    private const long SettleMilliseconds = 1500;

    private long? _holdStartedAt;
    private long _lastCastAt;

    public bool Holding { get; private set; }
    public string Reason { get; private set; } = string.Empty;
    public long HeldMilliseconds { get; private set; }

    public static int NormalizeHoldSeconds(int seconds) =>
        seconds <= 0 ? DefaultHoldSeconds : Math.Clamp(seconds, MinHoldSeconds, MaxHoldSeconds);

    /// <param name="castMatched">掃到符合清單的敵方讀條。</param>
    /// <param name="buffPresent">清單中的 buff 目前存在（自己或附近敵人身上）。</param>
    public bool Update(long now, bool castMatched, string castName, bool buffPresent, string buffName,
        int holdSeconds)
    {
        if (castMatched)
        {
            _holdStartedAt = now; // 每次新的讀條重新起算最長等待
            _lastCastAt = now;
            Holding = true;
            HeldMilliseconds = 0;
            Reason = $"偵測到「{castName}」讀條";
            return true;
        }

        bool settling = _holdStartedAt != null && now - _lastCastAt < SettleMilliseconds;
        if (buffPresent || settling)
        {
            _holdStartedAt ??= now;
            HeldMilliseconds = now - _holdStartedAt.Value;
            int limit = NormalizeHoldSeconds(holdSeconds);
            if (HeldMilliseconds > limit * 1000L)
            {
                Reset();
                Reason = $"等待「{buffName}」超過 {limit} 秒，已恢復輸出";
                return false;
            }
            Holding = true;
            Reason = buffPresent ? $"等待「{buffName}」消失" : "讀條結束，確認是否產生效果";
            return true;
        }

        Reset();
        return false;
    }

    public void Reset()
    {
        _holdStartedAt = null;
        _lastCastAt = 0;
        Holding = false;
        HeldMilliseconds = 0;
        Reason = string.Empty;
    }
}
