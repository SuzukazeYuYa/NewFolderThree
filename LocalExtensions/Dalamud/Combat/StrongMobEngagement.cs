using DeepDungeon.Fsd.Dalamud.Runtime.Floor;
using FFXIVClientStructs.FFXIV.Client.Game.Character;
using global::Dalamud.Game.ClientState.Objects.Types;

namespace DeepDungeon.Fsd.Dalamud.Runtime.Combat;

/// <summary>
/// 強力怪是否已經有仇恨：自機的仇恨清單，或原生戰鬥狀態（隊友承擔仇恨時仍然算已被激怒）。
/// </summary>
internal static class StrongMobEngagement
{
    internal static bool HasHate(ulong targetId) =>
        targetId != 0 &&
        (EnemyChaseHelper.IsAggroedToPlayer(targetId) || IsInCombat(targetId));

    private static unsafe bool IsInCombat(ulong targetId)
    {
        if (targetId == 0 || Service.GameObjects.SearchById(targetId) is not IBattleChara chara || chara.Address == 0)
            return false;
        var native = (Character*)chara.Address;
        return native != null && native->InCombat;
    }
}
