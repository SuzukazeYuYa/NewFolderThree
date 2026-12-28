using System.Numerics;
using global::Dalamud.Bindings.ImGui;
using DeepDungeon.Fsd.Core;
using DeepDungeon.Fsd.Dalamud.GameState;
using DeepDungeon.Fsd.Dalamud.Runtime;
using DeepDungeon.Fsd.Dalamud.Runtime.Scenarios;

namespace DeepDungeon.Fsd.Dalamud;

internal partial class FsdEngine
{
    private string? _farmingError;
    private static readonly Vector4 StatusErrorColor = new(1f, 0.55f, 0.55f, 1f);
    private static readonly Vector4 StatusInfoColor = new(0.45f, 0.9f, 0.55f, 1f);
    private const string SaveConfirmationTitle = "确认启动 FSD";
    private const string SaveConfirmationPopup = SaveConfirmationTitle + "###fsd_save_confirmation";
    private const string ResumableSaveNotice =
        "当前深层迷宫存在可以自动继续的存档，\n可先用“继续探索”接着打，或长按下方按钮另开新档。";
    private const string NewSaveWarning =
        "如果您确定要开启新的存档，请长按下方的确认按钮，\n此操作可能导致你的存档消失。";
    private const string ConfirmNewSaveLabel = "确认（长按 5 秒）";
    private const long SaveConfirmationHoldMs = 5000;
    private (ulong Character, FsdFarmingRequest Request)? _pendingFarmingStart;
    private long? _saveConfirmationHoldStartedAt;
    private int _saveConfirmationHoldFrame;
    private static readonly string[] FarmingModeLabels =
        ["挖宝藏", "强化/聚魔柄", "宝藏发现成就", "死灵术士（成就）", "普通登顶", "自由探索"];
    private static readonly string[] ProgressionModeLabels = ["死灵术士（成就）", "普通登顶", "强化/聚魔柄", "自由探索"];
    private static readonly string[] OrthosModeLabels = [.. ProgressionModeLabels, "挖宝藏"];
    private static readonly string[] HoardFloorsetLabels = ["21–30 层", "31–40 层"];
    private static readonly string[] FarmingDungeonLabels = ["朝圣交错路", "死者宫殿", "天之御柱", "正统优雷卡"];
    private static readonly string[] FullSaveDeletionSlotLabels = ["第 1 槽", "第 2 槽"];

    /// <summary>
    /// 「深層迷宮」「掛機模式」兩個下拉共用一個寬度：依所有可能出現的選項文字實際字寬算出，
    /// 避免像「死靈術士（成就）」這種長文案被截掉，同時又比原本的 260 窄，
    /// 讓標籤文字可以留在控件左邊。
    /// </summary>
    private static float SelectionComboWidth()
    {
        string[][] labelSets = [FarmingDungeonLabels, FarmingModeLabels, ProgressionModeLabels, OrthosModeLabels];
        float width = 0f;
        foreach (string[] labels in labelSets)
            foreach (string label in labels)
                width = MathF.Max(width, ImGui.CalcTextSize(label).X);
        // 下拉箭頭與左右內距約佔 30 餘像素，再限制在合理區間內。
        return Math.Clamp(width + 34f, 140f, 210f);
    }

    private bool IsOrthosHoard => _configuration.Farming is
        { DungeonId: 3, OrthosHoard: true, FreeExploration: false, RelicMaterial: false };

    private bool IsFixedFloorsetHoard => (IsOrthosHoard || _configuration.Farming.DungeonId == 4) &&
        !_configuration.Farming.FreeExploration &&
        (IsOrthosHoard || _configuration.Farming.RelicMaterial ||
         _fsfScenarioIndex is 0 or 1 && _configuration.Farming.Mode == FarmingMode.Hoard) &&
        _configuration.Farming.GetPreferences(_configuration, FarmingMode.Hoard).BandedEnabled == true;

    private string? GetSelectedDetailedMapScenarioKey() =>
        IsFixedFloorsetHoard
            ? IsOrthosHoard ? DetailedMapScenarioCatalog.EurekaOrthos21To30.Key
                : DetailedMapCatalogManager.GetScenarioKey(_configuration.Farming.RelicMaterial ? 0 : _fsfScenarioIndex)
            : null;

