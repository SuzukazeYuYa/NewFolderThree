namespace DeepDungeon.Fsd.Core;

/// <summary>
/// 多人組隊時的入場分工：只有隊長送出最後的入場申請（參加入場任務），
/// 隊員只做存檔確認與清理，然後原地等隊長帶隊。
/// 單人照舊：本機既做存檔操作也送出申請。
/// </summary>
public static class PartyEntryWaitPolicy
{
    public const string MemberWaitingStatus = "等待隊長參加任務。";
    public const string LeaderWaitingStatus = "等待隊員準備完畢。";

    /// <summary>多人且不是隊長：不送出入場申請。</summary>
    public static bool WaitsForLeader(int partyMembers, bool selfIsLeader) => partyMembers > 1 && !selfIsLeader;

    /// <summary>本機是否負責送出最後的入場申請。</summary>
    public static bool StartsDuty(int partyMembers, bool selfIsLeader) => !WaitsForLeader(partyMembers, selfIsLeader);

    /// <summary>多人入場時等待中的文案；單人不需要這層文案，回傳空字串。</summary>
    public static string WaitingStatus(int partyMembers, bool selfIsLeader) =>
        WaitsForLeader(partyMembers, selfIsLeader) ? MemberWaitingStatus
        : partyMembers > 1 ? LeaderWaitingStatus : "";

    /// <summary>
    /// 隊長的入場申請被遊戲否決（隊員尚未準備好或不符合條件）時，是否要繼續重複
    /// 確認存檔、清理存檔等原始操作，而不是把整個任務判成錯誤停住。
    /// </summary>
    public static bool RetriesRejectedCommence(int partyMembers, bool selfIsLeader, bool inDuty) =>
        partyMembers > 1 && selfIsLeader && !inDuty;

    /// <summary>
    /// 隊長每次退本後是否要先等一段可設定時間，再和入口 NPC 交互。
    /// 單人、隊員，或等待秒數為 0 時都維持原本「退本後直接前往入口」的行為。
    /// </summary>
    public static bool HoldsAfterExit(int partyMembers, bool selfIsLeader, int waitSeconds) =>
        partyMembers > 1 && selfIsLeader && waitSeconds > 0;

    /// <summary>隊長退本後的等待文案。</summary>
    public static string LeaderExitWaitStatus(int remainingSeconds) =>
        $"隊長退本後等待 {remainingSeconds} 秒再與入口 NPC 交互。";
}
