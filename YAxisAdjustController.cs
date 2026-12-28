using Dalamud.Bindings.ImGui;
using Dalamud.Hooking;
using Dalamud.Plugin.Services;
using DeepDungeon.Fsd.Runtime;
using DeepDungeon.Fsd.Dalamud;
using Gameplay.Dalamud.World;
using FFXIVClientStructs.FFXIV.Application.Network;
using OmenTools;
using OmenTools.Extensions;
using OmenTools.Info.Game.Packets.Upstream;
using System.Numerics;

namespace NewFolderThree;

internal sealed unsafe class YAxisAdjustController : IDisposable
{
    private readonly Configuration _configuration;
    private readonly IObjectTable _objects;
    private readonly IPartyList _party;
    private readonly IPluginLog _log;
    private Hook<ZoneClient.Delegates.SendPacket>? _hook;
    private long _lastPolicyRevision = -1;
    private bool _unavailable;
    private bool _disposed;
    private DateTime _lastPacketErrorAtUtc;
    private float _overlayOffset = float.NaN;
    private string _overlayLabel = string.Empty;

    // A temporary party decision must never be written to the personal settings.
    private volatile float partyOffset = float.NaN;
    private long partyUpdatedAt;
    internal void SetPartyHeight(float? value)
    {
        if (value.HasValue == float.IsNaN(partyOffset)) _lastPolicyRevision = -1;
        partyOffset = value ?? float.NaN;
        Volatile.Write(ref partyUpdatedAt, Environment.TickCount64);
    }

    private float EffectiveOffset
    {
        get
        {
            float value = partyOffset;
            if (float.IsNaN(value)) return _configuration.MovementYSubtract;
            return Environment.TickCount64 - Volatile.Read(ref partyUpdatedAt) <= 1000 &&
                _objects.LocalPlayer is { IsDead: false } ? value : 0;
        }
    }

    internal float ActualYOffset
    {
        get
        {
            float offset = EffectiveOffset;
            return _hook is { IsEnabled: true } && float.IsFinite(offset) ? Math.Clamp(offset, -15f, 15f) : 0f;
        }
    }

    public YAxisAdjustController(Configuration configuration, IObjectTable objects, IPartyList party, IPluginLog log)
    {
        _configuration = configuration;
        _objects = objects;
        _party = party;
        _log = log;
    }

