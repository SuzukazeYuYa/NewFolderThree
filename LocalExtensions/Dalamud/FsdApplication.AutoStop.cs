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
        FsdSection.Hint("每条规则是一组“技能 → buff”：侦测到敌方读条该技能就立刻停手，等这一条规则的 buff 消失后再继续输出。名称需与游戏内技能／状态名称一致。");

        var farming = _settings.Farming;
        bool enabled = farming.AutoStopEnabled;
        if (ImGui.Checkbox("启用自动停手##autoStopEnabled", ref enabled))
        {
            farming.AutoStopEnabled = enabled;
            _settings.Save();
        }
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip("停手期间仍然移动、闪避与处理机制，只是不打敌人；关闭后立即恢复原本输出。");

        ImGui.BeginDisabled(!enabled);
        int mode = farming.AutoStopTargetMode is (int)AutoStopTargetMode.SelectSelf ? 1 : 0;
        ImGui.SetNextItemWidth(160);
        if (ImGui.Combo("停手方式##autoStopMode", ref mode, "取消目标\0选中自己\0", 2))
        {
            farming.AutoStopTargetMode = mode;
            _settings.Save();
        }
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip("取消目标：直接清掉当前目标。\n选中自己：把目标移到自己身上，输出插件自然不会打敌人。");

        int hold = AutoStopRuleTracker.NormalizeHoldSeconds(farming.AutoStopMaxHoldSeconds);
        ImGui.SetNextItemWidth(130);
        if (ImGui.InputInt("最长等待秒数##autoStopHoldSeconds", ref hold, 5, 30))
        {
            farming.AutoStopMaxHoldSeconds = AutoStopRuleTracker.NormalizeHoldSeconds(hold);
            _settings.Save();
        }
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip($"单条规则的 buff 一直不消失时最多等多久就恢复输出，避免名称填错造成永久停手。可设 {AutoStopRuleTracker.MinHoldSeconds}–{AutoStopRuleTracker.MaxHoldSeconds} 秒。");
        ImGui.EndDisabled();

        ImGui.Spacing();

        var rules = farming.AutoStopRules ??= new List<AutoStopRule>();
        ImGui.TextDisabled($"规则列表（{rules.Count}）");
        if (rules.Count == 0)
            FsdSection.Hint("尚未新增规则；没有规则时不会停手。");

        int removeAt = -1;
        for (int i = 0; i < rules.Count; i++)
        {
            var rule = rules[i];
            ImGui.PushID(i);

            string skill = rule.Skill ?? string.Empty;
            ImGui.SetNextItemWidth(190);
            if (ImGui.InputTextWithHint("##autoStopRuleSkill", "敌方技能名称", ref skill, 200))
                rule.Skill = skill;
            if (ImGui.IsItemDeactivatedAfterEdit()) _settings.Save();
            if (ImGui.IsItemHovered())
                ImGui.SetTooltip("敌方读条技能名称，多个用逗号或顿号分隔。");

            ImGui.SameLine();
            string buff = rule.Buff ?? string.Empty;
            ImGui.SetNextItemWidth(190);
            if (ImGui.InputTextWithHint("##autoStopRuleBuff", "要等待消失的 buff", ref buff, 200))
                rule.Buff = buff;
            if (ImGui.IsItemDeactivatedAfterEdit()) _settings.Save();
            if (ImGui.IsItemHovered())
                ImGui.SetTooltip("这条技能要等它消失的 buff 名称，多个用逗号或顿号分隔。\n留空时读条结束就直接恢复。");

            ImGui.SameLine();
            if (ImGui.Button($"删除##autoStopRuleRemove{i}")) removeAt = i;

            ImGui.PopID();
        }

        if (removeAt >= 0)
        {
            rules.RemoveAt(removeAt);
            _settings.Save();
        }

        if (ImGui.Button("新增规则"))
        {
            rules.Add(new AutoStopRule());
            _settings.Save();
        }
        ImGui.SameLine();
        if (ImGui.Button("清空规则"))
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
