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

public sealed partial class ModuleWindow
{
    /// The pending version whose Decline was pressed, waiting for the Sub to confirm with an optional reason.
    private int? rbDeclineVersion;
    private string rbDeclineReason = "";

    private void DrawSubRulebook(PairingState pairing)
    {
        var config = plugin.Configuration;
        var service = plugin.RulebookService;
        var state = pairing.Rulebook;
        IconGlyph.WrappedDisabled($"{pairing.PeerName} 为你编写的规则。接受前不会执行，接受后仅对方可以更改或移除规则。");

        if (config.RulebookSuspended)
        {
            using (Section.Begin("rbSubSuspended"))
            {
                Status.Line(StatusKind.Caution, "紧急停止已暂停规则手册，手动恢复前不会触发。");
                if (ImGui.Button("恢复规则手册"))
                    service.Resume();
            }
        }
        else if (!config.Permissions.Rulebook || !config.RulebookAcknowledged)
        {
            Status.Line(StatusKind.Caution, config.RulebookAcknowledged
                ? "规则手册权限已关闭，规则不会触发。你仍可查看收到的内容。可前往「设置 > 权限」启用。"
                : "规则手册权限已关闭，规则不会触发。你仍可查看收到的内容。请先在「设置 > 服务条款」确认风险，再前往「设置 > 权限」启用。");
            DrawOpenPermissionButton(config.RulebookAcknowledged, "rulebookPerm");
        }

        DrawSubRulebookDelivery(pairing, state);
        service.MarkSeen(pairing);

        if (state.Pending is { } pending)
        {
            using (Section.Begin("rbSubPending", $"待审核的新版本 {pending.Version}"))
            {
                var startsOver = pending.ResetCount > state.AppliedResetCount;
                if (startsOver)
                    Status.Line(StatusKind.Caution, $"{pairing.PeerName ?? "你的主人"} 将重新开始。接受会清空誓约、积分、已关闭的规则和历史记录。进行中的誓约将结束且不触发结果，所有誓约会重新发出邀请。");
                using (Section.List("rbSubPendingDiff", Scaled(300)))
                    DrawRulebookDiff(startsOver ? null : state.Accepted, pending, startsOver ? new Dictionary<string, OathState>() : state.Oaths, pairing.PeerName ?? "你的主人");
                using (ImRaii.Disabled(plugin.CageService.IsCaged))
                {
                    if (rbDeclineVersion != pending.Version)
                    {
                        if (ImGui.Button("接受"))
                            service.AcceptPending(pairing);
                        ImGui.SameLine();
                        if (ImGui.Button("拒绝"))
                        {
                            rbDeclineVersion = pending.Version;
                            rbDeclineReason = "";
                        }
                    }
                    else
                    {
                        Layout.ItemWidth(Scaled(320));
                        ImGui.InputTextWithHint("##rbDeclineReason", "告知主人的原因（可选）", ref rbDeclineReason, CommandComposer.DecisionReasonMaxChars);
                        if (ImGui.Button($"拒绝 v{pending.Version}"))
                        {
                            service.DeclinePending(pairing, rbDeclineReason);
                            rbDeclineVersion = null;
                            rbDeclineReason = "";
                        }
                        ImGui.SameLine();
                        if (ImGui.Button("取消##rbDecline"))
                            rbDeclineVersion = null;
                    }
                }
                IconGlyph.HelpMarker(plugin.CageService.IsCaged
                    ? "开笼后才能接受或拒绝。"
                    : "拒绝后继续执行已接受的版本。主人会收到拒绝通知和你填写的原因（如有）。");
            }
        }

        if (state.Accepted is not { } accepted)
        {
            if (state.Pending is null)
                IconGlyph.WrappedDisabled("尚无规则手册。主人发布后将显示在此处。");
            return;
        }

        var offers = state.Oaths.Where(kv => kv.Value.Status == OathStatus.Offered).ToList();
        if (offers.Count > 0)
        {
            using (Section.Begin("rbSubOffers", "收到的誓约邀请"))
            {
                foreach (var (id, s) in offers)
                {
                    if (accepted.Oaths.FirstOrDefault(o => o.Id == id) is not { } oath)
                        continue;
                    ImGui.PushID(id);
                    ImGui.TextUnformatted(string.IsNullOrWhiteSpace(oath.Name) ? "誓约" : oath.Name);
                    DrawRuleSummary(RuleSentence.For(oath), OathText.Lines(oath));
                    if (OathConditions.IsRitual(oath.Condition))
                        IconGlyph.WrappedDisabled("午夜重置，今天算第一天。");
                    IconGlyph.WrappedDisabled($"邀请于 {TimeText.Until(s.OfferedUnixSeconds + (long)RulebookService.OfferLifetime.TotalSeconds)} 结束。");
                    if (ImGui.Button("我宣誓"))
                        service.AcceptOath(pairing, id);
                    ImGui.SameLine();
                    if (ImGui.Button("拒绝"))
                        service.DeclineOath(pairing, id);
                    ImGui.Separator();
                    ImGui.PopID();
                }
            }
        }

        DrawToday(pairing, accepted);
        DrawPointsPanel("rbSubPoints", PointsSummary.From(accepted, pairing.PeerName ?? "你的主人"), state.LedgerScore, sub: true);
        DrawSubLadder(pairing, accepted);
        if (ImGui.CollapsingHeader("我的誓约、全部规则、商店与动态###rbSubAll"))
            TwoColumns("rbSubColumns", () => DrawSubRulebookOaths(pairing, state, accepted), () => DrawSubRulebookRules(pairing, state, accepted, service));
    }

