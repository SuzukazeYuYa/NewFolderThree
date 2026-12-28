using System.Numerics;
using Dalamud.Game.ClientState.Conditions;
using DeepDungeon.Fsd.Core;
using DeepDungeon.Fsd.Dalamud.GameState;
using DeepDungeon.Fsd.Dalamud.Runtime.Navigation;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.Game.UI;
using FFXIVClientStructs.FFXIV.Client.UI;
using FFXIVClientStructs.FFXIV.Component.GUI;
using Gameplay.Dalamud.Movement;
using Gameplay.Dalamud.World;
using PreEcho;
using OmenTools.Extensions;
using OmenTools.Interop.Game.ExecuteCommand.Implementations;

namespace DeepDungeon.Fsd.Dalamud.Runtime.Entry;

internal sealed class DungeonEntranceTravel(DungeonData dungeon, RunContext context) : IDisposable
{
    private const uint MountRoulette = 9;
    private const long MovementReadyDelayMs = 500;
    private const long TravelTimeoutMs = 180_000;
    private const long TeleportTimeoutMs = 45_000;
    private const long ActionRetryMs = 1_500;
    private const long RelayDialogStepDelayMs = 400;
    private const long RelayDialogRetryMs = 2_000;
    private const float DirectWalkHandoffDistance = 5.0f;
    private static readonly NavigationRange EntranceApproachRange = new(2.0f);

    private readonly NavigationHelper _navigation = new(context.Navigator);
    private readonly DirectMovementController _directWalk = new("dungeon entrance travel")
    {
        Precision = 0.05f,
        ClampFinalStep = true
    };
    private long _startedAt = Environment.TickCount64;
    private long? _teleportRequestedAt;
    private long? _movableSince;
    private long _nextActionAt;
    private bool _loggedRoute;
    private bool _loggedRelayRoute;
    private bool _relayDirectFallback;
    private bool _relayDialogActive;
    private long _relayInteractedAt;
    private long? _relayConfirmedAt;
    private long _nextDutyBindWarnAt;
    private long? _meshWait;
    private bool _meshRecoveryAttempted;

