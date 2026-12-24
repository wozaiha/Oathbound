using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using Oathbound.Plugin.Commands;

namespace Oathbound.Plugin.Rulebook;

/// One plain sentence per consequence command, shown identically to the Owner while editing and the Sub in review.
public static partial class ConsequenceText
{
    public static string Describe(IReadOnlyList<string> commands) =>
        commands.Count == 0 ? "无" : string.Join("; ", commands.Select(Describe));

    public static string Describe(string command)
    {
        var text = command.Trim();
        var (word, rest) = Split(text);
        switch (word.ToLowerInvariant())
        {
            case "title":
                {
                    var (verb, tail) = Split(LockTimerOption.StripSeconds(rest, out var seconds));
                    return verb.Equals("clear", StringComparison.OrdinalIgnoreCase)
                        ? "清除称号"
                        : $"设置称号 {FirstQuoted(tail) ?? tail}{HeldFor(seconds)}";
                }
            case "outfit":
                {
                    var (verb, name) = Split(MoodleOption.Strip(LockTimerOption.StripSeconds(rest, out var seconds), out _));
                    return verb.ToLowerInvariant() switch
                    {
                        "lock" => $"穿上并锁定套装 {Unquote(name)}{HeldFor(seconds)}",
                        "wear" when seconds is not null => $"穿上并锁定套装 {Unquote(name)}{HeldFor(seconds)}",
                        "wear" => $"穿上套装 {Unquote(name)}",
                        "unlock" => "解锁套装",
                        _ => text,
                    };
                }
            case "gesture":
                {
                    var name = AnimationNames.Short(Unquote(LockTimerOption.StripSeconds(rest, out var hold)));
                    return hold is { } seconds
                        ? $"播放 {name}，保持 {RestraintLock.Format(TimeSpan.FromSeconds(seconds))}"
                        : $"播放 {name}";
                }
            case "moodle":
                {
                    var (verb, name) = Split(LockTimerOption.StripSeconds(rest, out var seconds));
                    if (verb.Equals(CustomMoodle.CustomWord, StringComparison.OrdinalIgnoreCase))
                        return CustomMoodle.TryDecode(name, out var custom) ? $"应用状态 {Config.MoodlesTextFormat.StripMarkup(custom.Title)}{(seconds is null ? "" : HeldFor(seconds))}" : text;
                    if (verb.Equals(CustomMoodle.RemoveWord, StringComparison.OrdinalIgnoreCase))
                        return CustomMoodle.TryDecodeId(name, out _) ? "移除一个状态效果" : $"移除状态 {Unquote(name)}";
                    return verb.Equals("apply", StringComparison.OrdinalIgnoreCase) ? $"应用状态 {Unquote(name)}{HeldFor(seconds)}" : verb.Equals("clear", StringComparison.OrdinalIgnoreCase) ? "清除状态效果" : text;
                }
            case "restraint":
                return DescribeRestraint(rest, text);
            case "toy":
                return $"toy: {rest}";
            case "revert":
                return "还原主人可以控制的全部项目";
            case ConsequenceValidator.DeckWord:
                return CardPiles.TryParseDraw(rest, out var pile) ? $"抽一张{CardPiles.DisplayName(pile)}牌" : text;
            case ConsequenceValidator.LadderWord:
                return LadderCommand.TryParse(rest, allowSet: true, out var step, out var setTo)
                    ? setTo is { } n ? $"将阶梯设为第 {n} 级" : step > 0 ? "收紧一级" : "放宽一级"
                    : text;
            case ConsequenceValidator.LedgerWord:
                return LedgerCommand.TryParse(rest, out var delta, out var reason)
                    ? $"{(delta > 0 ? "+" : "")}{delta} {Points(delta)}" + (reason.Length > 0 ? $" ({reason})" : "")
                    : text;
            case "customtrigger":
                {
                    var afterLock = LockTimerOption.Strip(rest, out var restraintLock).TrimStart();
                    if (afterLock.StartsWith("cast ", StringComparison.OrdinalIgnoreCase) &&
                        CustomTriggerCommand.TryParseCastCommand(afterLock[5..].Trim(), out var label, out var actions))
                        return $"\"{label}\": {string.Join(", ", actions.Select(CustomTriggerCommand.Summarize))}{LockSuffix(restraintLock)}";
                    return text;
                }
            default:
                return text;
        }
    }

