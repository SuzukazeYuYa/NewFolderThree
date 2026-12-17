using Dalamud.Bindings.ImGui;
using DeepDungeon.Fsd.Core;
using DeepDungeon.Fsd.Dalamud.GameState;
using DeepDungeon.Fsd.Dalamud.Runtime;
using DeepDungeon.Fsd.Dalamud.Runtime.Scenarios;

namespace DeepDungeon.Fsd.Dalamud;

internal partial class FsdEngine
{
    private (ulong Character, uint Dungeon, int BlockStart)? _pendingCurrentDuty;
    private long _nextContinuationHintAt;
    private string _lastContinuationBlocker = "";

    private void DrawCurrentDutyContinuation(bool enabled)
    {
        const string slotPopup = "原存檔槽位##fsf_continue_slot";
        CurrentDutyContinuation? current = null;
        ulong character = Service.PlayerState.ContentId;
        if (enabled && TryObserveContinuableDuty(out var observed))
            current = observed;

        bool inDungeonNow = DeepDungeonHelper.IsInDeepDungeonNow();
        // 人在深宮裡時按鈕一律可點：真的讀不到樓層就把原因顯示出來，
        // 不要留一個死灰按鈕讓玩家只能退本。
        ImGui.BeginDisabled(current == null && !(enabled && inDungeonNow));
        bool clicked = ImGui.Button("繼續探索##fsf_continue_current");
        ImGui.EndDisabled();
        if (current == null && enabled && inDungeonNow)
            DrawContinuationBlockerHint();
        if (clicked && current == null)
        {
            _dutyState?.Update(default!);
            if (TryObserveContinuableDuty(out var retried))
                current = retried;
            else
            {
                _farmingError = $"讀不到可接續的地宮樓層：{DescribeContinuationBlocker()}";
                Service.Log.Error($"[CurrentDuty] 現場接續失敗：{_farmingError}");
                return;
            }
        }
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
            ImGui.TextUnformatted($"請選擇本組入場時使用的存檔。通關後將驗證第 {live.BlockEndFloor + 1} 層。");
            bool first = ImGui.Button("存檔 1");
            ImGui.SameLine();
            bool second = ImGui.Button("存檔 2");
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

    // 現場接續以即時讀到的地宮／樓層為準，DutyState 只在讀不到導演資料時當備援：
    // 熱重載、意外中斷或快取剛好讀失敗時，只要人還在深宮裡就能接續，不需要退本重進。
    private bool TryObserveContinuableDuty(out CurrentDutyContinuation continuation)
    {
        continuation = default;
        if (!DeepDungeonHelper.TryReadLiveDuty(out uint dungeonId, out int floor))
        {
            if (dungeonId == 0)
            {
                if (_dutyState is not { IsInDuty: true } cached) return false;
                dungeonId = cached.DungeonId;
                floor = cached.Floor;
            }
            else if (floor <= 0 && _dutyState is { Floor: > 0 })
            {
                floor = _dutyState.Floor;
            }
        }
        return CurrentDutyContinuationPolicy.TryCreate(dungeonId, floor, out continuation, out _);
    }

    // 按鈕灰掉時把實際讀到的狀態寫在旁邊，並節流寫進日誌，避免只能猜原因。
    private void DrawContinuationBlockerHint()
    {
        string blocker = DescribeContinuationBlocker();
        ImGui.SameLine();
        ImGui.TextDisabled($"(無法接續：{blocker})");
        long now = Environment.TickCount64;
        if (blocker == _lastContinuationBlocker && now < _nextContinuationHintAt) return;
        _nextContinuationHintAt = now + 5000;
        _lastContinuationBlocker = blocker;
        Service.Log.Warning($"[CurrentDuty] 現場接續不可用：{blocker}");
    }

    private string DescribeContinuationBlocker()
    {
        bool live = DeepDungeonHelper.TryReadLiveDuty(out uint dungeonId, out int floor);
        string state = _dutyState is { } duty
            ? $"state(inDuty={duty.IsInDuty},dungeon={duty.DungeonId},floor={duty.Floor},transition={duty.IsTransitioning},error={duty.LastStateReadError})"
            : "state=null";
        return $"live={live}({dungeonId}/{floor}) {state} territory={Service.ClientState.TerritoryType}" +
            $" inDD={DeepDungeonHelper.IsInDeepDungeon()} character={Service.PlayerState.ContentId}" +
            $" clientTransition={DeepDungeon.Fsd.Dalamud.GameState.DutyState.IsClientTransitioning}";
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
            error = "FSD 已在運作中，不能重複接續。";
            return false;
        }
        if (_bridgeLeaveDutyContext != null || _bridgeDeleteSaveContext != null || _bridgeDeleteSaveFlow != null)
        {
            error = "目前有其他地宮操作正在進行，請稍後再接續。";
            return false;
        }

        EnsureGeneralAssists();
        // 先讓共用狀態對齊即時遊戲資料，熱重載或中斷後快取可能還沒趕上。
        _dutyState?.Update(default!);
        if (!TryObserveContinuableDuty(out var continuation))
        {
            error = DeepDungeonHelper.IsInDeepDungeon()
                ? "目前讀不到地宮樓層，請等角色載入完成後再接續。"
                : "目前不在可接續的地宮副本內。";
            return false;
        }
        if (DeepDungeon.Fsd.Dalamud.GameState.DutyState.IsClientTransitioning)
        {
            error = "目前仍在過圖，請等待層數穩定後再接續。";
            return false;
        }
        if (continuation.DungeonId is 1 or 2 && Service.LocalPlayer?.ClassJob.RowId is not (23 or 31 or 38))
        {
            error = "死宮／天宮死靈術士（成就）模式僅支援機工士、吟遊詩人、舞者。";
            return false;
        }
        if (continuation.RequiresSaveSlot && sourceSlot is not (0 or 1))
        {
            error = "請確認本組入場使用的原存檔槽位。";
            return false;
        }

        if (_dutyState is not { } dutyState)
        {
            error = "共用副本狀態尚未初始化，請晚一點再接續。";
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
                _configuration, _encounters, dutyState, _logMessageSource,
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
            error = $"現場接續啟動失敗：{ex.Message}";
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
        error = _farmingError ?? "現場接續未能啟動。";
        return false;
    }
}
