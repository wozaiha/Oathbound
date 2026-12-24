using System;
using System.Collections.Generic;
using System.Linq;
using Dalamud.Interface;

namespace Oathbound.Plugin.Achievements;

public enum AchievementCategory { Bonds, Leash, Restraints, Cage, Rulebook, Owner, Play, Secret }

public enum AchievementRole { Any, Owner, Sub }

/// Persisted by name, so members can be added freely; never rename one.
public enum StatKey
{
    PairingsActivated, MostPairings, MostSubs, LongestPairingDays, RecoverySaved, SafewordSet,
    Collared, CollaredDays, CollarLocksSent,
    Leashed, MinutesLeashed, LeashAreas, LeashArrivals, LeashSent,
    RestraintsApplied, StruggledFree, HardStruggle, KeyUnlocks, MinutesRestrained, MinutesGagged, MinutesBlindfolded,
    FullSet, DistinctRestraints, RestraintSent, KeyedLockSent,
    Caged, MinutesCaged, DistinctCages, LongestCageStay, BroughtHome, CagesSent, CagesSaved,
    RulebookAccepted, OathsKept, RitualsDone, LedgerHigh, ShopPurchases, RulebooksPublished, CardsDrawn,
    CommandsSent, OutfitsSent, TitlesSent, MoodlesSent, CustomMoodlesSent, ToySent,
    CommandsApplied, OutfitsApplied, AnimationsApplied, Teleported,
    GamesWon, GamesLost, NothingLeft, ReactionsFired, TriggersFired, CatalogSyncs,
    DungeonWalk, NewYearsVow, HouseCage, GaggedLines, WipeRestrained, NightOwlMinutes,
}

/// `Tiers` are thresholds on `Stat`, Bronze/Silver/Gold when there are three. `Unit` only changes how progress reads.
public sealed record AchievementDef(
    string Id, AchievementCategory Category, AchievementRole Role, string Name, string Description, StatKey Stat,
    long[] Tiers, FontAwesomeIcon Icon, bool Secret = false, AchievementUnit Unit = AchievementUnit.Count)
{
    public bool Tiered => Tiers.Length > 1;
}

public enum AchievementUnit { Count, Minutes, Days }

public static class AchievementCatalog
{
    private static AchievementDef D(string id, AchievementCategory c, AchievementRole r, string name, string desc, StatKey s,
        long[] tiers, FontAwesomeIcon icon, bool secret = false, AchievementUnit unit = AchievementUnit.Count) =>
        new(id, c, r, name, desc, s, tiers, icon, secret, unit);

    private const AchievementCategory Bonds = AchievementCategory.Bonds, Leash = AchievementCategory.Leash,
        Restraints = AchievementCategory.Restraints, Cage = AchievementCategory.Cage, Rulebook = AchievementCategory.Rulebook,
        Owner = AchievementCategory.Owner, Play = AchievementCategory.Play, Secret = AchievementCategory.Secret;
    private const AchievementRole A = AchievementRole.Any, O = AchievementRole.Owner, S = AchievementRole.Sub;
    private const AchievementUnit Min = AchievementUnit.Minutes, Days = AchievementUnit.Days;

