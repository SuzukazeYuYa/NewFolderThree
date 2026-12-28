using Dalamud.Bindings.ImGui;
using DeepDungeon.Fsd.Core;
using DeepDungeon.Fsd.Dalamud.GameState;
using DeepDungeon.Fsd.Dalamud.Runtime;
using DeepDungeon.Fsd.Dalamud.Runtime.Scenarios;

namespace DeepDungeon.Fsd.Dalamud;

internal partial class FsdEngine
{
    private (ulong Character, uint Dungeon, int BlockStart)? _pendingCurrentDuty;

    private void DrawCurrentDutyContinuation(bool enabled)
    {
        const string slotPopup = "原存档槽位##fsf_continue_slot";
        CurrentDutyContinuation? current = null;
        ulong character = Service.PlayerState.ContentId;
        if (enabled && character != 0 && _dutyState is { IsInDuty: true, IsTransitioning: false } duty &&
            !DeepDungeon.Fsd.Dalamud.GameState.DutyState.IsClientTransitioning &&
            CurrentDutyContinuationPolicy.TryCreate(duty.DungeonId, duty.Floor, out var observed, out _))
            current = observed;

        ImGui.BeginDisabled(current == null);
        bool clicked = ImGui.Button("继续探索##fsf_continue_current");
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip("在其他区域启动会使用游戏传送，可能消耗金币或传送券。抵达后自动导航至入口并交谈。");
        ImGui.EndDisabled();
        if (clicked && current is { } continuation)
        {
            if (!continuation.RequiresSaveSlot)
            {
                ContinueCurrentDuty(null);
                return;
            }
            _pendingCurrentDuty = (character, continuation.DungeonId, continuation.BlockStartFloor);
            ImGui.OpenPopup(slotPopup);
        }

        if (!ImGui.BeginPopup(slotPopup)) return;
        try
        {
            if (current is not { RequiresSaveSlot: true } live ||
                _pendingCurrentDuty != (character, live.DungeonId, live.BlockStartFloor))
            {
                ImGui.CloseCurrentPopup();
                return;
            }
            ImGui.TextUnformatted($"请选择本组入场时使用的存档。通关后将验证第 {live.BlockEndFloor + 1} 层。");
            bool first = ImGui.Button("存档 1");
            ImGui.SameLine();
            bool second = ImGui.Button("存档 2");
            ImGui.SameLine();
            bool cancel = ImGui.Button("取消");
            if (first || second || cancel)
            {
                ImGui.CloseCurrentPopup();
                if (!cancel) ContinueCurrentDuty(first ? 0 : 1);
            }
        }
        finally
        {
            ImGui.EndPopup();
        }
    }

    private void ContinueCurrentDuty(int? sourceSlot)
    {
        if (TryContinueCurrentDuty(sourceSlot, out var error))
            _farmingError = null;
        else
        {
            _farmingError = error;
            Service.Log.Warning($"[Necromancer] Current-duty continuation rejected: {error}");
        }
    }

    private bool TryContinueCurrentDuty(int? sourceSlot, out string error)
    {
        _runLogExportNotice = null;
        _runLogExportFailed = false;

        if (_tryAuthorizeFsdStart is not null && !_tryAuthorizeFsdStart(out _))
        {
            error = HostDeniedFsdStartError;
            return false;
        }
        if (_ddHost?.FsdActive == true)
        {
            error = "FSD 已在运作中，不能重复接续。";
            return false;
        }
        if (_bridgeLeaveDutyContext != null || _bridgeDeleteSaveContext != null || _bridgeDeleteSaveFlow != null)
        {
            error = "目前有其他深层迷宫操作正在进行，请稍后再接续。";
            return false;
        }

        EnsureGeneralAssists();
        if (_dutyState is not { IsInDuty: true } duty)
        {
            error = "目前不在可接续的深层迷宫副本内。";
            return false;
        }
        if (duty.IsTransitioning || DeepDungeon.Fsd.Dalamud.GameState.DutyState.IsClientTransitioning)
        {
            error = "目前仍在过图，请等待层数稳定后再接续。";
            return false;
        }
        if (!CurrentDutyContinuationPolicy.TryCreate(duty.DungeonId, duty.Floor,
                out var continuation, out error))
            return false;
        if (continuation.DungeonId is 1 or 2 && Service.LocalPlayer?.ClassJob.RowId is not (23 or 31 or 38))
        {
            error = "死宫／天宫死灵术士（成就）模式仅支持机工士、吟游诗人、舞者。";
            return false;
        }
        if (continuation.RequiresSaveSlot && sourceSlot is not (0 or 1))
        {
            error = "请确认本组入场使用的原存档槽位。";
            return false;
        }

        if (!_detailedMapCatalogManager.TryAcquireRunSnapshot(
                useDetailedMap: false, scenarioKey: null,
                out DetailedMapRunSnapshot detailedMapSnapshot, out error))
            return false;

        var plan = new FarmingPlan(
            FarmingMode.DeepProgression, SaveUse.Create, continuation.BlockStartFloor,
            TargetCycles: 1, Infinite: false,
            BandedEnabled: false, OpenGold: true, OpenSilver: true, OpenBronze: false)
        {
            DungeonId = continuation.DungeonId,
            ContinuesExistingProgress = true
        };
        var session = new FarmingSession(plan, continuationSlot: sourceSlot);
        bool firstScenario = true;

        try
        {
            _executionLease.Acquire();
            _ddHost ??= new RunHost(
                _configuration, _encounters, _dutyState, _logMessageSource, _hostVersion,
                _floorEvidenceObserver, _runTelemetryObserver,
                _spinBossMovementFactory, _movementSpeedProvider);
            _ddHost.StartFsd(
                () =>
                {
                    if (firstScenario)
                    {
                        firstScenario = false;
                        return new FarmingScenario(session, continuation);
                    }
                    return CreateLocalFarmingScenario(session);
                },
                targetLoops: 1, infinite: false, detailedMapRunSnapshot: detailedMapSnapshot);
        }
        catch (Exception ex)
        {
            _detailedMapCatalogManager.ReleaseRunSnapshot();
            if (_executionLease.IsHeld) _executionLease.Release();
            error = $"现场接续启动失败：{ex.Message}";
            Service.Log.Error($"[FsdEngine] Current-duty continuation failed: {ex}");
            return false;
        }

        if (_ddHost.FsdActive)
        {
            error = string.Empty;
            return true;
        }

        _detailedMapCatalogManager.ReleaseRunSnapshot();
        if (_executionLease.IsHeld) _executionLease.Release();
        error = _farmingError ?? "现场接续未能启动。";
        return false;
    }
}
