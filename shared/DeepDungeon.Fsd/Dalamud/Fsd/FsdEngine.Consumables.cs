using System;
using System.Collections.Generic;
using DeepDungeon.Fsd.Dalamud.GameState;
using DeepDungeon.Fsd.Dalamud.Items;
using global::Dalamud.Bindings.ImGui;

namespace DeepDungeon.Fsd.Dalamud;

internal partial class FsdEngine
{
    /// <summary>食药设置里所有下拉/滑条的统一宽度，保证左侧对齐。</summary>
    private const float ConsumableControlWidth = 260f;

    private static readonly string[] EmptyChoiceLabels = ["（未选择）"];
    private static readonly uint[] EmptyChoiceIds = [0u];

    private DateTime _nextConsumableScan;
    private List<InventoryConsumables.Entry> _medicineChoices = [];
    private List<InventoryConsumables.Entry> _foodChoices = [];
    private string[] _medicineLabels = EmptyChoiceLabels;
    private uint[] _medicineIds = EmptyChoiceIds;
    private string[] _foodLabels = EmptyChoiceLabels;
    private uint[] _foodIds = EmptyChoiceIds;

    /// <summary>玩家自选药品：非深宫自带那 4 种药的背包药品，血量低于阈值时自动使用。</summary>
    private void DrawOtherMedicineSettings()
    {
        ImGui.TextDisabled("其他药物（背包自选，不含深宫自带药）");

        bool enabled = _configuration.AutoUseOtherMedicine;
        if (ImGui.Checkbox("自动使用其他药物##fsdOtherMedicine", ref enabled))
        {
            _configuration.AutoUseOtherMedicine = enabled;
            _configuration.Save();
        }
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip("从背包里挑一件药品（不含深层迷宫自带的那几种恢复药），\n血量低于下方阈值时自动使用。");

        ImGui.BeginDisabled(!enabled);

        RefreshConsumableChoices();
        (_medicineLabels, _medicineIds) = BuildChoices(_medicineChoices, _configuration.OtherMedicineItemId);

        int index = Math.Max(0, Array.IndexOf(_medicineIds, _configuration.OtherMedicineItemId));
        ImGui.SetNextItemWidth(ConsumableControlWidth);
        if (ImGui.Combo("药物##fsdOtherMedicineItem", ref index, _medicineLabels, _medicineLabels.Length))
        {
            _configuration.OtherMedicineItemId = _medicineIds[index];
            _configuration.Save();
        }

        int threshold = _configuration.OtherMedicineHpThresholdPercent;
        ImGui.SetNextItemWidth(ConsumableControlWidth);
        if (ImGui.SliderInt("血量阈值 (%)##fsdOtherMedicineThreshold", ref threshold, 1, 99, "%d", ImGuiSliderFlags.AlwaysClamp))
        {
            _configuration.OtherMedicineHpThresholdPercent = threshold;
            _configuration.Save();
        }

        ImGui.EndDisabled();

        ImGui.TextDisabled(_medicineChoices.Count == 0
            ? "背包内没有可用的其他药品。"
            : $"背包药品 {_medicineChoices.Count} 项；血量低于 {threshold}% 时自动使用。");
        ImGui.Spacing();
    }

    /// <summary>玩家自选食物：饱食剩余时间低于设定分钟数时自动进食。</summary>
    private void DrawFoodSettings()
    {
        ImGui.TextDisabled("食物（背包自选）");

        bool enabled = _configuration.AutoUseFood;
        if (ImGui.Checkbox("自动使用食物##fsdAutoFood", ref enabled))
        {
            _configuration.AutoUseFood = enabled;
            _configuration.Save();
        }
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip("从背包里挑一件食物，饱食剩余时间低于设定值时自动进食。");

        ImGui.BeginDisabled(!enabled);

        RefreshConsumableChoices();
        (_foodLabels, _foodIds) = BuildChoices(_foodChoices, _configuration.FoodItemId);

        int index = Math.Max(0, Array.IndexOf(_foodIds, _configuration.FoodItemId));
        ImGui.SetNextItemWidth(ConsumableControlWidth);
        if (ImGui.Combo("食物##fsdFoodItem", ref index, _foodLabels, _foodLabels.Length))
        {
            _configuration.FoodItemId = _foodIds[index];
            _configuration.Save();
        }

        int minutes = _configuration.FoodRefreshMinutes;
        ImGui.SetNextItemWidth(ConsumableControlWidth);
        if (ImGui.InputInt("剩余分钟数##fsdFoodMinutes", ref minutes, 1, 5))
        {
            _configuration.FoodRefreshMinutes = Math.Clamp(minutes, 1, 60);
            _configuration.Save();
        }

        ImGui.EndDisabled();

        ImGui.TextDisabled(_foodChoices.Count == 0
            ? "背包内没有可用的食物。"
            : $"背包食物 {_foodChoices.Count} 项；{CurrentFoodText()}");
    }

    private static string CurrentFoodText()
    {
        if (Service.LocalPlayer is not { } player) return "当前未登录角色。";
        foreach (var status in player.StatusList)
        {
            if (status.StatusId != FsdStatusIds.WellFed) continue;
            return $"当前饱食剩余 {TimeSpan.FromSeconds(Math.Max(0f, status.RemainingTime)):mm\\:ss}。";
        }
        return "当前没有饱食状态。";
    }

    private void RefreshConsumableChoices()
    {
        if (DateTime.UtcNow < _nextConsumableScan) return;

        _nextConsumableScan = DateTime.UtcNow.AddSeconds(2);

        var excluded = new HashSet<uint>();
        foreach (var dungeon in DungeonCatalog.All)
        {
            if (dungeon.RecoveryPotionItemId != 0)
                excluded.Add(dungeon.RecoveryPotionItemId);
        }

        _medicineChoices = InventoryConsumables.Collect(food: false, excluded);
        _foodChoices = InventoryConsumables.Collect(food: true, excluded);
    }

    private static (string[] Labels, uint[] Ids) BuildChoices(List<InventoryConsumables.Entry> entries, uint selectedId)
    {
        var labels = new List<string>(entries.Count + 2) { "（未选择）" };
        var ids = new List<uint>(entries.Count + 2) { 0u };

        foreach (var entry in entries)
        {
            labels.Add($"{entry.Name}{(entry.Hq ? "（HQ）" : string.Empty)} ×{entry.Count}");
            ids.Add(entry.RawItemId);
        }

        if (selectedId != 0 && !ids.Contains(selectedId))
        {
            labels.Add($"已选：{InventoryConsumables.Describe(selectedId)}（背包内已无）");
            ids.Add(selectedId);
        }

        return (labels.ToArray(), ids.ToArray());
    }
}