    /// Delivery problems in either direction; each stays until the next item gets through.
    private static void DrawSubRulebookDelivery(PairingState pairing, RulebookPairingState state)
    {
        var owner = pairing.PeerName ?? "你的主人";
        if (state.RulebookDelivery.LastFailureCode is { } failure)
            Status.Line(StatusKind.Error, $"无法读取 {owner} 上次发送的规则手册：{MailboxStatusText.OwnFailure(failure)}。已通知对方插件。");
        if (MailboxStatusText.IsProblem(state.RulebookDelivery.PeerSenderCode))
            IconGlyph.WrappedDisabled($"{owner} 的插件{MailboxStatusText.SenderProblem(state.RulebookDelivery.PeerSenderCode, "规则手册")}。");
        if (state.ReportUploadError is { } error)
            Status.Line(StatusKind.Error, $"向 {owner} 发送动态报告失败：{error} 将自动重试。");
        if (Relay.MailboxStatusService.Evaluate(state.ReportDelivery, state.NextReportSequence) == Relay.MailboxSentState.Rejected)
            Status.Line(StatusKind.Error, $"{owner} 的插件无法读取你上次的动态报告：{MailboxStatusText.Reject(state.ReportDelivery.PeerReceiptCode)}。"
                + (Relay.MailboxStatusService.ShouldResend(state.ReportDelivery, state.NextReportSequence) ? " 将自动重发。" : ""));
    }

    private void DrawSubRulebookOaths(PairingState pairing, RulebookPairingState state, RulebookDocument accepted)
    {
        var open = state.Oaths.Where(kv => kv.Value.Status == OathStatus.Open && kv.Value.Terms is not null).ToList();
        using (Section.Begin("rbSubOpen", "你的誓约"))
        {
            if (open.Count == 0)
                IconGlyph.WrappedDisabled("暂无生效中的誓约。");
            foreach (var (id, s) in open)
            {
                var terms = s.Terms!;
                ImGui.TextUnformatted(string.IsNullOrWhiteSpace(terms.Name) ? "誓约" : terms.Name);
                IconGlyph.WrappedDisabled($"{OathText.Describe(terms)}. {OathStatusText(s.Status, s.ScopeEndsUnixSeconds)}" +
                    (terms.Scope == OathScope.NextDuty && !s.DutyEntered ? " 从下次副本开始。" : ""));
                if (OathConditions.CountsTimes(terms.Condition))
                {
                    var due = RitualCalendar.RepeatEnd(s.PeriodStartUnixSeconds, terms.PeriodDays);
                    var done = s.PeriodCount >= terms.TimesPerPeriod;
                    IconGlyph.WrappedColored(done ? Theme.Ok : Theme.Caution,
                        done ? $"本周期已完成，下个周期从 {TimeText.Until(due)} 开始。" : $"已完成 {s.PeriodCount}/{terms.TimesPerPeriod}，截止时间 {TimeText.Until(due)}。");
                }
                if (OathConditions.IsRitual(terms.Condition) && s.ScopeEndsUnixSeconds is { } ends)
                {
                    var period = Math.Max(1, terms.PeriodDays);
                    var days = RitualCalendar.DurationDays(terms.DurationMinutes);
                    var firstDay = RitualCalendar.LocalDate(ends).AddDays(-days);
                    var total = Math.Max(1, (days + period - 1) / period);
                    var current = Math.Clamp((RitualCalendar.LocalDate(s.PeriodStartUnixSeconds) - firstDay).Days / period + 1, 1, total);
                    var unit = OathText.Unit(terms);
                    IconGlyph.WrappedDisabled($"第 {current} / {total} {unit}，午夜重置。 " + (s.MissedPeriods > 0
                        ? $"已错过 {s.MissedPeriods} 次，结束时将判定违约。"
                        : "如果没有漏做，誓约结束时将执行履约结果。"));
                }
                if (terms.Condition == OathCondition.GreetOwner)
                    DrawPerform(pairing, id, terms);
                DrawOpenOathExtras(pairing, id, s, terms);
            }
        }

        if (accepted.Shop.Count > 0)
            DrawSubShop(pairing, accepted);

        var draws = state.Activity.Where(e => e.Kind == RulebookEventKind.CardDrawn).Reverse().Take(5).ToList();
        if (draws.Count > 0)
        {
            using (Section.Begin("rbSubLedger", "最近抽牌记录"))
            {
                foreach (var d in draws)
                    IconGlyph.WrappedDisabled($"{TimeText.Ago(d.At)} - {d.Text}");
            }
        }
    }