    private void DrawFarmingSelection(bool running)
    {
        var settings = _configuration.Farming;
        int dungeon = settings.DungeonId switch
        {
            1 => 1,
            2 => 2,
            3 => 3,
            _ => 0
        };
        ImGui.BeginDisabled(running);
        float comboWidth = SelectionComboWidth();
        ImGui.AlignTextToFramePadding();
        ImGui.TextUnformatted("深层迷宫");
        ImGui.SameLine();
        ImGui.SetNextItemWidth(comboWidth);
        if (ImGui.Combo("##fsdDungeon", ref dungeon, FarmingDungeonLabels, FarmingDungeonLabels.Length))
        {
            settings.DungeonId = dungeon switch
            {
                1 => 1u,
                2 => 2u,
                3 => 3u,
                _ => 4u
            };
            if (settings.DungeonId != 4)
            {
                _fsfScenarioIndex = 1;
                _configuration.NecromancerFsdScenarioIndex = 1;
            }
            _configuration.Save();
            _farmingError = null;
        }
        ImGui.EndDisabled();

        bool pt = settings.DungeonId == 4;
        var baseMode = settings.GetMode(settings.DungeonId);
        int mode;
        if (pt)
        {
            mode = settings.FreeExploration ? 5
                : settings.RelicMaterial || baseMode == FarmingMode.Aetherpool ? 1
                : (int)baseMode;
        }
        else
        {
            mode = settings.FreeExploration ? 3
                : settings.RelicMaterial ? 2
                : IsOrthosHoard ? 4
                : baseMode == FarmingMode.NormalSummit ? 1
                : 0;
        }
        var modeLabels = pt ? FarmingModeLabels : settings.DungeonId == 3 ? OrthosModeLabels : ProgressionModeLabels;
        ImGui.BeginDisabled(running);
        ImGui.AlignTextToFramePadding();
        ImGui.TextUnformatted("挂机模式");
        ImGui.SameLine();
        ImGui.SetNextItemWidth(comboWidth);
        if (ImGui.Combo("##fsdMode", ref mode, modeLabels, modeLabels.Length))
        {
            if (pt)
            {
                settings.FreeExploration = mode == 5;
                settings.RelicMaterial = mode == 1;
                settings.SetMode(4, mode switch
                {
                    0 => FarmingMode.Hoard,
                    1 => FarmingMode.Hoard,
                    2 => FarmingMode.HoardDiscovery,
                    3 => FarmingMode.DeepProgression,
                    4 => FarmingMode.NormalSummit,
                    _ => FarmingMode.DeepProgression
                });
            }
            else
            {
                settings.FreeExploration = mode == 3;
                settings.RelicMaterial = mode == 2;
                settings.SetMode(settings.DungeonId, mode == 4 ? FarmingMode.Hoard : mode == 1 ? FarmingMode.NormalSummit : FarmingMode.DeepProgression);
            }
            _configuration.Save();
            _farmingError = null;
        }
        ImGui.EndDisabled();

        if (settings.FreeExploration)
        {
            DrawFreeExplorationSelection(running);
            return;
        }

        ImGui.BeginDisabled(running);
        bool preparedStrength = DrawStrengthSaveSource();
        var effectiveMode = settings.RelicMaterial ? FarmingMode.Hoard : settings.GetMode(settings.DungeonId);
        if (settings.RelicMaterial)
            DrawRelicPresetSelection();
        else if (IsOrthosHoard)
        {
            ImGui.TextUnformatted("固定层段 21–30 层");
            if (_detailedMapCatalogManager.CurrentCatalog?.ScenarioKey != DetailedMapScenarioCatalog.EurekaOrthos21To30.Key)
                ImGui.TextDisabled("尚无正统优雷卡详细地图，将使用一般探索。");
        }
        else if (effectiveMode == FarmingMode.Hoard)
        {
            int floor = _fsfScenarioIndex;
            ImGui.SetNextItemWidth(180);
            if (ImGui.Combo("起始层段##fsdFloorset", ref floor, HoardFloorsetLabels, 2))
            {
                _fsfScenarioIndex = floor;
                _configuration.NecromancerFsdScenarioIndex = floor;
                _configuration.Save();
            }
        }
        else if (preparedStrength)
            ImGui.TextWrapped("准备1份较多跳层松杜香的 1、11 或 21 层起点存档");
        else if (effectiveMode == FarmingMode.HoardDiscovery)
            ImGui.TextWrapped("准备1份有至少1个感知宝藏的任意起点层存档");
        else if (effectiveMode == FarmingMode.NormalSummit)
            ImGui.TextUnformatted($"第 {FarmingPlan.SummitStartFloor(settings.DungeonId)} 层开始，直到登顶");
        ImGui.EndDisabled();
        DrawGripExchangeSettings(running, effectiveMode);
        if (FarmingPlan.IsProgressionMode(effectiveMode))
        {
            DrawExternalSaveSelection(running);
            var prefs = settings.GetPreferences(_configuration, effectiveMode);
            if (prefs.KeepSave && prefs.Cycles == 2 &&
                (_currentInDeepDungeon || _useExternalSave && _externalSelected is { } first &&
                    _externalSlots.Any(s => s.Index != first.Index && s.Empty)))
            {
                ImGui.BeginDisabled(running);
                DrawSecondSaveStart(settings.DungeonId, settings.DungeonId == 1 ? 200 : 100, prefs);
                ImGui.EndDisabled();
            }
        }
    }