    public void Update(in DeepDungeonStateSnapshot state)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (float.IsNaN(partyOffset) && state.IsValid && !state.IsTransitioning && state.Revision != _lastPolicyRevision)
        {
            _lastPolicyRevision = state.Revision;
            if (_configuration.AutoYAxisAdjustment &&
                DeepDungeonFloorPresentation.AutomaticYOffset(state) is float offset)
            {
                if (offset != 0f && _configuration.MovementYDisableInParty && _party.Length > 1)
                    offset = 0f;
                if (_configuration.MovementYSubtract != offset)
                    SetOffset(offset);
            }
        }
        UpdateHookState();
    }

    private void UpdateHookState()
    {
        float delta = EffectiveOffset;
        if (!float.IsFinite(delta) || Math.Abs(delta) <= 0.0001f)
        {
            _hook?.Dispose();
            _hook = null;
            _unavailable = false;
            return;
        }
        if (_hook != null || _unavailable)
            return;

        try
        {
            if (UpstreamOpcode.PositionUpdateOpcode <= 0 || UpstreamOpcode.PositionUpdateInstanceOpcode <= 0 ||
                UpstreamOpcode.PositionUpdateOpcode == UpstreamOpcode.PositionUpdateInstanceOpcode)
                throw new InvalidOperationException("Movement packet opcodes are unavailable.");
            _hook = DService.Instance().Hook.HookFromMemberFunction(
                typeof(ZoneClient.MemberFunctionPointers), "SendPacket",
                (ZoneClient.Delegates.SendPacket)OnSendPacket);
            _hook.Enable();
            if (!_hook.IsEnabled)
                throw new InvalidOperationException("Y-axis packet hook did not enable.");
        }
        catch (Exception error)
        {
            _hook?.Dispose();
            _hook = null;
            _unavailable = true;
            _log.Warning($"[YAxis] Could not enable movement packet adjustment: {error.Message}");
        }
    }

    private bool OnSendPacket(ZoneClient* client, nint packet, uint a3, uint a4, bool prioritize)
    {
        try
        {
            if (packet != 0)
            {
                int opcode = *(ushort*)packet;
                if ((opcode == UpstreamOpcode.PositionUpdateOpcode || opcode == UpstreamOpcode.PositionUpdateInstanceOpcode) &&
                    _objects.LocalPlayer is { } player)
                {
                    bool instance = opcode == UpstreamOpcode.PositionUpdateInstanceOpcode;
                    if (!GroundPullHeight.Suspended || !GroundPullHeight.TryUseGroundPosition(
                            instance ? ((PositionUpdateInstancePacket*)packet)->Position : ((PositionUpdatePacket*)packet)->Position))
                        YAxisPacketAdjustment.TryAdjust(packet, instance, EffectiveOffset, player.Position);
                }
            }
        }
        catch (Exception error)
        {
            DateTime now = DateTime.UtcNow;
            if (now - _lastPacketErrorAtUtc >= TimeSpan.FromSeconds(2))
            {
                _lastPacketErrorAtUtc = now;
                _log.Warning($"[YAxis] Movement packet adjustment failed: {error.Message}");
            }
        }
        return _hook!.Original(client, packet, a3, a4, prioritize);
    }

    private void SetOffset(float offset)
    {
        _configuration.MovementYSubtract = Math.Clamp(offset, -15f, 15f);
        _configuration.Save(_configuration.Fsd);
    }

    public void DrawOverlay()
    {
        float offset = EffectiveOffset;
        if (GroundPullHeight.Suspended || _disposed || !float.IsFinite(offset) || Math.Abs(offset) <= 0.0001f ||
            _objects.LocalPlayer is not { } player)
            return;

        offset = Math.Clamp(offset, -15f, 15f);
        if (_overlayOffset != offset)
        {
            _overlayOffset = offset;
            _overlayLabel = $"Y offset\n{offset:+0.0;-0.0}m";
        }

        WorldDrawHelper.DrawWorldLabel(
            ImGui.GetBackgroundDrawList(),
            player.Position + new Vector3(0f, 2.2f, 0f),
            _overlayLabel,
            ImGui.ColorConvertFloat4ToU32(new Vector4(1f, 0.95f, 0.5f, 1f)),
            ImGui.ColorConvertFloat4ToU32(new Vector4(0f, 0f, 0f, 0.72f)),
            borderColor: ImGui.ColorConvertFloat4ToU32(new Vector4(1f, 0.75f, 0.25f, 0.95f)),
            anchorY: 1.0f,
            rounding: 2f);
    }

    public void DrawSettings()
    {
        if (!float.IsNaN(partyOffset))
            ImGui.TextWrapped("组队协作中已启用独立飞天遁地高度，以下个人设置只在组队结束后恢复生效。");
        ImGui.TextDisabled("坐标Y轴偏移");
        float offset = _configuration.MovementYSubtract;
        ImGui.SetNextItemWidth(220);
        if (ImGui.SliderFloat("米##YAxis", ref offset, -15f, 15f, "%.1f"))
            SetOffset(offset);
        if (ImGui.Button("设定为0")) SetOffset(0f);
        ImGui.SameLine();
        if (ImGui.Button("设定为-7")) SetOffset(-7f);
        ImGui.SameLine();
        if (ImGui.Button("设定为+11")) SetOffset(11f);
        ImGui.Spacing();

        bool automatic = _configuration.AutoYAxisAdjustment;
        if (ImGui.Checkbox("于深宫自动设定偏移", ref automatic))
        {
            _configuration.AutoYAxisAdjustment = automatic;
            _lastPolicyRevision = -1;
            _configuration.Save(_configuration.Fsd);
        }
        ImGui.BeginDisabled(!automatic);
        bool disableInParty = _configuration.MovementYDisableInParty;
        if (ImGui.Checkbox("在队伍内不自动偏移", ref disableInParty))
        {
            _configuration.MovementYDisableInParty = disableInParty;
            _lastPolicyRevision = -1;
            _configuration.Save(_configuration.Fsd);
        }
        ImGui.EndDisabled();
        ImGui.Spacing();
    }

    public void Dispose()
    {
        if (_disposed) return;
        _hook?.Dispose();
        _hook = null;
        _disposed = true;
    }
}