    private static string DescribeRestraint(string rest, string text)
    {
        var afterLock = LockTimerOption.Strip(rest, out var restraintLock).TrimStart();
        var (verb, tail) = Split(afterLock);
        switch (verb.ToLowerInvariant())
        {
            case "unlock":
                return tail.Length > 0 ? $"解锁 {tail}" : "解除束缚";
            case "timer":
                return RestraintCommand.TryParseTimerAdjust(tail, out var delta)
                    ? $"将所有束缚计时器{(delta > 0 ? "延长" : "缩短")} {RestraintLock.Format(TimeSpan.FromSeconds(Math.Abs(delta)))}"
                    : text;
            case "lock" or "wear" or "catalog":
                return $"使用 {FirstQuoted(tail) ?? "一项束缚"} 施加束缚{LockSuffix(restraintLock)}";
            default:
                return text;
        }
    }

    /// A title, outfit or moodle the Owner puts on stays locked until cleared, or for its timer.
    private static string HeldFor(int? seconds) =>
        RestraintLock.FromSeconds(seconds).Duration is { } d ? $" 持续 {RestraintLock.Format(d)}" : " 直到主人清除";

    private static string LockSuffix(RestraintLock restraintLock) =>
        (restraintLock.Duration is { } d ? $"，锁定 {RestraintLock.Format(d)}" : "") + (restraintLock.Key is not null ? "，带钥匙" : "");

    public static string Points(int n) => "积分";

    private static (string Head, string Tail) Split(string text)
    {
        var t = text.Trim();
        var space = t.IndexOf(' ');
        return space < 0 ? (t, "") : (t[..space], t[(space + 1)..].Trim());
    }

    private static string Unquote(string text)
    {
        var t = text.Trim();
        return t.Length >= 2 && t[0] == '"' && t[^1] == '"' ? t[1..^1] : t;
    }

    private static string? FirstQuoted(string text)
    {
        var m = QuotedPattern().Match(text);
        return m.Success ? m.Groups[1].Value : null;
    }

    [GeneratedRegex("\"([^\"]*)\"")]
    private static partial Regex QuotedPattern();
}

