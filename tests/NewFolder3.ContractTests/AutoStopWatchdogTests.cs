using DeepDungeon.Fsd.Core;

namespace NewFolderThree;

internal static class AutoStopWatchdogTests
{
    public static void Run()
    {
        // 名稱清單：逗號、頓號、換行都算分隔，重複與空白要去掉。
        var names = AutoStopNames.Split(" 无敌， 大漩涡 、\n无敌, 反射 ");
        Assert(names.Length == 3, "Names must be split on every supported separator and de-duplicated.");
        Assert(names[0] == "无敌" && names[1] == "大漩涡" && names[2] == "反射", "Name order and trimming must be stable.");
        Assert(AutoStopNames.Split(null).Length == 0, "An empty list must stay empty.");
        Assert(AutoStopNames.Split("   ").Length == 0, "A whitespace-only list must stay empty.");

        var tracker = new AutoStopRuleTracker();

        // 讀條命中：立刻停手。
        Assert(tracker.Update(1000, true, "无敌", false, string.Empty, "无敌", 30), "A matched cast must hold.");
        Assert(tracker.Holding, "The tracker must report holding while the cast runs.");
        Assert(tracker.Reason.Contains("无敌"), "The reason must name the matched cast.");

        // 讀條結束、本規則的 buff 出現：繼續等。
        Assert(tracker.Update(4000, false, string.Empty, true, "无敌", "无敌", 30), "A present buff must keep holding.");
        Assert(tracker.Reason.Contains("无敌"), "The reason must name the awaited buff.");

        // buff 消失：恢復輸出。
        Assert(!tracker.Update(12000, false, string.Empty, false, string.Empty, "无敌", 30),
            "The hold must end once the buff is gone.");
        Assert(!tracker.Holding, "Holding must be cleared after release.");

        // 讀條結束但 buff 沒出現：只多等一小段確認時間就恢復。
        Assert(tracker.Update(20000, true, "反射", false, string.Empty, "反射", 30), "A matched cast must hold.");
        Assert(tracker.Update(21000, false, string.Empty, false, string.Empty, "反射", 30),
            "A settling window must keep the hold right after the cast.");
        Assert(!tracker.Update(24000, false, string.Empty, false, string.Empty, "反射", 30),
            "Without the buff the hold must release after the settling window.");

        // buff 一直不消失：最長等待秒數兜底。
        Assert(tracker.Update(30000, false, string.Empty, true, "无敌", "无敌", 5), "A present buff must hold.");
        Assert(!tracker.Update(40000, false, string.Empty, true, "无敌", "无敌", 5),
            "A buff that never clears must hit the configured limit.");
        Assert(tracker.Reason.Contains("5"), "The timeout reason must state the configured limit.");

        // 兩條規則互不影響：A 的讀條/ buff 不會讓等 B 的規則跟著停手。
        // 執行期每條規則只掃自己那組名稱，B 看到的 buffPresent 自然是 false。
        var ruleA = new AutoStopRuleTracker();
        var ruleB = new AutoStopRuleTracker();
        Assert(ruleA.Update(1000, true, "技能甲", false, string.Empty, "无敌", 30), "Rule A must hold on its own cast.");
        Assert(!ruleB.Update(1000, false, string.Empty, false, string.Empty, "反射", 30),
            "A cast belonging to another rule must not hold an unrelated rule.");
        Assert(ruleA.Update(9000, false, string.Empty, true, "无敌", "无敌", 30),
            "Rule A must keep holding on its own buff.");
        Assert(!ruleB.Update(9000, false, string.Empty, false, string.Empty, "反射", 30),
            "Rule B must stay idle while rule A waits.");

        // 最長等待秒數夾在合法區間。
        Assert(AutoStopRuleTracker.NormalizeHoldSeconds(0) == AutoStopRuleTracker.DefaultHoldSeconds,
            "An unset limit falls back to the default.");
        Assert(AutoStopRuleTracker.NormalizeHoldSeconds(1) == AutoStopRuleTracker.MinHoldSeconds,
            "A tiny limit is clamped to the minimum.");
        Assert(AutoStopRuleTracker.NormalizeHoldSeconds(9999) == AutoStopRuleTracker.MaxHoldSeconds,
            "A huge limit is clamped to the maximum.");
    }

    private static void Assert(bool condition, string message)
    {
        if (!condition)
            throw new InvalidOperationException(message);
    }
}