    public bool Update()
    {
        long now = Environment.TickCount64;
        var condition = Service.Condition;
        // 組隊正在申請／排隊中，或角色仍綁在副本上時只等待，不判錯停止，
        // 也不把等待時間算進前往入口的逾時。
        if (condition.IsBoundByDuty)
        {
            Suspend();
            _startedAt = now;
            context.StatusLine = "其他副本或排队中，等待可前往深层迷宫入口。";
            ReportDutyBindWait(now);
            return false;
        }
        if (now - _startedAt >= TravelTimeoutMs)
            return Fail("前往入口超时。");

        if (Service.LocalPlayer is not { } player || DutyState.IsClientTransitioning)
        {
            Suspend();
            return false;
        }

        bool hasRelay = dungeon.RelayNpcDataId != 0;
        bool inEntranceZone = EurekaOrthosTravelPolicy.IsInEntranceZone(
            hasRelay, Vector3.Distance(player.Position, dungeon.EntrancePosition), dungeon.EntranceZoneRadius);
        float distanceToRelay = hasRelay ? Vector3.Distance(player.Position, dungeon.RelayPosition) : 0f;

        if (EurekaOrthosTravelPolicy.NeedsZoneTeleport(
            Service.ClientState.TerritoryType, dungeon.TerritoryIdOutside, hasRelay, inEntranceZone, distanceToRelay))
        {
            Suspend();
            ResetRelayState();
            return UpdateTeleport(now);
        }

        if (hasRelay && !inEntranceZone)
            return UpdateRelayTravel(player.Position, condition, now);

        if (_relayDialogActive || _relayConfirmedAt.HasValue)
        {
            Service.Log.Info($"[DungeonTravel] Arrived in entrance zone after relay teleport: dungeon={dungeon.DungeonId}, territory={Service.ClientState.TerritoryType}, position={player.Position}");
            ResetRelayState();
            Suspend();
            context.StatusLine = "已传送至入口区域，等待角色可移动满 0.5 秒。";
            return false;
        }

        if (hasRelay && !condition.IsOccupiedInEvent)
            CloseLingeringTalk();

        bool mounted = condition[ConditionFlag.Mounted];
        bool strictEntranceProximity = hasRelay || dungeon.DirectWalkInEntranceZone;
        var entranceNpc = NpcInteractionGuard.FindByBaseId(dungeon.NpcDataId);
        bool entranceNpcReady = entranceNpc is { IsTargetable: true } && (strictEntranceProximity
            ? EurekaOrthosTravelPolicy.IsWithinStrictNpcDistance(Vector3.Distance(player.Position, entranceNpc.Position))
            : NpcInteractionGuard.InteractionRange.HasArrived(player.Position, entranceNpc.Position));
        bool atEntrance = entranceNpcReady;
        if (atEntrance && !mounted && !condition.IsCasting && !condition[ConditionFlag.Mounting])
        {
            _navigation.Cancel();
            ReleaseDirectWalk();
            Service.Log.Info($"[DungeonTravel] Arrived: dungeon={dungeon.DungeonId}, territory={dungeon.TerritoryIdOutside}, position={player.Position}");
            return true;
        }

        if (!CanTravel() || (atEntrance || !mounted) && condition[ConditionFlag.Jumping])
        {
            Suspend();
            context.StatusLine = "等待角色可移动。";
            return false;
        }

        _movableSince ??= now;
        if (now - _movableSince.Value < MovementReadyDelayMs)
            return false;

        if (atEntrance)
        {
            _navigation.Cancel();
            ReleaseDirectWalk();
            context.StatusLine = "已到达入口，正在下坐骑。";
            if (now >= _nextActionAt)
            {
                _nextActionAt = now + ActionRetryMs;
                MountCommand.Dismount();
            }
            return false;
        }

        if (dungeon.DirectWalkInEntranceZone)
        {
            _navigation.Cancel();
            if (mounted)
            {
                ReleaseDirectWalk();
                context.StatusLine = "正在下坐骑以前往入口 NPC。";
                if (now >= _nextActionAt)
                {
                    _nextActionAt = now + ActionRetryMs;
                    MountCommand.Dismount();
                }
                return false;
            }
            if (!_loggedRoute)
            {
                _loggedRoute = true;
                Service.Log.Info($"[DungeonTravel] Direct entrance route: dungeon={dungeon.DungeonId}, territory={dungeon.TerritoryIdOutside}, destination={dungeon.EntrancePosition}");
            }
            var walkTarget = entranceNpc is { IsTargetable: true }
                ? entranceNpc.Position
                : dungeon.EntrancePosition;
            if (entranceNpc is not { IsTargetable: true } && EntranceApproachRange.HasArrived(player.Position, walkTarget))
            {
                ReleaseDirectWalk();
                context.StatusLine = "已到达入口座标，等待可互动的 NPC。";
                return false;
            }
            DriveDirectWalk(walkTarget, "前往深层迷宫入口 NPC（小于 1m）");
            return false;
        }

        if (!EnsureNavigationReady(now)) return false;

        float entranceDistance = NavigationRange.Point.Distance(player.Position, dungeon.EntrancePosition);
        bool mountRequired = EurekaOrthosTravelPolicy.ShouldMount(
            CanMount(), false, isRelayLeg: false, _teleportRequestedAt.HasValue,
            entranceDistance, NpcInteractionGuard.MaxInteractDistance);
        if (!mounted && mountRequired)
        {
            _navigation.Cancel();
            ReleaseDirectWalk();
            context.StatusLine = "正在使用随机坐骑。";
            if (now >= _nextActionAt)
            {
                _nextActionAt = now + ActionRetryMs;
                TryMount();
            }
            return false;
        }

        if (!_loggedRoute)
        {
            _loggedRoute = true;
            Service.Log.Info($"[DungeonTravel] Route: dungeon={dungeon.DungeonId}, territory={dungeon.TerritoryIdOutside}, destination={dungeon.EntrancePosition}, mounted={mounted}, teleported={_teleportRequestedAt.HasValue}");
        }
        var navTarget = entranceNpc is { IsTargetable: true } ? entranceNpc.Position : dungeon.EntrancePosition;
        var navRange = entranceNpc is { IsTargetable: true } ? NpcInteractionGuard.InteractionRange : EntranceApproachRange;
        var state = _navigation.Navigate(navTarget, player.Position, navRange);
        context.StatusLine = $"前往深层迷宫入口：{state}";
        if (state == NavigationState.StuckGiveUp)
            return Fail($"无法抵达入口座标 {navTarget}。");
        if (state == NavigationState.Arrived)
            context.StatusLine = "已到达入口座标，等待可互动的 NPC。";
        return false;
    }

