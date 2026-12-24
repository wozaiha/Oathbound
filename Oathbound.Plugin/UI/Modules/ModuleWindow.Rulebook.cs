using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Threading.Tasks;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Dalamud.Interface.Utility.Raii;
using Oathbound.Plugin.Commands;
using Oathbound.Plugin.Config;
using Oathbound.Plugin.Relay;
using Oathbound.Plugin.Rulebook;
using static Oathbound.Plugin.UI.Layout;

namespace Oathbound.Plugin.UI;

/// The Rulebook module: the Owner writes and publishes, the Sub reviews, accepts and switches rules off.
public sealed partial class ModuleWindow
{
    public const string RulebookOverviewTab = "概览";
    public const string RulebookOathsTab = "誓约";
    public const string RulebookDeckTab = "牌组";
    public const string RulebookPlacesTab = "地点";
    public const string RulebookPresenceTab = "在线状态";
    public const string RulebookLedgerTab = "账本";
    public const string RulebookScheduleTab = "日程";
    public const string RulebookShopTab = "商店";

    private static readonly (string Group, (OathCondition Condition, string Label, string Help)[] Items)[] OathChoices =
    [
        ("仪式", [
            (OathCondition.GreetOwner, "用动作向我问候", "每天或每隔几天对你执行指定次数的动作，例如 /kneel、/bow 或 /beckon。"),
            (OathCondition.MessageOwner, "给我发消息", "每天或每隔几天给你发送指定次数的悄悄话。可要求包含特定内容，例如「早安」。"),
            (OathCondition.CheckIn, "签到", "每天或每隔几天至少登录一次。"),
            (OathCondition.DutyQuota, "完成副本", "每天或每隔几天完成指定数量的副本，可选任意副本或指定副本。中途退出不计入。"),
        ]),
        ("服从", [
            (OathCondition.KeepItOn, "保持我选择的套装", "必须保持你最后设置的套装。脱下时会收到提醒，宽限期内可一键穿回。"),
            (OathCondition.StayAtSide, "留在我身边", "双方靠近时，对方必须保持在指定范围内。离开范围超过宽限时间即违约。"),
            (OathCondition.AskBeforeLogoff, "下线前先请示", "仅在你点击概览页「准许下线」后的一段时间内可以下线。"),
        ]),
        ("礼仪", [
            (OathCondition.SayGoodnight, "下线前道晚安", "下线前 15 分钟内给你发送悄悄话，可指定必须包含的内容。"),
            (OathCondition.AddressOwner, "用指定称呼叫我", "每次主动与你交谈时（间隔 15 分钟后的第一条悄悄话），必须包含指定称呼，例如「主人」或「先生」。后续回复无需包含。"),
            (OathCondition.ForbiddenWord, "禁用词", "在任意聊天频道输入此词即违约。"),
            (OathCondition.QuietInPublic, "在公共频道保持安静", "禁止使用 /say、/shout 和 /yell。"),
        ]),
        ("地点与时间", [
            (OathCondition.StayInPlaces, "只能待在指定地点", "进入其他地点即违约。"),
            (OathCondition.AvoidPlaces, "禁止进入指定地点", "进入任一指定地点即违约。"),
            (OathCondition.Curfew, "宵禁", "指定时段内在线即违约。"),
        ]),
        ("职责", [
            (OathCondition.NoDeaths, "禁止死亡", "角色死亡即违约。"),
            (OathCondition.NoWipes, "禁止团灭", "队伍团灭即违约。"),
            (OathCondition.DutyTimeLimit, "限时完成每个副本", "超过时限即违约。"),
            (OathCondition.JobLock, "限定职业", "使用其他职业进入副本即违约。例如仅允许治疗职业。"),
        ]),
    ];
    private static readonly string[] OathRecurrenceNames = ["一次", "自动重新开始", "再次邀请"];
    private static readonly string[] OathScopeNames = ["下次副本期间", "指定时长"];
    private string rbEmoteSearch = "";
    /// The oath whose editor switched to "a modded animation" before one was picked.
    private string? rbGreetAnimationMode;
    private string? rbPerformError;
    private static readonly string[] PlaceKindNames = ["指定地点", "任意主城", "任意住宅区", "任意房屋或公寓内", "任意副本"];
    private static readonly string[] ThresholdDirectionNames = ["达到或高于", "达到或低于"];
    private static readonly string[] CardPileNames = ["惩罚", "奖励"];

