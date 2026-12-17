namespace DeepDungeon.Fsd.Core;

/// <summary>
/// 出口（燈籠）接觸等待的時限。單人時站上可用燈籠八秒還沒轉層視為踩空，換下一個出口；
/// 多人組隊要等所有隊友一起站進出口，這段等待不設上限，只保留燈籠消失與觀測失敗的判定。
/// </summary>
public static class PassageWaitPolicy
{
    /// <summary>單人站在可用燈籠上等待轉層的上限（秒）。</summary>
    public const float SoloTransferWaitSeconds = 8f;

    /// <summary>燈籠消失後，等到物件證據刷新才判定未觀察到（秒）。</summary>
    public const float BeaconMissingWaitSeconds = 8f;

    /// <summary>連物件證據都拿不到時的上限（秒），屬於觀測失敗而非等待。</summary>
    public const float ObservationWaitSeconds = 30f;

    /// <summary>隊伍成員超過一人時，出口等待要等隊友到齊。</summary>
    public static bool WaitsForParty(int partyMembers) => partyMembers > 1;

    /// <summary>站在可用燈籠上沒有轉層。多人時隊友可能還在路上，不判踩空。</summary>
    public static bool TransferTimedOut(int partyMembers, float seconds) =>
        !WaitsForParty(partyMembers) && seconds >= SoloTransferWaitSeconds;

    /// <summary>燈籠消失且物件證據已刷新：踩空或已被使用。</summary>
    public static bool BeaconMissingTimedOut(float seconds) => seconds >= BeaconMissingWaitSeconds;

    /// <summary>物件證據拿不到，屬於觀測失敗。</summary>
    public static bool ObservationTimedOut(float seconds) => seconds >= ObservationWaitSeconds;
}