    private bool UpdateRelayTravel(Vector3 playerPos, global::Dalamud.Plugin.Services.ICondition condition, long now)
    {
        if (_relayDialogActive)
            return UpdateRelayDialog(condition, now);

        bool mounted = condition[ConditionFlag.Mounted];
        var relayNpc = NpcInteractionGuard.FindByBaseId(dungeon.RelayNpcDataId);
        bool withinStrictRelayNpc = relayNpc is { IsTargetable: true } &&
            EurekaOrthosTravelPolicy.IsWithinStrictNpcDistance(Vector3.Distance(playerPos, relayNpc.Position));
        bool atRelay = withinStrictRelayNpc &&
            (NavigationRange.Point.HasArrived(playerPos, dungeon.RelayPosition) ||
             Vector3.Distance(playerPos, relayNpc!.Position) < EurekaOrthosTravelPolicy.StrictNpcInteractMaxDistance);

        if (!CanTravel() || (atRelay || !mounted) && condition[ConditionFlag.Jumping])
        {
            Suspend();
            context.StatusLine = "等待角色可移动。";
            return false;
        }

        _movableSince ??= now;
        if (now - _movableSince.Value < MovementReadyDelayMs)
        {
            context.StatusLine = "等待角色可移动满 0.5 秒后前往传送 NPC。";
            return false;
        }

        if (atRelay)
        {
            _navigation.Cancel();
            ReleaseDirectWalk();
            if (mounted || condition.IsCasting || condition[ConditionFlag.Mounting])
            {
                context.StatusLine = "已到达传送 NPC 座标，正在下坐骑。";
                if (now >= _nextActionAt)
                {
                    _nextActionAt = now + ActionRetryMs;
                    MountCommand.Dismount();
                }
                return false;
            }
            if (now < _nextActionAt)
                return false;
            if (NpcInteractionGuard.TryInteract(dungeon.RelayNpcDataId, "前往八剑士前庭", out string interactStatus))
            {
                _relayDialogActive = true;
                _relayInteractedAt = now;
                _relayConfirmedAt = null;
                _nextActionAt = now + RelayDialogStepDelayMs;
                Service.Log.Info($"[DungeonTravel] Interacted with relay NPC {dungeon.RelayNpcDataId} at {playerPos} (dist={Vector3.Distance(playerPos, relayNpc!.Position):F2}m)");
            }
            else
            {
                _nextActionAt = now + ActionRetryMs;
            }
            context.StatusLine = interactStatus;
            return false;
        }

        float relayDistance = NavigationRange.Point.Distance(playerPos, dungeon.RelayPosition);
        if (relayDistance <= DirectWalkHandoffDistance || _relayDirectFallback)
        {
            _navigation.Cancel();
            if (mounted)
            {
                ReleaseDirectWalk();
                context.StatusLine = "接近传送 NPC，正在下坐骑。";
                if (now >= _nextActionAt)
                {
                    _nextActionAt = now + ActionRetryMs;
                    MountCommand.Dismount();
                }
                return false;
            }
            var walkTarget = relayNpc is { IsTargetable: true }
                ? relayNpc.Position
                : dungeon.RelayPosition;
            if (relayNpc is not { IsTargetable: true } && EntranceApproachRange.HasArrived(playerPos, walkTarget))
            {
                ReleaseDirectWalk();
                context.StatusLine = "已到达传送 NPC 座标，等待可互动的 NPC。";
                return false;
            }
            DriveDirectWalk(walkTarget, "精准前往传送 NPC（小于 1m）");
            return false;
        }

        if (!EnsureNavigationReady(now)) return false;

        bool mountRequired = EurekaOrthosTravelPolicy.ShouldMount(
            CanMount(), false, isRelayLeg: true, _teleportRequestedAt.HasValue,
            relayDistance, NpcInteractionGuard.MaxInteractDistance);
        if (!mounted && mountRequired)
        {
            _navigation.Cancel();
            ReleaseDirectWalk();
            context.StatusLine = "正在使用随机坐骑。";
            if (now >= _nextActionAt)
            {
                _nextActionAt = now + ActionRetryMs;
                TryMount();
            }
            return false;
        }

        if (!_loggedRelayRoute)
        {
            _loggedRelayRoute = true;
            Service.Log.Info($"[DungeonTravel] Relay route: dungeon={dungeon.DungeonId}, territory={dungeon.TerritoryIdOutside}, relay={dungeon.RelayPosition}, npc={dungeon.RelayNpcDataId}");
        }
        var state = _navigation.Navigate(dungeon.RelayPosition, playerPos, 1.5f);
        context.StatusLine = $"前往传送 NPC：{state}";
        if (state is NavigationState.Arrived or NavigationState.Failed or NavigationState.StuckGiveUp)
        {
            _navigation.Cancel();
            _relayDirectFallback = true;
        }
        return false;
    }

