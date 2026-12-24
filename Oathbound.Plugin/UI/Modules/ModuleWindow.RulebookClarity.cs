using System;
using System.Linq;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Dalamud.Interface.Utility.Raii;
using Oathbound.Plugin.Config;
using Oathbound.Plugin.Rulebook;
using static Oathbound.Plugin.UI.Layout;

namespace Oathbound.Plugin.UI;

public sealed partial class ModuleWindow
{
    /// Where points come from and go. `balance` null = no report yet (Owner side).
    private static void DrawPointsPanel(string id, PointsSummary summary, int? balance, bool sub)
    {
        using var section = Section.Begin(id, "积分");
        if (balance is { } b)
            ImGui.TextUnformatted(sub ? $"你有 {b} 积分。" : $"对方有 {b} 积分（据最近报告）。");
        else
            IconGlyph.WrappedDisabled("对方插件上报后即可查看积分。");

        if (summary.Empty)
        {
            IconGlyph.WrappedDisabled(sub ? "此规则手册不使用积分。" : "尚未设置积分用途。可让规则增减积分，并添加可用积分兑换的商品。");
            return;
        }

        void Lines(string heading, System.Collections.Generic.IReadOnlyList<PointsSummary.Line> lines, Vector4 color)
        {
            if (lines.Count == 0)
                return;
            Section.SubHeading(heading);
            foreach (var l in lines)
            {
                ImGui.TextColored(color, $"{(l.Points > 0 ? "+" : "")}{l.Points}");
                ImGui.SameLine();
                IconGlyph.WrappedDisabled($"{l.Rule} - {l.When}");
            }
        }
        Lines(sub ? "你获得积分" : "对方获得积分", summary.Earn, Theme.Ok);
        Lines(sub ? "你失去积分" : "对方失去积分", summary.Lose, Theme.Caution);

        if (summary.Spend.Count > 0)
        {
            Section.SubHeading(sub ? "你可以兑换" : "对方可以兑换");
            foreach (var item in summary.Spend)
            {
                var name = string.IsNullOrWhiteSpace(item.Name) ? "商品" : item.Name.Trim();
                Status.Inline(StatusKind.Caution, $"{item.Price}");
                ImGui.SameLine();
                if (balance is { } have)
                    IconGlyph.WrappedDisabled(have >= item.Price ? $"{name} · 可购买" : $"{name} · 还差 {item.Price - have} 分");
                else
                    IconGlyph.WrappedDisabled(name);
            }
        }

        if (summary.Thresholds.Count > 0)
        {
            Section.SubHeading("里程碑");
            foreach (var t in summary.Thresholds)
            {
                var distance = balance is { } have
                    ? t.Direction == ThresholdDirection.AtOrAbove
                        ? have >= t.Score ? "已达到" : $"还差 {t.Score - have} 分"
                        : have <= t.Score ? "已达到" : $"超出 {have - t.Score} 分"
                    : null;
                IconGlyph.WrappedDisabled(RuleSentence.For(t) + (distance is null ? "" : $" ({distance})"));
            }
        }
    }

    private void DrawToday(PairingState pairing, RulebookDocument accepted)
    {
        var today = TodayView.Build(pairing.Rulebook, DateTime.UtcNow);
        using var section = Section.Begin("rbSubToday", "今天");
        var balance = pairing.Rulebook.LedgerScore;
        var affordable = accepted.Shop.Count(i => i.Price <= balance);
        ImGui.TextUnformatted($"积分：{balance}");
        if (accepted.Shop.Count > 0)
        {
            ImGui.SameLine();
            ImGui.TextColored(affordable > 0 ? Theme.Ok : Theme.TextMuted,
                affordable == 0 ? "· 商店暂无商品" : $"· 可购买 {affordable} 件商品");
        }

        if (accepted.Ladder is { Stages.Count: > 0 } ladder)
            ImGui.TextColored(pairing.Rulebook.Ladder.Stage > 0 ? Theme.Caution : Theme.TextMuted,
                pairing.Rulebook.Ladder.Stage == 0 ? "阶梯：自由" : $"阶梯：第 {pairing.Rulebook.Ladder.Stage} / {ladder.Stages.Count} 级，{RulebookService.LadderStageName(ladder, pairing.Rulebook.Ladder.Stage)}");

        if (today.Empty && today.DoneToday.Count == 0)
        {
            IconGlyph.WrappedDisabled("目前没有到期或面临违约的誓约。");
            return;
        }
        if (today.Empty)
            Status.Line(StatusKind.Ok, "当前已全部完成。");

        void Items(string heading, System.Collections.Generic.IReadOnlyList<TodayView.Item> items, Vector4 color, FontAwesomeIcon icon)
        {
            if (items.Count == 0)
                return;
            Section.SubHeading(heading);
            foreach (var item in items)
            {
                using (ImRaii.PushFont(Plugin.PluginInterface.UiBuilder.FontIcon))
                    ImGui.TextColored(color, icon.ToIconString());
                ImGui.SameLine();
                var when = item.When is { } at ? $" - {TimeText.Until(at)}" : "";
                var stake = item.Stake is null ? "" : $" ({item.Stake})";
                IconGlyph.WrappedDisabled($"{item.Name}: {item.What}{when}{stake}");
            }
        }
        Items("现已到期", today.DueNow, Theme.Caution, FontAwesomeIcon.Circle);
        Items("可能违约", today.AtRisk, Theme.Error, FontAwesomeIcon.ExclamationTriangle);
        if (today.DoneToday.Count > 0)
        {
            Section.SubHeading("已完成");
            foreach (var done in today.DoneToday)
            {
                using (ImRaii.PushFont(Plugin.PluginInterface.UiBuilder.FontIcon))
                    Status.Inline(StatusKind.Ok, FontAwesomeIcon.CheckCircle.ToIconString());
                ImGui.SameLine();
                IconGlyph.WrappedDisabled(done);
            }
        }
    }