    private void DrawFarmingOptions()
    {
        FsdSection.Header("挂机选项");
        ImGui.Indent();
        bool running = _ddHost?.FsdActive == true;
        var activePlan = running ? _ddHost?.Context?.FarmingPlan : null;
        var settings = _configuration.Farming;
        var mode = activePlan?.Mode ?? (settings.RelicMaterial ? FarmingMode.Hoard : settings.GetMode(settings.DungeonId));
        bool free = activePlan?.FreeExploration ?? settings.FreeExploration;
        bool relic = activePlan?.RelicMaterial ?? settings.RelicMaterial;
        bool continuing = activePlan?.ContinuesExistingProgress == true;
        var preferences = settings.GetPreferences(_configuration, mode);
        var options = running ? _ddHost?.RunOptionsProvider?.Current : null;
        bool hoard = options?.BandedEnabled ?? (preferences.BandedEnabled == true);
        bool gold = options?.OpenGold ?? preferences.OpenGold;
        bool silver = options?.OpenSilver ?? preferences.OpenSilver;
        bool bronze = options?.OpenBronze ?? preferences.OpenBronze;
        bool editableChests = free || activePlan is { ManagedContinuation: true, IsProgression: true };
        bool changed;

        // 地圖／道具面板的懸浮窗開關放在最上面，方便隨時開關。
        bool showOverlayWindow = _configuration.NecromancerShowDungeonOverlayWindow;
        if (ImGui.Checkbox("开启悬浮窗##fsdDungeonOverlayWindow", ref showOverlayWindow))
        {
            _configuration.NecromancerShowDungeonOverlayWindow = showOverlayWindow;
            _configuration.Save();
        }
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip("把地图与道具／魔石面板单独显示为悬浮窗；四个深层迷宫以外自动隐藏，窗口大小跟随内容，可拖动位置。");

        // 失敗後繼續緊跟懸浮窗開關一行之後。
        bool cycleKeepSave = running ? _ddHost?.Context?.FarmingPlan?.KeepSave == true : preferences.KeepSave;
        if (mode != FarmingMode.NormalSummit && !cycleKeepSave)
        {
            bool retry = _ddHost?.ActiveFarming?.Session.Plan.ContinueOnFailure ?? preferences.ContinueOnFailure;
            if (ImGui.Checkbox("失败后继续##fsf_retry_fail", ref retry))
            {
                preferences.ContinueOnFailure = retry;
                if (_ddHost?.ActiveFarming is { } active)
                {
                    active.Session.SetContinueOnFailure(retry);
                    if (_ddHost.Context is { } ctx) ctx.FarmingPlan = active.Session.Plan;
                }
                _configuration.Save();
            }
        }
        ImGui.Spacing();

        ImGui.BeginDisabled(ProgressionPauseLocked);
        ImGui.BeginDisabled(running);
        bool autoDeleteSave = settings.AutoDeleteSaveWhenFull;
        if (ImGui.Checkbox("存档已满时自动清理", ref autoDeleteSave))
        {
            settings.AutoDeleteSaveWhenFull = autoDeleteSave;
            _configuration.Save();
        }
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip("新建存档时，若两槽皆有存档，清理所选槽位后继续。");
        ImGui.SameLine();
        bool forceDelete = settings.ForceDeleteSlotOnEntry;
        ImGui.BeginDisabled(!autoDeleteSave);
        int deletionSlot = settings.FullSaveDeletionSlot is 0 ? 0 : 1;
        ImGui.SetNextItemWidth(100);
        if (ImGui.Combo("##fullSaveDeletionSlot", ref deletionSlot, FullSaveDeletionSlotLabels, 2))
        {
            settings.FullSaveDeletionSlot = deletionSlot;
            _configuration.Save();
        }
        ImGui.EndDisabled();
        ImGui.BeginDisabled(!autoDeleteSave);
        bool forceDeleteChanged = ImGui.Checkbox("进入副本前或退出副本后强制删除所选存档槽", ref forceDelete);
        ImGui.EndDisabled();
        if (forceDeleteChanged)
        {
            settings.ForceDeleteSlotOnEntry = forceDelete;
            _configuration.Save();
        }
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip("需先开启「存档已满时自动清理」：\n新建存档入场前、以及退出副本后，若所选槽位有存档，会强制删除该槽位。");
        if (forceDelete && autoDeleteSave)
            ImGui.TextColored(new Vector4(1f, 0.35f, 0.35f, 1f), "有一定丢档风险");

        // 隊長專屬設定：非隊長、以及單人時都看不到這一行。
        if (DeepDungeon.Fsd.Dalamud.Runtime.Entry.PartyEntryRole.SelfIsLeader &&
            DeepDungeon.Fsd.Dalamud.Runtime.Entry.PartyEntryRole.Members > 1)
        {
            int leaderWait = settings.LeaderPartyWaitSeconds;
            ImGui.SetNextItemWidth(90);
            if (ImGui.InputInt("出发前等待队友时间（秒）##leaderPartyWait", ref leaderWait))
            {
                if (leaderWait < 0) leaderWait = 0;
                else if (leaderWait > 120) leaderWait = 120;
                settings.LeaderPartyWaitSeconds = leaderWait;
                _configuration.Save();
            }
            if (ImGui.IsItemHovered())
                ImGui.SetTooltip("多人组队时，队长在启动后第一次入场前原地等待队友的时间。0 为关闭；单人模式不生效。");
        }

        if (mode == FarmingMode.NormalSummit && !free)
        {
            bool restart = activePlan?.RestartSummitAfterFailure ?? settings.RestartSummitAfterFailure;
            if (ImGui.Checkbox("失败后重新开始", ref restart))
            {
                settings.RestartSummitAfterFailure = restart;
                _configuration.Save();
            }
            if (ImGui.IsItemHovered())
                ImGui.SetTooltip("角色持续倒下 30 秒后退本，退本后可移动满 0.5 秒才开始重试。");
        }
        ImGui.EndDisabled();
        ImGui.Spacing();
        if (settings.DungeonId == 3)
        {
            bool skipStrong = settings.OrthosSkipStrongMonsters;
            if (ImGui.Checkbox("不主动攻击强力怪物##orthosSkipStrongMonsters", ref skipStrong))
            {
                settings.OrthosSkipStrongMonsters = skipStrong;
                _configuration.Save();
            }
            if (ImGui.IsItemHovered())
                ImGui.SetTooltip("正统优雷卡非首领楼层：血量超过门槛的怪物没有仇恨时不选中、不攻击、也不挑衅拉怪；被它或队友的战斗带进仇恨后照常处理。");
            ImGui.SameLine();
            ImGui.BeginDisabled(!skipStrong);
            int strongHp = (int)OrthosStrongMobPolicy.NormalizeMaxHp(settings.OrthosStrongMobMaxHp);
            ImGui.SetNextItemWidth(130);
            if (ImGui.InputInt("血量门槛##orthosStrongMobMaxHp", ref strongHp, 10000, 100000))
            {
                settings.OrthosStrongMobMaxHp = (uint)Math.Clamp(strongHp,
                    (int)OrthosStrongMobPolicy.MinStrongMobMaxHpThreshold,
                    (int)OrthosStrongMobPolicy.MaxStrongMobMaxHpThreshold);
                _configuration.Save();
            }
            ImGui.EndDisabled();
            if (ImGui.IsItemHovered())
                ImGui.SetTooltip("血量超过这个数字才算强力怪，默认 300000。后续楼层若出现血更高的普通小怪，把门槛往上调。");
        }
        bool preferEngaged = settings.PreferEngagedTargets;
        if (ImGui.Checkbox("优先选中有仇恨的目标##preferEngagedTargets", ref preferEngaged))
        {
            settings.PreferEngagedTargets = preferEngaged;
            _configuration.Save();
        }
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip("多人组队：优先选中队友已经开怪的目标并进攻，而不是另外拉一只新的；没有人开怪时照原本逻辑选怪。单人不受影响。");

        ImGui.Spacing();
        ImGui.BeginDisabled(continuing);
        DrawCycleOptions(preferences, mode);
        if (FarmingPlan.IsProgressionMode(mode) && !free)
            ImGui.TextWrapped("单轮攻略领取最终层奖励后会留在副本内。多轮或无限循环会在领奖后退本。");
        ImGui.EndDisabled();
        ImGui.EndDisabled();
        if (running)
        {
            if (ProgressionPauseLocked && _ddHost is { } active && !string.IsNullOrEmpty(active.CurrentStatus))
                ImGui.TextWrapped(active.CurrentStatus);
            ImGui.TextDisabled($"完成循环：{_ddHost!.CompletedLoops}/{(_ddHost.Infinite ? "∞" : _ddHost.TargetLoops)}");
            if ((_ddHost.ActiveFarming?.Session.Plan is { } retryPlan && FarmingSessionPolicy.RetriesAfterFailure(retryPlan)) ||
                _ddHost.FarmingFailures > 0)
                ImGui.TextDisabled($"失败重试：{_ddHost.FarmingFailures}");
            if (mode == FarmingMode.HoardDiscovery)
                ImGui.TextDisabled($"宝藏发现：{_ddHost.HoardDiscoveries}");
            if (_ddHost.Context?.FarmingPlan?.SaveUse == SaveUse.Prepared)
                ImGui.TextDisabled(_ddHost.PreparedSaveDescription);
        }
        ImGui.Unindent();

        // 寶箱與挖寶自成一組，放在掛機選項之後，不再混在選項清單中間。
        FsdSection.Header("宝箱/挖宝");
        ImGui.Indent();
        ImGui.BeginDisabled(ProgressionPauseLocked);
        ImGui.BeginDisabled(!free && FarmingTargetPolicy.LocksHoard(mode));
        changed = ImGui.Checkbox("埋藏的宝藏", ref hoard);
        ImGui.EndDisabled();
        DrawFreeBlindSearchOptions(running, free, hoard);
        ImGui.BeginDisabled(!editableChests && FarmingTargetPolicy.LocksGold(mode));
        changed |= ImGui.Checkbox("开启金宝箱", ref gold);
        ImGui.EndDisabled();
        ImGui.BeginDisabled(!editableChests && FarmingTargetPolicy.LocksSilverBronze(mode) ||
            relic || mode == FarmingMode.Aetherpool && silver && !bronze);
        changed |= ImGui.Checkbox("开启银宝箱", ref silver);
        ImGui.EndDisabled();
        ImGui.BeginDisabled(!editableChests && FarmingTargetPolicy.LocksSilverBronze(mode) ||
            mode == FarmingMode.Aetherpool && bronze && !silver);
        changed |= ImGui.Checkbox("开启铜宝箱", ref bronze);
        ImGui.EndDisabled();
        if (settings.DungeonId == 4 && (relic || mode == FarmingMode.Aetherpool) && ImGui.IsItemHovered())
            ImGui.SetTooltip("要刷陶片，请勾选铜宝箱。");
        if (changed)
        {
            if (!continuing)
            {
                preferences.BandedEnabled = hoard;
                preferences.OpenGold = gold; preferences.OpenSilver = silver; preferences.OpenBronze = bronze;
                _configuration.Save();
            }
            _ddHost?.SetFarmingTargets(hoard, gold, silver, bronze);
            _farmingError = null;
        }
        ImGui.BeginDisabled(mode == FarmingMode.HoardDiscovery);
        bool aggressiveChestInteraction = free
            ? settings.GetFreeExplorationPreferences().AggressiveChestInteraction
            : _configuration.AggressiveChestInteraction;
        if (ImGui.Checkbox("更积极的开箱##aggressiveChestInteraction", ref aggressiveChestInteraction))
        {
            if (free)
            {
                settings.GetFreeExplorationPreferences().AggressiveChestInteraction = aggressiveChestInteraction;
                _ddHost?.RunOptionsProvider?.Update(o => o.LocalAggressiveChestInteraction = aggressiveChestInteraction);
            }
            else _configuration.AggressiveChestInteraction = aggressiveChestInteraction;
            _configuration.Save();
        }
        ImGui.SameLine();
        ImGui.TextDisabled("(?)");
        if (ImGui.IsItemHovered())
        {
            ImGui.BeginTooltip();
            ImGui.PushTextWrapPos(ImGui.GetFontSize() * 32f);
            ImGui.TextUnformatted("启用该项目会增加开箱的力度, 如帧数较低或战斗时很难成功开箱, 请启用以增加对输出或其他插件抢占成功率. 若没有遇到这个问题, 请不要启用");
            ImGui.PopTextWrapPos();
            ImGui.EndTooltip();
        }
        ImGui.EndDisabled();
        ImGui.EndDisabled();
        ImGui.Unindent();
    }

