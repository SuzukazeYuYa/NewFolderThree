using System;
using DeepDungeon.Fsd.Core;
using DeepDungeon.Fsd.Runtime;
using DeepDungeon.Fsd.Dalamud.Actions;
using DeepDungeon.Fsd.Dalamud.Items;
using global::Dalamud.Game.ClientState.Conditions;
using global::Dalamud.Game.ClientState.Objects.SubKinds;

namespace DeepDungeon.Fsd.Dalamud.Runtime.Helpers;

/// <summary>
/// 食药自动使用：恢复药剂（深宫自带药）、玩家自选的另一件药品、玩家自选的食物。
/// 三者共用同一套「能动作」的前置判定，各自独立冷却，互不阻塞。
/// </summary>
internal sealed class RecoveryPotionHelper(FsdSettings configuration)
{
    private readonly RecoveryPotionPolicy _potionPolicy = new();
    private readonly RecoveryPotionPolicy _medicinePolicy = new();
    private long _nextDiagnostic;
    private long _retryAfterError;
    private long _nextFoodAttempt;

    public void Update(in DeepDungeonStateSnapshot state)
    {
        if (!configuration.AutoUseRecoveryPotion && !configuration.AutoUseOtherMedicine && !configuration.AutoUseFood)
            return;

        long now = Environment.TickCount64;
        try
        {
            if (now < _retryAfterError || PreEcho.MechanicExecutionState.ActionsBlocked ||
                Service.Condition[ConditionFlag.BetweenAreas] || Service.Condition[ConditionFlag.BetweenAreas51] ||
                Service.LocalPlayer is not { IsDead: false } player) return;

            bool casting = player.IsCasting || Service.Condition[ConditionFlag.Casting];
            bool recovering = false;
            bool dark = false;
            foreach (var status in player.StatusList)
            {
                if (status.StatusId == FsdStatusIds.HealthRecovering && status.RemainingTime >= 3f)
                    recovering = true;
                if (status.StatusId == PreEcho.Pt99TargetPolicy.DarkStatusId)
                    dark = true;
            }

            bool maintain = dark && state is { IsInDuty: true, DungeonId: 4, Floor: 99 } &&
                Service.Condition[ConditionFlag.InCombat];

            if (configuration.AutoUseRecoveryPotion)
                UseRecoveryPotion(now, player, casting, recovering, maintain);
            if (configuration.AutoUseOtherMedicine)
                UseOtherMedicine(now, player, casting, recovering);
            if (configuration.AutoUseFood)
                UseFood(now, player, casting);
        }
        catch (Exception ex)
        {
            _retryAfterError = now + 200;
            if (now < _nextDiagnostic) return;
            _nextDiagnostic = now + 5000;
            Service.Log.Warning(ex, "[RecoveryPotion] Could not evaluate consumable use, will retry.");
        }
    }

    private void UseRecoveryPotion(long now, IPlayerCharacter player, bool casting, bool recovering, bool maintain)
    {
        int threshold = configuration.RecoveryPotionHpThresholdPercent;
        if (!_potionPolicy.ShouldCheck(now, threshold) ||
            !_potionPolicy.Due(now, player.CurrentHp, player.MaxHp, threshold, maintain, recovering, casting)) return;
        if (!DeepDungeonHelper.TryGetRecoveryPotionForCurrentDungeon(out uint id, out _)) return;

        if (!FsdItemExecutor.IsItemReady(id))
        {
            _potionPolicy.CooldownObserved(now);
            if (now >= _nextDiagnostic)
            {
                _nextDiagnostic = now + 5000;
                Service.Log.Debug($"[RecoveryPotion] Waiting for item {id}, HP={player.CurrentHp}/{player.MaxHp}");
            }
            return;
        }

        bool accepted = FsdItemExecutor.UseItem(id);
        _potionPolicy.Attempted(now, accepted);
        if (accepted || now >= _nextDiagnostic)
        {
            _nextDiagnostic = now + 1000;
            Service.Log.Debug($"[RecoveryPotion] Item={id}, HP={player.CurrentHp}/{player.MaxHp}, accepted={accepted}");
        }
    }

    private void UseOtherMedicine(long now, IPlayerCharacter player, bool casting, bool recovering)
    {
        uint rawId = configuration.OtherMedicineItemId;
        if (rawId == 0) return;

        int threshold = configuration.OtherMedicineHpThresholdPercent;
        if (!_medicinePolicy.ShouldCheck(now, threshold) ||
            !_medicinePolicy.Due(now, player.CurrentHp, player.MaxHp, threshold, false, recovering, casting)) return;

        uint baseId = InventoryConsumables.BaseId(rawId);
        bool hq = InventoryConsumables.IsHq(rawId);
        if (!FsdItemExecutor.IsItemReady(baseId, hq))
        {
            _medicinePolicy.CooldownObserved(now);
            return;
        }

        bool accepted = FsdItemExecutor.UseItem(baseId, hq);
        _medicinePolicy.Attempted(now, accepted);
        Service.Log.Debug($"[Medicine] Item={baseId}{(hq ? " (HQ)" : string.Empty)}, " +
            $"HP={player.CurrentHp}/{player.MaxHp}, accepted={accepted}");
    }

    private void UseFood(long now, IPlayerCharacter player, bool casting)
    {
        uint rawId = configuration.FoodItemId;
        if (rawId == 0 || casting || now < _nextFoodAttempt) return;

        float threshold = Math.Clamp(configuration.FoodRefreshMinutes, 1, 60) * 60f;
        float remaining = 0f;
        bool hasFood = false;
        foreach (var status in player.StatusList)
        {
            if (status.StatusId != FsdStatusIds.WellFed) continue;
            remaining = status.RemainingTime;
            hasFood = true;
            break;
        }
        if (hasFood && remaining > threshold) return;

        uint baseId = InventoryConsumables.BaseId(rawId);
        bool hq = InventoryConsumables.IsHq(rawId);
        if (!FsdItemExecutor.IsItemReady(baseId, hq))
        {
            _nextFoodAttempt = now + 2000;
            return;
        }

        bool accepted = FsdItemExecutor.UseItem(baseId, hq);
        _nextFoodAttempt = now + (accepted ? 5000 : 2000);
        Service.Log.Debug($"[Food] Item={baseId}{(hq ? " (HQ)" : string.Empty)}, " +
            $"remaining={remaining:F0}s, accepted={accepted}");
    }
}
