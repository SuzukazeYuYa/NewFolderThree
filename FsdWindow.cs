using System.Net.Http;
using System.Numerics;
using Dalamud.Interface.Windowing;
using Dalamud.Bindings.ImGui;
using Dalamud.Utility;
using DeepDungeon.Fsd.Dalamud;

namespace NewFolderThree;

internal sealed class FsdWindow : Window
{
    private const string BeginnerGuideUrl = "https://github.com/Angelways/DalamudPlugins/blob/main/Docx/NewFolderThree%E4%BD%BF%E7%94%A8%E6%95%99%E7%A8%8B.md";

    private readonly FsdApplication _application;
    private readonly YAxisAdjustController _yAxis;
    private readonly AntiKickController _antiKick;
    // 自動嘗試恢復戰鬥循環已停用，欄位保留註解以便日後恢復。
    // private readonly CombatRecovery _combatRecovery;
    private readonly ReconnectController _reconnect;
    private readonly Configuration _configuration;
    private readonly DeepDungeonSpeedController _potdSpeed;
    private readonly DeepDungeonMovementController _movement;
    private volatile bool _communityConnected;
    private int _probeInFlight;
    private long _nextProbeTick;
    private string? _tutorialOpenError;

    public FsdWindow(FsdApplication application, YAxisAdjustController yAxis,
        AntiKickController antiKick, ReconnectController reconnect,
        Configuration configuration, DeepDungeonSpeedController potdSpeed, DeepDungeonMovementController movement)
        : base($"你是坏孩子###{ProductIdentity.InternalName}")
    {
        _application = application ?? throw new ArgumentNullException(nameof(application));
        _yAxis = yAxis ?? throw new ArgumentNullException(nameof(yAxis));
        _antiKick = antiKick ?? throw new ArgumentNullException(nameof(antiKick));
        // _combatRecovery = combatRecovery;
        _reconnect = reconnect;
        _configuration = configuration ?? throw new ArgumentNullException(nameof(configuration));
        _potdSpeed = potdSpeed ?? throw new ArgumentNullException(nameof(potdSpeed));
        _movement = movement;
    }

    public override void Draw()
    {
        if (!ImGui.BeginTabBar("##FsdHostTabs"))
            return;

        if (ImGui.BeginTabItem("说明"))
        {
            FsdSection.Header("新手教程");
            FsdSection.BeginBody();
            DrawTutorialButton();
            FsdSection.EndBody();

            FsdSection.Header("依赖检查");
            FsdSection.BeginBody();
            _application.DrawCompanionSettings();
            FsdSection.EndBody();

            FsdSection.Header("使用须知");
            FsdSection.BeginBody();
            FsdSection.Hint("它也许能帮你挖到一些宝藏，并成为死灵术士。");
            FsdSection.Hint("请启用输出插件的“非战斗时对选中目标主动攻击”。");
            FsdSection.Hint("非妖宫建议关闭输出插件的 AoE，避免引来轻易置你于死地的怪。");
            ImGui.TextDisabled("请关闭其他插件的以下功能：");
            ImGui.BulletText("目标选择");
            ImGui.BulletText("攻击未选中的目标");
            ImGui.BulletText("移动速度修正");
            ImGui.BulletText("自动躲避（如 Bossmod Reborn）");
            ImGui.Spacing();
            FsdSection.Hint("死灵术士对电脑性能要求较高，请勿限制帧率。");
            FsdSection.EndBody();

            ImGui.Spacing();
            ImGui.Separator();
            ImGui.Spacing();
            ImGui.TextDisabled(ProductIdentity.VersionLine);
            ImGui.EndTabItem();
        }

        if (ImGui.BeginTabItem("单人挂机"))
        {
            if (_reconnect.Status is { } status)
            {
                FsdSection.BeginBody();
                ImGui.TextWrapped(status);
                FsdSection.EndBody();
            }
            if (_reconnect.IsPending && ImGui.Button("取消重连并停止 FSD"))
                _reconnect.Cancel();
            bool reconnecting = _reconnect.IsPending;
            ImGui.BeginDisabled(reconnecting);
            _application.DrawDeepDungeonFormalPanel();
            ImGui.EndDisabled();
            ImGui.EndTabItem();
        }

        if (ImGui.BeginTabItem("组队挂机###NF3PartyTab"))
        {
            try { _application.DrawPartyPanel(); }
            finally { ImGui.EndTabItem(); }
        }

        if (ImGui.BeginTabItem("食药设置"))
        {
            FsdSection.Header("恢复药持有情况");
            FsdSection.BeginBody();
            _application.DrawRecoveryPotionCounts();
            FsdSection.EndBody();

            FsdSection.Header("阈值设置");
            FsdSection.BeginBody();
            _application.DrawGeneralAssistantSettings();
            FsdSection.EndBody();
            ImGui.EndTabItem();
        }

        if (ImGui.BeginTabItem("通用设置"))
        {
            FsdSection.Header("自动战斗");
            FsdSection.BeginBody();
            _application.DrawAutoCombatSettings();
            FsdSection.EndBody();

            FsdSection.Header("朝圣交错路道具");
            FsdSection.BeginBody();
            _application.DrawPtJuniperSettings();
            FsdSection.EndBody();

            FsdSection.Header("视角与高度");
            FsdSection.BeginBody();
            _yAxis.DrawSettings();
            FsdSection.EndBody();

            FsdSection.Header("移速调整");
            FsdSection.BeginBody();
            DrawPotdSpeedSettings();
            FsdSection.EndBody();

            FsdSection.Header("移动行为");
            FsdSection.BeginBody();
            DrawMovementSettings();
            FsdSection.EndBody();

            FsdSection.Header("防止无操作踢出");
            FsdSection.BeginBody();
            _antiKick.DrawSettings();
            FsdSection.EndBody();

            FsdSection.Header("社群共创详细地图服务");
            FsdSection.BeginBody();
            DrawTelemetryDisclosure();
            FsdSection.EndBody();
            ImGui.EndTabItem();
        }

        // 【自動嘗試恢復戰鬥循環】整體功能已停用（相關代碼保留為註解）。
        // if (ImGui.BeginTabItem("自動嘗試恢復戰鬥循環"))
        // {
        //     _application.DrawGcdProtectionSettings();
        //     ImGui.Spacing();
        //     ImGui.Separator();
        //     ImGui.Spacing();
        //     _combatRecovery.Draw();
        //     ImGui.EndTabItem();
        // }

        if (ImGui.BeginTabItem("黑名单"))
        {
            FsdSection.Header("自动停手", "技能 → buff 逐条规则");
            FsdSection.BeginBody();
            _application.DrawAutoStopSettings();
            FsdSection.EndBody();

            FsdSection.Header("怪物黑名单", "没有仇恨时不主动攻击");
            FsdSection.BeginBody();
            _application.DrawAutoAttackBlacklistSettings();
            FsdSection.EndBody();
            ImGui.EndTabItem();
        }

        // 【目前可以自動繼續的存檔】暫時隱藏，代碼不做處理。
        // if (ImGui.BeginTabItem("目前可以自動繼續的存檔"))
        // {
        //     _application.DrawProgressionSaves();
        //     ImGui.EndTabItem();
        // }

        ImGui.EndTabBar();
    }

