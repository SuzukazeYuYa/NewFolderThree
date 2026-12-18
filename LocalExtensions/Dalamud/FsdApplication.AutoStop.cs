using System.Numerics;
using global::Dalamud.Bindings.ImGui;
using DeepDungeon.Fsd.Core;

namespace DeepDungeon.Fsd.Dalamud;

public sealed partial class FsdApplication
{
    private static readonly Vector4 AutoStopIdleColor = new(0.6f, 0.6f, 0.6f, 1f);
    private static readonly Vector4 AutoStopHoldColor = new(1f, 0.75f, 0.35f, 1f);

    public void DrawAutoStopSettings()
    {
        ImGui.TextWrapped("偵測到敵方讀條指定技能時立刻停手，等對應 buff 消失後再繼續輸出。名稱需與遊戲內技能／狀態名稱一致。");

        var farming = _settings.Farming;
        bool enabled = farming.AutoStopEnabled;
        if (ImGui.Checkbox("啟用自動停手##autoStopEnabled", ref enabled))
        {
            farming.AutoStopEnabled = enabled;
            _settings.Save();
        }
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip("停手期間仍然移動、閃避與處理機制，只是不打敵人；關閉後立即恢復原本輸出。");

        int mode = farming.AutoStopTargetMode is (int)AutoStopTargetMode.SelectSelf ? 1 : 0;
        ImGui.SetNextItemWidth(160);
        if (ImGui.Combo("停手方式##autoStopMode", ref mode, "取消目標\0選中自己\0", 2))
        {
            farming.AutoStopTargetMode = mode;
            _settings.Save();
        }
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip("取消目標：直接清掉當前目標。\n選中自己：把目標移到自機身上，輸出外掛自然不會打敵人。");

        ImGui.Spacing();
        ImGui.TextUnformatted("技能名稱（敵方讀條）");
        string skills = farming.AutoStopSkillNames ?? string.Empty;
        ImGui.SetNextItemWidth(-1);
        if (ImGui.InputTextMultiline("##autoStopSkillNames", ref skills, 2000, new Vector2(-1, 60)))
            farming.AutoStopSkillNames = skills;
        if (ImGui.IsItemDeactivatedAfterEdit()) _settings.Save();
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip("多個名稱用逗號、頓號、分號或換行分隔，例如：\n無敵, 大漩涡");

        ImGui.TextUnformatted("Buff 名稱（等它消失）");
        string buffs = farming.AutoStopBuffNames ?? string.Empty;
        ImGui.SetNextItemWidth(-1);
        if (ImGui.InputTextMultiline("##autoStopBuffNames", ref buffs, 2000, new Vector2(-1, 60)))
            farming.AutoStopBuffNames = buffs;
        if (ImGui.IsItemDeactivatedAfterEdit()) _settings.Save();
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip("停手後持續檢查自機與附近敵人身上的狀態，全部消失才恢復輸出。\n名稱留空時，讀條結束就直接恢復。");

        int hold = AutoStopWatchdog.NormalizeHoldSeconds(farming.AutoStopMaxHoldSeconds);
        ImGui.SetNextItemWidth(130);
        if (ImGui.InputInt("最長等待秒數##autoStopHoldSeconds", ref hold, 5, 30))
        {
            farming.AutoStopMaxHoldSeconds = AutoStopWatchdog.NormalizeHoldSeconds(hold);
            _settings.Save();
        }
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip($"Buff 一直不消失時最多等多久就恢復輸出，避免名稱填錯造成永久停手。可設 {AutoStopWatchdog.MinHoldSeconds}–{AutoStopWatchdog.MaxHoldSeconds} 秒。");

        ImGui.Spacing();
        ImGui.Separator();
        ImGui.Spacing();

        bool holding = AutoStopGuard.Holding;
        string status = holding
            ? $"停手中：{AutoStopGuard.Status}"
            : "目前未停手";
        ImGui.TextColored(holding ? AutoStopHoldColor : AutoStopIdleColor, status);
    }
}
