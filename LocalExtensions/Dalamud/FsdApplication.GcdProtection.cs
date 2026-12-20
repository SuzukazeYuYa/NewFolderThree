using global::Dalamud.Bindings.ImGui;
using DeepDungeon.Fsd.Core;

namespace DeepDungeon.Fsd.Dalamud;

public sealed partial class FsdApplication
{
    public void DrawGcdProtectionSettings()
    {
        bool enabled = _settings.Farming.GcdStallProtection;
        if (ImGui.Checkbox("啟用 GCD 停滯保護##localGcdProtection", ref enabled))
        {
            _settings.Farming.GcdStallProtection = enabled;
            _settings.Save();
        }
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip("僅地宮內，選中敵人超過設定秒數沒打 GCD 時嘗試補一招。\n不需啟動 FSD；完全停手請關閉。");
        FsdSection.HintInline($"觸發次數：{_module.TriggerCounters?.Count(FeatureTriggerKind.GcdProtection) ?? 0}");
        if (ImGui.IsItemHovered() && _module.TriggerCounters?.SaveError is { } error)
            ImGui.SetTooltip(error);

        ImGui.BeginDisabled(!enabled);
        int seconds = GcdStallWatchdog.NormalizeWaitSeconds(_settings.Farming.GcdStallWaitSeconds);
        ImGui.SetNextItemWidth(130);
        if (ImGui.InputInt("等待秒數##localGcdWaitSeconds", ref seconds))
        {
            _settings.Farming.GcdStallWaitSeconds = Math.Clamp(seconds,
                GcdStallWatchdog.MinWaitSeconds, GcdStallWatchdog.MaxWaitSeconds);
            _settings.Save();
        }
        ImGui.EndDisabled();
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip("多久沒打 GCD 才補打一招。可設 1–300 秒，預設 6 秒。");

        FsdSection.Hint("依職業自動選擇可用的攻擊 GCD 補招；自動停手或手動停手期間不會介入。");
    }
}
