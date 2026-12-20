using System.Numerics;
using global::Dalamud.Bindings.ImGui;
using DeepDungeon.Fsd.Core;
using DeepDungeon.Fsd.Runtime;

namespace DeepDungeon.Fsd.Dalamud;

public sealed partial class FsdApplication
{
    private static readonly Vector4 AutoStopIdleColor = new(0.6f, 0.6f, 0.6f, 1f);
    private static readonly Vector4 AutoStopHoldColor = new(1f, 0.75f, 0.35f, 1f);

    public void DrawAutoStopSettings()
    {
        FsdSection.Hint("每條規則是一組「技能 → buff」：偵測到敵方讀條該技能就立刻停手，等這一條規則的 buff 消失後再繼續輸出。名稱需與遊戲內技能／狀態名稱一致。");

        var farming = _settings.Farming;
        bool enabled = farming.AutoStopEnabled;
        if (ImGui.Checkbox("啟用自動停手##autoStopEnabled", ref enabled))
        {
            farming.AutoStopEnabled = enabled;
            _settings.Save();
        }
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip("停手期間仍然移動、閃避與處理機制，只是不打敵人；關閉後立即恢復原本輸出。");

        ImGui.BeginDisabled(!enabled);
        int mode = farming.AutoStopTargetMode is (int)AutoStopTargetMode.SelectSelf ? 1 : 0;
        ImGui.SetNextItemWidth(160);
        if (ImGui.Combo("停手方式##autoStopMode", ref mode, "取消目標\0選中自己\0", 2))
        {
            farming.AutoStopTargetMode = mode;
            _settings.Save();
        }
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip("取消目標：直接清掉當前目標。\n選中自己：把目標移到自機身上，輸出外掛自然不會打敵人。");

        int hold = AutoStopRuleTracker.NormalizeHoldSeconds(farming.AutoStopMaxHoldSeconds);
        ImGui.SetNextItemWidth(130);
        if (ImGui.InputInt("最長等待秒數##autoStopHoldSeconds", ref hold, 5, 30))
        {
            farming.AutoStopMaxHoldSeconds = AutoStopRuleTracker.NormalizeHoldSeconds(hold);
            _settings.Save();
        }
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip($"單條規則的 buff 一直不消失時最多等多久就恢復輸出，避免名稱填錯造成永久停手。可設 {AutoStopRuleTracker.MinHoldSeconds}–{AutoStopRuleTracker.MaxHoldSeconds} 秒。");
        ImGui.EndDisabled();

        ImGui.Spacing();

        var rules = farming.AutoStopRules ??= new List<AutoStopRule>();
        ImGui.TextDisabled($"規則列表（{rules.Count}）");
        if (rules.Count == 0)
            FsdSection.Hint("尚未新增規則；沒有規則時不會停手。");

        int removeAt = -1;
        for (int i = 0; i < rules.Count; i++)
        {
            var rule = rules[i];
            ImGui.PushID(i);

            string skill = rule.Skill ?? string.Empty;
            ImGui.SetNextItemWidth(190);
            if (ImGui.InputTextWithHint("##autoStopRuleSkill", "敵方技能名稱", ref skill, 200))
                rule.Skill = skill;
            if (ImGui.IsItemDeactivatedAfterEdit()) _settings.Save();
            if (ImGui.IsItemHovered())
                ImGui.SetTooltip("敵方讀條技能名稱，多個用逗號或頓號分隔。");

            ImGui.SameLine();
            string buff = rule.Buff ?? string.Empty;
            ImGui.SetNextItemWidth(190);
            if (ImGui.InputTextWithHint("##autoStopRuleBuff", "要等待消失的 buff", ref buff, 200))
                rule.Buff = buff;
            if (ImGui.IsItemDeactivatedAfterEdit()) _settings.Save();
            if (ImGui.IsItemHovered())
                ImGui.SetTooltip("這條技能要等它消失的 buff 名稱，多個用逗號或頓號分隔。\n留空時讀條結束就直接恢復。");

            ImGui.SameLine();
            if (ImGui.Button($"刪除##autoStopRuleRemove{i}")) removeAt = i;

            ImGui.PopID();
        }

        if (removeAt >= 0)
        {
            rules.RemoveAt(removeAt);
            _settings.Save();
        }

        if (ImGui.Button("新增規則"))
        {
            rules.Add(new AutoStopRule());
            _settings.Save();
        }
        ImGui.SameLine();
        if (ImGui.Button("清空規則"))
        {
            rules.Clear();
            _settings.Save();
        }

        ImGui.Spacing();

        bool holding = AutoStopGuard.Holding;
        ImGui.TextColored(holding ? AutoStopHoldColor : AutoStopIdleColor,
            holding ? $"停手中：{AutoStopGuard.Status}" : "目前未停手");
    }
}