    /// Ids are stored with unlock times; never change or reuse one.
    public static readonly IReadOnlyList<AchievementDef> All =
    [
        D("first-oath", Bonds, A, "初次立誓", "首次与其他人配对。", StatKey.PairingsActivated, [1], FontAwesomeIcon.Handshake),
        D("full-house", Bonds, A, "高朋满座", "同时保有多个配对。", StatKey.MostPairings, [2, 3, 5], FontAwesomeIcon.Users),
        D("anniversary", Bonds, A, "周年纪念", "持续维持一段配对关系。", StatKey.LongestPairingDays, [30, 180, 365], FontAwesomeIcon.BirthdayCake, unit: Days),
        D("insurance", Bonds, A, "保险", "保存恢复码。", StatKey.RecoverySaved, [1], FontAwesomeIcon.Shield),
        D("safe-word", Bonds, S, "安全第一", "设置安全词。", StatKey.SafewordSet, [1], FontAwesomeIcon.ShieldAlt),
        D("claimed", Bonds, S, "已有归属", "首次戴上锁定的项圈。", StatKey.Collared, [1], FontAwesomeIcon.Lock),
        D("devoted", Bonds, S, "忠诚", "连续多日佩戴项圈。", StatKey.CollaredDays, [7, 30, 100], FontAwesomeIcon.Heart, unit: Days),
        D("claim-staked", Bonds, O, "宣示主权", "为服从者锁上项圈。", StatKey.CollarLocksSent, [1, 5, 25], FontAwesomeIcon.Key),
        D("stable", Bonds, O, "稳定", "同时拥有多位服从者。", StatKey.MostSubs, [2, 3, 5], FontAwesomeIcon.Crown),

        D("short-leash", Leash, S, "寸步不离", "首次被牵引。", StatKey.Leashed, [1], FontAwesomeIcon.Link),
        D("walkies", Leash, S, "遛弯", "累计被牵引时间。", StatKey.MinutesLeashed, [60, 600, 6000], FontAwesomeIcon.Paw, unit: Min),
        D("globetrotter", Leash, S, "环游世界", "被牵引时进入不同区域。", StatKey.LeashAreas, [10, 50, 150], FontAwesomeIcon.GlobeEurope),
        D("heel", Leash, S, "随行", "沿着牵引绳一路跟到主人身边。", StatKey.LeashArrivals, [5, 25, 100], FontAwesomeIcon.Route),
        D("walker", Leash, O, "行者", "为服从者系上牵引绳。", StatKey.LeashSent, [1, 25, 100], FontAwesomeIcon.Walking),

        D("tied-up", Restraints, S, "五花大绑", "首次佩戴束缚。", StatKey.RestraintsApplied, [1], FontAwesomeIcon.Handcuffs),
        D("houdini", Restraints, S, "逃脱大师", "通过挣扎解开锁。", StatKey.StruggledFree, [1, 10, 50], FontAwesomeIcon.Magic),
        D("hard-mode", Restraints, S, "困难模式", "挣脱困难难度的锁。", StatKey.HardStruggle, [1], FontAwesomeIcon.FistRaised),
        D("keyholder", Restraints, S, "钥匙持有者", "使用钥匙解开束缚。", StatKey.KeyUnlocks, [1, 10, 25], FontAwesomeIcon.Key),
        D("knotted", Restraints, S, "绳结", "累计受束缚时间。", StatKey.MinutesRestrained, [60, 600, 6000], FontAwesomeIcon.Handcuffs, unit: Min),
        D("silent-treatment", Restraints, S, "沉默是金", "累计佩戴口塞时间。", StatKey.MinutesGagged, [60, 600, 3000], FontAwesomeIcon.CommentSlash, unit: Min),
        D("blind-faith", Restraints, S, "盲目信任", "累计蒙眼时间。", StatKey.MinutesBlindfolded, [60, 600, 3000], FontAwesomeIcon.EyeSlash, unit: Min),
        D("full-set", Restraints, S, "全套装备", "同时戴上口塞、眼罩和镣铐。", StatKey.FullSet, [1], FontAwesomeIcon.LayerGroup),
        D("chain-wardrobe", Restraints, S, "锁链衣橱", "佩戴不同的束缚。", StatKey.DistinctRestraints, [5, 15, 40], FontAwesomeIcon.Boxes),
        D("rigger", Restraints, O, "绳艺师", "为服从者施加束缚。", StatKey.RestraintSent, [1, 50, 250], FontAwesomeIcon.Tools),
        D("locksmith", Restraints, O, "锁匠", "使用钥匙锁上束缚。", StatKey.KeyedLockSent, [1, 10, 50], FontAwesomeIcon.UnlockAlt),

        D("kept", Cage, S, "被珍藏者", "首次入笼。", StatKey.Caged, [1], FontAwesomeIcon.Dungeon),
        D("homebody", Cage, S, "宅家派", "累计入笼时间。", StatKey.MinutesCaged, [60, 600, 3000], FontAwesomeIcon.Home, unit: Min),
        D("pet-shop", Cage, S, "宠物店", "被关进不同的笼子。", StatKey.DistinctCages, [3, 10, 25], FontAwesomeIcon.Store),
        D("long-stay", Cage, S, "长住客", "在同一笼中停留一小时。", StatKey.LongestCageStay, [60], FontAwesomeIcon.HourglassHalf, unit: Min),
        D("brought-home", Cage, S, "带回家", "被带到笼边并锁入其中。", StatKey.BroughtHome, [1, 10, 25], FontAwesomeIcon.TruckMoving),
        D("zookeeper", Cage, O, "饲养员", "将服从者关入笼中。", StatKey.CagesSent, [1, 25, 100], FontAwesomeIcon.Dungeon),
        D("architect", Cage, O, "建筑师", "保存自己的笼子。", StatKey.CagesSaved, [1, 5, 15], FontAwesomeIcon.DraftingCompass),

        D("sworn", Rulebook, S, "立誓", "接受规则手册。", StatKey.RulebookAccepted, [1], FontAwesomeIcon.FileSignature),
        D("oathkeeper", Rulebook, S, "守誓者", "遵守誓约。", StatKey.OathsKept, [1, 10, 50], FontAwesomeIcon.CheckDouble),
        D("ritualist", Rulebook, S, "仪式大师", "完成每日仪式。", StatKey.RitualsDone, [7, 30, 100], FontAwesomeIcon.CalendarCheck),
        D("golden-star", Rulebook, S, "金星", "账本积分达到高分。", StatKey.LedgerHigh, [100, 1000, 5000], FontAwesomeIcon.Star),
        D("retail-therapy", Rulebook, S, "购物疗法", "在主人的商店购物。", StatKey.ShopPurchases, [1, 10, 50], FontAwesomeIcon.ShoppingBag),
        D("lawgiver", Rulebook, O, "立法者", "发布规则手册。", StatKey.RulebooksPublished, [1, 10, 50], FontAwesomeIcon.Gavel),
        D("card-shark", Rulebook, O, "抽牌高手", "手动从牌组中抽牌。", StatKey.CardsDrawn, [1, 25, 100], FontAwesomeIcon.Clone),

        D("commander", Owner, O, "指挥官", "向服从者发送命令。", StatKey.CommandsSent, [100, 1000, 10000], FontAwesomeIcon.Bullhorn),
        D("stylist", Owner, O, "造型师", "为服从者换装。", StatKey.OutfitsSent, [1, 25, 100], FontAwesomeIcon.Tshirt),
        D("name-caller", Owner, O, "赐名者", "为服从者设置称号。", StatKey.TitlesSent, [1, 25, 100], FontAwesomeIcon.Heading),
        D("mood-setter", Owner, O, "氛围大师", "为服从者添加状态效果。", StatKey.MoodlesSent, [1, 25, 100], FontAwesomeIcon.Smile),
        D("wordsmith", Owner, O, "文字大师", "发送自己编写的状态效果。", StatKey.CustomMoodlesSent, [1, 10, 25], FontAwesomeIcon.PenFancy),
        D("remote-control", Owner, O, "远程控制", "控制服从者的玩具。", StatKey.ToySent, [1, 50, 250], FontAwesomeIcon.Plug),
        D("good-pet", Owner, S, "乖宠物", "成功执行主人的命令。", StatKey.CommandsApplied, [50, 500, 5000], FontAwesomeIcon.Bone),
        D("dressed-up", Owner, S, "盛装打扮", "由主人为你换装。", StatKey.OutfitsApplied, [1, 25, 100], FontAwesomeIcon.Tshirt),
        D("puppet", Owner, S, "木偶", "由主人控制你移动。", StatKey.AnimationsApplied, [1, 25, 100], FontAwesomeIcon.TheaterMasks),
        D("summoned", Owner, S, "应召而来", "被主人传送。", StatKey.Teleported, [1, 10, 50], FontAwesomeIcon.Magic),

        D("lucky-streak", Play, A, "连胜", "赢得游戏。", StatKey.GamesWon, [1, 10, 50], FontAwesomeIcon.Dice),
        D("sore-loser", Play, A, "输不起", "输掉游戏。", StatKey.GamesLost, [1, 10, 50], FontAwesomeIcon.SadTear),
        D("twitchy", Play, A, "颤动", "触发自己的反应。", StatKey.ReactionsFired, [10, 100, 1000], FontAwesomeIcon.Bolt),
        D("trigger-happy", Play, A, "一触即发", "运行自定义触发器。", StatKey.TriggersFired, [10, 100, 500], FontAwesomeIcon.BoltLightning),
        D("in-sync", Play, A, "步调一致", "发布或导入目录。", StatKey.CatalogSyncs, [1, 10, 50], FontAwesomeIcon.Sync),

        D("nothing-left", Secret, A, "一无所有", "已无装备可脱时输掉游戏。", StatKey.NothingLeft, [1], FontAwesomeIcon.Feather, secret: true),
        D("dungeon-walk", Secret, S, "副本漫步", "被牵引时完成副本。", StatKey.DungeonWalk, [1], FontAwesomeIcon.Dungeon, secret: true),
        D("new-years-vow", Secret, S, "新年誓言", "在新年零点佩戴项圈。", StatKey.NewYearsVow, [1], FontAwesomeIcon.GlassCheers, secret: true),
        D("home-sweet-home", Secret, S, "温馨之家", "在房屋内被关入笼中。", StatKey.HouseCage, [1], FontAwesomeIcon.HouseUser, secret: true),
        D("mmmph", Secret, S, "唔唔", "戴着口塞说一百句话。", StatKey.GaggedLines, [100], FontAwesomeIcon.CommentDots, secret: true),
        D("couldnt-help-it", Secret, S, "身不由己", "受束缚时在副本中团灭。", StatKey.WipeRestrained, [1], FontAwesomeIcon.Skull, secret: true),
        D("night-owl", Secret, A, "夜猫子", "在午夜至凌晨五点之间保持配对满四小时。", StatKey.NightOwlMinutes, [240], FontAwesomeIcon.Moon, secret: true, unit: Min),
    ];