    // 錯誤或提示只出現在按鈕列之後的同一行文字裡：錯誤紅字，一般提示（含隊長等待倒數）綠字。
    private void DrawFsdStatusText()
    {
        string? error = _farmingError
            ?? (_fsdStartDenialNoticeProvider?.Invoke() is { Length: > 0 } denial ? denial : null)
            ?? (_ddHost is { FsdActive: false, LastStatusIsError: true } ? _ddHost.LastStatus : null);
        if (!string.IsNullOrEmpty(error))
        {
            ImGui.TextColored(StatusErrorColor, error);
            return;
        }
        if (_ddHost?.CurrentStatus is { Length: > 0 } notice)
            ImGui.TextColored(StatusInfoColor, notice);
    }

    private void DrawCycleOptions(FarmingPreferences preferences, FarmingMode mode)
    {
        bool running = _ddHost?.FsdActive == true;
        bool keep = running ? _ddHost?.Context?.FarmingPlan?.KeepSave == true : preferences.KeepSave;
        ImGui.BeginDisabled(running);
        if (ImGui.Checkbox("达到目标后保留存档##fsf_keep", ref keep))
        {
            preferences.KeepSave = keep;
            if (keep)
            {
                preferences.Cycles = TaskContinuationPolicy.RetainedCycles(preferences.Cycles);
                preferences.Infinite = false;
            }
            _configuration.Save();
        }
        ImGui.EndDisabled();
        if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
            ImGui.SetTooltip("到达目标后保留存档；设定 2 次时将依序完成两个存档槽（双存档轮刷）。");
        // 「无限循环 + 循环 N 次」自成一行，不再跟在上面的存档选项后面。
        bool preparedOnly = !_configuration.Farming.RelicMaterial && !_configuration.Farming.FreeExploration &&
            _configuration.Farming.DungeonId == 4 &&
            _configuration.Farming.Mode is FarmingMode.Aetherpool or FarmingMode.HoardDiscovery;
        ImGui.BeginDisabled(keep);
        bool infinite = _ddHost?.FsdActive == true ? _ddHost.Infinite : preferences.Infinite;
        int cycles = _ddHost?.FsdActive == true ? _ddHost.TargetLoops : preferences.Cycles;
        if (keep)
        {
            infinite = false;
            cycles = preparedOnly ? 1 : TaskContinuationPolicy.RetainedCycles(cycles);
        }
        bool changed = ImGui.Checkbox("无限循环##fsf_inf", ref infinite);
        ImGui.EndDisabled();

        // 循環次數與無限循環同一行；勾選無限循環時隱藏「循环［ ］次」。
        if (!infinite)
        {
            ImGui.SameLine();
            ImGui.BeginDisabled(keep && (running || preparedOnly));
            ImGui.AlignTextToFramePadding();
            ImGui.TextUnformatted("循环");
            ImGui.SameLine();
            ImGui.SetNextItemWidth(70);
            changed |= ImGui.InputInt("##fsf_loops", ref cycles);
            ImGui.SameLine();
            ImGui.AlignTextToFramePadding();
            ImGui.TextUnformatted("次");
            ImGui.EndDisabled();
        }
        if (changed)
        {
            cycles = keep ? Math.Clamp(cycles, 1, 2) : Math.Max(1, cycles);
            preferences.Cycles = cycles;
            preferences.Infinite = infinite;
            _configuration.Save();
            _ddHost?.SetCycleTargets(cycles, infinite);
        }
        if (keep && !preparedOnly)
            ImGui.TextWrapped("1 次保留目前存档；2 次依序完成两个存档。另一档已达标就结束，团灭且无法进入才删除该档重建。");
    }

