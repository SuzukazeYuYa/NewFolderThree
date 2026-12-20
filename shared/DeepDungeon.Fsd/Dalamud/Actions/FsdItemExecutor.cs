using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.Game.InstanceContent;
using PreEcho;

namespace DeepDungeon.Fsd.Dalamud.Actions;

public static class FsdItemExecutor
{
    public static unsafe bool IsItemReady(uint baseItemId, bool isHq = false)
    {
        var itemId = ResolveItemId(baseItemId, isHq);
        var manager = ActionManager.Instance();
        // 只认 GetActionStatus：对 ActionType.Item，IsActionOffCooldown 在客户端里恒为 false，
        // 把它当必要条件会让所有道具永远判成「未就绪」。
        return itemId != 0 && manager != null &&
               manager->GetActionStatus(ActionType.Item, itemId) == Service.ActionStatus_Ready;
    }

    /// <summary>恢复药沿用旧判定：状态就绪 + 动作不在冷却（不要改动这条路径）。</summary>
    public static unsafe bool IsItemReadyWithCooldown(uint baseItemId, bool isHq = false)
    {
        var itemId = ResolveItemId(baseItemId, isHq);
        var manager = ActionManager.Instance();
        return itemId != 0 && manager != null &&
               manager->GetActionStatus(ActionType.Item, itemId) == Service.ActionStatus_Ready &&
               manager->IsActionOffCooldown(ActionType.Item, itemId);
    }

    /// <summary>诊断用：返回 ActionManager 对该物品判定的状态码（0 为可用）。</summary>
    public static unsafe uint ItemActionStatus(uint baseItemId, bool isHq = false)
    {
        var itemId = ResolveItemId(baseItemId, isHq);
        var manager = ActionManager.Instance();
        return itemId == 0 || manager == null ? uint.MaxValue : manager->GetActionStatus(ActionType.Item, itemId);
    }

    public static bool UseItem(uint baseItemId, bool isHq = false)
    {
        var itemId = ResolveItemId(baseItemId, isHq);
        return itemId != 0 && FsdActionExecutor.TryUseAction(
            ActionType.Item, itemId, 0xE0000000UL, requireReady: true);
    }

    /// <summary>诊断用：跳过 readiness 判定直接调用 UseAction，观察客户端是否真的接受该物品。</summary>
    public static bool UseItemRaw(uint baseItemId, bool isHq = false)
    {
        var itemId = ResolveItemId(baseItemId, isHq);
        return itemId != 0 && FsdActionExecutor.TryUseAction(
            ActionType.Item, itemId, 0xE0000000UL, requireReady: false);
    }

    /// <summary>诊断用：该物品的冷却判定结果。</summary>
    public static unsafe bool IsItemOffCooldown(uint baseItemId, bool isHq = false)
    {
        var itemId = ResolveItemId(baseItemId, isHq);
        var manager = ActionManager.Instance();
        return itemId != 0 && manager != null && manager->IsActionOffCooldown(ActionType.Item, itemId);
    }

    // Director items do not go through ActionManager.UseAction. They still
    // obey the same action restriction as inventory items and spells.
    public static unsafe bool UsePomander(InstanceContentDeepDungeon* director, uint slot)
    {
        if (director == null || MechanicExecutionState.ActionsBlocked) return false;
        director->UsePomander(slot);
        return true;
    }

    public static unsafe bool UseStone(InstanceContentDeepDungeon* director, uint slot)
    {
        if (director == null || MechanicExecutionState.ActionsBlocked) return false;
        director->UseStone(slot);
        return true;
    }

    private static uint ResolveItemId(uint baseItemId, bool isHq)
        => baseItemId == 0 ? 0 : isHq ? baseItemId + 1_000_000u : baseItemId;
}
