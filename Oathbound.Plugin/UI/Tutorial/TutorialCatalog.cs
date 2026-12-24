using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;

namespace Oathbound.Plugin.UI;

/// Anchor keys for controls that aren't a Section. Every Section anchors itself as `Section(id)`.
public static class TutorialAnchors
{
    public const string QuickAccess = "dtr:quickAccess";
    public const string MainCharacter = "main:character";
    public const string MainPairing = "main:pairing";
    public const string MainSafeword = "main:safeword";
    public const string MainRevertAll = "main:revertAll";
    public const string MainSubControl = "main:subControl";
    public const string MainNav = "main:nav";
    public const string MainSettings = "main:settings";
    public const string NavFavorites = "nav:favorites";
    public const string NavAchievements = "nav:achievements";
    public const string ModuleHelp = "module:help";
    public const string QuickRow = "quick:row";
    public const string QuickStar = "quick:star";
    public const string QuickSend = "quick:send";
    public const string QuickLock = "quick:lock";
    public const string ReactionNew = "reaction:new";
    public const string FavoritesHelp = "favorites:help";
    public const string FavoritesRow = "favorites:row";
    public const string MainChat = "main:chat";
    public const string ChatHelp = "chat:help";
    public const string ChatPartners = "chat:partners";
    public const string ChatHeader = "chat:header";
    public const string ChatMessages = "chat:messages";
    public const string ChatAttach = "chat:attach";
    public const string ChatInput = "chat:input";

    public static string Section(string id) => "section:" + id;
    public static string Fixed(string fixedActionId) => "fixed:" + fixedActionId;
}

/// Every tour's content. Keep in step with the UI: when a module's sections change, update its tour here.
public static class TutorialCatalog
{
    public const string OverviewId = "overview";

    private static string S(string id) => TutorialAnchors.Section(id);

    /// Debug builds only: every tour exists for both roles, is non-empty, and has no repeated step titles.
    [Conditional("DEBUG")]
    public static void Validate()
    {
        foreach (var id in OwnerTours.Keys.Union(SubTours.Keys))
        {
            foreach (var (role, tours) in new[] { ("主人", OwnerTours), ("服从者", SubTours) })
            {
                if (!tours.TryGetValue(id, out var steps) || steps.Count == 0)
                    Plugin.Log.Error($"Tutorial catalog: no {role} tour for \"{id}\".");
                else if (steps.GroupBy(s => s.Title).FirstOrDefault(g => g.Count() > 1) is { } dup)
                    Plugin.Log.Error($"Tutorial catalog: {role} tour \"{id}\" repeats the step \"{dup.Key}\".");
            }
        }
    }

    public static Tour? Get(string id, bool owner) =>
        (owner ? OwnerTours : SubTours).TryGetValue(id, out var steps) ? new Tour(id, owner, steps) : null;

    private static TourStep Help(string module, string what) => new(
        "本模块教程",
        $"{what}\n\n随时点击这里的问号即可重新开始教程。",
        TutorialAnchors.ModuleHelp, n => n.Module(module));

    private static TourStep Star() => new(
        "收藏夹",
        "点击星标即可收藏命令。在收藏夹窗口和屏幕顶部的快捷入口可直接发送收藏的命令，无需打开本模块。",
        TutorialAnchors.QuickStar, MissingText: "尚未保存任何命令，暂无星标可显示。");

    private static TourStep SendRow(string what) => new(
        "发送",
        $"点击发送即可通过 Oathbound 让服从者立即{what}。",
        TutorialAnchors.QuickSend, MissingText: "尚未保存任何命令。");