/// Catalog labels read "mod — group — option — /trigger"; people only need the option, without pack numbering,
/// [author] tags or (emote list) suffixes.
public static partial class AnimationNames
{
    public static string Short(string label)
    {
        var parts = label.Split(" — ", StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();
        if (parts.Count > 1 && parts[^1].StartsWith('/'))
            parts.RemoveAt(parts.Count - 1);
        var name = parts.Count > 1 ? parts[^1] : parts.FirstOrDefault() ?? label;
        var cleaned = Whitespace().Replace(Noise().Replace(LeadingNumber().Replace(name, ""), ""), " ").Trim(' ', '-', '*');
        return cleaned.Length > 0 ? cleaned : label.Trim();
    }

    [GeneratedRegex(@"^\s*\d+\s*[.)]\s*")]
    private static partial Regex LeadingNumber();

    [GeneratedRegex(@"\[[^\]]*\]|\([^)]*\)")]
    private static partial Regex Noise();

    [GeneratedRegex(@"\s{2,}")]
    private static partial Regex Whitespace();
}

/// An oath's condition and scope as one phrase, and its outcomes as labeled lines.
public static class OathText
{
    public static string Describe(Oath oath)
    {
        var condition = oath.Condition switch
        {
            OathCondition.NoDeaths => "不得死亡",
            OathCondition.NoWipes => "不得团灭",
            OathCondition.DutyTimeLimit => $"在 {oath.TimeLimitMinutes} 分钟内完成每个副本",
            OathCondition.StayInPlaces => $"留在 {Places(oath)}",
            OathCondition.AvoidPlaces => $"不得进入 {Places(oath)}",
            OathCondition.Curfew => $"{Clock(oath.CurfewStartMinutes)} 至 {Clock(oath.CurfewEndMinutes)} 期间不得在线",
            OathCondition.GreetOwner => $"用 {Greeting(oath)}{(string.IsNullOrEmpty(oath.AnimationId) ? "" : $" （保持 {Hold(oath)}）")} 向主人问候，{Repeat(oath)}",
            OathCondition.MessageOwner => $"向主人发送悄悄话{Containing(oath.Phrase)}，{Repeat(oath)}",
            OathCondition.CheckIn => $"{Every(oath.PeriodDays)}至少登录一次",
            OathCondition.SayGoodnight => $"下线前向主人道晚安{Containing(oath.Phrase)}",
            OathCondition.AddressOwner => $"主动与主人交谈时称呼对方为「{oath.Phrase.Trim()}」",
            OathCondition.ForbiddenWord => $"不得在聊天中说出「{oath.Phrase.Trim()}」",
            OathCondition.QuietInPublic => "不得在 /say、/shout 和 /yell 中发言",
            OathCondition.DutyQuota => $"完成 {(oath.Places.Count == 0 ? "任意副本" : Places(oath))}，{Repeat(oath)}",
            OathCondition.JobLock => $"只能以 {Jobs.Describe(oath.JobIds)} 进入副本",
            OathCondition.KeepItOn => $"保持主人指定的套装，脱下后需在 {Grace(oath)} 内穿回",
            OathCondition.AskBeforeLogoff => $"只能在主人准许「{oath.Phrase.Trim()}」后的 {oath.LeaveWindowMinutes} 分钟内下线",
            OathCondition.StayAtSide => $"主人在附近时保持在 {oath.RangeYalms:0} 码内{(oath.SkipInDuties ? " （副本外）" : "")}，超出后需在 {Grace(oath)} 内返回",
            _ => "执行此版本 Oathbound 无法识别的操作",
        };
        var scope = oath.Scope == OathScope.NextDuty ? "下次副本期间" : $"持续 {Duration(oath)}";
        return $"{condition} {scope}";
    }

    private static string Duration(Oath oath) => RestraintLock.Format(TimeSpan.FromMinutes(oath.DurationMinutes));

    public static string Hold(Oath oath) => RestraintLock.Format(TimeSpan.FromSeconds(oath.HoldSeconds));

    public static string Grace(Oath oath) => RestraintLock.Format(TimeSpan.FromSeconds(oath.GraceSeconds));

    /// "day" for daily rituals, "stretch" for longer repeats.
    public static string Unit(Oath oath) => oath.PeriodDays == 1 ? "天" : "周期";

    /// The emote by its command, or a modded animation by its short name.
    public static string Greeting(Oath oath) =>
        string.IsNullOrEmpty(oath.AnimationId) ? EmoteName(oath.EmoteId) : AnimationNames.Short(oath.AnimationLabel);

    private static string Repeat(Oath oath) =>
        $"{Every(oath.PeriodDays)} {oath.TimesPerPeriod} 次";

    private static string Every(int days) => days == 1 ? "每天" : $"每 {days} 天";

    private static string Containing(string phrase) => string.IsNullOrWhiteSpace(phrase) ? "" : $" 内容包含「{phrase.Trim()}」";

    public static string EmoteName(uint emoteId)
    {
        if (emoteId == 0)
            return "一个动作";
        var row = Plugin.DataManager.GetExcelSheet<Lumina.Excel.Sheets.Emote>().GetRowOrDefault(emoteId);
        var command = row?.TextCommand.ValueNullable?.Command.ExtractText();
        return string.IsNullOrWhiteSpace(command) ? row?.Name.ExtractText() ?? "一个动作" : command;
    }

