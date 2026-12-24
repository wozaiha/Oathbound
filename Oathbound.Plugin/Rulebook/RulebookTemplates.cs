using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;

namespace Oathbound.Plugin.Rulebook;

/// Starter rulebooks an Owner can fill an empty draft with. Each call builds fresh ids. Only points and titles, so they
/// work whatever the Sub has installed or synced.
public static class RulebookTemplates
{
    public sealed record Template(string Name, string Description, Func<RulebookDocument> Build);

    public static readonly IReadOnlyList<Template> All =
    [
        new("温和", "每日签到、晚安问候和亲昵称呼，配有小奖励和小商店。", Gentle),
        new("严格", "每日鞠躬、禁用词、宵禁和下线请示，并设置实际惩罚。", Strict),
        new("积分制度", "所有行为都涉及积分，商店规模更大，并在 50、100 和 200 分时设置里程碑。", PointEconomy),
    ];

    private const int Week = 7 * 1440;

    private static string Points(int n) => $"{ConsequenceValidator.LedgerWord} {(n > 0 ? "+" : "")}{n}";

    private static string Title(string text, Vector3 color) => Commands.TitleCommand.BuildStyleCommand(text, false, color);

    private static readonly Vector3 Pink = new(1f, 0.6f, 0.8f);
    private static readonly Vector3 Gold = new(1f, 0.85f, 0.35f);
    private static readonly Vector3 Grey = new(0.6f, 0.6f, 0.65f);

    private static uint EmoteId(string command)
    {
        try
        {
            return Plugin.DataManager.GetExcelSheet<Lumina.Excel.Sheets.Emote>()
                .FirstOrDefault(e => e.TextCommand.ValueNullable?.Command.ExtractText() == command).RowId;
        }
        catch
        {
            return 0;
        }
    }

    private static Oath Ritual(string name, OathCondition condition, int perDone, int kept, int broken) => new()
    {
        Name = name, Condition = condition, Scope = OathScope.ForATime, DurationMinutes = Week,
        PeriodDays = 1, TimesPerPeriod = 1, LedgerPerDone = perDone, KeptLedger = kept, BrokenLedger = broken,
    };

    private static List<DeckCard> Cards(params (string Name, CardPile Pile, string Command)[] cards) =>
        cards.Select(c => new DeckCard { Name = c.Name, Pile = c.Pile, Consequence = { c.Command } }).ToList();

    private static RulebookDocument Gentle()
    {
        var doc = new RulebookDocument();
        doc.Oaths.Add(Ritual("每日签到", OathCondition.CheckIn, 5, 10, -5));
        doc.Oaths.Add(new Oath { Scope = OathScope.ForATime, Name = "道晚安", Condition = OathCondition.SayGoodnight, DurationMinutes = Week, KeptLedger = 10, BrokenLedger = -5 });
        doc.Oaths.Add(new Oath { Scope = OathScope.ForATime, Name = "称我为主人", Condition = OathCondition.AddressOwner, Phrase = "主人", DurationMinutes = Week, KeptLedger = 10, Broken = { CardPiles.DrawCommand(CardPile.Punishment) } });
        doc.Deck.AddRange(Cards(
            ("小奖励", CardPile.Reward, Points(5)),
            ("乖宠物", CardPile.Reward, Title("乖宠物", Pink)),
            ("额外奖励", CardPile.Reward, Points(10)),
            ("啧啧", CardPile.Punishment, Points(-5)),
            ("调皮", CardPile.Punishment, Title("调皮", Grey)),
            ("扣几分", CardPile.Punishment, Points(-10))));
        doc.DrawOn.OathKept = true;
        doc.Shop.Add(new ShopItem { Name = "抽取奖励", Price = 30, DrawReward = true });
        doc.Shop.Add(new ShopItem { Name = "佩戴甜蜜称号", Price = 20, Consequence = { Title("宠爱", Pink) } });
        doc.Thresholds.Add(new LedgerThreshold { Name = "50 分", Score = 50, Direction = ThresholdDirection.AtOrAbove, DrawCard = true });
        return doc;
    }