    private static readonly Dictionary<string, IReadOnlyList<TourStep>> OwnerTours = new()
    {
        [OverviewId] =
        [
            new("快速访问", "屏幕右上角时钟旁的服务器信息栏中有一个星标。点击可使用收藏的命令，也可快速打开主窗口和设置。星标正在闪烁，方便你找到它。", TutorialAnchors.QuickAccess),
            new("打开 Oathbound", "输入 /ob 打开此窗口，输入 /obsettings 打开设置。"),
            new("你", "这是你当前的角色。此处所有操作都以该角色的身份执行。", TutorialAnchors.MainCharacter, n => n.Main()),
            new("你的配对", "在这里查看配对伙伴。如有多个配对，可选择当前配对。命令会发送给选中的伙伴，各模块也会显示相应的主人或服从者视图。", TutorialAnchors.MainPairing, n => n.Main()),
            new("全部还原", "点击两次即可还原当前服从者的束缚、套装、称号、牵引、动画、玩具和状态效果。项圈和配对不受影响。", TutorialAnchors.MainRevertAll, n => n.Main(), "以主人身份配对后显示。"),
            new("服从者控制面板", "在此窗口旁打开控制面板，集中使用所有模块的命令。", TutorialAnchors.MainSubControl, n => n.Main(), "以主人身份配对后显示。"),
            new("聊天", "点击气泡与服从者聊天。支持跨服、跨数据中心和离线消息，红色角标表示未读数。聊天窗口的问号可打开聊天教程。", TutorialAnchors.MainChat, n => n.Main(), "配对后显示。"),
            new("安全词", "这是你的安全词。无论当前身份如何，都可输入 /obpanic 触发紧急停止。", TutorialAnchors.MainSafeword, n => n.Main()),
            new("模块", "点击图标可打开对应模块，包括称号、套装、动画、状态、束缚、玩具、自定义触发器、项圈、牵引、笼子、游戏、规则手册、反应和同步。悬停在灰色图标上可查看缺少的插件。", TutorialAnchors.MainNav, n => n.Main()),
            new("收藏夹", "点击标题栏的星标可集中查看全部收藏。", TutorialAnchors.NavFavorites, n => n.Main()),
            new("成就", "成就记录你的里程碑，仅自己可见，不会发送给任何人。", TutorialAnchors.NavAchievements, n => n.Main()),
            new("设置", "点击齿轮打开设置。接下来会介绍各项设置。", TutorialAnchors.MainSettings, n => n.Main()),
            new("身份与触发短语", "选择身份（主人、服从者或可切换），并设置聊天反应的触发短语。", S("roleTrigger"), n => n.Settings(SettingsTab.Identity)),
            new("角色", "使用多个角色时，可在「角色」页逐一关联，让伙伴能联系到你。主人的每个新角色均须经服从者确认才能发送命令。", S("characters"), n => n.Settings(SettingsTab.Characters)),
            new("配对", "一方创建配对码，另一方输入，然后双方分别确认对方的角色。", S("pairWith"), n => n.Settings(SettingsTab.Identity)),
            new("恢复码", "重装或更换电脑时可恢复配对，请妥善保管。", S("recoveryCard"), n => n.Settings(SettingsTab.Identity)),
            new("致谢", "部分功能会自动控制角色，使用前需在此逐项确认。", S("tosCard"), n => n.Settings(SettingsTab.Tos)),
            new("每个模块都有教程", "点击模块标题栏的问号即可查看教程。也可随时在设置中重新播放本概览。", TutorialAnchors.MainNav, n => n.Main()),
            new("紧急停止", "输入 /obpanic 即可自行解除除锁定项圈外的所有效果，无需对方在线。锁定项圈仅能由主人解锁或通过解除配对移除。"),
        ],
        ["title"] =
        [
            Help("title", "给服从者设置称号。"),
            new("命令", "一键清除服从者的称号等。点击星标可收藏命令。", S("titleQuickFixed"), n => n.Module("title")),
            new("已保存的称号", "选中称号后，可在列表旁发送、收藏、编辑或删除。点击「+ 新建」设置文本、前后缀、颜色和可选的发光效果。", S("titleQuickSaved"), n => n.Module("title")),
            SendRow("显示该称号"),
            Star(),
        ],
        ["outfit"] =
        [
            Help("outfit", "为服从者换上其 Glamourer 设计中的套装。"),
            new("命令", "解锁后，服从者可再次自由换装。", S("outfitQuickFixed"), n => n.Module("outfit")),
            new("脱下单件装备", "逐件脱下或穿回服从者的装备。已脱下的部件会保持空置，直到你穿回、解锁或还原。", S("outfitStrip"), n => n.Module("outfit")),
            new("服从者的套装", "选中套装后，可在列表旁选择是否锁定并发送，也可设置状态效果、收藏或删除。", S("outfitQuickList"), n => n.Module("outfit"), "暂无套装。服从者的目录同步后会显示在这里。"),
            new("已保存的套装", "这里是从服从者目录同步的设计。发送时可选择锁定（对方不能换下）或不锁定。", TutorialAnchors.QuickRow, n => n.Module("outfit"), "暂无套装，服从者的目录同步后会显示在这里，详见同步模块。"),
            SendRow("穿上该套装"),
            Star(),
        ],
        ["animation"] =
        [
            Help("animation", "让服从者播放其 Penumbra 动画模组中的动作或姿势。"),
            new("停止动画", "停止你发送的动画，让服从者恢复移动。", S("gestureQuickFixed"), n => n.Module("animation")),
            new("服从者的动画", "动画按模组分组。搜索并选择动画后，可在列表旁发送、设置保持时间、收藏或编辑。", S("gestureQuickList"), n => n.Module("animation"), "暂无动画，服从者的目录同步后会显示在这里。"),
            new("动画", "按模组分组。点击对应条目让服从者播放该动画。", TutorialAnchors.QuickRow, n => n.Module("animation"), "暂无动画。"),
            SendRow("播放该动画"),
            Star(),
        ],
        ["moodles"] =
        [
            Help("moodles", "为服从者应用或清除其 Moodles 状态。"),
            new("清除状态", "清除服从者的状态效果，仍在生效的项目附带的状态除外。", S("moodlesQuickFixed"), n => n.Module("moodles")),
            new("Moodles", "这里列出服从者的状态和你编写的状态。选中后可在列表旁发送、收藏或编辑。点击「+ 新建状态」填写标题、描述、图标和时长。使用自定义状态需要服从者授权。", S("customMoodles"), n => n.Module("moodles")),
            SendRow("显示该状态"),
            Star(),
        ],
        ["restraints"] =
        [
            Help("restraints", "通过装备或规则束缚服从者，例如强制姿势、仅限步行、禁用技能、口塞和镣铐。"),
            new("命令", "点击「解除束缚」即可移除你施加的全部束缚。", S("restraintQuickCommands"), n => n.Module("restraints")),
            new("你的束缚", "这里列出已保存的束缚模组、服从者共享的纯规则束缚和你自行保存的束缚。选择后可设置并发送。点击「+ 新建」添加服从者的模组或创建纯规则束缚，可只发送一次或保存。", S("restraintQuickConfigured"), n => n.Module("restraints")),
            new("束缚外观", "调整本机显示的镣铐和锁链外观。隐藏不会解除束缚。", S("restraintAppearance"), n => n.Module("restraints")),
            new("锁定计时器", "已锁定的束缚会持续到你解锁或此处设置的时间到期。", TutorialAnchors.QuickLock, n => n.Module("restraints"), "显示在束缚条目中。"),
            Star(),
        ],
        ["toycontrol"] =
        [
            Help("toycontrol", "经服从者授权后控制其连接的玩具。"),
            new("状态", "根据本机信息显示服从者的玩具是否连接。", S("toyQuickStatus"), n => n.Module("toycontrol")),
            new("振动", "选择强度和时长后发送，也可设置为持续运行直至停止。", S("toyQuickVibrate"), n => n.Module("toycontrol")),
            new("模式与停止", "发送振动模式或停止玩具。", S("toyQuickPatterns"), n => n.Module("toycontrol")),
            new("你的模式", "选择自建模式后，可在列表旁发送或编辑步骤，也可点击「+ 新建」。", S("toyQuickCustomPatterns"), n => n.Module("toycontrol")),
        ],
        ["customtriggers"] =
        [
            Help("customtriggers", "将多项操作组合为一条命令。"),
            new("还原", "还原自定义触发器施加的称号、套装、动画、状态和束缚。", S("ctqRevert"), n => n.Module("customtriggers")),
            new("组合", "这里列出已保存的组合和服从者的自定义触发词。选择后可在列表旁发送或编辑。点击「+ 新建」添加称号、套装、动画、状态、束缚或聊天消息，然后一起保存或发送。", S("ctqSaved"), n => n.Module("customtriggers")),
            new("一次性命令", "输入任意命令，仅发送一次，不保存。", S("freeformComposer"), n => n.Module("customtriggers")),
        ],
        ["collar"] =
        [
            Help("collar", "服从者的项圈是由你控制解锁的装备。"),
            new("命令", "从服从者为你准备的项圈中选一个锁上，或为其解锁。安全词不会移除锁定的项圈，只有你解锁或解除配对才能解除。", S("collarQuick"), n => n.Module("collar")),
        ],
        ["follow"] =
        [
            Help("follow", "给服从者系上牵引绳。"),
            new("命令", "设置长度并牵引，或解除牵引。服从者可在绳长范围内自由移动，超出范围会被牵着走。传送或进屋也会保留牵引，直到你解除。", S("followQuickCommands"), n => n.Module("follow")),
            new("拴柱", "将牵引中的服从者拴在脚下的柱子上，稍后再来接走。解开前会像笼子一样限制活动范围。", S("leashPost"), n => n.Module("follow")),
            new("牵引线", "调整本机牵引绳的外观。隐藏不会解除牵引。", S("leashAppearance"), n => n.Module("follow")),
            Star(),
        ],
        ["cage"] =
        [
            Help("cage", "将服从者关入已保存的笼子，可设置时限或等你开笼。"),
            new("状态", "根据对方客户端的最新报告，显示服从者已入笼还是仍在等待。点击「开笼」即可放出。", S("cageStatus"), n => n.Module("cage"), "选中服从者后显示。"),
            new("在此保存笼子", "站在目标位置保存笼子。可设置方形或矩形活动范围，也可固定在原地。在室内保存时会记录具体房屋。", S("cageSave"), n => n.Module("cage")),
            new("已保存的笼子", "选择手动开笼或定时开笼，并设置等待对方到达的时长，然后发送。对方在场时立即关笼，否则等对方到达。", S("cageSaved"), n => n.Module("cage")),
        ],
        ["games"] =
        [
            Help("games", "与配对伙伴玩游戏。双方都有可能输，惩罚只影响输家的角色。"),
            new("开始游戏", "选择游戏、掷骰方式和每轮失败的代价，然后发送邀请。对方接受后游戏开始。", S("gamesInvite"), n => n.Module("games"), "没有正在进行的游戏时显示。"),
            new("游戏进程", "这里显示当前回合、掷骰及其他操作、比分、双方脱下的装备和惩罚。退出会结束游戏并还原装备，仍在受罚的输家除外。", S("gamesSession"), n => n.Module("games"), "游戏进行时显示。"),
            new("你的脱衣顺序", "设置输掉脱衣回合时的装备移除顺序。已被束缚或锁定的装备会跳过。", S("gamesStrip"), n => n.Module("games")),
            new("你的卡牌", "在这里管理自己的真心话、大冒险和惩罚，也可禁用初始卡牌。", S("gamesDecks"), n => n.Module("games")),
        ],
        ["lookingforpair"] =
        [
            Help("lookingforpair", "寻找主人或服从者。创建资料、浏览他人资料并点赞。互相喜欢后即可匹配并聊天。"),
            new("开始之前", "寻找伙伴仅限成年人使用。请确认你已年满 18 周岁并接受社区规则。", S("lfpGate"), n => n.Module("lookingforpair"), "确认前显示。"),
            new("个人资料、浏览和匹配", "个人资料只显示昵称，不会公开角色。公开资料可在浏览页看到，私密资料仅凭资料码查看。浏览时可点赞、跳过或屏蔽。互相喜欢前，点赞仅自己可见。匹配后可聊天，并在你愿意时分享角色或发送配对邀请。", S("lfpTabs"), n => n.Module("lookingforpair"), "确认后显示。"),
        ],
        ["achievements"] =
        [
            Help("achievements", "成就记录你体验 Oathbound 各项功能的里程碑，仅自己可见。"),
            new("你的进度", "这里显示已解锁的成就数量。成就不会发送给任何人，也不会保存在中继服务器上。可筛选全部、已解锁或已锁定的成就。", S("achievementsSummary"), n => n.Module("achievements")),
            new("按类别查看成就", "各类别可展开或折叠。锁定的成就显示进度，分级成就每达成一级点亮一个圆点。悬停可查看解锁时间。隐藏成就在解锁前不可见。", S("achievementsList"), n => n.Module("achievements")),
        ],
        ["reactions"] =
        [
            Help("reactions", "有人对你使用情感动作或说出指定短语时，让角色自动回应。"),
            new("新建反应", "创建反应时先选择触发条件和允许触发的人。", TutorialAnchors.ReactionNew, n => n.Module("reactions")),
            new("你的反应", "反应可以播放动画、使用物品、启用模组、添加状态或发送聊天消息。点击「测试操作」立即在自己身上执行。选中反应后可在列表旁编辑。", S("reactionList"), n => n.Module("reactions"), "暂无反应。"),
            new("由反应启用的模组", "这里列出由反应启用的模组，你可以手动关闭。", S("reactionActiveMods"), n => n.Module("reactions"), "反应启用了模组时显示。"),
        ],
        ["rulebook"] =
        [
            Help("rulebook", "编写你离线时仍可运行的规则，包括誓约、卡牌、地点、在线状态和积分。"),
            new("发布", "这里显示最新版本的进度，包括未发布、已发送、对方插件已接收和已接受。发布时加密发送，对方接受前不会执行。", S("rbPublishBar"), n => n.RulebookTab(ModuleWindow.RulebookOverviewTab)),
            new("近期动态", "对方客户端会自动报告履约、违约、抽牌及积分情况。也可在此抽牌或加分。", S("rbReport"), n => n.RulebookTab(ModuleWindow.RulebookOverviewTab)),
            new("规则", "这里汇总服从者的全部规则，包括誓约、地点、你在附近时和指定时间触发的规则。每条规则都有文字说明，选中即可修改。", S("rbRules"), n => n.RulebookTab(ModuleWindow.RulebookRulesTab)),
            new("添加规则", "点击「+ 添加规则」，依次设置要求、细节、完成与未完成的结果，检查后即可添加。", S("rbRules"), n => n.RulebookTab(ModuleWindow.RulebookRulesTab)),
            new("模板", "不知道从哪里开始？用模板填充空白手册后再自由修改。发布前不会发送。", S("rbTemplates"), n => n.RulebookTab(ModuleWindow.RulebookRulesTab), "规则手册为空或点击「模板…」后显示。"),
            new("积分", "根据规则列出积分来源和用途。", S("rbOwnerPoints"), n => n.RulebookTab(ModuleWindow.RulebookPointsTab)),
            new("里程碑", "积分达到指定数值时执行操作。", S("rbLedger"), n => n.RulebookTab(ModuleWindow.RulebookPointsTab)),
            new("自动抽牌", "选择抽牌条件。负面事件抽取惩罚，履约抽取奖励。", S("rbDeckDraws"), n => n.RulebookTab(ModuleWindow.RulebookRewardsTab)),
            new("卡牌", "这里列出你的惩罚和奖励，以及各自的抽取概率。", S("rbDeck"), n => n.RulebookTab(ModuleWindow.RulebookRewardsTab)),
            new("商店", "对方可自行用积分购买奖励牌或你设定的其他内容。", S("rbShop"), n => n.RulebookTab(ModuleWindow.RulebookRewardsTab)),
            new("阶梯", "束缚逐级收紧或放宽，可由规则结果、挣扎失败或手动按钮触发。", S("rbLadder"), n => n.RulebookTab(ModuleWindow.RulebookRewardsTab)),
        ],
        ["sync"] =
        [
            Help("sync", "将服从者的套装、动画、状态和束缚导入对应模块。"),
            new("云端目录同步", "服从者的目录更改后，通常在半小时内自动同步到这里，全程端到端加密。", S("catalogRelay"), n => n.Module("sync")),
            new("从文件导入", "如果服从者发给你导出文件，可在这里导入。", S("catalogFileFallback"), n => n.Module("sync")),
        ],
        ["chat"] =
        [
            new("聊天", "在这里与伙伴跨服、跨数据中心聊天，即使 /tell 无法送达也能使用。消息采用端到端加密。\n\n随时点击这里的问号即可重新开始教程。", TutorialAnchors.ChatHelp, n => n.Chat()),
            new("你的伙伴", "有多位伙伴时，这里显示各自的头像和红色未读角标。与同一个人互为主人和服从者时，共用一段对话。", TutorialAnchors.ChatPartners, n => n.Chat(), "仅有一位伙伴时无需切换，此栏会隐藏。"),
            new("当前对话", "这里显示聊天对象。垃圾桶按钮仅清除本机记录，对方仍保留副本。", TutorialAnchors.ChatHeader, n => n.Chat(), "请先配对再开始聊天。"),
            new("消息", "你发送的消息在右侧。时钟表示发送中，单勾表示消息在中继服务器等待对方上线（最多 7 天），双勾表示已送达。右键可复制消息。", TutorialAnchors.ChatMessages, n => n.Chat(), "请先配对再开始聊天。"),
            new("图片", "点击回形针发送本机 PNG 或 JPEG 图片，也可截取游戏画面。已输入的文字会作为图片说明一同发送。点击图片查看原图。", TutorialAnchors.ChatAttach, n => n.Chat(), "配对期间显示。"),
            new("编写", "输入后按 Enter 发送。佩戴口塞时，服从者的消息会像游戏聊天一样被改写。", TutorialAnchors.ChatInput, n => n.Chat(), "配对期间显示。"),
            new("新消息提示音", "在设置中选择或关闭新消息提示音。", S("chatCard"), n => n.Settings(SettingsTab.Identity)),
        ],
        ["favorites"] =
        [
            new("收藏夹", "所有收藏的命令按模块分组，每条均有发送按钮。", TutorialAnchors.FavoritesHelp, n => n.Favorites()),
            new("收藏的命令", "可直接在这里发送。点击任意模块中已保存命令的星标即可添加收藏。", TutorialAnchors.FavoritesRow, n => n.Favorites(), "暂无收藏。请为任意模块中已保存的命令点击星标。"),
            new("快速访问", "点击屏幕顶部正在闪烁的星标，无需打开窗口即可访问同一组收藏。", TutorialAnchors.QuickAccess),
        ],
    };