    private unsafe bool UpdateRelayDialog(global::Dalamud.Plugin.Services.ICondition condition, long now)
    {
        _navigation.Cancel();
        ReleaseDirectWalk();

        bool yesnoReady = DeepDungeonUi.TryGetVisibleAddon("SelectYesno", out var yesno)
            && yesno->IsAddonAndNodesReady()
            && ((AddonSelectYesno*)yesno)->YesButton != null
            && ((AddonSelectYesno*)yesno)->YesButton->IsEnabled;
        bool talkReady = DeepDungeonUi.TryGetTalk(out var talk);
        var action = EurekaOrthosTravelPolicy.SelectRelayDialogAction(yesnoReady, talkReady);

        if (now >= _nextActionAt && action != RelayDialogAction.None)
        {
            if (action == RelayDialogAction.ConfirmYes)
            {
                if (DispatchSelectYesnoEvent(yesno))
                {
                    _relayConfirmedAt = now;
                    _nextActionAt = now + 500;
                    context.StatusLine = "已通过事件确认前往八剑士前庭，等待传送。";
                    Service.Log.Info("[DungeonTravel] Confirmed relay SelectYesno via native ButtonClick event.");
                }
                return false;
            }

            if (action == RelayDialogAction.AdvanceTalk)
            {
                if (DispatchTalkClickEvent(talk))
                {
                    _nextActionAt = now + RelayDialogStepDelayMs;
                    context.StatusLine = "正在通过事件推进传送 NPC 对话。";
                }
                return false;
            }
        }

        if (_relayConfirmedAt is { } confirmedAt)
        {
            if (now - confirmedAt >= TeleportTimeoutMs)
                return Fail("传送至八剑士前庭超时。");
            context.StatusLine = "等待传送至八剑士前庭。";
            return false;
        }

        if (!condition.IsOccupiedInEvent && now - _relayInteractedAt >= RelayDialogRetryMs)
        {
            _relayDialogActive = false;
            _nextActionAt = now;
        }
        return false;
    }

    private static unsafe bool DispatchTalkClickEvent(AtkUnitBase* talk)
    {
        if (talk == null || !talk->IsAddonAndNodesReady())
            return false;
        var stage = AtkStage.Instance();
        if (stage == null)
            return false;

        var evt = stackalloc AtkEvent[1]
        {
            new()
            {
                Listener = (AtkEventListener*)talk,
                State = new() { StateFlags = (AtkEventStateFlags)132 },
                Target = &stage->AtkEventTarget
            }
        };
        var data = stackalloc AtkEventData[1];
        talk->ReceiveEvent(AtkEventType.MouseClick, 0, evt, data);
        return true;
    }

    private static unsafe bool DispatchSelectYesnoEvent(AtkUnitBase* yesno)
    {
        if (yesno == null || !yesno->IsAddonAndNodesReady())
            return false;
        var yesButton = ((AddonSelectYesno*)yesno)->YesButton;
        if (yesButton == null || !yesButton->IsEnabled || yesButton->AtkComponentBase.OwnerNode == null)
            return false;

        var evt = yesButton->AtkComponentBase.OwnerNode->AtkResNode.AtkEventManager.Event;
        for (int i = 0; evt != null && i < 64; i++, evt = evt->NextEvent)
        {
            if (evt->State.EventType == AtkEventType.ButtonClick)
            {
                yesno->ReceiveEvent(evt->State.EventType, (int)evt->Param, evt);
                return true;
            }
        }
        return false;
    }

    private static unsafe void CloseLingeringTalk()
    {
        if (DeepDungeonUi.TryGetTalk(out var talk) && talk != null)
        {
            talk->Close(true);
            Service.Log.Info("[DungeonTravel] Closed lingering Talk dialog after relay teleport.");
        }
    }

    private void DriveDirectWalk(Vector3 destination, string status)
    {
        if (DirectMovementController.ActiveOwner is null || DirectMovementController.ActiveOwner == _directWalk.Name)
        {
            _directWalk.DesiredPosition = destination;
            _directWalk.Enabled = true;
        }
        context.StatusLine = status;
    }

    private void ReleaseDirectWalk()
    {
        if (_directWalk.Enabled)
            _directWalk.Release();
    }

    private void ResetRelayState()
    {
        _relayDialogActive = false;
        _relayConfirmedAt = null;
        _relayDirectFallback = false;
        _loggedRelayRoute = false;
    }