    private enum ConsequenceKind { Title, Outfit, Animation, Moodle, Restraint, CustomTrigger, Toy, Ledger, DeckDraw, RestraintTimer, UnlockRestraints, UnlockOutfit, RevertAll, Typed, Tighten, Loosen }

    private static readonly (ConsequenceKind Kind, string Label)[] ConsequenceKinds =
    [
        (ConsequenceKind.Title, "称号"), (ConsequenceKind.Outfit, "套装"), (ConsequenceKind.Animation, "动画"),
        (ConsequenceKind.Moodle, "状态效果"), (ConsequenceKind.Restraint, "束缚"), (ConsequenceKind.CustomTrigger, "自定义触发器"),
        (ConsequenceKind.Toy, "玩具模式"), (ConsequenceKind.Ledger, "积分"), (ConsequenceKind.DeckDraw, "抽牌"),
        (ConsequenceKind.RestraintTimer, "束缚计时器"), (ConsequenceKind.UnlockRestraints, "解除束缚"), (ConsequenceKind.UnlockOutfit, "解锁套装"),
        (ConsequenceKind.RevertAll, "全部还原"), (ConsequenceKind.Typed, "手动输入命令"),
        (ConsequenceKind.Tighten, "收紧一级"), (ConsequenceKind.Loosen, "放宽一级"),
    ];

    private static readonly string[] DeckPileNames = ["惩罚", "奖励"];

    private string? rbEditingId;
    private string? rbRequestedTab;
    private Task<string?>? rbPublishTask;
    private StatusMessage? rbPublishResult;
    private int rbLedgerAward = 1;
    private string rbLedgerReason = "";
    private int lastRulebookTabFrame = -10;
    private readonly Dictionary<string, string> rbPlaceSearch = new();

    // The "+ Add" popup; only one is open at a time, so one set of fields serves every list.
    private ConsequenceKind rbPickKind;
    /// The row being changed; null adds a new one.
    private int? rbPickIndex;
    private int rbAddDeckPile;
    private string rbAddSearch = "";
    private QuickCommand? rbAddPick;
    private int? rbAddLock;
    private int rbAddLedger = 1;
    private int rbAddTimerMinutes = -10;
    private int rbAddToy;
    private string rbAddTyped = "";

    private static List<(uint Id, string Name)>? territoryRows;

