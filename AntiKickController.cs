using System.Runtime.InteropServices;
using DeepDungeon.Fsd.Core;
using DeepDungeon.Fsd.Dalamud;
using Dalamud.Bindings.ImGui;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.Game.Event;
using FFXIVClientStructs.FFXIV.Client.System.Framework;
using FFXIVClientStructs.FFXIV.Client.UI.Misc;

namespace NewFolderThree;

/// <summary>
/// 防止深宮無操作踢出：依客戶端自身的無操作計時器，向遊戲視窗送出一個 200ms 的局部 Ctrl 脈衝。
/// 不移動、不攻擊、不找視窗，也不使用全局 SendInput；出本、過圖、過場或死亡時自動停用。
/// </summary>
internal sealed class AntiKickController : IDisposable
{
    private const uint KeyDownMessage = 0x100;
    private const uint KeyUpMessage = 0x101;
    private const uint VirtualKeyControl = 0xA2;
    private const uint AbortIfHung = 0x2;
    private const long VerifyDelayMilliseconds = 2_000;
    private const long ObservationIntervalMilliseconds = 1_000;

    private static readonly int[] ModifierKeys = [0x10, 0x11, 0x12, 0x5B, 0x5C];

    private readonly Configuration configuration;
    private readonly IClientState client;
    private readonly ICondition conditions;
    private readonly IObjectTable objects;
    private readonly IPluginLog log;
    private readonly AntiKickPulseScheduler scheduler = new();

    private nint pressedWindow;
    private long verifyAt;
    private long nextFailureLog;
    private long nextObservation;
    private AntiKickInputTimers before;

    public AntiKickController(Configuration configuration, IClientState client,
        ICondition conditions, IObjectTable objects, IPluginLog log)
    {
        this.configuration = configuration;
        this.client = client;
        this.conditions = conditions;
        this.objects = objects;
        this.log = log;
    }

    public unsafe void Update()
    {
        long now = Environment.TickCount64;
        if (!scheduler.Holding && now < nextObservation)
            return;
        nextObservation = now + ObservationIntervalMilliseconds;
        try
        {
            bool eligible = IsEligible();
            var timers = eligible
                ? ReadTimers()
                : new AntiKickInputTimers(float.NaN, float.NaN, float.NaN);

            if (verifyAt != 0 && now >= verifyAt)
            {
                verifyAt = 0;
                if (eligible)
                {
                    bool reset = timers.ObservedResetSince(before);
                    Log($"[AntiKick] input-timer-check before={before} after={timers} clientResetObserved={reset}；服务器端是否防踢无法确认。", !reset);
                }
            }

            switch (scheduler.Update(now, eligible, timers, eligible && !scheduler.Holding && ModifierHeld()))
            {
                case AntiKickPulseCommand.Press:
                    var framework = Framework.Instance();
                    nint window = framework == null || framework->GameWindow == null
                        ? 0
                        : framework->GameWindow->WindowHandle;
                    before = timers;
                    // 先登記視窗歸屬：即使送出逾時，key-down 仍可能已送達。
                    pressedWindow = window;
                    if (window == 0 || !SendKey(window, down: true))
                    {
                        ReleaseKey();
                        scheduler.CancelPulse();
                        Log("[AntiKick] 游戏窗口或输入不可用，本次未送出按键脉冲；重试受退避限制。", true);
                    }
                    else
                    {
                        Log($"[AntiKick] input-pulse-down timers={before}；等待抬起并观测计时器。");
                    }
                    break;
                case AntiKickPulseCommand.Release:
                    ReleaseKey();
                    verifyAt = eligible ? now + VerifyDelayMilliseconds : 0;
                    break;
            }

            if (!eligible)
                verifyAt = 0;
        }
        catch (Exception error)
        {
            ReleaseKey();
            scheduler.CancelPulse();
            verifyAt = 0;
            if (now >= nextFailureLog)
            {
                nextFailureLog = now + 60_000;
                Log($"[AntiKick] 观测或按键脉冲失败：{error.Message}", true);
            }
        }
    }

