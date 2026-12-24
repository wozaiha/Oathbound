using System.Collections.Generic;
using System.Linq;

namespace Oathbound.Plugin.Rulebook;

/// Whole-document checks: the Owner can't publish what fails here, and the Sub refuses a version that fails here.
public static class RulebookValidation
{
    public const string NeedsNewerVersion = "当前版本不支持其中的部分内容，请更新 Oathbound 后再接受";

    public static string? Check(RulebookDocument doc)
    {
        if (HasUnknownValues(doc))
            return NeedsNewerVersion;

        var ids = new HashSet<string>();
        foreach (var (id, name) in doc.AllRules())
        {
            if (string.IsNullOrWhiteSpace(id) || !ids.Add(id))
                return "两条规则使用了相同的 ID。";
            if (name.Length > RulebookLimits.MaxNameLength)
                return $"「{name[..20]}…」的名称超过 {RulebookLimits.MaxNameLength} 个字符。";
        }

        foreach (var o in doc.Oaths)
            if (CheckOath(o) is { } e) return $"誓约「{Label(o.Name)}」：{e}";

        if (ConsequenceValidator.CheckLadder(doc.Ladder) is { } ladderError)
            return $"阶梯：{ladderError}";
        if (doc.Ladder?.Stages.Any(st => st.Name.Length > RulebookLimits.MaxNameLength) == true)
            return $"阶梯等级名称超过 {RulebookLimits.MaxNameLength} 个字符。";
        if (doc.Ladder is not { Stages.Count: > 0 } && ConsequenceValidator.AllConsequences(doc).Any(c => c.Any(ConsequenceValidator.IsLadderMove)))
            return "阶梯至少需有一级才能收紧或放宽。";

        if (doc.Deck.Count > RulebookLimits.MaxDeckCards)
            return $"牌组超过 {RulebookLimits.MaxDeckCards} 张卡牌。";
        foreach (var c in doc.Deck)
        {
            if (string.IsNullOrWhiteSpace(c.Name) || c.Name.Length > RulebookLimits.MaxNameLength)
                return "每张卡牌都需要名称。";
            if (c.Weight is < RulebookLimits.MinCardWeight or > RulebookLimits.MaxCardWeight)
                return $"卡牌「{Label(c.Name)}」的权重必须为 {RulebookLimits.MinCardWeight} 至 {RulebookLimits.MaxCardWeight}。";
            if (c.Consequence.Count == 0)
                return $"卡牌「{Label(c.Name)}」未设置效果。";
            if (ConsequenceValidator.CheckAll(c.Consequence) is { } e)
                return $"卡牌「{Label(c.Name)}」：{e}";
        }

        foreach (var p in doc.Places)
        {
            if (p.Places.Count == 0)
                return $"地点规则「{Label(p.Name)}」未设置地点。";
            if (p.Enter.Count + p.Leave.Count == 0)
                return $"地点规则「{Label(p.Name)}」未设置操作。";
            if ((CheckCooldown(p.CooldownSeconds) ?? ConsequenceValidator.CheckAll(p.Enter.Concat(p.Leave))) is { } e)
                return $"地点规则「{Label(p.Name)}」：{e}";
        }

        foreach (var p in doc.Presence)
        {
            if (p.RangeYalms is < RulebookLimits.MinRangeYalms or > RulebookLimits.MaxRangeYalms)
                return $"在线状态规则「{Label(p.Name)}」的范围必须为 {RulebookLimits.MinRangeYalms} 至 {RulebookLimits.MaxRangeYalms} 码。";
            if (!p.DoesAnything)
                return $"在线状态规则「{Label(p.Name)}」未设置操作。";
            if (p.LeashLengthYalms is < Commands.LengthOption.MinYalms or > Commands.LengthOption.MaxYalms)
                return $"在线状态规则「{Label(p.Name)}」的绳长必须为 {Commands.LengthOption.MinYalms} 至 {Commands.LengthOption.MaxYalms} 码。";
            if ((CheckPresenceTell(p.ArriveTell) ?? CheckPresenceTell(p.DepartTell)) is { } tellError)
                return $"在线状态规则「{Label(p.Name)}」：{tellError}";
            if ((CheckCooldown(p.CooldownSeconds) ?? ConsequenceValidator.CheckAll(p.Arrive.Concat(p.Depart))) is { } e)
                return $"在线状态规则「{Label(p.Name)}」：{e}";
        }

        if (doc.Thresholds.Count > RulebookLimits.MaxThresholds)
            return $"里程碑超过 {RulebookLimits.MaxThresholds} 个。";
        foreach (var t in doc.Thresholds)
        {
            if (t.Score is < RulebookLimits.MinLedger or > RulebookLimits.MaxLedger)
                return $"里程碑「{Label(t.Name)}」的积分必须为 {RulebookLimits.MinLedger} 至 {RulebookLimits.MaxLedger}。";
            if (t.ResetTo is < RulebookLimits.MinLedger or > RulebookLimits.MaxLedger)
                return $"里程碑「{Label(t.Name)}」的重置值超出范围。";
            if (t.Consequence.Count == 0 && !t.DrawCard)
                return $"里程碑「{Label(t.Name)}」未设置操作。";
            if ((CheckCooldown(t.CooldownSeconds) ?? ConsequenceValidator.CheckAll(t.Consequence)) is { } e)
                return $"里程碑「{Label(t.Name)}」：{e}";
        }

        if (doc.Times.Count > RulebookLimits.MaxTimeRules)
            return $"时间规则超过 {RulebookLimits.MaxTimeRules} 条。";
        foreach (var t in doc.Times)
        {
            if (t.Trigger == TimeTrigger.AtTime && (t.Minutes is < 0 or >= 1440 || (t.Weekdays & TimeRules.EveryDay) == 0))
                return $"时间规则「{Label(t.Name)}」需要指定时间并选择至少一天。";
            if (t.Consequence.Count == 0)
                return $"时间规则「{Label(t.Name)}」未设置操作。";
            if ((CheckCooldown(t.CooldownSeconds) ?? ConsequenceValidator.CheckAll(t.Consequence)) is { } e)
                return $"时间规则「{Label(t.Name)}」：{e}";
        }

        if (doc.Shop.Count > RulebookLimits.MaxShopItems)
            return $"商店超过 {RulebookLimits.MaxShopItems} 件商品。";
        foreach (var i in doc.Shop)
        {
            if (string.IsNullOrWhiteSpace(i.Name))
                return "每件商品都需要名称。";
            if (i.Price is < RulebookLimits.MinPrice or > RulebookLimits.MaxPrice)
                return $"商品「{Label(i.Name)}」的价格必须为 {RulebookLimits.MinPrice} 至 {RulebookLimits.MaxPrice}。";
            if (!i.DrawReward && i.Consequence.Count == 0)
                return $"商品「{Label(i.Name)}」未设置购买效果。";
            if (i.DrawReward && i.Consequence.Count > 0)
                return $"商品「{Label(i.Name)}」只能选择抽牌或执行操作，不能同时选择。";
            if (i.CooldownSeconds != 0 && CheckCooldown(i.CooldownSeconds) is { } cooldownError)
                return $"商品「{Label(i.Name)}」：{cooldownError}";
            if (ConsequenceValidator.CheckAll(i.Consequence) is { } e)
                return $"商品「{Label(i.Name)}」：{e}";
        }

        return CheckCooldown(doc.DrawOn.CooldownSeconds) is { } drawError ? $"牌组抽牌：{drawError}" : null;
    }