    private static RulebookDocument Strict()
    {
        var doc = new RulebookDocument();
        var bow = EmoteId("/bow");
        if (bow != 0)
        {
            var greet = Ritual("每天向我鞠躬", OathCondition.GreetOwner, 5, 15, -15);
            greet.EmoteId = bow;
            greet.Broken.Add(CardPiles.DrawCommand(CardPile.Punishment));
            doc.Oaths.Add(greet);
        }
        doc.Oaths.Add(new Oath { Scope = OathScope.ForATime, Name = "禁止说「随便」", Condition = OathCondition.ForbiddenWord, Phrase = "随便", DurationMinutes = Week, KeptLedger = 15, BrokenLedger = -20, Broken = { CardPiles.DrawCommand(CardPile.Punishment) } });
        doc.Oaths.Add(new Oath { Scope = OathScope.ForATime, Name = "宵禁", Condition = OathCondition.Curfew, CurfewStartMinutes = 1 * 60, CurfewEndMinutes = 7 * 60, DurationMinutes = Week, KeptLedger = 10, BrokenLedger = -20 });
        doc.Oaths.Add(new Oath { Scope = OathScope.ForATime, Name = "下线前先请示", Condition = OathCondition.AskBeforeLogoff, Phrase = "同意", DurationMinutes = Week, KeptLedger = 15, BrokenLedger = -25 });
        doc.Deck.AddRange(Cards(
            ("应得的奖励", CardPile.Reward, Points(10)),
            ("听话", CardPile.Reward, Title("听话", Gold)),
            ("做得好", CardPile.Reward, Points(15)),
            ("令人失望", CardPile.Punishment, Points(-15)),
            ("不听话", CardPile.Punishment, Title("不听话", Grey)),
            ("交罚款", CardPile.Punishment, Points(-25))));
        doc.DrawOn.OathBroken = true;
        doc.Shop.Add(new ShopItem { Name = "抽取奖励", Price = 60, DrawReward = true, CooldownSeconds = 24 * 3600 });
        doc.Thresholds.Add(new LedgerThreshold { Name = "负分过多", Score = -10, Direction = ThresholdDirection.AtOrBelow, DrawCard = true, ResetTo = 0 });
        return doc;
    }

    private static RulebookDocument PointEconomy()
    {
        var doc = new RulebookDocument();
        doc.Oaths.Add(Ritual("每日签到", OathCondition.CheckIn, 5, 20, -10));
        doc.Oaths.Add(new Oath { Name = "每天给我发消息", Condition = OathCondition.MessageOwner, Scope = OathScope.ForATime, DurationMinutes = Week, PeriodDays = 1, TimesPerPeriod = 1, LedgerPerDone = 5, LedgerPerMissed = -5, KeptLedger = 15 });
        doc.Oaths.Add(new Oath { Scope = OathScope.ForATime, Name = "道晚安", Condition = OathCondition.SayGoodnight, DurationMinutes = Week, KeptLedger = 15, BrokenLedger = -10 });
        doc.Oaths.Add(new Oath { Name = "下次副本不得死亡", Condition = OathCondition.NoDeaths, Scope = OathScope.NextDuty, KeptLedger = 10, BrokenLedger = -10 });
        doc.Deck.AddRange(Cards(
            ("小额奖励", CardPile.Reward, Points(5)),
            ("额外奖励", CardPile.Reward, Points(10)),
            ("头奖", CardPile.Reward, Points(25)),
            ("小额罚款", CardPile.Punishment, Points(-5)),
            ("罚款", CardPile.Punishment, Points(-10)),
            ("大额罚款", CardPile.Punishment, Points(-25))));
        doc.DrawOn.OathKept = true;
        doc.DrawOn.OathBroken = true;
        doc.Shop.Add(new ShopItem { Name = "抽取奖励", Price = 25, DrawReward = true });
        doc.Shop.Add(new ShopItem { Name = "戴一天漂亮称号", Price = 40, Consequence = { Title("珍爱", Gold) } });
        doc.Shop.Add(new ShopItem { Name = "选择今晚的活动", Price = 80, Consequence = { Title("已选定今晚的活动", Pink) } });
        doc.Thresholds.Add(new LedgerThreshold { Name = "50 分", Score = 50, Direction = ThresholdDirection.AtOrAbove, DrawCard = true });
        doc.Thresholds.Add(new LedgerThreshold { Name = "100 分", Score = 100, Direction = ThresholdDirection.AtOrAbove, Consequence = { Title("百夫长", Gold) } });
        doc.Thresholds.Add(new LedgerThreshold { Name = "200 分", Score = 200, Direction = ThresholdDirection.AtOrAbove, DrawCard = true, ResetTo = 100 });
        return doc;
    }
}