    private void DrawSubRulebookRules(PairingState pairing, RulebookPairingState state, RulebookDocument accepted, Rulebook.RulebookService service)
    {
        using (Section.Begin("rbSubRules", "规则"))
        {
            IconGlyph.WrappedDisabled($"这里列出了已接受版本的全部内容。只有 {pairing.PeerName ?? "你的主人"} 可以更改或移除规则。使用安全词或关闭规则手册权限可全部暂停。");
            var sentences = RuleSentence.ById(accepted, pairing.PeerName ?? "你的主人");
            var groups = RuleText.All(accepted, pairing.PeerName ?? "你的主人")
                .Where(r => r.Id != DrawOnSettings.RuleId || accepted.DrawOn.Any)
                .GroupBy(r => SubRuleTab(r.Kind))
                .OrderBy(g => Array.IndexOf(SubRuleTabs, g.Key))
                .ToList();
            if (groups.Count > 0 && ImGui.BeginTabBar("rbSubRuleTabs"))
            {
                foreach (var group in groups)
                {
                    // The deck's draw settings aren't a rule of their own, so they don't add to the count.
                    var count = group.Count(r => r.Id != DrawOnSettings.RuleId);
                    if (!ImGui.BeginTabItem(count > 0 ? $"{group.Key} ({count})###rbSubTab{group.Key}" : $"{group.Key}###rbSubTab{group.Key}"))
                        continue;
                    using (Section.List($"rbSubRules{group.Key}", Scaled(300)))
                    {
                        var first = true;
                        foreach (var (id, _, name, _, lines) in group)
                        {
                            if (!first)
                                ImGui.Separator();
                            first = false;
                            ImGui.PushID(id);
                            ImGui.PushTextWrapPos(0);
                            ImGui.TextColored(Theme.AccentHover, name);
                            ImGui.PopTextWrapPos();
                            DrawRuleSummary(sentences.GetValueOrDefault(id, ""), lines);
                            ImGui.PopID();
                        }
                    }
                    ImGui.EndTabItem();
                }
                ImGui.EndTabBar();
            }
        }

        using (Section.Begin("rbSubActivity", "活动"))
        {
            using (Section.List("rbSubActivityList", Scaled(200)))
            {
                if (state.Activity.Count == 0)
                    IconGlyph.WrappedDisabled("暂无内容。");
                foreach (var e in Enumerable.Reverse(state.Activity).Take(50))
                    IconGlyph.WrappedDisabled($"{TimeText.Ago(e.At)} - {e.Text}");
            }
            var held = service.Queue.HeldCount(pairing.Id);
            if (held > 0)
                IconGlyph.WrappedDisabled($"有 {held} 项结果等待脱战或过场动画结束后执行。");
        }
    }

    private string? rbPutBackError;
    private StatusMessage? rbShopResult;
    private string? rbShopConfirm;

