using DeepDungeon.Fsd.Core;
using DeepDungeon.Fsd.Runtime;
using DeepDungeon.Fsd.Dalamud.Runtime.Scenarios;
using global::Dalamud.Bindings.ImGui;

namespace DeepDungeon.Fsd.Dalamud;

internal partial class FsdEngine
{
    private FarmingScenario CreateLocalFarmingScenario(FarmingSession session) =>
        new FarmingScenario(session).WithGripTracker(_aetherpoolTracker);

    private bool DrawStrengthSaveSource()
    {
        var settings = _configuration.Farming;
        bool prepared = !settings.RelicMaterial && settings.Mode == FarmingMode.Aetherpool;
        if (settings.DungeonId == 4 && (settings.RelicMaterial || prepared))
        {
            if (ImGui.Checkbox("使用准备存档##strengthPrepared", ref prepared))
            {
                settings.RelicMaterial = !prepared;
                settings.Mode = prepared ? FarmingMode.Aetherpool : FarmingMode.Hoard;
                _configuration.Save();
                _farmingError = null;
            }
            if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
                ImGui.SetTooltip("使用已有存档采集并保留原档；取消勾选则从 21 层新建循环，可兑换聚魔柄。");
        }
        return prepared;
    }

    private void DrawGripExchangeSettings(bool running, FarmingMode mode)
    {
        if (mode != FarmingMode.Hoard) return;
        var settings = _configuration.Farming;
        var stored = settings.GripExchange;
        bool relic = settings.RelicMaterial;
        bool enabled = relic ? !settings.RelicStrengthOnly : stored?.EnabledForHoard == true;
        ImGui.BeginDisabled(running);
        if (relic)
        {
            bool only = settings.RelicStrengthOnly;
            if (ImGui.Checkbox("不兑换聚魔柄##relicStrengthOnly", ref only))
            {
                settings.RelicStrengthOnly = only;
                enabled = !only;
                _configuration.Save();
            }
            if (ImGui.IsItemHovered()) ImGui.SetTooltip("勾选后跳过聚魔柄兑换，照常刷强化。");
        }
        if (!relic && ImGui.Checkbox("出本后自动制作聚魔柄##gripAuto", ref enabled))
        {
            settings.GripExchange ??= new();
            settings.GripExchange.EnabledForHoard = enabled;
            _configuration.Save();
        }
        if (!relic && _fsfScenarioIndex != 0)
            ImGui.TextWrapped("自动制作聚魔柄目前只接入朝圣 21–30；31–40 仍按原挖宝流程执行。");
        if (enabled)
        {
            var options = stored?.ToOptions() ?? new GripExchangeOptions();
            int threshold = options.Threshold, count = options.BatchCount;
            ImGui.SetNextItemWidth(50);
            if (ImGui.InputInt("兑换门槛##gripThreshold", ref threshold))
            {
                settings.GripExchange ??= new();
                settings.GripExchange.Threshold = AetherpoolExchangePolicy.NormalizeThreshold(threshold);
                _configuration.Save();
            }
            ImGui.SetNextItemWidth(50);
            if (ImGui.InputInt("兑换数量上限##gripBatch", ref count))
            {
                settings.GripExchange ??= new();
                settings.GripExchange.BatchCount = AetherpoolExchangePolicy.NormalizeCount(count);
                _configuration.Save();
            }
            ImGui.TextWrapped("武器和防具都达到门槛才兑换。每批会保留再次入场所需的强化，实际数量可能较少。");
        }
        if (relic && settings.DungeonId == 2)
            ImGui.TextWrapped("魔石：普通层溢出时使用；30层 Boss 战依冷却逐颗用完。");
        ImGui.EndDisabled();
        if (_aetherpoolTracker.TryGet(settings.DungeonId, out var state))
            ImGui.TextWrapped($"聚魔强化：武器 +{state.Weapon?.ToString() ?? "?"}／防具 +{state.Armor?.ToString() ?? "?"}（{state.Source}）");
        else ImGui.TextWrapped("聚魔强化：尚无本角色的有效读数。");
        if (enabled) ImGui.TextWrapped("未启用导航时，请先靠近兑换 NPC。");
    }

    private FsdControlResult StartRelicFarming(FsdStartRequest request, uint dungeon)
    {
        if (request.StopAfterFloor.HasValue || request.DiagnosticStartFloor.HasValue || request.ResumeSlot.HasValue ||
            request.HoldOnFailure || request.HoldAfterClear || request.Scenario == FsdStartScenario.ControlledSurvey)
            return new(false, "聚魔柄循环不能混用诊断、续用槽位或保留现场参数。");
        if (dungeon is 1 or 2 && Service.LocalPlayer?.ClassJob.RowId is not (23 or 31 or 38))
            return new(false, "死宫／天宫须使用机工士、吟游诗人或舞者。");
        var p = _configuration.Farming.GetRelicMaterialPreferences();
        if (!RelicFarmingPolicy.TryCreate(dungeon, SaveUse.Create,
                _configuration.Farming.GetRelicStartFloor(), p.Cycles, p.Infinite,
                new(p.BandedEnabled == true, p.OpenGold, p.OpenSilver, p.OpenBronze), out var plan, out var error))
            return new(false, error);
        plan = TaskContinuationPolicy.WithRetention(ConfigureGripExchange(plan!), p.KeepSave) with
        {
            ContinueOnFailure = p.ContinueOnFailure
        };
        var session = new FarmingSession(plan)
        {
            IsPausedSlotProtected = slot => IsPausedSlotProtected(dungeon, slot)
        };
        string? key = DetailedMapUsagePolicy.ScenarioKey(plan);
        bool started = TryStartOutsideDutyFsd(() => CreateLocalFarmingScenario(session), plan.TargetCycles, plan.Infinite, key, out error);
        if (started) { _farmingError = null; _configuration.Save(); }
        return new(started, error);
    }

    private FarmingPlan ConfigureGripExchange(FarmingPlan plan) =>
        _configuration.Farming.ConfigureGripExchange(plan);

    private void DrawRelicPresetSelection()
    {
        var settings = _configuration.Farming;
        if (settings.DungeonId == 1)
        {
            string[] labels = ["51–60 层", "1–50 层"];
            int preset = settings.RelicPotd1To50 ? 1 : 0;
            ImGui.SetNextItemWidth(180);
            if (ImGui.Combo("强化层段##relicPreset", ref preset, labels, labels.Length))
            {
                settings.RelicPotd1To50 = preset == 1;
                _configuration.Save();
                _farmingError = null;
            }
        }
        int start = settings.GetRelicStartFloor();
        int end = settings.DungeonId == 1 && start == 1 ? 50 : start + 9;
        ImGui.TextWrapped($"{start}–{end} 层为一轮，到达终点才计次。中途出本接续原档。\n 失败后能续打则续打，不能续打才清理本任务档重开。");
    }
}