    /// Values a newer Owner wrote that this version read as Unknown.
    private static bool HasUnknownValues(RulebookDocument doc) =>
        doc.Oaths.Any(o => o.Condition == OathCondition.Unknown || o.Scope == OathScope.Unknown || o.Recurrence == OathRecurrence.Unknown
                           || o.Places.Any(p => p.Kind == PlaceKind.Unknown))
        || doc.Deck.Any(c => c.Pile == CardPile.Unknown)
        || doc.Places.Any(r => r.Places.Any(p => p.Kind == PlaceKind.Unknown))
        || doc.Thresholds.Any(t => t.Direction == ThresholdDirection.Unknown)
        || doc.Times.Any(t => t.Trigger == TimeTrigger.Unknown);

    private static string? CheckOath(Oath o)
    {
        if (o.Kept.Count + o.Broken.Count == 0 && o.KeptLedger == 0 && o.BrokenLedger == 0 && o.LedgerPerDone == 0 && o.LedgerPerMissed == 0
            && o.LedgerPerStrike == 0 && o.StreakEvery == 0)
            return "未设置执行结果。";
        if (!OathConditions.IsRitual(o.Condition) && (o.LedgerPerDone != 0 || o.LedgerPerMissed != 0))
            return "仅仪式可在每次执行时增减积分。";
        if (o.Scope == OathScope.NextDuty && !OathConditions.IsDuty(o.Condition))
            return "仅副本誓约可将范围设为下次副本。";
        if (o.Strikes is < 0 or > RulebookLimits.MaxStrikes)
            return $"警告次数应为 0 至 {RulebookLimits.MaxStrikes}。";
        if ((o.Strikes > 0 || o.LedgerPerStrike != 0) && !OathConditions.CanStrike(o.Condition))
            return "此类誓约不支持警告。";
        if (o.StreakEvery != 0 && o.StreakEvery is < RulebookLimits.MinStreak or > RulebookLimits.MaxStreak)
            return $"连续次数应为 {RulebookLimits.MinStreak} 至 {RulebookLimits.MaxStreak}。";
        if (o.StreakEvery != 0 && o.StreakLedger == 0 && !o.StreakDrawReward)
            return "未设置连续奖励。";
        if (o.StreakEvery != 0 && !OathConditions.IsRitual(o.Condition) && o.Recurrence == OathRecurrence.Once)
            return "仅仪式和重复誓约支持连续奖励。";
        if (o.Condition == OathCondition.JobLock && o.JobIds.Count == 0)
            return "请至少选择一个允许的职业。";
        if (o.Condition == OathCondition.KeepItOn && o.GraceSeconds is < RulebookLimits.MinKeepItOnGraceSeconds or > RulebookLimits.MaxKeepItOnGraceSeconds)
            return "宽限时间应为 1 至 15 分钟。";
        if (o.Condition == OathCondition.StayAtSide)
        {
            if (o.GraceSeconds is < RulebookLimits.MinSideGraceSeconds or > RulebookLimits.MaxSideGraceSeconds)
                return "宽限时间应为 10 秒至 10 分钟。";
            if (o.RangeYalms is < RulebookLimits.MinRangeYalms or > RulebookLimits.MaxRangeYalms)
                return $"范围应为 {RulebookLimits.MinRangeYalms} 至 {RulebookLimits.MaxRangeYalms} 码。";
        }
        if (o.Condition == OathCondition.AskBeforeLogoff && CheckPresenceTell(o.Phrase) is { } grantError)
            return $"准许用词：{grantError}";
        if (o.Condition == OathCondition.AskBeforeLogoff && o.LeaveWindowMinutes is < RulebookLimits.MinLeaveWindowMinutes or > RulebookLimits.MaxLeaveWindowMinutes)
            return $"许可时长应为 {RulebookLimits.MinLeaveWindowMinutes} 至 {RulebookLimits.MaxLeaveWindowMinutes} 分钟。";
        if (o.Scope == OathScope.ForATime && o.DurationMinutes is < RulebookLimits.MinOathMinutes or > RulebookLimits.MaxOathMinutes)
            return "定时誓约时长应为 10 分钟至 30 天。";
        if (OathConditions.IsRitual(o.Condition))
        {
            if (o.PeriodDays is < 1 or > RulebookLimits.MaxPeriodDays)
                return $"重复间隔应为 1 至 {RulebookLimits.MaxPeriodDays} 天。";
            if (o.TimesPerPeriod is < 1 or > RulebookLimits.MaxTimesPerPeriod)
                return $"每周期需完成 1 至 {RulebookLimits.MaxTimesPerPeriod} 次。";
            if (o.DurationMinutes < o.PeriodDays * 1440)
                return "持续时间至少要覆盖一个完整周期。";
        }
        if (o.Condition == OathCondition.GreetOwner && o.EmoteId == 0 && string.IsNullOrEmpty(o.AnimationId))
            return "请选择问候时使用的动作或动画。";
        if (o.Condition == OathCondition.GreetOwner && o.HoldSeconds is < Commands.GestureCommand.MinHoldSeconds or > Commands.GestureCommand.MaxHoldSeconds)
            return $"保持时间应为 {Commands.GestureCommand.MinHoldSeconds} 至 {Commands.GestureCommand.MaxHoldSeconds} 秒。";
        if (o.AnimationLabel.Length > RulebookLimits.MaxPhraseLength * 4)
            return "动画名称过长。";
        if (OathConditions.NeedsPhrase(o.Condition) && string.IsNullOrWhiteSpace(o.Phrase))
            return o.Condition switch
            {
                OathCondition.AddressOwner => "请设置对方必须使用的称呼。",
                OathCondition.AskBeforeLogoff => "请设置准许下线的用词。",
                _ => "请设置禁用词。",
            };
        if (o.Phrase.Length > RulebookLimits.MaxPhraseLength)
            return $"文本最多 {RulebookLimits.MaxPhraseLength} 个字符。";
        if (o.Condition == OathCondition.DutyTimeLimit && o.TimeLimitMinutes is < 1 or > 600)
            return "副本时限应为 1 至 600 分钟。";
        if (o.Condition is OathCondition.StayInPlaces or OathCondition.AvoidPlaces && o.Places.Count == 0)
            return "至少需要一个地点。";
        if (o.Condition == OathCondition.Curfew && (o.CurfewStartMinutes is < 0 or >= 1440 || o.CurfewEndMinutes is < 0 or >= 1440 || o.CurfewStartMinutes == o.CurfewEndMinutes))
            return "宵禁需要设置开始和结束时间。";
        if (o.KeptLedger is < -RulebookLimits.MaxLedgerChange or > RulebookLimits.MaxLedgerChange ||
            o.BrokenLedger is < -RulebookLimits.MaxLedgerChange or > RulebookLimits.MaxLedgerChange ||
            o.LedgerPerDone is < -RulebookLimits.MaxLedgerChange or > RulebookLimits.MaxLedgerChange ||
            o.LedgerPerMissed is < -RulebookLimits.MaxLedgerChange or > RulebookLimits.MaxLedgerChange ||
            o.LedgerPerStrike is < -RulebookLimits.MaxLedgerChange or > RulebookLimits.MaxLedgerChange ||
            o.StreakLedger is < -RulebookLimits.MaxLedgerChange or > RulebookLimits.MaxLedgerChange)
            return $"单次积分变动最多 {RulebookLimits.MaxLedgerChange} 分。";
        return ConsequenceValidator.CheckAll(o.Kept.Concat(o.Broken));
    }

    /// Refuses a leading "collar..." word, so the message can never read as one of the plugin's own notice keywords.
    private static string? CheckPresenceTell(string text)
    {
        var t = text.Trim();
        if (t.Length == 0)
            return null;
        if (t.Length > RulebookLimits.MaxPresenceTellLength)
            return $"消息最多 {RulebookLimits.MaxPresenceTellLength} 个字符。";
        if (t.StartsWith('/') || t.StartsWith("collar", System.StringComparison.OrdinalIgnoreCase) || t.Contains('\n'))
            return "消息不能以 / 或「collar」开头，也不能包含换行。";
        return null;
    }

    private static string? CheckCooldown(int seconds) =>
        seconds < RulebookLimits.MinCooldownSeconds ? $"冷却时间至少为 {RulebookLimits.MinCooldownSeconds} 秒。" : null;

    private static string Label(string name) => string.IsNullOrWhiteSpace(name) ? "（未命名）" : name;
}