    private static readonly Dictionary<string, IReadOnlyList<TourStep>> SubTours = new()
    {
        [OverviewId] =
        [
            new("快速访问", "屏幕右上角时钟旁的服务器信息栏中有个星标，点击可打开主窗口和设置。它正在闪烁，方便你找到。", TutorialAnchors.QuickAccess),
            new("打开 Oathbound", "输入 /ob 打开此窗口，输入 /obsettings 打开设置。"),
            new("你", "这是你的角色。主人发送的命令由你自己的插件应用到此角色。", TutorialAnchors.MainCharacter, n => n.Main()),
            new("你的配对", "这里显示你的主人。有多个配对时可在这里选择当前配对。", TutorialAnchors.MainPairing, n => n.Main()),
            new("聊天", "点击气泡与主人聊天。支持跨服、跨数据中心和离线消息。红色角标表示未读数，聊天窗口中的问号可打开聊天教程。", TutorialAnchors.MainChat, n => n.Main(), "配对后显示。"),
            new("安全词", "你的安全词。输入 /obpanic 可立即解除锁定项圈以外的所有效果。", TutorialAnchors.MainSafeword, n => n.Main()),
            new("模块", "每个图标对应一种主人可执行的操作。你可以在模块内选择允许使用的套装、动画、状态和束缚。悬停在灰色图标上可查看缺少的插件。", TutorialAnchors.MainNav, n => n.Main()),
            new("收藏夹", "收藏命令是主人功能。如果你的身份为「可切换」，可通过标题栏的星标打开收藏夹。", TutorialAnchors.NavFavorites, n => n.Main()),
            new("设置", "点击齿轮打开设置。接下来会介绍各项设置。", TutorialAnchors.MainSettings, n => n.Main()),
            new("身份与触发短语", "设置身份和聊天反应的触发短语。", S("roleTrigger"), n => n.Settings(SettingsTab.Identity)),
            new("角色", "在角色页逐一关联角色，方便主人联系你。限制对每个角色都生效。主人的每个新角色均须经你确认才能发送命令。", S("characters"), n => n.Settings(SettingsTab.Characters)),
            new("配对", "使用配对码与主人配对。一方创建邀请，另一方输入配对码，然后双方各自确认对方角色。", S("pairWith"), n => n.Settings(SettingsTab.Identity)),
            new("恢复码", "重装或更换电脑时可恢复配对，请妥善保管。", S("recoveryCard"), n => n.Settings(SettingsTab.Identity)),
            new("权限", "只有在这里开启的类别才能对你生效。请仅开启你愿意接受的类别。", S("permissionsCard"), n => n.Settings(SettingsTab.Permissions)),
            new("致谢", "动画、牵引、束缚、传送、自定义聊天和玩具等功能需要先在这里确认风险。", S("tosCard"), n => n.Settings(SettingsTab.Tos)),
            new("每个模块都有教程", "点击模块标题栏的问号即可查看教程。也可随时在设置中重新播放本概览。", TutorialAnchors.MainNav, n => n.Main()),
            new("紧急停止", "输入 /obpanic 即可还原套装、称号、动画、牵引、束缚和玩具等效果，锁定的项圈会保留。随时可用，无需主人在线。"),
        ],
        ["title"] =
        [
            Help("title", "主人可通过 Honorific 为你设置的称号。"),
            new("固定指令", "主人随时可以使用的固定指令，例如清除称号。", S("titleFixed"), n => n.Module("title")),
            new("你的称号别名", "主人通过短语为你设置指定称号。选中后可在列表旁编辑，也可点击「+ 新建」设置别名、称号文本、前后缀和发光效果。", S("titleAliases"), n => n.Module("title")),
        ],
        ["outfit"] =
        [
            Help("outfit", "主人可为你穿上的套装，来自你自己的 Glamourer 设计。"),
            new("固定指令", "主人随时可以使用的固定指令，例如解锁套装。", S("outfitFixed"), n => n.Module("outfit")),
            new("你的套装别名", "通过短语应用指定设计。选中后可修改设计、锁定和状态效果。点击「+ 新建」设置别名、设计以及是否锁定至主人解锁。", S("outfitAliases"), n => n.Module("outfit")),
        ],
        ["animation"] =
        [
            Help("animation", "主人可让你播放 Penumbra 动画模组中的动画。动画会将你固定在原地，直到主人停止或你使用安全词。"),
            new("你的动画", "扫描到的动画按模组分组。选中后可查看播放内容、启用的选项，并设置主人可以发送的别名。", S("gestureAliases"), n => n.Module("animation"), "在同步模块扫描动画模组后显示。"),
        ],
        ["moodles"] =
        [
            Help("moodles", "主人可以为你添加的 Moodles 状态。"),
            new("固定指令", "主人随时可以使用的固定指令，例如清除状态效果。", S("moodleFixed"), n => n.Module("moodles")),
            new("你的状态效果", "这里列出扫描到的所有状态，选中即可设置主人可以发送的别名。", S("moodleAliases"), n => n.Module("moodles"), "在同步模块扫描 Moodles 状态后显示。"),
        ],
        ["restraints"] =
        [
            Help("restraints", "主人可以为你施加的束缚。"),
            new("当前生效", "这里显示当前佩戴的束缚和锁定情况。你可取下未锁定的束缚、在允许时挣扎，或使用主人给你的钥匙。", S("activeBanner"), n => n.Module("restraints")),
            new("你的束缚", "这里列出已设置的模组束缚和纯规则束缚。选中后可在列表旁编辑，点击「+ 新建」可添加 Penumbra 束缚模组或纯规则束缚。", S("configuredRestraintMods"), n => n.Module("restraints")),
            new("口塞语音", "设置戴口塞时的聊天效果。每个词都会模拟含混发音，并混入这里填写的拟声词。", S("gagSpeech"), n => n.Module("restraints")),
            new("束缚外观", "调整本机显示的镣铐和锁链外观。隐藏不会解除束缚。", S("restraintAppearance"), n => n.Module("restraints")),
        ],
        ["toycontrol"] =
        [
            Help("toycontrol", "通过 Intiface 连接你的玩具。只有连接设备并开启玩具控制后，设备才会接收命令。"),
            new("连接", "设置 Intiface 地址并连接或断开。", S("toyConnection"), n => n.Module("toycontrol")),
            new("状态", "查看已连接的设备，或点击「立即停止」。", S("toyStatus"), n => n.Module("toycontrol")),
            new("限制", "设置主人可用的最大强度和最长时限。", S("toyLimits"), n => n.Module("toycontrol")),
            new("模式", "主人可播放的模式。选中后可在列表旁编辑步骤，也可点击「+ 新建」。", S("toyPatterns"), n => n.Module("toycontrol")),
            new("自动触发器", "让玩具自动响应游戏中的生命值、情感动作、技能等事件，无需点击。选中后可在列表旁编辑，也可点击「+ 新建」。", S("toyTriggers"), n => n.Module("toycontrol")),
        ],
        ["customtriggers"] =
        [
            Help("customtriggers", "用一个词执行多项操作。"),
            new("你的自定义触发器", "每个触发器可包含称号、套装、动画、状态、束缚或聊天消息。聊天消息需单独确认。选中后可在列表旁编辑，也可点击「+ 新建」。", S("customTriggerList"), n => n.Module("customtriggers")),
        ],
        ["collar"] =
        [
            Help("collar", "项圈是主人可以为你锁上的装备。"),
            new("项圈", "每个项圈包含颈部装备、可选戒指、染色和状态效果。设置名称及允许使用的主人。可分别设置，也可共用。", S("collarPresets"), n => n.Module("collar")),
            new("各主人的默认项圈", "设置每位主人配对时或发送「collar lock」时使用的默认项圈。", S("collarDefaults"), n => n.Module("collar")),
        ],
        ["follow"] =
        [
            Help("follow", "你的牵引绳。"),
            new("固定指令", "主人使用的牵引和解除牵引指令。", S("leashFixed"), n => n.Module("follow")),
            new("牵引绳长度", "你接受的最大绳长。超过此值时会自动缩短。", S("leashLimit"), n => n.Module("follow")),
            new("附加状态", "被牵引时显示的状态。", S("leashMoodle"), n => n.Module("follow")),
            new("牵引线", "调整本机牵引绳的外观。隐藏不会解除牵引。", S("leashAppearance"), n => n.Module("follow")),
        ],
        ["cage"] =
        [
            Help("cage", "你的笼子。只有开启笼子权限后才会生效。"),
            new("你的笼子", "这里显示主人设置的笼子位置和时长。关笼后无法离开或更改权限，紧急停止始终可以开笼。", S("cageSub"), n => n.Module("cage")),
        ],
        ["reactions"] = OwnerTours["reactions"],
        ["achievements"] = OwnerTours["achievements"],
        ["lookingforpair"] = OwnerTours["lookingforpair"],
        ["games"] = OwnerTours["games"],
        ["rulebook"] =
        [
            Help("rulebook", "主人为你编写的规则。接受前不会执行，接受后只有主人能更改规则。"),
            new("新版本", "主人发布后，可在这里查看变更并接受或拒绝。主人会收到你的决定和填写的原因。查看前规则手册图标会显示标记。", S("rbSubPending"), n => n.Module("rulebook"), "收到新版本时显示。"),
            new("誓约邀请", "每个誓约都需单独同意。请先阅读履约和违约的结果。", S("rbSubOffers"), n => n.Module("rulebook"), "收到誓约邀请时显示。"),
            new("今天", "查看当前到期、即将违约和今天已完成的事项，以及你的积分。", S("rbSubToday"), n => n.Module("rulebook"), "接受规则手册后显示。"),
            new("你的阶梯", "你在主人设置的束缚阶梯中所处的等级，以及调整条件。", S("rbSubLadder"), n => n.Module("rulebook"), "接受含阶梯的规则手册后显示。"),
            new("积分", "查看积分增减条件、可购买的商品和接下来的里程碑。", S("rbSubPoints"), n => n.Module("rulebook"), "接受规则手册后显示。"),
            new("你的誓约", "查看已接受的誓约、进度和剩余时间。履约奖励在誓约结束时发放。", S("rbSubOpen"), n => n.Module("rulebook"), "接受规则手册后，位于「我的誓约、全部规则、商店与动态」下。"),
            new("抽牌记录", "你最近抽到的卡牌。", S("rbSubLedger"), n => n.Module("rulebook"), "抽牌后，位于「我的誓约、全部规则、商店与动态」下。"),
            new("商店", "用积分购买主人上架的商品。只有你可以购买。", S("rbSubShop"), n => n.Module("rulebook"), "主人设置了商店时，位于「我的誓约、全部规则、商店与动态」下。"),
            new("规则", "逐条查看已接受的规则。只有主人可以更改或删除规则，你可使用安全词全部暂停。", S("rbSubRules"), n => n.Module("rulebook"), "接受规则手册后显示。"),
            new("活动", "查看规则手册的执行记录，最新事件排在前面。", S("rbSubActivity"), n => n.Module("rulebook"), "接受规则手册后显示。"),
        ],
        ["sync"] =
        [
            Help("sync", "将你允许使用的内容分享给主人，显示在对方的模块中。"),
            new("云端目录同步", "目录会自动发送给主人，全程端到端加密。", S("subRelayInfo"), n => n.Module("sync")),
            new("扫描", "查找设计、动画、束缚和状态。点击「全部扫描」刷新所有内容。", S("subScan"), n => n.Module("sync")),
            new("未分享", "仅保留在本机的内容。", S("subShareLimits"), n => n.Module("sync")),
            new("离线 / 手动导出", "如果想自行传递目录，可在此导出文件。", S("subExport"), n => n.Module("sync")),
        ],
        ["chat"] =
        [
            new("聊天", "在这里与伙伴跨服、跨数据中心聊天，即使 /tell 无法送达也能使用。消息采用端到端加密。\n\n随时点击这里的问号即可重新开始教程。", TutorialAnchors.ChatHelp, n => n.Chat()),
            new("你的伙伴", "有多位伙伴时，这里显示各自的头像和红色未读角标。与同一个人互为主人和服从者时，共用一段对话。", TutorialAnchors.ChatPartners, n => n.Chat(), "仅有一位伙伴时无需切换，此栏会隐藏。"),
            new("当前对话", "这里显示聊天对象。垃圾桶按钮仅清除本机记录，对方仍保留副本。", TutorialAnchors.ChatHeader, n => n.Chat(), "请先配对再开始聊天。"),
            new("消息", "你发送的消息在右侧。时钟表示发送中，单勾表示消息在中继服务器等待对方上线（最多 7 天），双勾表示已送达。右键可复制消息。", TutorialAnchors.ChatMessages, n => n.Chat(), "请先配对再开始聊天。"),
            new("图片", "点击回形针发送本机 PNG 或 JPEG 图片，也可截取游戏画面。已输入的文字会作为图片说明一同发送。点击图片查看原图。", TutorialAnchors.ChatAttach, n => n.Chat(), "配对期间显示。"),
            new("编写", "输入后按 Enter 发送。佩戴口塞时，服从者的消息会像游戏聊天一样被改写。", TutorialAnchors.ChatInput, n => n.Chat(), "配对期间显示。"),
            new("新消息提示音", "在设置中选择或关闭新消息提示音。", S("chatCard"), n => n.Settings(SettingsTab.Identity)),
        ],
        ["favorites"] =
        [
            new("收藏夹", "收藏夹供主人使用。主人可在各模块中为命令添加星标，并从这里或快速访问入口发送。", TutorialAnchors.FavoritesHelp, n => n.Favorites()),
        ],
    };
}