    /// "Swear to", then when each outcome applies and what it does, then per-time scoring.
    public static List<(string Label, string Text)> Lines(Oath oath)
    {
        static string Part(IReadOnlyList<string> commands, int ledger)
        {
            var parts = commands.Select(ConsequenceText.Describe).ToList();
            if (ledger != 0)
                parts.Add($"{Signed(ledger)} {ConsequenceText.Points(ledger)}");
            return parts.Count == 0 ? "无" : string.Join("; ", parts);
        }

        var lines = new List<(string, string)> { ("承诺", RuleText.Cap(Describe(oath))) };
        var kept = Part(oath.Kept, oath.KeptLedger);
        var broken = Part(oath.Broken, oath.BrokenLedger);
        if (OathConditions.IsRitual(oath.Condition))
        {
            var unit = Unit(oath);
            lines.Add(("履约时", $"持续 {Duration(oath)} 且没有漏掉任何{unit}：{kept}"));
            lines.Add(("违约时", $"结束时若有遗漏的{unit}：{broken}"));
            var each = new List<string>();
            if (oath.LedgerPerDone != 0)
                each.Add($"每次完成 {Signed(oath.LedgerPerDone)} {ConsequenceText.Points(oath.LedgerPerDone)}");
            if (oath.LedgerPerMissed != 0)
                each.Add($"每次漏做 {Signed(oath.LedgerPerMissed)} {ConsequenceText.Points(oath.LedgerPerMissed)}");
            if (each.Count > 0)
                lines.Add(("每次", RuleText.Cap(string.Join(", ", each))));
        }
        else
        {
            lines.Add(("履约时", oath.Scope == OathScope.NextDuty ? $"完成副本时：{kept}" : $"满 {Duration(oath)} 后：{kept}"));
            lines.Add(("违约时", oath.Strikes > 0 ? $"第 {oath.Strikes + 1} 次警告时：{broken}" : $"立即执行：{broken}"));
        }
        if (oath.Strikes > 0)
            lines.Add(("警告次数", $"允许 {oath.Strikes} 次{(oath.LedgerPerStrike != 0 ? $"，每次 {Signed(oath.LedgerPerStrike)} {ConsequenceText.Points(oath.LedgerPerStrike)}" : "")}"));
        if (oath.StreakEvery > 0)
        {
            var bonus = new List<string>();
            if (oath.StreakLedger != 0)
                bonus.Add($"{Signed(oath.StreakLedger)} {ConsequenceText.Points(oath.StreakLedger)}");
            if (oath.StreakDrawReward)
                bonus.Add("抽一张奖励牌");
            var what = OathConditions.IsRitual(oath.Condition) ? $"完成的{Unit(oath)}" : "履约轮数";
            lines.Add(("连续次数", $"每连续 {oath.StreakEvery} 个{what}：{string.Join(" and ", bonus)}"));
        }
        if (oath.Recurrence != OathRecurrence.Once)
            lines.Add(("重复", oath.Recurrence == OathRecurrence.Renew
                ? "履约或违约后自动开始下一轮，直到你停止续约"
                : "履约或违约后再次向你发出邀请"));
        return lines;
    }

    private static string Signed(int v) => $"{(v > 0 ? "+" : "")}{v}";

    private static string Places(Oath oath) =>
        oath.Places.Count == 0 ? "（未设置地点）" : string.Join(", ", oath.Places.Select(RulebookPlaces.Describe));

    public static string Clock(int minutes) => $"{minutes / 60:00}:{minutes % 60:00}";
}

/// Each rule as a few labeled lines; the Sub's rules list, the review diff and the Owner's lists all use these.
public static class RuleText
{
    public static List<(string Label, string Text)> Place(PlaceRule r) =>
    [
        ("位置", Cap(string.Join(", ", r.Places.Select(RulebookPlaces.Describe)))),
        ("进入时", Cap(ConsequenceText.Describe(r.Enter))),
        ("离开时", Cap(ConsequenceText.Describe(r.Leave))),
        ("冷却时间", $"{r.CooldownSeconds}s"),
    ];

