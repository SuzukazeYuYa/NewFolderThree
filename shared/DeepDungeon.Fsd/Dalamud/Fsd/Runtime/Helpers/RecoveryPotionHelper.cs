using System;
using System.IO;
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
    private long _nextFoodDiagnostic;
    private long _nextMedicineDiagnostic;

    public void Update(in DeepDungeonStateSnapshot state)
    {
        if (!configuration.AutoUseRecoveryPotion && !configuration.AutoUseOtherMedicine && !configuration.AutoUseFood)
            return;

        long now = Environment.TickCount64;
        try
        {
            if (now < _retryAfterError || PreEcho.MechanicExecutionState.ActionsBlocked ||
                Service.Condition[ConditionFlag.BetweenAreas] || Service.Condition[ConditionFlag.BetweenAreas51] ||
                Service.LocalPlayer is not { IsDead: false } player)
            {
                LogDiag(now, ref _nextFoodDiagnostic, "FoodDiag",
                    now < _retryAfterError ? "跳过：异常退避中"
                    : PreEcho.MechanicExecutionState.ActionsBlocked ? "跳过：机制锁 ActionsBlocked"
                    : Service.Condition[ConditionFlag.BetweenAreas] || Service.Condition[ConditionFlag.BetweenAreas51] ? "跳过：过图/切层中"
                    : "跳过：角色未登入或已死亡");
                return;
            }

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

        if (!FsdItemExecutor.IsItemReadyWithCooldown(id))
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

        if (!TryResolveUsable(rawId, out uint baseId, out bool hq))
        {
            _medicinePolicy.CooldownObserved(now);
            var (nqCount, hqCount) = InventoryConsumables.CountByQuality(InventoryConsumables.BaseId(rawId));
            LogDiag(now, ref _nextMedicineDiagnostic, "MedDiag",
                $"跳过：药品未就绪 base={InventoryConsumables.BaseId(rawId)} " +
                $"nqStatus={FsdItemExecutor.ItemActionStatus(InventoryConsumables.BaseId(rawId), false)} " +
                $"hqStatus={FsdItemExecutor.ItemActionStatus(InventoryConsumables.BaseId(rawId), true)} " +
                $"背包NQ={nqCount} HQ={hqCount} HP={player.CurrentHp}/{player.MaxHp}");
            return;
        }

        bool accepted = FsdItemExecutor.UseItem(baseId, hq);
        _medicinePolicy.Attempted(now, accepted);
        LogDiag(now, ref _nextMedicineDiagnostic, "MedDiag",
            $"吃药 base={baseId}{(hq ? " HQ" : string.Empty)}, HP={player.CurrentHp}/{player.MaxHp}, accepted={accepted}");
        Service.Log.Debug($"[Medicine] Item={baseId}{(hq ? " (HQ)" : string.Empty)}, " +
            $"HP={player.CurrentHp}/{player.MaxHp}, accepted={accepted}");
    }

    private void UseFood(long now, IPlayerCharacter player, bool casting)
    {
        uint rawId = configuration.FoodItemId;
        if (rawId == 0) { LogDiag(now, ref _nextFoodDiagnostic, "FoodDiag", "跳过：未选择食物 FoodItemId=0"); return; }
        if (casting) { LogDiag(now, ref _nextFoodDiagnostic, "FoodDiag", "跳过：读条/施法中"); return; }
        if (now < _nextFoodAttempt)
        {
            LogDiag(now, ref _nextFoodDiagnostic, "FoodDiag", $"跳过：节流中 剩 {_nextFoodAttempt - now}ms");
            return;
        }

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
        if (hasFood && remaining > threshold)
        {
            LogDiag(now, ref _nextFoodDiagnostic, "FoodDiag",
                $"跳过：饱食剩余 {remaining:F0}s > 阈值 {threshold:F0}s");
            return;
        }

        if (!TryResolveUsable(rawId, out uint baseId, out bool hq))
        {
            _nextFoodAttempt = now + 2000;
            var (nqCount, hqCount) = InventoryConsumables.CountByQuality(InventoryConsumables.BaseId(rawId));
            LogDiag(now, ref _nextFoodDiagnostic, "FoodDiag",
                $"跳过：食物未就绪 base={InventoryConsumables.BaseId(rawId)} " +
                $"nqStatus={FsdItemExecutor.ItemActionStatus(InventoryConsumables.BaseId(rawId), false)} " +
                $"hqStatus={FsdItemExecutor.ItemActionStatus(InventoryConsumables.BaseId(rawId), true)} " +
                $"背包NQ={nqCount} HQ={hqCount}");
            return;
        }

        bool accepted = FsdItemExecutor.UseItem(baseId, hq);
        _nextFoodAttempt = now + (accepted ? 5000 : 2000);
        LogDiag(now, ref _nextFoodDiagnostic, "FoodDiag",
            $"进食 base={baseId}{(hq ? " HQ" : string.Empty)}, remaining={remaining:F0}s, accepted={accepted}");
        Service.Log.Debug($"[Food] Item={baseId}{(hq ? " (HQ)" : string.Empty)}, " +
            $"remaining={remaining:F0}s, accepted={accepted}");
    }

    /// <summary>
    /// 解析出真正可用的品质：配置里存的品质不就绪时退回另一品质
    /// （国服背包常只剩 HQ，而配置存的是 NQ 的 id，客户端会回「没有道具」）。
    /// </summary>
    private static bool TryResolveUsable(uint rawId, out uint baseId, out bool hq)
    {
        baseId = InventoryConsumables.BaseId(rawId);
        hq = InventoryConsumables.IsHq(rawId);
        if (baseId == 0) return false;
        if (FsdItemExecutor.IsItemReady(baseId, hq)) return true;
        if (FsdItemExecutor.IsItemReady(baseId, !hq))
        {
            hq = !hq;
            return true;
        }
        return false;
    }

    /// <summary>食药路径的诊断，限频 5 秒，同时写 Dalamud 日志与 FoodDiag.log。</summary>
    private static void LogDiag(long now, ref long next, string tag, string message)
    {
        if (now < next) return;
        next = now + 5000;
        Service.Log.Info($"[{tag}] {message}");
        try
        {
            string dir = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "XIVLauncherCN");
            Directory.CreateDirectory(dir);
            File.AppendAllText(Path.Combine(dir, "FoodDiag.log"),
                $"{DateTime.Now:HH:mm:ss.fff} [{tag}] {message}{Environment.NewLine}");
        }
        catch
        {
            // 诊断文件写不进去就算了，不影响主流程。
        }
    }
}