    /// Strikes, streak, renewal and the per-condition status (grace time, leave) under an open oath.
    private void DrawOpenOathExtras(PairingState pairing, string oathId, OathState s, Oath terms)
    {
        var service = plugin.RulebookService;
        var now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        ImGui.PushID("extras" + oathId);
        if (terms.Strikes > 0)
        {
            var left = terms.Strikes - s.StrikesUsed;
            IconGlyph.WrappedColored(left == 0 ? Theme.Caution : Theme.Muted,
                left == 0 ? "警告次数已用尽，下次失误即违约。" : $"剩余警告次数：{left} / {terms.Strikes}。");
        }
        if (terms.StreakEvery > 0)
            IconGlyph.WrappedDisabled($"连续达成 {s.Streak} 次（每 {terms.StreakEvery} 次获得奖励）。");

        switch (terms.Condition)
        {
            case OathCondition.KeepItOn:
            {
                var outfitName = pairing.Rulebook.OwnerOutfit?.DesignName;
                if (outfitName is null)
                    IconGlyph.WrappedDisabled($"在 {pairing.PeerName} 为你设置套装前暂无穿着要求。");
                else if (s.GraceEndsUnixSeconds is { } graceEnds)
                    Status.Line(StatusKind.Caution, $"{outfitName} 已脱下，请及时穿回（{TimeText.Left(graceEnds)}）。");
                else
                    IconGlyph.WrappedDisabled($"需保持穿着：{outfitName}。");
                if (outfitName is not null && ImGui.Button("重新穿上"))
                    rbPutBackError = service.PutBackOn(pairing);
                if (rbPutBackError is not null)
                    Status.Line(StatusKind.Error, rbPutBackError);
                break;
            }
            case OathCondition.StayAtSide when s.GraceEndsUnixSeconds is { } sideEnds:
                Status.Line(StatusKind.Caution, $"距离 {pairing.PeerName} 过远，请回到 {terms.RangeYalms:0} 码内（{TimeText.Left(sideEnds)}）。");
                break;
            case OathCondition.AskBeforeLogoff:
                IconGlyph.WrappedColored(s.LeaveGrantedUntilUnixSeconds > now ? Theme.Ok : Theme.Muted,
                    s.LeaveGrantedUntilUnixSeconds > now
                        ? $"你已获准在 {TimeText.Date(s.LeaveGrantedUntilUnixSeconds)} 前下线。"
                        : $"下线前请先征得 {pairing.PeerName} 同意。");
                break;
        }

        if (terms.Recurrence != OathRecurrence.Once)
        {
            if (s.StopRenewing)
                IconGlyph.WrappedDisabled("本轮结束后不再重新开始。");
            else
            {
                IconGlyph.WrappedDisabled(terms.Recurrence == OathRecurrence.Renew ? "结束后自动重新开始。" : "结束后会再次邀请你。");
                if (ImGui.Button("停止续约"))
                    service.StopRenewing(pairing, oathId);
                IconGlyph.HelpMarker("本轮仍会正常结算，之后不再自动开始。");
            }
        }
        ImGui.PopID();
    }

    private void DrawSubShop(PairingState pairing, RulebookDocument accepted)
    {
        var service = plugin.RulebookService;
        using var section = Section.Begin("rbSubShop", "商店");
        IconGlyph.WrappedDisabled($"消费你的积分（{pairing.Rulebook.LedgerScore}）。只有你可以在这里购物。");
        foreach (var item in accepted.Shop)
        {
            ImGui.PushID(item.Id);
            ImGui.TextUnformatted(string.IsNullOrWhiteSpace(item.Name) ? "物品" : item.Name);
            DrawRuleSummary(RuleSentence.For(item), RuleText.Shop(item));
            var blocker = service.BuyBlocker(pairing, item);
            if (rbShopConfirm == item.Id)
            {
                ImGui.TextUnformatted($"花费 {item.Price} 积分吗？");
                ImGui.SameLine();
                using (ImRaii.Disabled(blocker is not null))
                {
                    if (ImGui.Button("确认购买"))
                    {
                        rbShopResult = service.Buy(pairing, item.Id) is { } buyError ? StatusMessage.Error(buyError) : StatusMessage.Ok($"已购买「{item.Name}」。");
                        rbShopConfirm = null;
                    }
                }
                ImGui.SameLine();
                if (ImGui.Button("取消"))
                    rbShopConfirm = null;
            }
            else
            {
                using (ImRaii.Disabled(blocker is not null))
                {
                    if (ImGui.Button($"购买（{item.Price}）"))
                        rbShopConfirm = item.Id;
                }
                if (blocker is not null)
                {
                    ImGui.SameLine();
                    ImGui.TextDisabled(blocker);
                }
            }
            ImGui.Separator();
            ImGui.PopID();
        }
        Status.Line(rbShopResult);
    }