    public static List<(string Label, string Text)> Presence(PresenceRule r, string owner)
    {
        var arrive = r.Arrive.Select(ConsequenceText.Describe).ToList();
        if (r.LeashOnArrive)
            arrive.Add($"由 {owner} 牵引你（{r.LeashLengthYalms} 码{(r.LeashPauseInDuties ? "，副本内暂停" : "")}）");
        if (!string.IsNullOrWhiteSpace(r.ArriveTell))
            arrive.Add($"你向 {owner} 发送「{r.ArriveTell.Trim()}」");
        var depart = r.Depart.Select(ConsequenceText.Describe).ToList();
        if (r.UnleashOnDepart)
            depart.Add("解除牵引");
        if (!string.IsNullOrWhiteSpace(r.DepartTell))
            depart.Add($"你向 {owner} 发送「{r.DepartTell.Trim()}」");
        return
        [
            ("当", $"{Cap(owner)} 进入 {r.RangeYalms:0} 码范围内{(r.SkipInDuties ? "，仅副本外" : "")}"),
            ("到达", Cap(arrive.Count == 0 ? "无" : string.Join("; ", arrive))),
            ("离开", Cap(depart.Count == 0 ? "无" : string.Join("; ", depart))),
            ("冷却时间", $"{r.CooldownSeconds}s"),
        ];
    }

    public static List<(string Label, string Text)> Threshold(LedgerThreshold t)
    {
        var parts = t.Consequence.Select(ConsequenceText.Describe).ToList();
        if (t.DrawCard)
            parts.Add($"抽一张{CardPiles.DisplayName(t.Pile)}牌");
        var lines = new List<(string, string)>
        {
            ("当", $"积分{(t.Direction == ThresholdDirection.AtOrAbove ? "达到或高于" : "达到或低于")} {t.Score}"),
            ("执行", Cap(parts.Count == 0 ? "无" : string.Join("; ", parts))),
        };
        if (t.ResetTo is { } to)
            lines.Add(("然后", $"将积分重置为 {to}"));
        return lines;
    }

    public static List<(string Label, string Text)> Card(DeckCard c) =>
    [
        ("执行", Cap(ConsequenceText.Describe(c.Consequence))),
        ("牌堆", $"{(c.Pile == CardPile.Reward ? "奖励" : "惩罚")}，权重 {c.Weight}{(c.Once ? "，仅一次" : "")}"),
    ];

    public static List<(string Label, string Text)> DrawOn(DrawOnSettings d)
    {
        var bad = new List<string>();
        if (d.OathBroken) bad.Add("违背誓约");
        if (d.Wipe) bad.Add("队伍团灭");
        if (d.Death) bad.Add("你的角色死亡");
        var lines = new List<(string, string)>();
        if (bad.Count > 0) lines.Add(("惩罚", $"当{string.Join(", ", bad)}时"));
        if (d.OathKept) lines.Add(("奖励", "履约时"));
        if (lines.Count == 0)
            return [("", "不会自动抽牌。")];
        lines.Add(("冷却时间", $"{d.CooldownSeconds}s"));
        return lines;
    }

    public static List<(string Label, string Text)> Oath(Oath o) => OathText.Lines(o);

    public static List<(string Label, string Text)> Time(TimeRule t) =>
    [
        ("当", t.Trigger == TimeTrigger.OnLogin ? "每次服从者登录时" : $"{Days(t.Weekdays)} {OathText.Clock(t.Minutes)}（服从者当地时间）"),
        ("执行", Cap(ConsequenceText.Describe(t.Consequence))),
        ("冷却时间", $"{t.CooldownSeconds}s"),
    ];

    public static List<(string Label, string Text)> Shop(ShopItem i) =>
    [
        ("价格", $"{i.Price} {ConsequenceText.Points(i.Price)}"),
        ("给予", i.DrawReward ? "抽一张奖励牌" : Cap(ConsequenceText.Describe(i.Consequence))),
        ("冷却时间", i.CooldownSeconds == 0 ? "无" : RestraintLock.Format(TimeSpan.FromSeconds(i.CooldownSeconds))),
    ];