    private static readonly (uint DungeonId, string Label, string ShortLabel)[] SpeedDungeons =
    [
        (4u, "朝圣交错路", "朝圣"),
        (1u, "死者宫殿", "死宫"),
        (2u, "天之御柱", "天宫"),
        (3u, "正统优雷卡", "正统优雷卡")
    ];

    private void DrawPotdSpeedSettings()
    {
        if (ImGui.BeginTabBar("##deepDungeonSpeedTabs"))
        {
            foreach (var (dungeonId, label, _) in SpeedDungeons)
            {
                if (!ImGui.BeginTabItem($"{label}##speedTab_{dungeonId}"))
                    continue;

                var profile = _configuration.GetSpeedProfile(dungeonId);
                bool enabled = profile.Enabled;
                bool changed = ImGui.Checkbox($"启用移速调整##speedEn_{dungeonId}", ref enabled);

                ImGui.BeginDisabled(!enabled);
                float addition = profile.SpeedAddition;
                ImGui.SetNextItemWidth(220);
                changed |= ImGui.SliderFloat($"移速倍率增量##speedAdd_{dungeonId}", ref addition, 0f, 5f, "%.2f");

                bool maxAcceleration = profile.MaxAcceleration;
                changed |= ImGui.Checkbox($"最大加速度##speedAcc_{dungeonId}", ref maxAcceleration);
                ImGui.EndDisabled();

                if (changed)
                {
                    profile.Enabled = enabled;
                    profile.SpeedAddition = float.IsFinite(addition)
                        ? Math.Clamp(addition, 0f, 5f)
                        : 0f;
                    profile.MaxAcceleration = maxAcceleration;
                    _configuration.SavePluginConfig();
                }

                ImGui.Spacing();
                FsdSection.Hint("死者宫殿与天之御柱于非首领层（整十层除外）生效；正统优雷卡与朝圣交错路于所有楼层（含首领层）均生效。");
                ImGui.EndTabItem();
            }
            ImGui.EndTabBar();
        }

        var summary = string.Join(" | ", SpeedDungeons.Select(d =>
        {
            var p = _configuration.GetSpeedProfile(d.DungeonId);
            return $"{d.ShortLabel}：{(p.Enabled ? $"+{p.SpeedAddition:F2}{(p.MaxAcceleration ? "/急加速" : "")}" : "关")}";
        }));
        ImGui.TextDisabled($"目前设定：{summary}");

        FsdSection.Hint("同时，本插件会在特定的层数阻止某些危险技能的释放。");
        if (_potdSpeed.Status is { Length: > 0 } status)
        {
            ImGui.Spacing();
            FsdSection.Hint(status);
        }
    }