    private static List<(uint Id, string Name)> TerritoryRows => territoryRows ??=
        Plugin.DataManager.GetExcelSheet<Lumina.Excel.Sheets.TerritoryType>()
            .Select(t => (t.RowId, Name: t.PlaceName.ValueNullable?.Name.ExtractText() ?? ""))
            .Where(t => t.RowId > 0 && t.Name.Length > 0)
            .GroupBy(t => t.Name, StringComparer.OrdinalIgnoreCase)
            .Select(g => g.First())
            .OrderBy(t => t.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();

    /// For tours: opens the module on one of the Owner's tabs.
    public void ShowRulebookTab(string tab)
    {
        rbRequestedTab = tab;
        Show("rulebook");
    }

    private void DrawRulebookModule(bool isOwner)
    {
        var pairing = plugin.Configuration.ActivePairing;
        var direction = isOwner ? PairingDirection.OwnerSide : PairingDirection.SubSide;
        if (pairing is null || pairing.Direction != direction)
        {
            IconGlyph.WrappedDisabled(isOwner
                ? "请在顶部选择主人身份的配对以编写规则手册。"
                : "请在顶部选择服从者身份的配对以查看规则手册。");
            return;
        }

        // Opening the module picks up a waiting rulebook or report right away.
        var frame = ImGui.GetFrameCount();
        if (frame - lastRulebookTabFrame > 2)
            plugin.RulebookService.CheckNow(pairing);
        lastRulebookTabFrame = frame;

        if (isOwner)
            DrawOwnerRulebook(pairing);
        else
            DrawSubRulebook(pairing);
    }

    // ---- Owner ----

    private void DrawOwnerRulebook(PairingState pairing)
    {
        var draft = pairing.Rulebook.Draft;
        DrawPublishBar(pairing);
        if (!ImGui.BeginTabBar("rbOwnerTabs"))
            return;

        if (BeginRulebookTab(RulebookOverviewTab))
        {
            if (ShowTemplateCard(draft))
                DrawTemplateCard(draft);
            DrawPublish(pairing);
            DrawOwnerReport(pairing);
            ImGui.EndTabItem();
        }
        if (BeginRulebookTab(RulebookRulesTab, draft.Oaths.Count + draft.Places.Count + draft.Presence.Count + draft.Times.Count))
        {
            DrawRulesSection(pairing, draft);
            ImGui.EndTabItem();
        }
        if (BeginRulebookTab(RulebookPointsTab, draft.Thresholds.Count))
        {
            DrawPointsSection(pairing, draft);
            ImGui.EndTabItem();
        }
        if (BeginRulebookTab(RulebookRewardsTab, draft.Deck.Count + draft.Shop.Count))
        {
            DrawRewardsSection(draft);
            ImGui.EndTabItem();
        }
        ImGui.EndTabBar();
    }

    private bool BeginRulebookTab(string name, int? count = null)
    {
        var requested = rbRequestedTab is { } r ? SectionFor(r) : null;
        var flags = requested == name ? ImGuiTabItemFlags.SetSelected : ImGuiTabItemFlags.None;
        if (requested == name)
            rbRequestedTab = null;
        var label = count is > 0 ? $"{name} ({count})###rbTab{name}" : $"{name}###rbTab{name}";
        return ImGui.BeginTabItem(label, flags);
    }

    private void DrawPublish(PairingState pairing)
    {
        var state = pairing.Rulebook;
        using var section = Section.Begin("rbPublish", "发布");
        IconGlyph.WrappedDisabled($"只有 {pairing.PeerName} 接受并开启规则手册权限后，规则才会在对方客户端运行。可在上方各页编辑。");

        if (state.PublishedVersion > 0)
            IconGlyph.WrappedDisabled($"版本 {state.PublishedVersion} 已发送，{TimeText.Ago(state.PublishedAtUnixSeconds)}。若丢失会自动重发。");
        if (state.Draft.RequiredSchemaVersion >= 3)
            Status.Line(StatusKind.Caution, $"这里的称号、套装或状态效果会持续指定时间。{NewSubNote}");

        var sentResets = state.PublishedDocument?.ResetCount ?? 0;
        var startingOver = state.Draft.ResetCount > sentResets;
        if (startingOver)
            Status.Line(StatusKind.Caution, $"下次发送时将重置。{pairing.PeerName} 接受后，誓约、积分、已关闭的规则和历史记录均会清空，所有誓约将重新发出邀请。");
        if (ImGui.Button(startingOver ? "取消重置" : "重新开始"))
        {
            state.Draft.ResetCount = startingOver ? sentResets : sentResets + 1;
            plugin.Configuration.Save();
        }
        IconGlyph.HelpMarker($"下次发送时重置 {pairing.PeerName} 的规则手册数据。对方接受该版本前不会有任何变化。");
    }

    private void DrawOwnerReport(PairingState pairing)
    {
        var state = pairing.Rulebook;
        using var section = Section.Begin("rbReport", $"{pairing.PeerName} 的近况");
        var reportDelivery = state.ReportDelivery;
        if (MailboxStatusText.IsProblem(reportDelivery.PeerSenderCode))
            Status.Line(StatusKind.Error, $"未收到 {pairing.PeerName} 的报告，对方插件{MailboxStatusText.SenderProblem(reportDelivery.PeerSenderCode, "报告")}。");
        if (reportDelivery.LastFailureCode is { } reportFailure)
            Status.Line(StatusKind.Error, $"无法读取 {pairing.PeerName} 上次的报告：{MailboxStatusText.OwnFailure(reportFailure)}。对方插件会自动发送下一份。");

        if (state.LastReport is not { } report)
        {
            IconGlyph.WrappedDisabled("暂无记录。对方接受手册后，动态通常会在半小时内自动显示。");
        }
        else
        {
            ImGui.TextUnformatted($"积分：{report.LedgerScore}");
            ImGui.SameLine();
            ImGui.TextDisabled(report.AcceptedVersion == 0 ? "· 尚未接受任何版本" : $"· 正在使用版本 {report.AcceptedVersion}");
            if (report.LadderStage is { } stage)
                IconGlyph.WrappedDisabled(stage == 0 ? "阶梯：自由。" : $"阶梯：第 {stage} 级「{report.LadderStageName}」。");
            if (report.PendingVersion is { } pending)
                IconGlyph.WrappedDisabled($"版本 {pending} 正等待对方审核。");
            if (state.FreshDecision() is { Accepted: false } decision)
                Status.Line(StatusKind.Caution, decision.Reason is { } why ? $"对方已拒绝版本 {decision.Version}：{why}" : $"对方已拒绝版本 {decision.Version}。");
            else if (state.FreshDecision() is { Accepted: true } acceptedNow)
                IconGlyph.WrappedDisabled($"对方已接受版本 {acceptedNow.Version}，下一份报告将显示运行状态。");
            else if (report.DeclinedVersion is { } declined && declined > report.AcceptedVersion)
                Status.Line(StatusKind.Caution, $"对方已拒绝版本 {declined}。");
            if (!report.PermissionOn)
                Status.Line(StatusKind.Caution, "对方已关闭规则手册权限，所有规则均不会触发。");
            if (report.Suspended)
                Status.Line(StatusKind.Caution, "紧急停止后已暂停，对方恢复前不会触发。");
            if (report.DisabledRuleIds.Count > 0)
            {
                var names = report.DisabledRuleIds.Select(id => state.Draft.AllRules().FirstOrDefault(r => r.Id == id).Name ?? "已移除的规则").ToList();
                IconGlyph.WrappedDisabled($"对方已关闭：{string.Join(", ", names)}。");
            }

            using (Section.List("rbReportEvents", Scaled(160)))
            {
                foreach (var e in Enumerable.Reverse(report.Events).Take(40))
                    IconGlyph.WrappedDisabled($"{TimeText.Ago(e.At)} - {e.Text}");
            }
            ImGui.TextDisabled($"上报于 {TimeText.Ago(report.GeneratedAt)}。");
        }

        Section.SubHeading("当前");
        // The rulebook shown is the active pairing's, so this only blocks while the header switches.
        var notActive = plugin.Configuration.ActivePairing?.Id != pairing.Id ? "请先在顶部选择此配对。" : null;
        void RightNow(string id, string label, string command, string? blocked = null) =>
            SendButton.Draw(plugin, new SendSpec(id, label)
            {
                Command = command,
                Pairing = pairing,
                BlockedReason = notActive ?? blocked,
                Custom = () =>
                {
                    plugin.RulebookService.SendOwnerCommand(command);
                    return null;
                },
            });

        RightNow("rbDrawReward", "抽取奖励", CardPiles.DrawCommand(CardPile.Reward));
        ContinueRowOrWrap(ButtonWidth("抽取惩罚"));
        RightNow("rbDrawPunishment", "抽取惩罚", CardPiles.DrawCommand(CardPile.Punishment));

        ItemWidth(90);
        ImGui.InputInt("##rbAward", ref rbLedgerAward, 1, 5);
        rbLedgerAward = Math.Clamp(rbLedgerAward, -RulebookLimits.MaxLedgerChange, RulebookLimits.MaxLedgerChange);
        ContinueRowOrWrap(Scaled(160));
        ItemWidth(160);
        ImGui.InputTextWithHint("##rbAwardReason", "原因（可选）", ref rbLedgerReason, 60);
        ContinueRowOrWrap(ButtonWidth("扣分"));
        RightNow("rbAward", rbLedgerAward < 0 ? "扣分" : "加分", LedgerCommandText(rbLedgerAward, rbLedgerReason),
            rbLedgerAward == 0 ? "请先设置分值。" : null);
        IconGlyph.HelpMarker("更改对方的积分。达到积分页设置的里程碑时会触发相应操作。");

        if (state.PublishedDocument?.Ladder is { Stages.Count: > 0 })
        {
            RightNow("rbLadderUp", "收紧", LadderCommand.UpCommand);
            ImGui.SameLine();
            RightNow("rbLadderDown", "放宽", LadderCommand.DownCommand);
            ImGui.SameLine();
            RightNow("rbLadderFree", "自由", $"{ConsequenceValidator.LadderWord} {LadderCommand.Set} 0");
            IconGlyph.HelpMarker("调整一级阶梯或完全解除。每一级的束缚仍需对方授权。");
        }

        // The words their client knows are the ones in the version it has, not the draft.
        if ((state.PublishedDocument?.Oaths ?? []).Any(o => o.Condition == OathCondition.AskBeforeLogoff))
        {
            SendButton.Draw(plugin, new SendSpec("rbGrantLeave", "准许下线")
            {
                Pairing = pairing,
                BlockedReason = notActive,
                Help = $"允许 {pairing.PeerName} 在誓约规定的时间内下线。",
                Custom = () =>
                {
                    plugin.RulebookService.SendGrantLeave(pairing);
                    return null;
                },
            });
            IconGlyph.HelpMarker($"允许 {pairing.PeerName} 在誓约规定的时间内下线。");
        }
    }

    private static string LedgerCommandText(int delta, string reason)
    {
        var text = $"{ConsequenceValidator.LedgerWord} {(delta > 0 ? "+" : "-")}{Math.Abs(delta)}";
        var clean = reason.Replace('"', '\'').Trim();
        return clean.Length > 0 ? $"{text} {clean}" : text;
    }

    // ---- Tabs ----

    private readonly Dictionary<string, ListDetail> rbLists = new();

    /// One tab's rules beside the selected rule's editor. Editors write into the draft directly (Publish is what sends
    /// it), so there's nothing unsaved to guard. `display` sets the list order when it differs from the draft's.
    private void DrawRuleListDetail<T>(string id, List<T> list, Func<T, string> idOf, Func<T, string> nameOf, string kind,
        Func<T, List<(string Label, string Text)>> lines, Action<T> editor, Action? toolbar, string emptyText,
        Func<T, string?>? status = null, Func<T, string?>? group = null, Func<T, string?>? badge = null, IEnumerable<T>? display = null)
    {
        if (!rbLists.TryGetValue(id, out var listDetail))
            rbLists[id] = listDetail = new ListDetail();
        // A rule just made with + New becomes the selection.
        if (rbEditingId is { } editing && list.Any(x => idOf(x) == editing) && listDetail.Selected != editing)
            listDetail.Select(editing);

        string Name(T x) => string.IsNullOrWhiteSpace(nameOf(x)) ? $"（未命名的{kind}）" : nameOf(x);
        var items = (display ?? list).Select(x => new ListDetailItem(idOf(x), Name(x), badge?.Invoke(x), Group: group?.Invoke(x))).ToList();
        listDetail.Draw(id, items, toolbar, item =>
            {
                if (item is null || list.FirstOrDefault(x => idOf(x) == item.Key) is not { } rule)
                {
                    IconGlyph.WrappedDisabled(toolbar is null ? $"请选择{kind}。" : $"选择{kind}或新建。");
                    return;
                }
                ImGui.PushID(item.Key);
                ImGui.AlignTextToFramePadding();
                ImGui.TextColored(Theme.AccentHover, Name(rule));
                ImGui.SameLine();
                if (ConfirmDelete.Button("delete", Name(rule)))
                {
                    list.Remove(rule);
                    rbEditingId = null;
                    plugin.Configuration.Save();
                    listDetail.Deleted();
                    ImGui.PopID();
                    return;
                }
                DrawRuleSummary(RuleSentence.Of(rule!, "你"), lines(rule));
                if (status?.Invoke(rule) is { } text)
                    IconGlyph.WrappedColored(Theme.AccentHover, text);
                ImGui.Separator();
                editor(rule);
                ImGui.PopID();
            },
            null, item => rbEditingId = item?.Key, emptyText);
    }

    private static readonly (DayOfWeek Day, string Label)[] WeekdayChoices =
        [(DayOfWeek.Monday, "周一"), (DayOfWeek.Tuesday, "周二"), (DayOfWeek.Wednesday, "周三"), (DayOfWeek.Thursday, "周四"), (DayOfWeek.Friday, "周五"), (DayOfWeek.Saturday, "周六"), (DayOfWeek.Sunday, "周日")];

    private void StartNew<T>(List<T> list, T item, Func<T, string> id)
    {
        list.Add(item);
        rbEditingId = id(item);
        plugin.Configuration.Save();
    }

    private static string? StatusOf(RulebookPairingState state, string oathId) =>
        state.FreshOathDecision(oathId) is { } decided ? OathStatusText(decided, null)
        : state.LastReport?.Oaths.FirstOrDefault(o => o.Id == oathId) is { } reported ? OathStatusText(reported.Status, reported.ScopeEndsAt) : null;

    private static readonly string[] SubRuleTabs = ["誓约", "牌组", "地点", "在线状态", "日程", "商店", "积分"];

    private static string SubRuleTab(string kind) => kind switch
    {
        "誓约" => "誓约",
        "卡牌" or "牌组" => "牌组",
        "地点规则" => "地点",
        "在线状态规则" => "在线状态",
        "时间规则" => "日程",
        "商品" => "商店",
        _ => "积分",
    };

    /// Label column on the left, wrapped text on the right, so each part of a rule reads on its own line.
    /// The rule's sentence, with its detailed lines one click away. Callers push the rule's id.
    private static void DrawRuleSummary(string sentence, IReadOnlyList<(string Label, string Text)> lines)
    {
        if (string.IsNullOrWhiteSpace(sentence))
        {
            DrawRuleLines(lines);
            return;
        }
        ImGui.PushTextWrapPos(0);
        ImGui.TextUnformatted(sentence);
        ImGui.PopTextWrapPos();
        if (ImGui.TreeNode("详情##ruleDetails"))
        {
            DrawRuleLines(lines);
            ImGui.TreePop();
        }
    }

    private static void DrawRuleLines(IReadOnlyList<(string Label, string Text)> lines)
    {
        if (!ImGui.BeginTable("##ruleLines", 2))
            return;
        ImGui.TableSetupColumn("label", ImGuiTableColumnFlags.WidthFixed, Scaled(78));
        ImGui.TableSetupColumn("text", ImGuiTableColumnFlags.WidthStretch);
        foreach (var (label, text) in lines)
        {
            ImGui.TableNextRow();
            ImGui.TableNextColumn();
            ImGui.TextColored(Theme.TextMuted, label);
            ImGui.TableNextColumn();
            ImGui.PushTextWrapPos(0);
            ImGui.TextUnformatted(text);
            ImGui.PopTextWrapPos();
        }
        ImGui.EndTable();
    }

    private void DrawRuleRow(string id, string name, string kind, List<(string Label, string Text)> lines, string? status, Action remove)
    {
        ImGui.PushID(id);
        var editing = rbEditingId == id;
        ImGui.PushTextWrapPos(0);
        if (editing)
            ImGui.TextColored(Theme.AccentHover, string.IsNullOrWhiteSpace(name) ? $"（未命名的{kind}）" : name);
        else
            ImGui.TextUnformatted(string.IsNullOrWhiteSpace(name) ? $"（未命名的{kind}）" : name);
        ImGui.PopTextWrapPos();
        DrawRuleLines(lines);
        if (status is not null)
            IconGlyph.WrappedColored(Theme.AccentHover, status);
        if (ImGui.Button(editing ? "关闭" : "编辑"))
            rbEditingId = editing ? null : id;
        ContinueRowOrWrap(ButtonWidth("删除"));
        if (ConfirmDelete.Button("delete", string.IsNullOrWhiteSpace(name) ? $"（未命名的{kind}）" : name))
        {
            remove();
            if (editing) rbEditingId = null;
            plugin.Configuration.Save();
        }
        ImGui.Separator();
        ImGui.PopID();
    }

    // ---- Editors ----

    private static bool DrawName(string current, out string updated)
    {
        updated = current;
        ItemWidth(260);
        return ImGui.InputText("名称##rbName", ref updated, RulebookLimits.MaxNameLength);
    }

    /// Every rule's default cooldown.
    private const int DefaultRuleCooldown = 60;

    /// Advanced settings show when turned on, or when this rule already uses one.
    private bool ShowAdvanced(bool ruleUsesIt) => plugin.Configuration.RulebookAdvanced || ruleUsesIt;

    /// Hidden in Simple mode while it's still the default.
    private bool DrawCooldown(string id, ref int seconds, string help)
    {
        if (!ShowAdvanced(seconds != DefaultRuleCooldown))
            return false;
        ItemWidth(120);
        var changed = ImGui.InputInt($"冷却时间（秒）##{id}", ref seconds, 30, 300);
        seconds = Math.Max(seconds, RulebookLimits.MinCooldownSeconds);
        IconGlyph.HelpMarker(help);
        return changed;
    }

    private void DrawDoneButton()
    {
        ImGui.Spacing();
        if (ImGui.Button("已完成"))
            rbEditingId = null;
    }
}