    public FsdControlResult StartSelectedFarming(FsdStartRequest request)
    {
        if (Service.ClientState.TerritoryType == PreEcho.EncounterCatalog.StandalonePt99Territory)
        {
            if (request.StopAfterFloor.HasValue || request.DiagnosticStartFloor.HasValue || request.ResumeSlot.HasValue ||
                request.Scenario == FsdStartScenario.ControlledSurvey)
                return new(false, "单 99 王战没有十层组起点或存档槽位。");
            if (_dutyState is not { IsInDuty: true, IsTransitioning: false, DungeonId: 4, Floor: 99, PassageOpen: false } ||
                Service.LocalPlayer is not { IsDead: false })
                return new(false, "等待已加载且尚未结束的单 99 王战。");
            if (!TryStartOutsideDutyFsd(() => new StandalonePt99Scenario(), 1, false, null, out var standaloneError))
                return new(false, standaloneError);
            return new(true, Scenario: StandalonePt99Scenario.Title);
        }
        if (request.Scenario == FsdStartScenario.ControlledSurvey)
            return new FsdControlResult(false, "妖宫受控采集已移除。");
        var settings = _configuration.Farming;
        uint dungeonId = settings.DungeonId is 1 or 2 or 3 ? settings.DungeonId : 4u;
        if (settings.RelicMaterial) return StartRelicFarming(request, dungeonId);
        if (settings.FreeExploration) return StartFreeExploration(request, dungeonId);
        var effectiveMode = settings.GetMode(dungeonId);
        if (FarmingPlan.IsProgressionMode(effectiveMode) && _useExternalSave)
            return StartExternalSave(request, dungeonId);
        bool started = TryStartFarming(CreateSelectedFarmingRequest(request), out string error);
        return new FsdControlResult(started, error);
    }