    public static readonly IReadOnlyDictionary<StatKey, AchievementDef[]> ByStat =
        All.GroupBy(a => a.Stat).ToDictionary(g => g.Key, g => g.ToArray());

    public static int TotalUnlocks => All.Sum(a => a.Tiers.Length);

    /// A Sub earns and sees Sub and shared achievements, an Owner Owner and shared, a Switch all of them.
    public static bool ForRole(AchievementDef def, Config.PluginRole role) => def.Role == AchievementRole.Any || role switch
    {
        Config.PluginRole.Owner => def.Role == AchievementRole.Owner,
        Config.PluginRole.Sub => def.Role == AchievementRole.Sub,
        _ => true,
    };

    static AchievementCatalog()
    {
        var dupes = All.GroupBy(a => a.Id).Where(g => g.Count() > 1).Select(g => g.Key).ToList();
        if (dupes.Count > 0)
            throw new InvalidOperationException($"Duplicate achievement ids: {string.Join(", ", dupes)}");
    }

    public static string TierName(int tier, int tiers) => tiers <= 1 ? "" : tier switch { 0 => "青铜", 1 => "白银", _ => "黄金" };

    public static string Format(long value, AchievementUnit unit) => unit switch
    {
        AchievementUnit.Minutes => value < 60 ? $"{value} 分钟" : $"{value / 60} h",
        AchievementUnit.Days => $"{value} 天",
        _ => value.ToString("N0"),
    };
}