    private unsafe bool UpdateTeleport(long now)
    {
        context.StatusLine = "等待传送至深层迷宫入口地图。";
        if (_teleportRequestedAt is { } requestedAt)
            return now - requestedAt >= TeleportTimeoutMs
                ? Fail($"传送后未到达地图 {dungeon.TerritoryIdOutside}。")
                : false;

        if (now < _nextActionAt || !CanTravel())
            return false;
        _nextActionAt = now + ActionRetryMs;
        var telepo = Telepo.Instance();
        if (telepo == null)
            return false;

        telepo->UpdateAetheryteList();
        foreach (var destination in telepo->TeleportList.AsSpan())
        {
            if (destination.AetheryteId != dungeon.AetheryteId || destination.SubIndex != 0)
                continue;
            if (telepo->Teleport(destination.AetheryteId, destination.SubIndex))
            {
                _teleportRequestedAt = now;
                Service.Log.Info($"[DungeonTravel] Teleport requested: dungeon={dungeon.DungeonId}, aetheryte={dungeon.AetheryteId}, territory={dungeon.TerritoryIdOutside}");
            }
            return false;
        }
        return Fail($"尚未解锁入口以太之光 {dungeon.AetheryteId}。");
    }

    private static bool CanTravel()
    {
        var condition = Service.Condition;
        return !condition.IsOccupiedInEvent && !condition.IsCasting && !condition[ConditionFlag.InCombat]
            && !condition[ConditionFlag.Mounting71];
    }

    private static unsafe bool CanMount()
    {
        var actions = ActionManager.Instance();
        return actions != null && actions->GetActionStatus(ActionType.GeneralAction, MountRoulette) == 0;
    }

    private static unsafe void TryMount()
    {
        var actions = ActionManager.Instance();
        if (actions != null && actions->GetActionStatus(ActionType.GeneralAction, MountRoulette) == 0)
            actions->UseAction(ActionType.GeneralAction, MountRoulette);
    }

    // 排隊／副本綁定造成的等待每 30 秒只提示一次，避免刷滿主日誌。
    private void ReportDutyBindWait(long now)
    {
        if (now < _nextDutyBindWarnAt)
            return;
        _nextDutyBindWarnAt = now + 30_000;
        Service.Log.Warning("[DungeonTravel] 其他副本或排队中，等待可前往深层迷宫入口（不停止 FSD）。");
    }

    private bool EnsureNavigationReady(long now)
    {
        if (VNav.NavmeshReady())
        {
            _meshWait = null;
            return true;
        }
        _meshWait ??= now;
        if (!_meshRecoveryAttempted && now - _meshWait >= 5000 && !VNav.HasProvider)
        {
            _meshRecoveryAttempted = true;
            try
            {
                var provider = EntranceRecoveryProvider(Service.PluginInterface.InstalledPlugins
                    .Where(p => p.InternalName is "vnavmesh" or "Navex")
                    .Select(p => (p.Name, p.IsLoaded, !p.IsDev && !p.IsBanned && !p.IsOutdated)).ToArray());
                if (provider != null)
                    Service.CommandManager.ProcessCommand($"/xlenableplugintemp \"{provider}\"");
            }
            catch (Exception ex)
            {
                Service.Log.Warning(ex, "Entrance navigation recovery failed");
            }
        }
        if (now - _meshWait > 90000)
            return Fail("入口导航网格未就绪，请检查 Navex 或 vnavmesh。");
        context.StatusLine = "等待深层迷宫入口导航网格就绪";
        return false;
    }

    private static string? EntranceRecoveryProvider((string Name, bool Loaded, bool Eligible)[] plugins)
    {
        if (plugins.Any(p => p.Loaded)) return null;
        var navex = plugins.Where(p => p.Name == "Navex").ToArray();
        if (navex.Length == 1 && navex[0].Eligible) return navex[0].Name;
        plugins = plugins.Where(p => p.Name != "Navex").ToArray();
        var cn = plugins.Where(p => p.Name == "vnavmesh CN").ToArray();
        if (cn.Length != 0) return cn.Length == 1 && cn[0].Eligible ? cn[0].Name : null;
        return plugins.Length == 1 && plugins[0] is { Name: "vnavmesh", Eligible: true } ? plugins[0].Name : null;
    }

    private bool Fail(string status)
    {
        _navigation.Cancel();
        ReleaseDirectWalk();
        context.StatusLine = status;
        context.StatusIsError = true;
        Service.Log.Warning($"[DungeonTravel] {status}");
        return false;
    }

    public void Suspend()
    {
        _movableSince = null;
        _navigation.Cancel();
        ReleaseDirectWalk();
    }

    public void Dispose()
    {
        Suspend();
        _directWalk.Dispose();
    }
}