    private FsdFarmingRequest CreateSelectedFarmingRequest(FsdStartRequest request)
    {
        var settings = _configuration.Farming;
        uint dungeonId = settings.DungeonId is 1 or 2 or 3 ? settings.DungeonId : 4u;
        var effectiveMode = settings.GetMode(dungeonId);
        var p = settings.GetPreferences(_configuration, effectiveMode);
        bool prepared = effectiveMode is FarmingMode.Aetherpool or FarmingMode.HoardDiscovery;
        int startFloor = effectiveMode switch
        {
            FarmingMode.DeepProgression => 1,
            FarmingMode.NormalSummit => FarmingPlan.SummitStartFloor(dungeonId),
            _ => dungeonId == 3 || _fsfScenarioIndex == 0 ? 21 : 31
        };
        return new FsdFarmingRequest(effectiveMode, prepared ? SaveUse.Prepared : SaveUse.Create,
            startFloor, p.Cycles, p.Infinite,
            new FarmingTargets(p.BandedEnabled == true, p.OpenGold, p.OpenSilver, p.OpenBronze),
            request, DungeonId: dungeonId) { ContinueOnFailure = p.ContinueOnFailure, KeepSave = p.KeepSave };
    }

    private void OnFarmingStartClicked()
    {
        if (Service.ClientState.TerritoryType == PreEcho.EncounterCatalog.StandalonePt99Territory)
        {
            var result = StartSelectedFarming(new FsdStartRequest());
            _farmingError = result.Ok ? null : result.Error;
            if (!result.Ok)
                Service.Log.Warning($"[Necromancer] FSD start rejected: {result.Error}");
            return;
        }
        var settings = _configuration.Farming;
        uint dungeonId = settings.DungeonId is 1 or 2 or 3 ? settings.DungeonId : 4u;
        if (settings.RelicMaterial || settings.FreeExploration || _useExternalSave)
        {
            ConfirmPilgrimsJob(dungeonId, () =>
            {
                var result = StartSelectedFarming(new FsdStartRequest());
                _farmingError = result.Ok ? null : result.Error;
                if (!result.Ok)
                    Service.Log.Warning($"[Necromancer] FSD start rejected: {result.Error}");
            }, FarmingJobPopup, ref _pendingFarmingJob);
            return;
        }
        var request = CreateSelectedFarmingRequest(new FsdStartRequest());
        ConfirmPilgrimsJob(request.DungeonId, () => ConfirmFarmingSave(request), FarmingJobPopup, ref _pendingFarmingJob);
    }

    private void ConfirmFarmingSave(FsdFarmingRequest request)
    {
        ulong character = Service.PlayerState.ContentId;
        if (character == 0 || !HasResumableSave(character, request.DungeonId))
        {
            StartFarmingFromUi(request);
            return;
        }

        _pendingFarmingStart = (character, request);
        _saveConfirmationHoldStartedAt = null;
        ImGui.OpenPopup(SaveConfirmationPopup);
    }

    private void DrawFarmingSaveConfirmation(bool startDisabled)
    {
        if (!ImGui.IsPopupOpen(SaveConfirmationPopup))
        {
            _pendingFarmingStart = null;
            _saveConfirmationHoldStartedAt = null;
            return;
        }

        float font = ImGui.GetFontSize();
        var padding = new Vector2(font * 1.3f, font);
        var viewport = ImGui.GetMainViewport();
        float width = Math.Clamp(viewport.WorkSize.X - 4 * padding.X, 14 * font, 35 * font);
        var center = viewport.WorkPos + viewport.WorkSize * 0.5f;
        ImGui.SetNextWindowPos(center, ImGuiCond.Appearing, new Vector2(0.5f));
        float windowWidth = width + 2 * padding.X;
        ImGui.SetNextWindowSizeConstraints(new Vector2(windowWidth, 0), new Vector2(windowWidth, float.MaxValue));
        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, padding);
        ImGui.PushStyleVar(ImGuiStyleVar.PopupRounding, font * 0.7f);
        ImGui.PushStyleVar(ImGuiStyleVar.WindowRounding, font * 0.7f);
        ImGui.PushStyleVar(ImGuiStyleVar.PopupBorderSize, 1f);
        ImGui.PushStyleVar(ImGuiStyleVar.FrameRounding, font * 0.4f);
        ImGui.PushStyleColor(ImGuiCol.PopupBg, 0xff382821);
        ImGui.PushStyleColor(ImGuiCol.Border, 0xff82624b);