    /// The Sub's open oaths in the main window's header, a line each with the action it needs, so the Rulebook doesn't
    /// have to be opened to keep them.
    public void DrawHeaderOaths()
    {
        var config = plugin.Configuration;
        var subPairings = config.Pairings.Where(p => p.IsPaired && p.Direction == PairingDirection.SubSide && p.Rulebook.Accepted is not null).ToList();
        var rows = subPairings
            .SelectMany(p => p.Rulebook.Oaths.Where(kv => kv.Value.Status == OathStatus.Open && kv.Value.Terms is not null).Select(kv => (Pairing: p, Id: kv.Key, State: kv.Value)))
            .ToList();
        if (rows.Count == 0)
            return;

        ImGui.Spacing();
        ImGui.Separator();
        IconGlyph.Text(FontAwesomeIcon.Scroll, "你的誓约");
        if (config.RulebookSuspended)
            Status.Line(StatusKind.Caution, "紧急停止后已暂停，请在规则手册中恢复。");
        foreach (var (pairing, id, s) in rows)
        {
            var terms = s.Terms!;
            ImGui.PushID($"headerOath_{pairing.Id}_{id}");
            var name = string.IsNullOrWhiteSpace(terms.Name) ? "誓约" : terms.Name;
            if (subPairings.Count > 1)
                name += $" ({pairing.PeerName})";
            ImGui.AlignTextToFramePadding();
            ImGui.TextUnformatted(name);
            if (ImGui.IsItemHovered())
                ImGui.SetTooltip($"{OathText.Describe(terms)}. {OathStatusText(s.Status, s.ScopeEndsUnixSeconds)}");
            if (HeaderOathStatus(pairing, s, terms) is { } status)
            {
                ImGui.SameLine();
                ImGui.TextColored(status.Color, status.Text);
            }

            if (terms.Condition == OathCondition.GreetOwner)
            {
                ImGui.Indent();
                DrawPerform(pairing, id, terms);
                ImGui.Unindent();
            }
            else if (terms.Condition == OathCondition.KeepItOn && s.GraceEndsUnixSeconds is not null && pairing.Rulebook.OwnerOutfit?.DesignName is not null)
            {
                ContinueRowOrWrap(ButtonWidth("重新穿上"));
                if (ImGui.Button("重新穿上"))
                    rbPutBackError = plugin.RulebookService.PutBackOn(pairing);
                if (rbPutBackError is not null)
                    Status.Line(StatusKind.Error, rbPutBackError);
            }
            ImGui.PopID();
        }
    }

    private static (string Text, Vector4 Color)? HeaderOathStatus(PairingState pairing, OathState s, Oath terms)
    {
        var now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        if (terms.Scope == OathScope.NextDuty && !s.DutyEntered)
            return ("从下次副本开始", Theme.TextMuted);
        switch (terms.Condition)
        {
            case OathCondition.KeepItOn when s.GraceEndsUnixSeconds is { } graceEnds:
                return ($"已脱下，请及时穿回（{TimeText.Left(graceEnds)}）", Theme.Caution);
            case OathCondition.StayAtSide when s.GraceEndsUnixSeconds is { } sideEnds:
                return ($"距离过远，请返回（{TimeText.Left(sideEnds)}）", Theme.Caution);
            case OathCondition.AskBeforeLogoff:
                return s.LeaveGrantedUntilUnixSeconds > now
                    ? ($"已获准在 {TimeText.Date(s.LeaveGrantedUntilUnixSeconds)} 前下线", Theme.Ok)
                    : ($"下线前请先询问 {pairing.PeerName}", Theme.TextMuted);
        }
        if (OathConditions.CountsTimes(terms.Condition))
        {
            var due = RitualCalendar.RepeatEnd(s.PeriodStartUnixSeconds, terms.PeriodDays);
            return s.PeriodCount >= terms.TimesPerPeriod
                ? ("本周期已完成", Theme.Ok)
                : ($"{s.PeriodCount}/{terms.TimesPerPeriod} · 截止 {TimeText.Until(due)}", Theme.Caution);
        }
        return null;
    }