    /// Rules added, removed or changed since the last send.
    private static int UnpublishedChanges(RulebookPairingState state)
    {
        var draft = RuleText.All(state.Draft, "你").ToDictionary(r => r.Id, r => r.Name + "\n" + r.Summary);
        if (state.PublishedDocument is not { } published)
            return draft.Count(r => r.Key != DrawOnSettings.RuleId);
        var sent = RuleText.All(published, "你").ToDictionary(r => r.Id, r => r.Name + "\n" + r.Summary);
        return draft.Count(r => !sent.TryGetValue(r.Key, out var old) || old != r.Value) + sent.Keys.Count(k => !draft.ContainsKey(k));
    }

    /// Draft -> Sent -> Delivered -> Accepted, with the Publish button.
    private void DrawPublishBar(PairingState pairing)
    {
        var state = pairing.Rulebook;
        var report = state.LastReport;
        var unpublished = state.PublishedDigest != Relay.RulebookMailboxService.DraftDigest(state.Draft);
        var changes = unpublished ? Math.Max(1, UnpublishedChanges(state)) : 0;
        var sent = state.PublishedVersion > 0;
        var delivery = Relay.MailboxStatusService.Evaluate(state.RulebookDelivery, state.PublishedVersion);
        var delivered = delivery is Relay.MailboxSentState.Delivered or Relay.MailboxSentState.PickedUp;
        var rejected = delivery == Relay.MailboxSentState.Rejected;
        // The Sub's decision notice arrives ahead of the next report, which replaces it.
        var decision = state.FreshDecision() is { } fresh && fresh.Version >= state.PublishedVersion ? fresh : null;
        var accepted = sent && (decision is not null ? decision.Accepted : report?.AcceptedVersion >= state.PublishedVersion);
        var declined = sent && (decision is not null ? !decision.Accepted : report?.DeclinedVersion is { } d && d >= state.PublishedVersion);

        using var card = Section.Begin("rbPublishBar");
        void Step(string text, bool doneStep, bool warn = false)
        {
            ImGui.TextColored(warn ? Theme.Caution : doneStep ? Theme.Ok : Theme.TextMuted, text);
            ImGui.SameLine();
        }
        void Arrow()
        {
            ImGui.TextColored(Theme.TextMuted, "->");
            ImGui.SameLine();
        }
        Step(changes > 0 ? $"草稿：{changes} 处未发布的更改" : "草稿：已是最新", changes == 0, warn: changes > 0);
        Arrow();
        Step(sent ? $"已发送 v{state.PublishedVersion}" : "尚未发送", sent);
        Arrow();
        if (rejected)
        {
            Step($"无法读取：{MailboxStatusText.Reject(state.RulebookDelivery.PeerReceiptCode)}", false, warn: true);
        }
        else
        {
            Step(delivery switch
            {
                Relay.MailboxSentState.AwaitingConfirmation => "已接收，等待确认",
                Relay.MailboxSentState.Lost => "正在重发",
                _ => "已送达",
            }, delivered);
            Arrow();
            if (!state.SubSupportsRulebook)
                Step($"{pairing.PeerName} 的插件暂时无法接收规则手册", false, warn: true);
            else if (declined)
                Step(decision is { Reason: { } why } ? $"已拒绝 v{decision.Version}：{why}" : "已拒绝", false, warn: true);
            else
                Step(accepted ? "已接受" : "等待接受", accepted);
        }
        ImGui.NewLine();

        var invalid = RulebookValidation.Check(state.Draft);
        if (invalid is not null)
            Status.Line(StatusKind.Caution, $"请先修正：{invalid}");
        if (rejected)
            Status.Line(StatusKind.Error, Relay.MailboxStatusService.ShouldResend(state.RulebookDelivery, state.PublishedVersion)
                ? $"{pairing.PeerName} 的插件无法读取版本 {state.PublishedVersion}，将自动重发。"
                : $"{pairing.PeerName} 的插件无法读取版本 {state.PublishedVersion}。点击发布可重发。");
        if (state.PublishError is { } publishError)
            Status.Line(StatusKind.Error, publishError);

        if (rbPublishTask is { IsCompleted: true } done)
        {
            // A send error is shown from PublishError until the next success; only other refusals are shown here.
            rbPublishResult = done.Result is null ? StatusMessage.Ok($"已发送版本 {state.PublishedVersion}。")
                : done.Result == state.PublishError ? null : StatusMessage.Error(done.Result);
            rbPublishTask = null;
        }
        var busy = rbPublishTask is { IsCompleted: false };
        var canResend = rejected || state.PublishError is not null;
        using (ImRaii.Disabled(busy || invalid is not null || !unpublished && sent && !canResend))
        {
            if (ImGui.Button(busy ? "发送中…" : sent ? "发布更改" : "发布"))
            {
                rbPublishResult = null;
                rbPublishTask = plugin.RulebookService.PublishAsync(pairing);
            }
        }
        Status.Line(rbPublishResult);
    }
}
