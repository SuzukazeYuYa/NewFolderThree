using System;
using FFXIVClientStructs.FFXIV.Client.Game.Group;
using FFXIVClientStructs.FFXIV.Client.UI.Info;

namespace DeepDungeon.Fsd.Dalamud.Runtime.Entry;

/// <summary>
/// 本機在隊伍中的入場角色。
/// 隊伍資料優先直讀遊戲的 <c>GroupManager.MainGroup</c>，讀不到才退回 Dalamud 的 <c>IPartyList</c>，
/// 避免其中一個服務沒注入或延遲時整條判定直接失效（失效時會把所有人當成隊長）。
/// 隊長身分依序用 ContentId、EntityId、遊戲跨服旗標比對；全部讀不到才回退為「隊長」，
/// 也就是維持原本的入場行為。判定依據會寫進日誌，並可用 <see cref="DebugSummary"/> 直接顯示在 UI 上。
/// </summary>
internal static class PartyEntryRole
{
    private static string _lastSignature = string.Empty;
    private static bool _groupReadFailedLogged;
    private static bool _crossRealmProbeFailedLogged;

    internal static int Members => Math.Max(ReadGroup().Members, 1);

    internal static bool SelfIsLeader
    {
        get
        {
            bool? resolved;
            string signature;
            try
            {
                resolved = Resolve(out signature);
            }
            catch (Exception ex)
            {
                Service.Log.Warning($"[PartyEntryRole] 判定失敗，按隊長處理：{ex.Message}");
                return true;
            }

            if (!string.Equals(signature, _lastSignature, StringComparison.Ordinal))
            {
                _lastSignature = signature;
                Service.Log.Info($"[PartyEntryRole] {signature}");
            }

            return resolved ?? true;
        }
    }

    /// <summary>UI 用的判定摘要，直接把原始數值攤開，方便在遊戲內確認隊長判定依據。</summary>
    internal static string DebugSummary
    {
        get
        {
            try
            {
                Resolve(out string signature);
                return signature;
            }
            catch (Exception ex)
            {
                return $"讀取失敗：{ex.Message}";
            }
        }
    }

    private static bool? Resolve(out string signature)
    {
        GroupSnapshot group = ReadGroup();
        bool? gameFlag = CrossRealmLeaderFlag();
        ulong selfContentId = SelfContentId;
        uint selfEntityId = Service.LocalPlayer?.EntityId ?? 0;
        bool? resolved;

        if (group.Members <= 1)
        {
            resolved = true;
        }
        else if (selfContentId != 0 && group.LeaderContentId != 0)
        {
            resolved = group.LeaderContentId == selfContentId;
        }
        else if (selfEntityId != 0 && group.LeaderEntityId != 0)
        {
            resolved = group.LeaderEntityId == selfEntityId;
        }
        else
        {
            resolved = gameFlag;
        }

        signature =
            $"src={group.Source ?? "none"} members={group.Members} leaderIndex={group.LeaderIndex} " +
            $"leaderCid={group.LeaderContentId} leaderEid={group.LeaderEntityId} " +
            $"selfCid={selfContentId} selfEid={selfEntityId} flag={gameFlag?.ToString() ?? "n/a"} " +
            $"isLeader={resolved?.ToString() ?? "unknown"}";

        return resolved;
    }

    private static GroupSnapshot ReadGroup()
    {
        GroupSnapshot live = ReadGameGroup();
        return live.Members > 0 ? live : ReadDalamudGroup();
    }

    /// <summary>直讀遊戲的隊伍資料（不依賴 Dalamud 服務）。</summary>
    private static unsafe GroupSnapshot ReadGameGroup()
    {
        try
        {
            var manager = GroupManager.Instance();
            if (manager == null) return default;

            ref var group = ref manager->MainGroup;
            int members = group.MemberCount;
            if (members <= 0) return default;

            uint leaderIndex = group.PartyLeaderIndex;
            var slots = group.PartyMembers;
            if (leaderIndex >= (uint)slots.Length) return new GroupSnapshot(members, leaderIndex, 0, 0, "cs");

            ref var leader = ref slots[(int)leaderIndex];
            return new GroupSnapshot(members, leaderIndex, leader.ContentId, leader.EntityId, "cs");
        }
        catch (Exception ex)
        {
            if (!_groupReadFailedLogged)
            {
                _groupReadFailedLogged = true;
                Service.Log.Warning($"[PartyEntryRole] 直讀 GroupManager 失敗：{ex.Message}");
            }

            return default;
        }
    }

    /// <summary>退回 Dalamud 的隊伍清單。</summary>
    private static GroupSnapshot ReadDalamudGroup()
    {
        try
        {
            var party = Service.PartyList;
            if (party == null || party.Length <= 0) return default;

            int members = party.Length;
            uint leaderIndex = party.PartyLeaderIndex;
            if (leaderIndex >= (uint)members) return new GroupSnapshot(members, leaderIndex, 0, 0, "dalamud");

            var leader = party[(int)leaderIndex];
            return leader == null
                ? new GroupSnapshot(members, leaderIndex, 0, 0, "dalamud")
                : new GroupSnapshot(members, leaderIndex, (ulong)leader.ContentId, leader.EntityId, "dalamud");
        }
        catch
        {
            return default;
        }
    }

    private static ulong SelfContentId => (ulong)(Service.PlayerState?.ContentId ?? 0);

    /// <summary>遊戲自己的「本機是隊長」旗標（跨服隊伍也適用）。讀不到時回傳 null。</summary>
    private static bool? CrossRealmLeaderFlag()
    {
        try
        {
            return InfoProxyCrossRealm.IsLocalPlayerPartyLeader();
        }
        catch (Exception ex)
        {
            if (!_crossRealmProbeFailedLogged)
            {
                _crossRealmProbeFailedLogged = true;
                Service.Log.Warning($"[PartyEntryRole] 跨服隊長旗標讀取失敗：{ex.Message}");
            }

            return null;
        }
    }

    private readonly record struct GroupSnapshot(
        int Members,
        uint LeaderIndex,
        ulong LeaderContentId,
        uint LeaderEntityId,
        string? Source);
}
