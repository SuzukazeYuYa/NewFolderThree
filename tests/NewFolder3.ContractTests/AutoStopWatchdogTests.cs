using DeepDungeon.Fsd.Core;

namespace NewFolderThree;

internal static class AutoStopWatchdogTests
{
    public static void Run()
    {
        // 名稱清單：逗號、頓號、換行都算分隔，重複與空白要去掉。
        var names = AutoStopNames.Split(" 無敵， 大漩渦 、\n無敵, 反射 ");
        Assert(names.Length == 3, "Names must be split on every supported separator and de-duplicated.");
        Assert(names[0] == "無敵" && names[1] == "大漩渦" && names[2] == "反射", "Name order and trimming must be stable.");
        Assert(AutoStopNames.Split(null).Length == 0, "An empty list must stay empty.");
        Assert(AutoStopNames.Split("   ").Length == 0, "A whitespace-only list must stay empty.");

        var watchdog = new AutoStopWatchdog();

        // 讀條命中：立刻停手。
        Assert(watchdog.Update(1000, true, "無敵", false, string.Empty, 30), "A matched cast must hold.");
        Assert(watchdog.Holding, "The watchdog must report holding while the cast runs.");
        Assert(watchdog.Reason.Contains("無敵"), "The reason must name the matched cast.");

        // 讀條結束、buff 出現：繼續等。
        Assert(watchdog.Update(4000, false, string.Empty, true, "無敵", 30), "A present buff must keep holding.");
        Assert(watchdog.Reason.Contains("無敵"), "The reason must name the awaited buff.");

        // buff 消失：恢復輸出。
        Assert(!watchdog.Update(12000, false, string.Empty, false, string.Empty, 30),
            "The hold must end once the buff is gone.");
        Assert(!watchdog.Holding, "Holding must be cleared after release.");

        // 讀條結束但 buff 沒出現：只多等一小段確認時間就恢復。
        Assert(watchdog.Update(20000, true, "反射", false, string.Empty, 30), "A matched cast must hold.");
        Assert(watchdog.Update(21000, false, string.Empty, false, string.Empty, 30),
            "A settling window must keep the hold right after the cast.");
        Assert(!watchdog.Update(24000, false, string.Empty, false, string.Empty, 30),
            "Without the buff the hold must release after the settling window.");

        // buff 一直不消失：最長等待秒數兜底。
        Assert(watchdog.Update(30000, false, string.Empty, true, "無敵", 5), "A present buff must hold.");
        Assert(!watchdog.Update(40000, false, string.Empty, true, "無敵", 5),
            "A buff that never clears must hit the configured limit.");
        Assert(watchdog.Reason.Contains("5"), "The timeout reason must state the configured limit.");

        // 最長等待秒數夾在合法區間。
        Assert(AutoStopWatchdog.NormalizeHoldSeconds(0) == AutoStopWatchdog.DefaultHoldSeconds,
            "An unset limit falls back to the default.");
        Assert(AutoStopWatchdog.NormalizeHoldSeconds(1) == AutoStopWatchdog.MinHoldSeconds,
            "A tiny limit is clamped to the minimum.");
        Assert(AutoStopWatchdog.NormalizeHoldSeconds(9999) == AutoStopWatchdog.MaxHoldSeconds,
            "A huge limit is clamped to the maximum.");
    }

    private static void Assert(bool condition, string message)
    {
        if (!condition)
            throw new InvalidOperationException(message);
    }
}