    public static List<(string Label, string Text)> Ladder(Ladder ladder)
    {
        var lines = new List<(string, string)>();
        for (var i = 0; i < ladder.Stages.Count; i++)
        {
            var stage = ladder.Stages[i];
            lines.Add(($"第 {i + 1} 级", $"{(stage.Name.Length > 0 ? stage.Name + ": " : "")}{Cap(ConsequenceText.Describe(stage.Command))}, " +
                (stage.Struggle == StruggleLevel.None ? "禁止挣扎" : $"挣扎难度：{RestraintStruggle.LevelNames[(int)stage.Struggle]}。成功放宽一级，失败收紧一级")));
        }
        lines.Add(("已锁定", "每级束缚持续至阶梯调整。安全词会解除束缚并保留当前等级，恢复后继续。"));
        if (ladder.FailedStruggles > 0)
            lines.Add(("挣扎中", ladder.FailedStruggles == 1
                ? "每次尝试挣脱主人的其他锁失败时收紧一级"
                : $"每累计 {ladder.FailedStruggles} 次尝试挣脱主人的其他锁失败时收紧一级"));
        if (ladder.DecayHours > 0)
            lines.Add(("衰减", $"每连续 {ladder.DecayHours} 小时未收紧则放宽一级"));
        return lines;
    }

    private static readonly DayOfWeek[] Week =
        [DayOfWeek.Monday, DayOfWeek.Tuesday, DayOfWeek.Wednesday, DayOfWeek.Thursday, DayOfWeek.Friday, DayOfWeek.Saturday, DayOfWeek.Sunday];

    public static string Days(int weekdays)
    {
        if ((weekdays & TimeRules.EveryDay) == TimeRules.EveryDay)
            return "每天";
        var days = Week.Where(d => TimeRules.On(weekdays, d)).Select(d => $"周{"日一二三四五六"[(int)d]}").ToList();
        return days.Count == 0 ? "从不" : string.Join(", ", days);
    }

    /// Every rule of a document by id, with a kind label and its lines; Summary joins them for change detection.
    public static List<(string Id, string Kind, string Name, string Summary, List<(string Label, string Text)> Lines)> All(RulebookDocument doc, string owner)
    {
        var list = new List<(string, string, string, string, List<(string, string)>)>();
        void Add(string id, string kind, string name, List<(string Label, string Text)> lines) =>
            list.Add((id, kind, name, string.Join("\n", lines.Select(l => $"{l.Label}: {l.Text}")), lines));
        foreach (var o in doc.Oaths) Add(o.Id, "誓约", Name(o.Name, "誓约"), Oath(o));
        foreach (var c in doc.Deck) Add(c.Id, "卡牌", Name(c.Name, "卡牌"), Card(c));
        foreach (var p in doc.Places) Add(p.Id, "地点规则", Name(p.Name, "地点规则"), Place(p));
        foreach (var p in doc.Presence) Add(p.Id, "在线状态规则", Name(p.Name, "在线状态规则"), Presence(p, owner));
        foreach (var t in doc.Thresholds) Add(t.Id, "里程碑", Name(t.Name, "里程碑"), Threshold(t));
        foreach (var t in doc.Times) Add(t.Id, "时间规则", Name(t.Name, "时间规则"), Time(t));
        foreach (var i in doc.Shop) Add(i.Id, "商品", Name(i.Name, "商品"), Shop(i));
        Add(DrawOnSettings.RuleId, "牌组", "事件触发抽牌", DrawOn(doc.DrawOn));
        if (doc.Ladder is { Stages.Count: > 0 } ladder)
            Add(Rulebook.Ladder.RuleId, "阶梯", $"阶梯（{ladder.Stages.Count} 级）", Ladder(ladder));
        return list;
    }

    public static string Cap(string text) => text.Length == 0 ? text : char.ToUpperInvariant(text[0]) + text[1..];

    private static string Name(string name, string fallback) => string.IsNullOrWhiteSpace(name) ? $"（{fallback.ToLowerInvariant()} 未命名）" : name;
}