        bool visible = ImGui.BeginPopupModal(SaveConfirmationPopup,
            ImGuiWindowFlags.AlwaysAutoResize | ImGuiWindowFlags.NoTitleBar | ImGuiWindowFlags.NoMove);
        try
        {
            if (!visible)
            {
                _saveConfirmationHoldStartedAt = null;
                return;
            }
            if (_pendingFarmingStart is not { } pending || pending.Character != Service.PlayerState.ContentId)
            {
                CloseFarmingSaveConfirmation();
                return;
            }

            DrawSaveConfirmationNotice(width, font);
            ImGui.Spacing();
            ImGui.PushTextWrapPos(ImGui.GetCursorPosX() + width);
            ImGui.TextUnformatted(NewSaveWarning);
            ImGui.PopTextWrapPos();
            ImGui.Spacing();

            const string cancelLabel = "取消";
            float cancelWidth = ImGui.CalcTextSize(cancelLabel).X + 2.4f * font;
            float confirmWidth = ImGui.CalcTextSize(ConfirmNewSaveLabel).X + 2.4f * font;
            float gap = font * 0.65f;
            float height = ImGui.GetFrameHeight() + font * 0.8f;
            ImGui.SetCursorPosX(ImGui.GetCursorPosX() + Math.Max(0, width - cancelWidth - gap - confirmWidth));
            ImGui.PushStyleColor(ImGuiCol.Button, 0xff47352c);
            ImGui.PushStyleColor(ImGuiCol.ButtonHovered, 0xff5b493b);
            ImGui.PushStyleColor(ImGuiCol.ButtonActive, 0xff45392e);
            bool cancelled = ImGui.Button(cancelLabel, new Vector2(cancelWidth, height));
            ImGui.PopStyleColor(3);
            if (cancelled)
            {
                CloseFarmingSaveConfirmation();
                return;
            }

            ImGui.SameLine(0, gap);
            ImGui.BeginDisabled(startDisabled);
            ImGui.PushStyleColor(ImGuiCol.Button, 0xff865831);
            ImGui.PushStyleColor(ImGuiCol.ButtonHovered, 0xffa37144);
            ImGui.PushStyleColor(ImGuiCol.ButtonActive, 0xff9b6635);
            ImGui.Button(ConfirmNewSaveLabel, new Vector2(confirmWidth, height));
            bool holding = !startDisabled && ImGui.IsItemActive() && ImGui.IsItemHovered() &&
                ImGui.IsMouseDown(ImGuiMouseButton.Left);
            float progress = UpdateSaveConfirmationHold(holding, ImGui.IsMouseClicked(ImGuiMouseButton.Left),
                ImGui.GetFrameCount(), Environment.TickCount64);
            DrawSaveConfirmationProgress(progress, font);
            ImGui.PopStyleColor(3);
            ImGui.EndDisabled();

            if (progress < 1f)
                return;

            CloseFarmingSaveConfirmation();
            StartFarmingFromUi(pending.Request);
        }
        finally
        {
            if (visible) ImGui.EndPopup();
            ImGui.PopStyleColor(2);
            ImGui.PopStyleVar(5);
        }
    }

    private static void DrawSaveConfirmationNotice(float width, float font)
    {
        var draw = ImGui.GetWindowDrawList();
        Vector2 header = ImGui.GetCursorScreenPos();
        float iconSize = 2 * font;
        float iconFont = font * 1.17f;
        draw.AddRectFilled(header, header + new Vector2(iconSize), ImGui.GetColorU32(0xff734e30), font * 0.45f);
        Vector2 iconTextSize = ImGui.CalcTextSize("i") * (iconFont / font);
        draw.AddText(ImGui.GetFont(), iconFont, header + (new Vector2(iconSize) - iconTextSize) * 0.5f,
            ImGui.GetColorU32(0xfffed6bb), "i");
        draw.AddText(ImGui.GetFont(), font * 1.22f, header + new Vector2(iconSize + font * 0.7f, font * 0.39f),
            ImGui.GetColorU32(ImGuiCol.Text), SaveConfirmationTitle);
        ImGui.Dummy(new Vector2(width, iconSize));
        ImGui.Spacing();

        float inset = font * 0.75f;
        float wrapWidth = width - 2 * inset;
        Vector2 card = ImGui.GetCursorScreenPos();
        float cardHeight = ImGui.CalcTextSize(ResumableSaveNotice, false, wrapWidth).Y + 2 * inset;
        draw.AddRectFilled(card, card + new Vector2(width, cardHeight), ImGui.GetColorU32(0xff4e3728), font * 0.45f);
        ImGui.SetCursorScreenPos(card + new Vector2(inset));
        ImGui.PushTextWrapPos(ImGui.GetCursorPosX() + wrapWidth);
        ImGui.TextUnformatted(ResumableSaveNotice);
        ImGui.PopTextWrapPos();
        ImGui.SetCursorScreenPos(new Vector2(card.X, card.Y + cardHeight));
        ImGui.Dummy(Vector2.Zero);
    }

    private static void DrawSaveConfirmationProgress(float progress, float font)
    {
        Vector2 min = ImGui.GetItemRectMin();
        Vector2 max = ImGui.GetItemRectMax();
        float inset = font * 0.22f;
        float height = font * 0.24f;
        var left = new Vector2(min.X + inset, max.Y - inset - height);
        var right = new Vector2(max.X - inset, max.Y - inset);
        var draw = ImGui.GetWindowDrawList();
        draw.AddRectFilled(left, right, ImGui.GetColorU32(0xff4b3322), height * 0.5f);
        if (progress > 0)
        {
            right.X = left.X + (right.X - left.X) * progress;
            draw.AddRectFilled(left, right, ImGui.GetColorU32(0xffffc791), height * 0.5f);
        }
    }

    private float UpdateSaveConfirmationHold(bool holding, bool pressed, int frame, long now)
    {
        if (!holding || _saveConfirmationHoldFrame != frame - 1)
            _saveConfirmationHoldStartedAt = null;
        if (holding && pressed)
            _saveConfirmationHoldStartedAt = now;
        _saveConfirmationHoldFrame = frame;
        return _saveConfirmationHoldStartedAt is { } startedAt
            ? Math.Clamp((now - startedAt) / (float)SaveConfirmationHoldMs, 0f, 1f)
            : 0f;
    }

    private void CloseFarmingSaveConfirmation()
    {
        _pendingFarmingStart = null;
        _saveConfirmationHoldStartedAt = null;
        ImGui.CloseCurrentPopup();
    }

    private void StartFarmingFromUi(FsdFarmingRequest request)
    {
        try
        {
            bool started = TryStartFarming(request, out string error);
            _farmingError = started ? null : error;
            if (!started)
                Service.Log.Warning($"[Necromancer] FSD start rejected: {error}");
        }
        catch (Exception ex)
        {
            _farmingError = "启动 FSD 时发生错误，请检查日志。";
            Service.Log.Error($"[Necromancer] FSD start failed: {ex}");
        }
    }

    public bool TryStartFarming(FsdFarmingRequest request, out string error)
    {
        var (mode, saveUse, startFloor, cycles, infinite, targets, checkpointOptions, dungeonId) = request;
        if (mode == FarmingMode.DeepProgression && dungeonId is 1 or 2 &&
            Service.LocalPlayer?.ClassJob.RowId is not (23 or 31 or 38))
        {
            error = "死宫／天宫死灵术士（成就）模式仅支持机工士、吟游诗人、舞者。请切换职业后再启动。";
            return false;
        }
        var (hoard, gold, silver, bronze) = targets;
        var (stopAfterFloor, diagnosticStartFloor, resumeSlot, holdOnFailure, _) = checkpointOptions ?? new FsdStartRequest();
        bool holdAfterClear = checkpointOptions?.HoldAfterClear == true;
        int maxFloor = dungeonId == 1 ? 200 : 100;
        int terminalEntry = maxFloor - 9;
        bool hoardReview = holdAfterClear && dungeonId == 4 && mode == FarmingMode.Hoard &&
            diagnosticStartFloor is 21 or 31 && !stopAfterFloor.HasValue;
        if (stopAfterFloor.HasValue && (!FarmingPlan.IsProgressionMode(mode) ||
            stopAfterFloor.Value < startFloor + 9 || stopAfterFloor.Value > maxFloor || stopAfterFloor.Value % 10 != 0))
        {
            error = $"停止层数只支持深层攻略模式，且必须为 10 至 {maxFloor} 的十层边界。";
            return false;
        }
        if (!FarmingPlan.TryCreate(mode, saveUse, startFloor, cycles, infinite, hoard, gold, silver, bronze,
                out var plan, out error, dungeonId)) return false;
        if (!hoardReview && (holdOnFailure || resumeSlot.HasValue) && (mode != FarmingMode.DeepProgression ||
            (!stopAfterFloor.HasValue && (!diagnosticStartFloor.HasValue || resumeSlot.HasValue && !holdOnFailure)) ||
            (resumeSlot.HasValue && (resumeSlot.Value < 0 || !diagnosticStartFloor.HasValue))))
        {
            error = "保留现场须指定深层测试起点或停止层；续用槽位须指定起点，并设定停止层或保留失败现场。";
            return false;
        }
        bool validDiagnosticStart = dungeonId switch
        {
            1 => diagnosticStartFloor is 1 or 51,
            2 or 3 => diagnosticStartFloor is 1 or 21,
            _ => diagnosticStartFloor is 1 or 21 or 31 or 51 or 71
        };
        if (!hoardReview && diagnosticStartFloor is { } checkpoint && (mode != FarmingMode.DeepProgression ||
            (resumeSlot.HasValue ? checkpoint < 1 || checkpoint > terminalEntry || checkpoint % 10 != 1
                : !validDiagnosticStart) ||
            stopAfterFloor is { } endFloor && endFloor < checkpoint + 9))
        {
            error = "新建测试起点与深层迷宫设定不符；指定续用槽位须为十层组起点，且停止层数如有指定须为组末或之后。";
            return false;
        }
        plan = plan! with { StopAfterFloor = stopAfterFloor, StartFloor = diagnosticStartFloor ?? plan.StartFloor,
            ContinueOnFailure = request.ContinueOnFailure, HoldOnFailure = holdOnFailure,
            HoldAfterClear = holdAfterClear,
            RestartSummitAfterFailure = _configuration.Farming.RestartSummitAfterFailure };
        if (_dutyState is { IsInDuty: true } duty &&
            ((!holdOnFailure && !hoardReview) || !resumeSlot.HasValue || resumeSlot is < 0 or > 1 ||
            duty.IsTransitioning || duty.DungeonId != dungeonId ||
            duty.Floor < plan.StartFloor || duty.Floor >= plan.StartFloor + 10))
        {
            error = "原副本接续只支持保留现场的测试，须指定来源槽位与目前所在层段起点。";
            return false;
        }
        plan = TaskContinuationPolicy.WithRetention(ConfigureGripExchange(plan), request.KeepSave);
        cycles = plan.TargetCycles;
        infinite = plan.Infinite;
        var session = new FarmingSession(plan, resumeSlot ?? -1)
        {
            IsPausedSlotProtected = slot => IsPausedSlotProtected(dungeonId, slot)
        };
        string? key = DetailedMapUsagePolicy.ScenarioKey(plan!);
        bool started = TryStartOutsideDutyFsd(() => CreateLocalFarmingScenario(session), cycles, infinite, key, out error);
        if (started)
        {
            _farmingError = null;
            _configuration.Farming.DungeonId = dungeonId;
            _configuration.Farming.RelicMaterial = false;
            _configuration.Farming.FreeExploration = false;
            _configuration.Farming.SetMode(dungeonId, mode);
            _fsfScenarioIndex = dungeonId == 4 && mode == FarmingMode.Hoard && startFloor == 21 ? 0 : 1;
            _configuration.NecromancerFsdScenarioIndex = _fsfScenarioIndex;
            var p = _configuration.Farming.GetPreferences(_configuration, mode);
            p.BandedEnabled = hoard; p.OpenGold = gold; p.OpenSilver = silver; p.OpenBronze = bronze;
            p.ContinueOnFailure = plan.ContinueOnFailure; p.Cycles = cycles; p.Infinite = infinite;
            _configuration.Save();
        }
        return started;
    }
}
