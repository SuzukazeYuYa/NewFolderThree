using global::Dalamud.Bindings.ImGui;
using DeepDungeon.Fsd.Core;

namespace DeepDungeon.Fsd.Dalamud;

public sealed partial class FsdApplication
{
    public void DrawGcdProtectionSettings()
    {
        bool enabled = _settings.Farming.GcdStallProtection;
        if (ImGui.Checkbox("启用 GCD 停滞保护##localGcdProtection", ref enabled))
        {
            _settings.Farming.GcdStallProtection = enabled;
            _settings.Save();
        }
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip("仅深层迷宫内，选中敌人超过设定秒数没打 GCD 时尝试补一招。\n不需启动 FSD；完全停手请关闭。");
        FsdSection.HintInline($"触发次数：{_module.TriggerCounters?.Count(FeatureTriggerKind.GcdProtection) ?? 0}");
        if (ImGui.IsItemHovered() && _module.TriggerCounters?.SaveError is { } error)
            ImGui.SetTooltip(error);

        ImGui.BeginDisabled(!enabled);
        int seconds = GcdStallWatchdog.NormalizeWaitSeconds(_settings.Farming.GcdStallWaitSeconds);
        ImGui.SetNextItemWidth(130);
        if (ImGui.InputInt("等待秒数##localGcdWaitSeconds", ref seconds))
        {
            _settings.Farming.GcdStallWaitSeconds = Math.Clamp(seconds,
                GcdStallWatchdog.MinWaitSeconds, GcdStallWatchdog.MaxWaitSeconds);
            _settings.Save();
        }
        ImGui.EndDisabled();
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip("多久没打 GCD 才补打一招。可设 1–300 秒，默认 6 秒。");

        FsdSection.Hint("依职业自动选择可用的攻击 GCD 补招；自动停手或手动停手期间不会介入。");
    }
}