    private void DrawMovementSettings()
    {
        bool preventKnockback = _configuration.PtKnockbackPreventionEnabled;
        bool forceMove = _configuration.DeepDungeonForceMoveEnabled;
        bool movementChanged = ImGui.Checkbox("防击退（妖宫 71–99 层）", ref preventKnockback);
        if (!_movement.KnockbackAvailable)
            FsdSection.Hint("防击退目前无法使用。");
        movementChanged |= ImGui.Checkbox("强制移动（正统优雷卡除外）", ref forceMove);
        if (!_movement.ForceMoveAvailable)
            FsdSection.Hint("强制移动目前无法使用。");
        if (movementChanged)
        {
            _configuration.PtKnockbackPreventionEnabled = preventKnockback;
            _configuration.DeepDungeonForceMoveEnabled = forceMove;
            _configuration.SavePluginConfig();
        }
    }

    private void DrawTutorialButton()
    {
        if (ImGui.Button("打开新手教程"))
        {
            try
            {
                Util.OpenLink(BeginnerGuideUrl);
                _tutorialOpenError = null;
            }
            catch (Exception)
            {
                _tutorialOpenError = $"无法自动打开浏览器，请手动前往：{BeginnerGuideUrl}";
            }
        }
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip("在浏览器中打开线上新手教程");
        if (!string.IsNullOrEmpty(_tutorialOpenError))
        {
            ImGui.Spacing();
            ImGui.TextColored(new Vector4(1f, 0.45f, 0.45f, 1f), _tutorialOpenError);
        }
    }

    private void DrawTelemetryDisclosure()
    {
        bool telemetryEnabled = _configuration.CommunityTelemetryEnabled;
        if (ImGui.Checkbox("启用社群共创详细地图服务", ref telemetryEnabled))
        {
            _configuration.CommunityTelemetryEnabled = telemetryEnabled;
            if (!telemetryEnabled)
            {
                _communityConnected = false;
                _nextProbeTick = 0;
                if (_configuration.Fsd.UseDetailedMap)
                {
                    _configuration.Fsd.UseDetailedMap = false;
                    _configuration.Save(_configuration.Fsd);
                }
                else
                {
                    _configuration.SavePluginConfig();
                }
            }
            else
            {
                _nextProbeTick = 0;
                _configuration.SavePluginConfig();
            }
        }
        ImGui.SameLine();
        ImGui.TextDisabled("(?)");
        if (ImGui.IsItemHovered())
        {
            ImGui.BeginTooltip();
            ImGui.PushTextWrapPos(ImGui.GetFontSize() * 28f);
            ImGui.TextUnformatted("启用时将以随机匿名识别码上传不含角色、账号或服务器信息的深宫地图证据；取消勾选即立即禁用并同时关闭“使用详细地图”。");
            ImGui.PopTextWrapPos();
            ImGui.EndTooltip();
        }
        FsdSection.Hint("深宫地图与宝藏存在某种规律，加入社群共创开启完善详细地图服务。");

        var capabilities = NewFolder3BuildProfile.Capabilities;
        bool hasEndpoint = capabilities.HasOnlineCatalogService ||
            capabilities.HasCommunityEvidenceUpload ||
            capabilities.HasUsageTelemetry ||
            capabilities.HasLongRunLogUpload;
        if (telemetryEnabled && hasEndpoint)
            TriggerCommunityHealthProbe(capabilities);
        else
            _communityConnected = false;

        ImGui.TextDisabled("连接状态：");
        ImGui.SameLine(0f, 0f);
        if (_communityConnected)
            ImGui.TextColored(new Vector4(0.35f, 0.85f, 0.55f, 1f), "已连接");
        else
            ImGui.TextDisabled("未连接");
    }

    private void TriggerCommunityHealthProbe(NewFolder3BuildCapabilities capabilities)
    {
        long now = Environment.TickCount64;
        if (now < Volatile.Read(ref _nextProbeTick))
            return;
        if (Interlocked.CompareExchange(ref _probeInFlight, 1, 0) != 0)
            return;

        Uri? baseUri = capabilities.DetailedMapCatalogEndpoint ?? capabilities.CommunityEvidenceEndpoint;
        if (baseUri == null)
        {
            Volatile.Write(ref _probeInFlight, 0);
            _communityConnected = false;
            return;
        }
        var healthUri = new Uri(baseUri, "/healthz");
        string? pin = capabilities.ServerCertificateSha256;
        Volatile.Write(ref _nextProbeTick, now + 60_000);

        _ = Task.Run(async () =>
        {
            bool ok = false;
            try
            {
                HttpMessageHandler? handler = DetailedMapHostOptions.CreatePinnedHttpMessageHandler(pin);
                using var client = handler == null
                    ? new HttpClient()
                    : new HttpClient(handler, disposeHandler: true);
                client.Timeout = TimeSpan.FromSeconds(3);
                using HttpResponseMessage resp = await client.GetAsync(healthUri).ConfigureAwait(false);
                ok = resp.IsSuccessStatusCode;
            }
            catch
            {
                ok = false;
            }
            finally
            {
                _communityConnected = ok;
                if (!ok)
                    Volatile.Write(ref _nextProbeTick, Environment.TickCount64 + 15_000);
                Volatile.Write(ref _probeInFlight, 0);
            }
        });
    }

}