    private void DrawPerform(PairingState pairing, string oathId, Oath terms)
    {
        var service = plugin.RulebookService;
        ImGui.PushID($"perform_{oathId}");
        if (service.IsPerforming(pairing, oathId))
        {
            var left = service.PerformSecondsLeft is { } seconds ? $" · 剩余 {Math.Ceiling(seconds):0} 秒" : "";
            Status.Line(StatusKind.Caution, $"正在执行{left}，请保持不动直至结束。");
        }
        else
        {
            var blocker = service.PerformBlocker(pairing, oathId);
            using (ImRaii.Disabled(blocker is not null))
            {
                if (ImGui.Button($"执行（{OathText.Hold(terms)}）"))
                    rbPerformError = service.Perform(pairing, oathId);
            }
            var full = string.IsNullOrEmpty(terms.AnimationId) ? "" : $"\n\n动画：{terms.AnimationLabel}";
            IconGlyph.HelpMarker($"对 {pairing.PeerName} 播放 {OathText.Greeting(terms)}，并在原地保持 {OathText.Hold(terms)}。结束后才计入，提前停止或紧急停止不计入。{full}");
            if (blocker is not null && blocker != "本周期已完成。")
                IconGlyph.WrappedDisabled(blocker);
            if (rbPerformError is not null)
                Status.Line(StatusKind.Error, rbPerformError);
        }
        ImGui.PopID();
    }

    private static void DrawRulebookDiff(RulebookDocument? accepted, RulebookDocument pending, IReadOnlyDictionary<string, OathState> oaths, string owner)
    {
        var before = accepted is null ? new() : RuleText.All(accepted, owner).ToDictionary(r => r.Id);
        var after = RuleText.All(pending, owner).ToDictionary(r => r.Id);
        var sentences = RuleSentence.ById(pending, owner);
        var any = false;
        foreach (var (id, rule) in after)
        {
            if (!before.TryGetValue(id, out var old))
            {
                if (id == DrawOnSettings.RuleId && !pending.DrawOn.Any)
                    continue;
                Status.Line(StatusKind.Ok, $"新增{rule.Kind.ToLowerInvariant()}：{rule.Name}");
            }
            else if (old.Summary != rule.Summary || old.Name != rule.Name)
                Status.Line(StatusKind.Caution, $"已更改{rule.Kind.ToLowerInvariant()}：{rule.Name}");
            else
                continue;
            ImGui.PushID(id);
            DrawRuleSummary(sentences.GetValueOrDefault(id, ""), rule.Lines);
            ImGui.PopID();
            any = true;
        }
        foreach (var (id, rule) in before.Where(kv => !after.ContainsKey(kv.Key)))
        {
            IconGlyph.WrappedColored(Theme.TextMuted, $"已移除{rule.Kind.ToLowerInvariant()}：{rule.Name}");
            any = true;
        }
        foreach (var (id, s) in oaths.Where(kv => kv.Value.Status == OathStatus.Open && kv.Value.Terms is not null))
        {
            var running = s.Terms!;
            var name = string.IsNullOrWhiteSpace(running.Name) ? "誓约" : running.Name;
            if (pending.Oaths.FirstOrDefault(o => o.Id == id) is not { } next)
                Status.Line(StatusKind.Caution, $"接受后，进行中的誓约「{name}」将结束且不触发结果。");
            else if (!RulebookService.SameTermsIgnoringName(running, next))
                Status.Line(StatusKind.Caution, $"接受后，进行中的誓约「{name}」将按新条款重新开始。");
            else
                continue;
            any = true;
        }
        if (!any)
            IconGlyph.WrappedDisabled("与已接受的版本相比没有变化。");
    }

    private static string OathStatusText(OathStatus status, long? scopeEnds) => status switch
    {
        OathStatus.Offered => "已发出邀请，等待答复。",
        OathStatus.Declined => "已拒绝。",
        OathStatus.Expired => "邀请已过期。",
        OathStatus.Withdrawn => "已撤回。",
        OathStatus.Open => scopeEnds is { } ends ? $"进行中，结束于 {TimeText.Until(ends)}。" : "已开启。",
        OathStatus.Kept => "已履约。",
        OathStatus.Broken => "已违约。",
        OathStatus.Voided => "已作废。",
        _ => "",
    };
}
