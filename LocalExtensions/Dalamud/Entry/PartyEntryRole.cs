namespace DeepDungeon.Fsd.Dalamud.Runtime.Entry;

/// <summary>
/// 本機在隊伍中的入場角色。只用公開隊伍資訊判斷，無法辨識時一律按「隊長」處理，
/// 也就是維持原本的入場行為。
/// </summary>
internal static class PartyEntryRole
{
    internal static int Members => Service.PartyList?.Length ?? 1;

    internal static bool SelfIsLeader
    {
        get
        {
            var party = Service.PartyList;
            if (party == null || party.Length <= 1) return true;
            uint index = party.PartyLeaderIndex;
            if (index >= (uint)party.Length) return true;
            var leader = party[(int)index];
            if (leader == null) return true;
            ulong self = Service.PlayerState?.ContentId ?? 0;
            return self == 0 || leader.ContentId == self;
        }
    }
}