    private unsafe bool IsEligible()
    {
        if (!configuration.Fsd.Farming.AntiKickEnabled || !client.IsLoggedIn)
            return false;
        if (!conditions[ConditionFlag.InDeepDungeon] ||
            !(conditions[ConditionFlag.BoundByDuty] || conditions[ConditionFlag.BoundByDuty56] ||
                conditions[ConditionFlag.BoundByDuty95]) ||
            conditions[ConditionFlag.BetweenAreas] || conditions[ConditionFlag.BetweenAreas51] ||
            conditions[ConditionFlag.WatchingCutscene] || conditions[ConditionFlag.WatchingCutscene78] ||
            conditions[ConditionFlag.OccupiedInCutSceneEvent] || conditions[ConditionFlag.Unconscious] ||
            objects.LocalPlayer is not { IsDead: false })
            return false;

        var events = EventFramework.Instance();
        var dungeon = events == null ? null : events->GetInstanceContentDeepDungeon();
        return dungeon != null && dungeon->DeepDungeonId is >= 1 and <= 4 && dungeon->Floor >= 1;
    }

    private static unsafe AntiKickInputTimers ReadTimers()
    {
        var timers = InputTimerModule.Instance();
        return timers == null
            ? new(float.NaN, float.NaN, float.NaN)
            : new(timers->AfkTimer, timers->ContentInputTimer, timers->InputTimer);
    }

    private static bool ModifierHeld() => ModifierKeys
        .Any(key => (GetAsyncKeyState(key) & 0x8000) != 0);

    private static bool SendKey(nint window, bool down)
    {
        // 只對遊戲視窗送 Ctrl：不做全局 SendInput、不移動、不攻擊、不搜尋視窗。
        // 按鍵需跨幀保持按下，同幀的 down/up 可能被遊戲漏掉。
        nint keyBits = down ? 1 : unchecked((nint)0xC0000001);
        return SendMessageTimeout(window, down ? KeyDownMessage : KeyUpMessage, VirtualKeyControl, keyBits,
            AbortIfHung, 100, out _) != 0;
    }

    private void ReleaseKey()
    {
        nint window = pressedWindow;
        if (window == 0)
            return;
        pressedWindow = 0;
        try
        {
            if (!SendKey(window, down: false))
                Log("[AntiKick] 同步 key-up 超时，改为对同一游戏窗口补送 key-up。", true);
        }
        catch { }
        finally
        {
            // 重複抬起無害，並可覆蓋同步投遞失敗的情況。
            try { PostMessage(window, KeyUpMessage, VirtualKeyControl, unchecked((nint)0xC0000001)); } catch { }
        }
    }

    public void DrawSettings()
    {
        bool enabled = configuration.Fsd.Farming.AntiKickEnabled;
        if (ImGui.Checkbox("防止深宫无操作踢出##antiKick", ref enabled))
        {
            configuration.Fsd.Farming.AntiKickEnabled = enabled;
            nextObservation = 0;
            if (!enabled)
            {
                ReleaseKey();
                scheduler.Reset();
                verifyAt = 0;
            }
            configuration.Save(configuration.Fsd);
        }
        if (ImGui.IsItemHovered())
        {
            ImGui.SetTooltip("勾选后在深层迷宫内生效，不需启动 FSD；长时间无操作时轻按 Ctrl 尝试防踢。\n" +
                "出本、过图、过场或死亡时自动禁用。");
        }
        FsdSection.Hint("依客户端自身的无操作计时器判断，满 60 秒才送一次 200 毫秒的局部 Ctrl；出本或死亡期间不会送出。");
    }

    private void Log(string message, bool warning = false)
    {
        try
        {
            if (warning) log.Warning(message);
            else log.Info(message);
        }
        catch { }
    }

    public void Dispose()
    {
        ReleaseKey();
        scheduler.Reset();
        verifyAt = 0;
    }

    [DllImport("user32.dll", EntryPoint = "SendMessageTimeoutW", SetLastError = true)]
    private static extern nint SendMessageTimeout(nint window, uint message, nuint wParam,
        nint lParam, uint flags, uint timeoutMs, out nuint result);

    [DllImport("user32.dll", EntryPoint = "PostMessageW", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool PostMessage(nint window, uint message, nuint wParam, nint lParam);

    [DllImport("user32.dll")]
    private static extern short GetAsyncKeyState(int key);
}
