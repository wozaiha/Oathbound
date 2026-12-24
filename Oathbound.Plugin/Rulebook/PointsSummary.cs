using System.Collections.Generic;
using System.Linq;

namespace Oathbound.Plugin.Rulebook;

/// Where a rulebook's points come from and where they go, read straight from its rules.
public sealed record PointsSummary(
    IReadOnlyList<PointsSummary.Line> Earn,
    IReadOnlyList<PointsSummary.Line> Lose,
    IReadOnlyList<ShopItem> Spend,
    IReadOnlyList<LedgerThreshold> Thresholds)
{
    public sealed record Line(string Rule, string When, int Points);

    public bool Empty => Earn.Count == 0 && Lose.Count == 0 && Spend.Count == 0 && Thresholds.Count == 0;

    public static PointsSummary From(RulebookDocument doc, string owner)
    {
        var lines = new List<Line>();
        void Add(string rule, string when, int points)
        {
            if (points != 0)
                lines.Add(new Line(rule, when, points));
        }
        static string Name(string name, string fallback) => string.IsNullOrWhiteSpace(name) ? fallback : name.Trim();

        foreach (var o in doc.Oaths)
        {
            var name = Name(o.Name, "誓约");
            Add(name, "每次完成时", o.LedgerPerDone);
            Add(name, "每次漏做时", o.LedgerPerMissed);
            Add(name, "每次警告", o.LedgerPerStrike);
            Add(name, $"每连续 {o.StreakEvery} 次", o.StreakEvery > 0 ? o.StreakLedger : 0);
            Add(name, "履约时", o.KeptLedger + RuleSentence.PointsIn(o.Kept));
            Add(name, "违约时", o.BrokenLedger + RuleSentence.PointsIn(o.Broken));
        }
        foreach (var p in doc.Places)
        {
            Add(Name(p.Name, "地点规则"), "进入时", RuleSentence.PointsIn(p.Enter));
            Add(Name(p.Name, "地点规则"), "离开时", RuleSentence.PointsIn(p.Leave));
        }
        foreach (var p in doc.Presence)
        {
            Add(Name(p.Name, "在线状态规则"), $"{owner} 到达时", RuleSentence.PointsIn(p.Arrive));
            Add(Name(p.Name, "在线状态规则"), $"{owner} 离开时", RuleSentence.PointsIn(p.Depart));
        }
        foreach (var t in doc.Times)
            Add(Name(t.Name, "日程"), t.Trigger == TimeTrigger.OnLogin ? "登录时" : $"{RuleText.Days(t.Weekdays).ToLowerInvariant()} {OathText.Clock(t.Minutes)}", RuleSentence.PointsIn(t.Consequence));
        foreach (var c in doc.Deck)
            Add(Name(c.Name, "卡牌"), $"抽中时（{CardPiles.DisplayName(c.Pile)}）", RuleSentence.PointsIn(c.Consequence));
        foreach (var i in doc.Shop)
            Add(Name(i.Name, "商品"), "购买时，除商品价格外", RuleSentence.PointsIn(i.Consequence));

        return new PointsSummary(
            lines.Where(l => l.Points > 0).OrderByDescending(l => l.Points).ToList(),
            lines.Where(l => l.Points < 0).OrderBy(l => l.Points).ToList(),
            doc.Shop.OrderBy(i => i.Price).ToList(),
            doc.Thresholds.OrderBy(t => t.Score).ToList());
    }
}
