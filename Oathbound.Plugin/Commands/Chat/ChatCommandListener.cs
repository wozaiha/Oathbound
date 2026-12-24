using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using Glamourer.Api.Enums;
using Oathbound.Plugin.Config;
using Oathbound.Plugin.Safety;
using Oathbound.Plugin.Ipc;
using Oathbound.Plugin.UI;
using Oathbound.Plugin.Relay;
using Dalamud.Game.Text;
using Dalamud.Game.Text.SeStringHandling;
using Dalamud.Game.Text.SeStringHandling.Payloads;

namespace Oathbound.Plugin.Commands;

/// The peer's role in the pairing that just ended, so the header can say "your Sub" or "your Owner".
public readonly record struct PeerUnpairedNotice(PluginRole PeerRole);

/// The rulebook's reserved Owner command words, gated by the rulebook itself.
public interface IRulebookCommandSink
{
    LocalTestResult DeckDraw(string rest, PairingState? sourcePairing);
    LocalTestResult Ledger(string rest, PairingState? sourcePairing);
    LocalTestResult Ladder(string rest, PairingState? sourcePairing);
}

/// Runs what a paired peer sends over the live relay channel (collar/relay-messaging): commands from an Owner go
/// through the Sub's normal dispatch, and notices to their handlers. The only game chat it reads is dice roll lines.
public sealed class ChatCommandListener : IDisposable
{
    private const string CatalogPermissionDeniedKeyword = "collarcatalogdenied";
    private const string LeashOffNoticeKeyword = CommandComposer.LeashOffNoticeKeyword;

    /// First tokens that route to the Owner's override grammar; Sub aliases can't use them.
    public static readonly string[] ReservedCategoryWords = ["title", "outfit", "gesture", "collar", "moodle", "restraint", "toy", "customtrigger", "teleport", "cage",
        Rulebook.ConsequenceValidator.DeckWord, Rulebook.ConsequenceValidator.LedgerWord];

    /// Set once by Plugin; the rulebook service is built after this listener.
    public IRulebookCommandSink? RulebookSink { get; set; }

    /// Set once by Plugin.
    public CageService? Cage { get; set; }

    /// Set once by Plugin: whether a plugin or app a command needs answers right now.
    public Func<DependencyId, bool> DependencyReady { get; set; } = static _ => true;

    /// Set once by Plugin. Sub side: answers each receipt-asking Owner command.
    public CommandReceiptSender? Receipts { get; set; }

    /// Set once by Plugin. Owner side: reads the Sub's apply receipts.
    public OwnerReceiptTracker? OwnerReceipts { get; set; }

    /// Set once by Plugin.
    public OwnerSafewordAlerts? SafewordAlerts { get; set; }

    /// A paired Owner's command applied on this client.
    public event Action? CommandApplied;

    /// Set once by Plugin.
    public Games.GamesService? Games { get; set; }

    /// A rulebook or oath decision from the Sub of an Owner-side pairing, with the text after the keyword.
    public event Action<PairingState, string>? DecisionReceived;

    /// A verified grant-leave notice from the Owner of this Sub-side pairing.
    public event Action<PairingState>? GrantLeaveReceived;

    /// An Owner on an older plugin asked for this Sub's catalog; it is answered through the mailbox.
    public event Action<PairingState>? CatalogRequestReceived;

    private readonly PluginConfig config;
    private readonly PeerMessenger messenger;
    private readonly TitleCommand title;
    private readonly OutfitCommand outfit;
    private readonly GestureCommand gesture;
    private readonly FollowCommand follow;
    private readonly CollarCommand collar;
    private readonly MoodlesCommand moodles;
    private readonly RestraintCommand restraints;
    private readonly ToyControlCommand toyControl;
    private readonly CustomTriggerCommand customTriggers;
    private readonly TeleportCommand teleport;
    private readonly LeashOffNotifier leashOffNotifier;
    private readonly OwnerStatusEstimateTracker estimates;

    private readonly Dictionary<Guid, PeerUnpairedNotice> peerUnpairedNotices = new();
    public IReadOnlyDictionary<Guid, PeerUnpairedNotice> PeerUnpairedNotices => peerUnpairedNotices;
    public event Action? PeerUnpairedNoticeChanged;

    public void DismissPeerUnpairedNotice(Guid pairingId)
    {
        if (peerUnpairedNotices.Remove(pairingId))
            PeerUnpairedNoticeChanged?.Invoke();
    }

    /// The peer ended this pairing (seen from the relay); the header says so until dismissed.
    public void NotePeerUnpaired(PairingState pairing)
    {
        var peerRole = pairing.Direction == PairingDirection.OwnerSide ? PluginRole.Sub : PluginRole.Owner;
        peerUnpairedNotices[pairing.Id] = new PeerUnpairedNotice(peerRole);
        PeerUnpairedNoticeChanged?.Invoke();
    }

    public ChatCommandListener(PluginConfig config, PeerMessenger messenger, TitleCommand title, OutfitCommand outfit, GestureCommand gesture, FollowCommand follow, CollarCommand collar, MoodlesCommand moodles, RestraintCommand restraints, ToyControlCommand toyControl, CustomTriggerCommand customTriggers, TeleportCommand teleport, LeashOffNotifier leashOffNotifier, OwnerStatusEstimateTracker estimates)
    {
        this.config = config;
        this.messenger = messenger;
        this.title = title;
        this.outfit = outfit;
        this.gesture = gesture;
        this.follow = follow;
        this.collar = collar;
        this.moodles = moodles;
        this.restraints = restraints;
        this.toyControl = toyControl;
        this.customTriggers = customTriggers;
        this.teleport = teleport;
        this.leashOffNotifier = leashOffNotifier;
        this.estimates = estimates;

        messenger.FrameAccepted += OnFrame;
        Plugin.ChatGui.ChatMessage += OnChatMessage;
    }

    public void Dispose()
    {
        messenger.FrameAccepted -= OnFrame;
        Plugin.ChatGui.ChatMessage -= OnChatMessage;
    }

    private void OnChatMessage(Dalamud.Game.Chat.IHandleableChatMessage message)
    {
        if (Games is { } games && global::Oathbound.Plugin.Games.RollReader.TryRead(message, out var roll))
            games.OnRollLine(roll);
    }

    private void OnFrame(PairingState pairing, PeerMessagePlaintext message, long seq)
    {
        var text = message.Text.Trim();
        if (message.Kind == PeerMessagePlaintext.NoticeKind)
        {
            if (!(TryHandleCatalogRequestMessage(text, pairing)
                || TryHandleCatalogPermissionDeniedMessage(text, pairing)
                || TryHandleLeashOffNoticeMessage(text, pairing)
                || TryHandleStruggleNoticeMessage(text, pairing)
                || TryHandleSafewordNoticeMessage(text, pairing)
                || TryHandleGrantLeaveMessage(text, pairing)
                || TryHandlePresenceMessage(text, pairing)
                || TryHandleReceiptMessage(text, pairing)
                || TryHandleDecisionMessage(text, pairing)
                || TryHandleGameMessage(text, pairing)))
                Plugin.Log.Information("A notice from a paired peer wasn't recognized; their version may be newer.");
            return;
        }

        // Only a Sub-side pairing takes commands.
        if (pairing.Direction != PairingDirection.SubSide)
            return;
        var asksReceipt = message.AsksReceipt;
        if (text.Length == 0)
        {
            if (asksReceipt)
                Receipts?.Add(pairing, seq, RefusalCode.Unsupported);
            return;
        }

        var who = pairing.PeerName ?? "你的主人";
        if (message.Character is not { } sender || !pairing.IsConfirmedCharacter(sender.Name, sender.World))
        {
            var from = message.Character is { } c ? $"{c.Name}@{c.World}" : "一个角色";
            Plugin.Log.Information($"Command ignored: sent from {from}, which isn't a confirmed character of that Owner.");
            OathboundChat.Print(Sentence($"{who} 的命令未生效：命令来自 {from}，你尚未确认这是对方的角色"));
            if (asksReceipt)
                Receipts?.Add(pairing, seq, RefusalCode.Unconfirmed);
            return;
        }
        who = sender.Name;

        LocalTestResult outcome;
        try
        {
            outcome = ResolveFromPairing(text, pairing);
            Plugin.Log.Information($"Command dispatch: {outcome.Message}");
        }
        catch (Exception ex)
        {
            Plugin.Log.Error(ex, $"Failed to apply \"{text}\" from a paired Owner.");
            outcome = LocalTestResult.Fail(ex.Message, $"发送了「{text}」，但在你这边执行失败", RefusalCode.Failed);
        }

        if (asksReceipt)
            Receipts?.Add(pairing, seq, outcome.Success ? null : outcome.ReceiptCode);

        if (outcome.Success)
            CommandApplied?.Invoke();

        OathboundChat.Print(Sentence(outcome.Feedback is { } feedback
            ? $"{who} {feedback}"
            : outcome.Success ? $"{who}: {outcome.Message}" : $"{who} 的命令未生效：{outcome.Message}"));
    }

    /// Only from the Sub of an Owner-side pairing; OwnerReceiptTracker checks each seq against what it sent.
    private bool TryHandleReceiptMessage(string text, PairingState from)
    {
        if (!text.StartsWith(CommandComposer.ReceiptNoticeKeyword + " ", StringComparison.OrdinalIgnoreCase))
            return false;
        if (from is { IsPaired: true, Direction: PairingDirection.OwnerSide } ownerPairing)
            OwnerReceipts?.OnReceipt(ownerPairing, text[CommandComposer.ReceiptNoticeKeyword.Length..]);
        else
            Plugin.Log.Warning("Receipt ignored: it came on a pairing where this install isn't the Owner.");
        return true;
    }

    /// The Sub's rulebook or oath decision; only from the Sub of an Owner-side pairing.
    private bool TryHandleDecisionMessage(string text, PairingState from)
    {
        if (!text.StartsWith(CommandComposer.DecisionNoticeKeyword + " ", StringComparison.OrdinalIgnoreCase))
            return false;
        if (from is { IsPaired: true, Direction: PairingDirection.OwnerSide } ownerPairing)
            DecisionReceived?.Invoke(ownerPairing, text[CommandComposer.DecisionNoticeKeyword.Length..].Trim());
        else
            Plugin.Log.Warning("Decision notice ignored: it came on a pairing where this install isn't the Owner.");
        return true;
    }

    /// Ends with exactly one sentence mark.
    private static string Sentence(string text)
    {
        var trimmed = text.TrimEnd();
        return trimmed.EndsWith('.') || trimmed.EndsWith('!') || trimmed.EndsWith('?') ? trimmed : trimmed + ".";
    }

    /// Only an Owner from before mailbox receipts sends this; the request id is never fetched, the mailbox answers it.
    private bool TryHandleCatalogRequestMessage(string text, PairingState from)
    {
        if (!text.StartsWith(CommandComposer.CatalogRequestKeyword + " ", StringComparison.OrdinalIgnoreCase))
            return false;
        if (from.Direction == PairingDirection.SubSide)
            CatalogRequestReceived?.Invoke(from);
        return true;
    }

    /// Recognized so it isn't reported as unknown; this version never sends a catalog request to be denied.
    private static bool TryHandleCatalogPermissionDeniedMessage(string text, PairingState from) =>
        text.StartsWith(CatalogPermissionDeniedKeyword, StringComparison.OrdinalIgnoreCase);

    /// Either side of a pairing; GamesService checks it against the invite or session.
    private bool TryHandleGameMessage(string text, PairingState from)
    {
        if (Games is not { } games || !text.StartsWith(global::Oathbound.Plugin.Games.GamesService.Keyword + " ", StringComparison.OrdinalIgnoreCase))
            return false;
        return games.HandleFrame(from, text);
    }

    /// The Owner's "Grant leave" press, from the Owner of this Sub-side pairing.
    private bool TryHandleGrantLeaveMessage(string text, PairingState from)
    {
        if (!text.Equals(CommandComposer.GrantLeaveKeyword, StringComparison.OrdinalIgnoreCase))
            return false;
        if (from.Direction == PairingDirection.SubSide)
            GrantLeaveReceived?.Invoke(from);
        return true;
    }

    /// A presence rule's Owner-written message, from this Owner's Sub; shown as an Oathbound line.
    private bool TryHandlePresenceMessage(string text, PairingState from)
    {
        if (!text.StartsWith(CommandComposer.PresenceMessageKeyword + " ", StringComparison.OrdinalIgnoreCase))
            return false;
        var said = text[CommandComposer.PresenceMessageKeyword.Length..].Trim();
        if (said.Length > 0 && from.Direction == PairingDirection.OwnerSide)
            OathboundChat.Print($"{from.PeerName}: {said}");
        return true;
    }

    /// Only from the Sub of an Owner-side pairing.
    private bool TryHandleStruggleNoticeMessage(string text, PairingState from)
    {
        if (!text.StartsWith(CommandComposer.StruggleNoticeKeyword + " ", StringComparison.OrdinalIgnoreCase))
            return false;
        var (word, restraint) = SplitFirstToken(text[CommandComposer.StruggleNoticeKeyword.Length..].Trim());
        var usedKey = word.Equals(CommandComposer.StruggleKeyWord, StringComparison.OrdinalIgnoreCase);
        if (!usedKey && !word.Equals(CommandComposer.StruggleFreeWord, StringComparison.OrdinalIgnoreCase))
            return true;
        if (restraint.Length == 0 || from is not { IsPaired: true, Direction: PairingDirection.OwnerSide } ownerPairing)
            return true;
        estimates.MarkUnrestrained(ownerPairing.Id, restraint);
        var what = restraint;
        Plugin.NotificationManager.AddNotification(new Dalamud.Interface.ImGuiNotification.Notification
        {
            Title = usedKey ? "已使用钥匙" : "已挣脱",
            Content = usedKey ? $"{ownerPairing.PeerName} 使用钥匙解开了 {what}。" : $"{ownerPairing.PeerName} 挣脱了 {what}。",
            Type = Dalamud.Interface.ImGuiNotification.NotificationType.Warning,
        });
        return true;
    }

    /// `collarsafeword panic <at>`, only from the Sub of an Owner-side pairing.
    private bool TryHandleSafewordNoticeMessage(string text, PairingState from)
    {
        if (!text.StartsWith(CommandComposer.SafewordNoticeKeyword + " ", StringComparison.OrdinalIgnoreCase))
            return false;
        var (moodWord, rest) = SplitFirstToken(text[CommandComposer.SafewordNoticeKeyword.Length..].Trim());
        if (!CommandComposer.IsSafewordWord(moodWord) || !long.TryParse(SplitFirstToken(rest).First, out var at) || at <= 0)
            return true;
        if (from is not { IsPaired: true, Direction: PairingDirection.OwnerSide } ownerPairing)
            return true;
        SafewordAlerts?.Accept(ownerPairing, at);
        return true;
    }

    /// Runs a rulebook consequence through the same dispatch as a command from `pairing`, so every permission check
    /// applies. Re-checks the allowlist here too, so nothing outside it can run even from a tampered config.
    public LocalTestResult RunRulebookCommand(string commandText, PairingState pairing)
    {
        if (Rulebook.ConsequenceValidator.Check(commandText) is { } refused)
            return LocalTestResult.Fail(refused);
        try
        {
            return ResolveFromPairing(commandText.Trim(), pairing);
        }
        catch (Exception ex)
        {
            Plugin.Log.Error(ex, "A rulebook consequence threw.");
            return LocalTestResult.Fail($"出现异常：{ex.Message}");
        }
    }

    /// An outfit applied while this runs counts as that pairing's Owner's, which a Keep it on oath holds the Sub to,
    /// and a restraint lock it sets is theirs, so a struggle escape is reported to them.
    private LocalTestResult ResolveFromPairing(string commandText, PairingState sourcePairing)
    {
        outfit.CommandSourcePairingId = sourcePairing.Id;
        restraints.PendingLockPairingId = sourcePairing.Id;
        try
        {
            return Resolve(commandText, sourcePairing);
        }
        finally
        {
            outfit.CommandSourcePairingId = null;
            restraints.PendingLockPairingId = null;
            restraints.PendingStruggle = default;
        }
    }

    /// Only from the Sub of an Owner-side pairing. The Owner is told only if their estimate still showed the Sub leashed.
    private bool TryHandleLeashOffNoticeMessage(string text, PairingState from)
    {
        if (!text.StartsWith(LeashOffNoticeKeyword + " ", StringComparison.OrdinalIgnoreCase))
            return false;

        var (word, rest) = SplitFirstToken(text[LeashOffNoticeKeyword.Length..].Trim());
        var on = word.Equals(CommandComposer.LeashOnWord, StringComparison.OrdinalIgnoreCase);
        var paused = word.Equals(CommandComposer.LeashPausedWord, StringComparison.OrdinalIgnoreCase);
        var teleportFailed = word.Equals(CommandComposer.TeleportFailedWord, StringComparison.OrdinalIgnoreCase);
        if (!on && !paused && !teleportFailed && !word.Equals(CommandComposer.LeashOffWord, StringComparison.OrdinalIgnoreCase))
            return true;
        if (from is not { IsPaired: true, Direction: PairingDirection.OwnerSide } ownerPairing)
            return true;

        if (paused || teleportFailed)
        {
            // Neither changes the estimate: a paused leash is still on.
            var code = TeleportRefusalExtensions.FromNoticeWord(SplitFirstToken(rest).First);
            Plugin.NotificationManager.AddNotification(new Dalamud.Interface.ImGuiNotification.Notification
            {
                Title = paused ? "牵引已暂停" : "传送未执行",
                Content = paused
                    ? $"{ownerPairing.PeerName} 的牵引已暂停：{code.ToOwnerText()}"
                    : $"无法将 {ownerPairing.PeerName} 带到你身边：{code.ToOwnerText()}",
                Type = Dalamud.Interface.ImGuiNotification.NotificationType.Info,
            });
            return true;
        }

        if (on)
        {
            estimates.MarkLeashed(ownerPairing.Id);
            Plugin.NotificationManager.AddNotification(new Dalamud.Interface.ImGuiNotification.Notification
            {
                Title = "Leashed",
                Content = $"你的在线状态规则已将 {ownerPairing.PeerName} 牵引到你身边。",
                Type = Dalamud.Interface.ImGuiNotification.NotificationType.Info,
            });
            return true;
        }

        var reason = LeashEndExtensions.FromNoticeWord(SplitFirstToken(rest).First);
        if (!estimates.MarkUnleashed(ownerPairing.Id))
            return true;
        Plugin.NotificationManager.AddNotification(new Dalamud.Interface.ImGuiNotification.Notification
        {
            Title = "牵引已解除",
            Content = $"{ownerPairing.PeerName} 的牵引已解除：{reason.ToOwnerText()}",
            Type = Dalamud.Interface.ImGuiNotification.NotificationType.Info,
        });
        return true;
    }

    private static bool TryParseRole(string token, out PluginRole role)
    {
        switch (token.ToLowerInvariant())
        {
            case "sub":
                role = PluginRole.Sub;
                return true;
            case "owner":
                role = PluginRole.Owner;
                return true;
            default:
                role = default;
                return false;
        }
    }

    /// Reserved category words go to the override grammar, anything else to the Sub's aliases.
    private LocalTestResult Resolve(string commandText, PairingState? sourcePairing)
    {
        var (firstToken, rest) = SplitFirstToken(commandText);
        var permissions = config.Permissions;

        switch (firstToken.ToLowerInvariant())
        {
            // `lockfor:` comes off first; a malformed one is left in place, so the verb isn't recognized.
            case "title":
                return permissions.Title
                    ? HandleForceTitle(LockTimerOption.StripSeconds(rest, out var titleSeconds), LockExpiry(titleSeconds), sourcePairing)
                    : LocalTestResult.Fail("未启用称号权限。", "尝试更改你的称号，但称号权限已关闭", code: RefusalCode.Permission);
            case "outfit":
                return permissions.Outfit
                    ? HandleForceOutfit(MoodleOption.Strip(LockTimerOption.StripSeconds(rest, out var outfitSeconds), out var outfitMoodle), outfitMoodle, LockExpiry(outfitSeconds), outfitSeconds is not null)
                    : LocalTestResult.Fail("未启用套装权限。", "尝试更换你的套装，但套装权限已关闭", code: RefusalCode.Permission);
            case "gesture":
                return permissions.Gesture && config.TosAcknowledged ? HandleForceGesture(rest, sourcePairing) : LocalTestResult.Fail("未启用动画权限或未确认自动化风险。", "尝试让你播放动画，但未启用动画权限或未确认自动化风险", code: RefusalCode.Permission);
            case "collar":
                return permissions.Collar ? HandleForceCollar(rest, sourcePairing) : LocalTestResult.Fail("未启用项圈权限。", "尝试使用你的项圈，但项圈权限已关闭", code: RefusalCode.Permission);
            case "moodle":
                return permissions.Moodles
                    ? HandleForceMoodle(LockTimerOption.StripSeconds(rest, out var moodleSeconds), moodleSeconds, sourcePairing)
                    : LocalTestResult.Fail("未启用 Moodles 权限。", "尝试更改你的状态，但 Moodles 权限已关闭", code: RefusalCode.Permission);
            case "restraint":
                // `lockfor:` comes off first, then the trailing `moodle:`. Unlock only ever removes, and the Sub's own
                // reactions can put restraints on without this permission, so it skips both checks.
                return permissions.Restraints && config.TosAcknowledged || IsRestraintUnlock(rest)
                    ? HandleForceRestraint(MoodleOption.Strip(LockTimerOption.Strip(rest, out var restraintLock), out var restraintMoodle), restraintMoodle, restraintLock)
                    : LocalTestResult.Fail("未启用束缚权限或未确认自动化风险。", "尝试束缚你，但未启用束缚权限或未确认自动化风险", code: RefusalCode.Permission);
            case "toy":
                return permissions.ToyControl && config.ToyControlAcknowledged ? HandleForceToy(rest) : LocalTestResult.Fail("未启用玩具控制权限或未单独确认风险。", "尝试控制玩具，但未启用权限或未确认风险", code: RefusalCode.Permission);
            case "customtrigger":
                // No outer gate: each bundled action checks its own permission.
                return HandleForceCustomTrigger(LockTimerOption.Strip(rest, out var customTriggerLock), customTriggerLock, sourcePairing);
            case ControlWords.Leash when SplitFirstToken(rest) is { First: var leashWord } && leashWord.Equals(CommandComposer.LeashTravelWord, StringComparison.OrdinalIgnoreCase):
                // Bare `leash [options]` falls through to ResolveAlias.
                if (permissions.Follow)
                    return HandleLeashTravel(SplitFirstToken(rest).Remainder, sourcePairing);
                if (follow.LeashedPairingId != sourcePairing?.Id)
                    NotifyNotLeashed(sourcePairing);
                else if (sourcePairing is not null)
                    follow.ReportTravelRefused(sourcePairing.Id, TeleportRefusal.Permission);
                return LocalTestResult.Fail("未启用跟随权限。", "尝试牵引你，但跟随权限已关闭", code: RefusalCode.Permission);
            case "teleport":
                // No outer gate: TeleportCommand owns every guard, each with its own reportable reason.
                return HandleForceTeleport(rest, sourcePairing);
            case "cage":
                // CageService owns the permission check, so `cage open` from the holding Owner always works.
                return Cage is { } cage ? cage.Handle(rest, sourcePairing) : NotUnderstood("笼子功能不可用。");
            case "revert":
                // No outer gate: each category below checks its own permission.
                return HandleForceRevert(rest);
            case Rulebook.ConsequenceValidator.DeckWord:
                return RulebookSink is { } deckSink ? deckSink.DeckDraw(rest, sourcePairing) : LocalTestResult.Fail("规则手册不可用。", "发送了规则手册命令，但规则手册不可用", code: RefusalCode.Other);
            case Rulebook.ConsequenceValidator.LedgerWord:
                return RulebookSink is { } ledgerSink ? ledgerSink.Ledger(rest, sourcePairing) : LocalTestResult.Fail("规则手册不可用。", "发送了规则手册命令，但规则手册不可用", code: RefusalCode.Other);
            case Rulebook.ConsequenceValidator.LadderWord:
                return RulebookSink is { } ladderSink ? ladderSink.Ladder(rest, sourcePairing) : LocalTestResult.Fail("规则手册不可用。", "发送了规则手册命令，但规则手册不可用", code: RefusalCode.Other);
        }

        return ResolveAlias(commandText, sourcePairing);
    }

    /// Reverts everything the Owner can command, per the Sub's permissions. Never touches the collar or any pairing.
    private LocalTestResult HandleForceRevert(string rest)
    {
        if (!rest.Equals("all", StringComparison.OrdinalIgnoreCase))
            return NotUnderstood($"无法识别 revert 子命令「{rest}」，应为 all。");

        var permissions = config.Permissions;
        var done = new List<string>();
        var failed = new List<string>();
        void Step(string name, bool allowed, Action action)
        {
            if (!allowed) return;
            try
            {
                action();
                done.Add(name);
            }
            catch (Exception ex)
            {
                Plugin.Log.Warning(ex, $"revert all: {name} step failed - continuing.");
                failed.Add(name);
            }
        }

        // Restraints first: releasing their slots can hand a slot back to the outfit, which the next step clears.
        Step("束缚", permissions.Restraints, () => restraints.ForceUnlock());
        // The outfit before the strips: a strip on top gets the outfit's earlier piece, so one write puts it back.
        Step("套装", permissions.Outfit, () =>
        {
            outfit.RevertToBase();
            outfit.ReleaseStrips();
        });
        Step("称号", permissions.Title, title.ForceClear);
        Step("牵引", permissions.Follow, () => follow.Release(LeashEnd.OwnerRevertAll));
        Step("动画", permissions.Gesture, gesture.ResetActiveTemporary);
        Step("玩具", permissions.ToyControl, () => toyControl.ForceStop());
        Step("传送", permissions.Teleport && teleport.IsInProgress, () => teleport.Stop("主人发送了全部还原命令"));
        // Last, so the releases above have already dropped their own holds.
        Step("状态", permissions.Moodles, () =>
        {
            moodles.EndAllLocks();
            moodles.Ledger.ClearAllExceptCollar();
        });
        // A later "revert custom triggers" must not undo something applied after this.
        customTriggers.ForgetEffects();

        if (done.Count == 0 && failed.Count == 0)
            return LocalTestResult.Fail("未还原任何内容，所有相关权限均已关闭。", "尝试全部还原，但你未开启任何相关权限", code: RefusalCode.Permission);
        var summary = $"已还原 {string.Join(", ", done)}（项圈和配对不受影响）。";
        return failed.Count == 0
            ? LocalTestResult.Ok(summary, $"还原了你的{string.Join(", ", done)}（项圈保留）")
            : LocalTestResult.Fail($"{summary} 失败：{string.Join(", ", failed)}。", $"还原了你的{string.Join(", ", done)}，但 {string.Join(", ", failed)} 失败", code: RefusalCode.Failed);
    }

    /// Clamped like a restraint timer, counted from now.
    private static DateTime? LockExpiry(int? seconds) =>
        RestraintLock.FromSeconds(seconds).Duration is { } duration ? DateTime.UtcNow + duration : null;

    private LocalTestResult HandleForceTitle(string rest, DateTime? expiresAtUtc, PairingState? sourcePairing)
    {
        if (rest.Equals("clear", StringComparison.OrdinalIgnoreCase))
        {
            title.ForceClear();
            return LocalTestResult.Ok("已清除称号。", "清除了你的称号");
        }

        const string createPrefix = "create ";
        if (rest.StartsWith(createPrefix, StringComparison.OrdinalIgnoreCase))
        {
            var text = StripQuotes(rest[createPrefix.Length..].Trim());
            if (text.Length > 0)
            {
                title.ForceApply(text, expiresAtUtc, sourcePairing?.Id);
                return LocalTestResult.Ok($"已应用称号「{text}」{Until(expiresAtUtc)}。", $"将你的称号设为「{text}」{Until(expiresAtUtc)}");
            }
            return NotUnderstood("title create 未指定文本。");
        }

        const string stylePrefix = "style ";
        if (rest.StartsWith(stylePrefix, StringComparison.OrdinalIgnoreCase))
        {
            if (TitleCommand.TryParseStyleCommand(rest[stylePrefix.Length..], out var text, out var isPrefix, out var color, out var glow))
            {
                title.ForceApply(text, isPrefix, color, glow, expiresAtUtc, sourcePairing?.Id);
                return LocalTestResult.Ok($"已应用带样式的称号「{text}」{Until(expiresAtUtc)}。", $"将你的称号设为「{text}」{Until(expiresAtUtc)}");
            }
            return NotUnderstood("\"title style\" 格式错误，应为 \"style \\\"<text>\\\" prefix:<0|1> color:<r>,<g>,<b> [glow:<r>,<g>,<b>]\".");
        }

        return NotUnderstood($"无法识别 \"title\" 子命令 \"{rest}\"，应为 \"create <text>\", \"style \\\"<text>\\\" prefix:<0|1> color:<r>,<g>,<b>\", 或 \"clear\".");
    }

    private static string Until(DateTime? expiresAtUtc) =>
        expiresAtUtc is { } end ? $"，锁定 {RestraintLock.Format(end - DateTime.UtcNow)}" : "";

    private LocalTestResult HandleForceOutfit(string rest, string? moodleOverride, DateTime? expiresAtUtc, bool hadLockTimer)
    {
        var words = rest.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (words.Length > 0 && (words[0].Equals("strip", StringComparison.OrdinalIgnoreCase) || words[0].Equals("dress", StringComparison.OrdinalIgnoreCase)))
            return HandleOutfitStripOrDress(words, moodleOverride is not null || hadLockTimer);

        if (rest.Equals("unlock", StringComparison.OrdinalIgnoreCase))
        {
            return outfit.ForceUnlock()
                ? LocalTestResult.Ok("已解锁套装并移除附加状态。", "解锁了你的套装")
                : LocalTestResult.Fail("套装未锁定且没有附加状态，无需解锁。", "尝试解锁套装，但没有锁定的内容", code: RefusalCode.Other);
        }

        // `outfit wear <name>`: like `lock`, but nothing gets locked.
        const string wearPrefix = "wear ";
        if (rest.StartsWith(wearPrefix, StringComparison.OrdinalIgnoreCase))
        {
            var name = StripQuotes(rest[wearPrefix.Length..].Trim());
            if (name.Length == 0)
                return NotUnderstood("outfit wear 未指定设计名称。");
            var (worn, wearReason) = outfit.ForceApply(name, moodleOverride, lockOutfit: false, expiresAtUtc);
            return worn
                ? LocalTestResult.Ok($"已应用套装「{name}」（{(expiresAtUtc is null ? "未锁定" : Until(expiresAtUtc).TrimStart('，', ' '))}）。" + (wearReason is null ? "" : $" {wearReason}"), $"为你换上 {name}{Until(expiresAtUtc)}")
                : LocalTestResult.Fail($"未应用套装「{name}」：{wearReason}", $"尝试为你换上 {name}：{wearReason}", code: FailedOr(DependencyId.Glamourer));
        }

        const string lockPrefix = "lock ";
        if (rest.StartsWith(lockPrefix, StringComparison.OrdinalIgnoreCase))
        {
            var name = StripQuotes(rest[lockPrefix.Length..].Trim());
            if (name.Length > 0)
            {
                var (success, reason) = outfit.ForceApply(name, moodleOverride, expiresAtUtc: expiresAtUtc);
                return success
                    ? LocalTestResult.Ok($"已应用并锁定套装「{name}」{Until(expiresAtUtc)}。" + (reason is null ? "" : $" {reason}"), $"锁定了你的套装：{name}{Until(expiresAtUtc)}")
                    : LocalTestResult.Fail($"未应用套装「{name}」：{reason}", $"尝试锁定你的套装 {name}：{reason}", code: FailedOr(DependencyId.Glamourer));
            }
            return NotUnderstood("outfit lock 未指定设计名称。");
        }

        return NotUnderstood($"无法识别 \"outfit\" 子命令 \"{rest}\"，应为 \"lock <design name>\", \"wear <design name>\", \"strip <slot>\", \"dress <slot|all>\" 或 \"unlock\".");
    }

    /// `strip <slot>` / `dress <slot|all>`; there is deliberately no `strip all`.
    private LocalTestResult HandleOutfitStripOrDress(string[] words, bool hadOptions)
    {
        var verb = words[0].ToLowerInvariant();
        if (hadOptions || words.Length != 2)
            return NotUnderstood($"「outfit {verb}」只接受一个装备部位，不接受其他选项。");

        if (verb == "dress")
        {
            ApiEquipSlot? target = null;
            if (!words[1].Equals("all", StringComparison.OrdinalIgnoreCase))
            {
                if (!GearSlots.TryParseWireWord(words[1], out var parsed))
                    return NotUnderstood($"outfit dress 无法识别装备部位「{words[1]}」。");
                target = parsed;
            }
            var what = target is { } one ? $"你的{GearSlots.SlotName(one)}" : "你";
            return outfit.Dress(target)
                ? LocalTestResult.Ok($"已穿回{(target is { } d ? GearSlots.SlotName(d) : "所有已脱下的装备")}。", $"为{what}重新穿上装备")
                : LocalTestResult.Fail("对应部位未脱下装备，无需穿回。", $"尝试为{what}穿回装备，但没有脱下的装备", code: RefusalCode.Other);
        }

        if (!GearSlots.TryParseWireWord(words[1], out var slot))
            return NotUnderstood($"outfit strip 无法识别装备部位「{words[1]}」。");
        var name = GearSlots.SlotName(slot);
        var (result, detail) = outfit.Strip(slot);
        return result switch
        {
            StripResult.Stripped => LocalTestResult.Ok($"已脱下{name}装备。", $"脱下了你的{name}装备"),
            StripResult.AlreadyStripped => LocalTestResult.Fail($"{name}装备已脱下，无需重复操作。", $"尝试脱下你的{name}装备，但该部位已经脱下", code: RefusalCode.Other),
            StripResult.AlreadyEmpty => LocalTestResult.Fail($"{name}未穿戴装备，无需脱下。", $"尝试脱下你的{name}装备，但该部位为空", code: RefusalCode.Other),
            StripResult.HeldBy => LocalTestResult.Fail($"无法脱下{name}装备，该部位已被 {detail} 锁定。", $"尝试脱下你的{name}装备，但该部位被{SlotHolderLabel(detail)}占用", code: RefusalCode.Other),
            StripResult.Unavailable => LocalTestResult.Fail($"无法脱下{name}装备，Glamourer 不可用。", $"尝试脱下你的{name}装备，但 Glamourer 不可用", code: FailedOr(DependencyId.Glamourer)),
            _ => LocalTestResult.Fail($"脱下{name}装备失败：{detail}", $"尝试脱下你的{name}装备，但执行失败", code: RefusalCode.Failed),
        };
    }

    private static string SlotHolderLabel(string? owner) => owner switch
    {
        CollarCommand.Owner => "collar",
        Oathbound.Plugin.Games.StripService.PenaltyOwner => "游戏惩罚",
        RestraintCommand.SlotLockOwner => "restraint",
        _ => "lock",
    };

    private LocalTestResult HandleForceGesture(string rest, PairingState? sourcePairing)
    {
        var name = LockTimerOption.StripSeconds(rest, out var holdSeconds).Trim();
        if (name.Length == 0)
            return NotUnderstood("gesture 未指定动作名称。");
        // Reserved, so no animation called "stop" can be sent by name.
        if (name.Equals(CommandComposer.StopGestureWord, StringComparison.OrdinalIgnoreCase))
            return gesture.Stop() ? LocalTestResult.Ok("已停止动画。", "停止了你的动画") : LocalTestResult.Ok("没有正在播放的动画。", "尝试停止你的动画，但当前没有播放动画");

        var result = gesture.ForceApplyDetailed(name, sourcePairing?.Id, holdSeconds);
        var held = holdSeconds is { } s ? $"，保持 {RestraintLock.Format(TimeSpan.FromSeconds(Math.Clamp(s, GestureCommand.MinHoldSeconds, GestureCommand.MaxHoldSeconds)))}" : "";
        return result.Status switch
        {
            GestureCommand.ApplyStatus.Success => LocalTestResult.Ok($"动作「{result.DisplayName ?? name}」已加入播放队列{held}。", $"让你播放 {result.DisplayName ?? name}{held}"),
            GestureCommand.ApplyStatus.Missing => LocalTestResult.Fail($"服从者的当前动画目录中缺少动作「{name}」或动作已失效。请重新导入并编辑主人的快捷命令。", $"尝试让你播放 {name}，但你的动画列表中没有该动画", code: RefusalCode.Failed),
            GestureCommand.ApplyStatus.Ambiguous => LocalTestResult.Fail($"动作「{name}」匹配多个动画，请进一步指定。", $"尝试让你播放 {name}，但匹配到多个动画", code: RefusalCode.Failed),
            GestureCommand.ApplyStatus.Malformed => NotUnderstood($"动作选择器「{name}」格式错误。"),
            GestureCommand.ApplyStatus.CollectionUnavailable => LocalTestResult.Fail("服从者的当前 Penumbra 合集不可用，动作执行失败。", $"尝试让你播放 {name}，但你的 Penumbra 合集不可用", code: RefusalCode.Unavailable),
            GestureCommand.ApplyStatus.TemporarySettingsFailed => LocalTestResult.Fail($"应用临时 Penumbra 设置时动作「{result.DisplayName ?? name}」失败（{result.PenumbraError?.ToString() ?? "未知"}）。", $"尝试让你播放 {result.DisplayName ?? name}，但 Penumbra 无法应用{PenumbraRefusalReason(result.PenumbraError)}", code: FailedOr(DependencyId.Penumbra)),
            GestureCommand.ApplyStatus.RedrawFailed => LocalTestResult.Fail($"动作「{result.DisplayName ?? name}」重绘失败，已还原临时设置。", $"尝试让你播放 {result.DisplayName ?? name}，但重绘失败", code: FailedOr(DependencyId.Penumbra)),
            _ => LocalTestResult.Fail($"动作「{name}」执行失败。", $"尝试让你播放 {name}，但播放失败", code: FailedOr(DependencyId.Penumbra)),
        };
    }

    private LocalTestResult HandleForceCollar(string rest, PairingState? sourcePairing)
    {
        if (sourcePairing is null)
            return LocalTestResult.Fail("找不到此命令对应的配对。", code: RefusalCode.Other);

        if (rest.Equals("unlock", StringComparison.OrdinalIgnoreCase))
        {
            return collar.ForceUnlock(sourcePairing.Id)
                ? LocalTestResult.Ok("项圈已解锁。", "解锁了你的项圈")
                : LocalTestResult.Fail("项圈解锁失败，此配对未锁定任何项圈。", "尝试解锁你的项圈，但该项圈并非由对方锁定", code: RefusalCode.Other);
        }

        var (verb, presetId) = SplitFirstToken(rest);
        if (verb.Equals("lock", StringComparison.OrdinalIgnoreCase))
        {
            presetId = presetId.Trim();
            // Always supersedes whichever pairing owned the collar before.
            var result = collar.ForceApply(sourcePairing.Id, presetId.Length == 0 ? null : presetId);
            var name = collar.CurrentPreset?.Name ?? "collar";
            return result switch
            {
                CollarApplyResult.Applied => LocalTestResult.Ok($"已戴上并锁定项圈「{name}」。", $"为你锁上了 {name}"),
                CollarApplyResult.NotAllowed => LocalTestResult.Fail("已拒绝佩戴项圈，项圈不存在或此主人无权使用。", "尝试为你戴上未获授权的项圈", code: RefusalCode.Unknown),
                CollarApplyResult.NoCollar => LocalTestResult.Fail("佩戴失败，未为该主人设置项圈。", "尝试锁上你的项圈，但你尚未为对方设置项圈", code: RefusalCode.Other),
                _ => LocalTestResult.Fail("佩戴失败，无法锁定项圈的装备栏。", "尝试锁上你的项圈，但佩戴失败", code: RefusalCode.Failed),
            };
        }

        return NotUnderstood($"无法识别 collar 子命令「{rest}」，应为 lock 或 unlock。");
    }

    /// `lockSeconds` set locks the moodle for that long; a custom one is only locked when it has a timer.
    private LocalTestResult HandleForceMoodle(string rest, int? lockSeconds, PairingState? sourcePairing)
    {
        var expiresAtUtc = LockExpiry(lockSeconds);
        var (verb, payload) = SplitFirstToken(rest);
        if (verb.Equals(CustomMoodle.CustomWord, StringComparison.OrdinalIgnoreCase))
        {
            if (!moodles.CustomAllowed)
                return LocalTestResult.Fail("未启用「允许主人自定义状态效果」。", "尝试应用自定义状态，但你未允许主人自定义状态效果", code: RefusalCode.Permission);
            if (!CustomMoodle.TryDecode(payload, out var custom))
                return NotUnderstood("自定义状态格式错误或超出限制。");
            // Moodles matches the applier against friends/party as Name@World.
            var applier = sourcePairing is { PeerName: { } name, PeerWorld: { } world } ? $"{name}@{world}" : "Owner";
            var applied = moodles.ApplyCustom(custom, applier, locked: lockSeconds is not null, expiresAtUtc, sourcePairing?.Id);
            return applied.Success ? applied : applied with { Code = FailedOr(DependencyId.Moodles) };
        }
        // `remove <id>` takes off a custom moodle; `remove "<name>"` (below) one from the Sub's library or a locked one.
        if (lockSeconds is null && verb.Equals(CustomMoodle.RemoveWord, StringComparison.OrdinalIgnoreCase) && CustomMoodle.TryDecodeId(payload, out _))
        {
            if (!moodles.CustomAllowed)
                return LocalTestResult.Fail("未启用「允许主人自定义状态效果」。", "尝试移除自定义状态，但你未允许主人自定义状态效果", code: RefusalCode.Permission);
            return CustomMoodle.TryDecodeId(payload, out var id) && moodles.RemoveCustom(id)
                ? LocalTestResult.Ok("已移除自定义状态。", "移除了对方编写的状态")
                : LocalTestResult.Fail("无法移除自定义状态。", "尝试移除自定义状态，但移除失败", code: FailedOr(DependencyId.Moodles));
        }

        if (rest.Equals("clear", StringComparison.OrdinalIgnoreCase))
        {
            return moodles.ForceClear()
                ? LocalTestResult.Ok("已清除状态效果。", "清除了你的状态效果")
                : LocalTestResult.Fail("清除失败，Moodles 可能不可用。", "尝试清除你的状态，但 Moodles 可能不可用", code: FailedOr(DependencyId.Moodles));
        }

        const string applyPrefix = "apply ";
        if (rest.StartsWith(applyPrefix, StringComparison.OrdinalIgnoreCase))
        {
            var name = rest[applyPrefix.Length..].Trim();
            if (name.Length > 0)
            {
                return moodles.ForceApply(name, expiresAtUtc, sourcePairing?.Id)
                    ? LocalTestResult.Ok($"已应用状态「{name}」{Until(expiresAtUtc)}。", $"为你添加了状态 {StripQuotes(name)}{Until(expiresAtUtc)}")
                    : LocalTestResult.Fail($"未找到名为「{name}」的 Moodles 状态，或应用失败。", $"尝试为你添加状态 {StripQuotes(name)}，但状态不存在或应用失败", code: FailedOr(DependencyId.Moodles));
            }
            return NotUnderstood("moodle apply 未指定状态名称。");
        }

        const string removePrefix = "remove ";
        if (lockSeconds is null && rest.StartsWith(removePrefix, StringComparison.OrdinalIgnoreCase))
        {
            var name = rest[removePrefix.Length..].Trim();
            return moodles.Remove(name)
                ? LocalTestResult.Ok($"已移除状态 {name}。", $"移除了你的状态 {StripQuotes(name)}")
                : LocalTestResult.Fail($"未找到名为 {name} 的锁定状态或 Moodles 状态。", $"尝试移除你的状态 {StripQuotes(name)}，但你没有该状态", code: FailedOr(DependencyId.Moodles));
        }

        return NotUnderstood($"无法识别 \"moodle\" 子命令 \"{rest}\"，应为 \"apply <status name>\", \"remove <status name>\" 或 \"clear\".");
    }

    /// A refused apply never uses the redraw request, so it's cleared here rather than left for the next apply.
    /// Checked on the text HandleForceRestraint sees, so the bypass can never reach one of its apply forms.
    private static bool IsRestraintUnlock(string rest)
    {
        var stripped = MoodleOption.Strip(LockTimerOption.Strip(rest, out _), out _);
        return stripped.Equals("unlock", StringComparison.OrdinalIgnoreCase)
            || stripped.StartsWith("unlock ", StringComparison.OrdinalIgnoreCase);
    }

    private LocalTestResult HandleForceRestraint(string rest, string? moodleOverride, RestraintLock restraintLock)
    {
        restraints.PendingRedraw = RestraintCommand.HasRedrawToken(rest);
        try { return HandleForceRestraintCore(rest, moodleOverride, restraintLock); }
        finally { restraints.PendingRedraw = false; }
    }

    private LocalTestResult HandleForceRestraintCore(string rest, string? moodleOverride, RestraintLock restraintLock)
    {
        restraints.PendingStruggle = RestraintStruggle.FromCommand(rest);
        if (rest.Equals("unlock", StringComparison.OrdinalIgnoreCase))
        {
            return restraints.ForceUnlock()
                ? LocalTestResult.Ok("已解锁束缚。", "解锁了你的束缚")
                : LocalTestResult.Fail("解锁失败，没有强制锁定的束缚。", "尝试解锁你的束缚，但没有锁定的束缚", code: RefusalCode.Other);
        }

        const string unlockPrefix = "unlock ";
        if (rest.StartsWith(unlockPrefix, StringComparison.OrdinalIgnoreCase))
        {
            // Unlock carries no lock options; refusing them keeps a malformed command from unlocking.
            if (restraintLock.IsTimed || restraintLock.Key is not null)
                return NotUnderstood("restraint unlock 不接受锁定选项。");
            return restraints.UnlockByReference(rest[unlockPrefix.Length..], restraints.PendingLockPairingId);
        }

        const string timerPrefix = "timer ";
        if (rest.StartsWith(timerPrefix, StringComparison.OrdinalIgnoreCase))
        {
            // No lock option on this form; refusing one keeps a timed command from being misread.
            if (restraintLock.IsTimed)
                return NotUnderstood("restraint timer 不接受 lockfor: 选项。");
            return RestraintCommand.TryParseTimerAdjust(rest[timerPrefix.Length..], out var delta)
                ? restraints.AdjustTimedLock(delta)
                : NotUnderstood("restraint timer 需要 +<seconds> 或 -<seconds>，范围为 60 至 604800 秒。");
        }

        const string lockPrefix = "lock ";
        if (rest.StartsWith(lockPrefix, StringComparison.OrdinalIgnoreCase))
        {
            var remainder = rest[lockPrefix.Length..];
            if (RestraintCommand.TryParseLockCommand(remainder, out var name, out var rules) && name.Length > 0)
            {
                var applied = rules is { Count: > 0 } ? restraints.ForceApply(name, rules, moodleOverride, restraintLock) : restraints.ForceApply(name, moodleOverride, restraintLock);
                return applied
                    ? LocalTestResult.Ok($"已应用束缚设备「{name}」。", $"为你锁上了 {name}")
                    : LocalTestResult.Fail($"未找到名为「{name}」的束缚设备，或应用失败。", $"尝试为你锁上 {name}，但设备不存在或应用失败", code: RestraintCode());
            }
            return NotUnderstood("restraint lock 未指定设备名称。");
        }

        const string catalogPrefix = "catalog ";
        if (rest.StartsWith(catalogPrefix, StringComparison.OrdinalIgnoreCase))
        {
            if (!RestraintCommand.TryParseCatalogCommand(rest[catalogPrefix.Length..], out var id, out var label, out var itemId, out var rules))
                return NotUnderstood("目录束缚命令格式错误。");
            return restraints.ForceApplyCatalog(id, itemId, rules, moodleOverride, restraintLock, label)
                ? LocalTestResult.Ok("已应用共享束缚。", $"为你锁上了 {label}")
                : LocalTestResult.Fail(restraints.LastFailureReason ?? "无法应用共享束缚。", $"尝试为你锁上 {label}：{restraints.LastFailureReason ?? "无法应用"}", code: RestraintCode());
        }

        const string wearPrefix = "wear ";
        if (rest.StartsWith(wearPrefix, StringComparison.OrdinalIgnoreCase))
        {
            var remainder = rest[wearPrefix.Length..];
            if (RestraintCommand.TryParseWearCommand(remainder, out var slot, out var itemId, out var label, out var rules))
            {
                return restraints.ForceApplyAdHoc(slot, itemId, label, rules, moodleOverride, restraintLock)
                    ? LocalTestResult.Ok($"已应用临时束缚设备「{label}」。", $"为你锁上了 {label}")
                    : LocalTestResult.Fail($"无法应用临时束缚设备「{label}」。", $"尝试为你锁上 {label}，但执行失败", code: RestraintCode());
            }
            return NotUnderstood("\"restraint wear\" 格式错误，应为 \"wear <slot> <itemId> \\\"<label>\\\" rules:...\".");
        }

        return NotUnderstood($"无法识别 \"restraint\" 子命令 \"{rest}\"，应为 \"catalog <id> \\\"<label>\\\" rules:...\", \"disable <id>\", \"wear <slot> <itemId> \\\"<label>\\\" rules:...\", \"timer +|-<seconds>\", 或 \"unlock\"（应用命令前可加 lockfor:<seconds>）.");
    }

    private LocalTestResult HandleForceToy(string rest)
    {
        if (rest.Equals("stop", StringComparison.OrdinalIgnoreCase))
        {
            return toyControl.ForceStop()
                ? LocalTestResult.Ok("玩具已停止。", "停止了你的玩具")
                : LocalTestResult.Fail("玩具停止失败。", "尝试停止你的玩具，但执行失败", code: FailedOr(DependencyId.Intiface));
        }

        const string patternPrefix = "pattern:";
        if (rest.StartsWith(patternPrefix, StringComparison.OrdinalIgnoreCase))
        {
            var name = rest[patternPrefix.Length..].Trim();
            return toyControl.ForceApplyPattern(name)
                ? LocalTestResult.Ok($"已启动玩具模式「{name}」。", $"为你的玩具启动了 {name} 模式")
                : LocalTestResult.Fail($"无法识别玩具模式「{name}」，或未连接玩具。", $"尝试启动 {name} 模式，但未找到模式或未连接玩具", code: FailedOr(DependencyId.Intiface));
        }

        const string vibratePrefix = "vibrate ";
        if (rest.StartsWith(vibratePrefix, StringComparison.OrdinalIgnoreCase))
        {
            if (ToyControlCommand.TryParseVibrateCommand(rest[vibratePrefix.Length..], out var intensity, out var duration))
            {
                return toyControl.ForceApplyVibrate(intensity, duration)
                    ? LocalTestResult.Ok($"玩具正在以 {intensity}% 强度振动。", $"将玩具振动强度设为 {intensity}%")
                    : LocalTestResult.Fail("振动失败，未连接玩具。", "尝试让玩具振动，但未连接玩具", code: FailedOr(DependencyId.Intiface));
            }
            return NotUnderstood("\"toy vibrate\" 格式错误，应为 \"intensity:<0-100> [duration:<seconds>|duration:permanent]\".");
        }

        const string sequencePrefix = "sequence ";
        if (rest.StartsWith(sequencePrefix, StringComparison.OrdinalIgnoreCase))
        {
            if (ToyControlCommand.TryParseCustomSequenceCommand(rest[sequencePrefix.Length..], out var steps, out var loop))
            {
                return toyControl.ForceApplyCustomSequence(steps, loop)
                    ? LocalTestResult.Ok($"玩具正在播放 {steps.Count} 步自定义序列。", $"为你的玩具启动了 {steps.Count} 步模式")
                    : LocalTestResult.Fail("序列播放失败，未连接玩具。", "尝试播放玩具模式，但未连接玩具", code: FailedOr(DependencyId.Intiface));
            }
            return NotUnderstood("\"toy sequence\" 格式错误，应为 \"steps:<intensity>=<ms>,... [loop:true]\".");
        }

        return NotUnderstood($"无法识别 \"toy\" 子命令 \"{rest}\"，应为 \"vibrate intensity:<0-100> [duration:<seconds>|duration:permanent]\", \"pattern:<weak|medium|strong|pulse|a custom pattern name>\", \"sequence steps:<intensity>=<ms>,... [loop:true]\", 或 \"stop\".");
    }

    private LocalTestResult HandleForceCustomTrigger(string rest, RestraintLock restraintLock, PairingState? sourcePairing)
    {
        // An older Sub rejects this sub-verb, so it fails closed.
        if (rest.Trim().Equals("revert", StringComparison.OrdinalIgnoreCase))
            return customTriggers.RevertEffects();

        const string castPrefix = "cast ";
        if (rest.StartsWith(castPrefix, StringComparison.OrdinalIgnoreCase))
        {
            var remainder = rest[castPrefix.Length..];
            if (CustomTriggerCommand.TryParseCastCommand(remainder, out var label, out var actions))
            {
                var result = customTriggers.Apply(actions, restraintLock, sourcePairing?.Id);
                return result.Success
                    ? LocalTestResult.Ok($"自定义触发器「{label}」：{result.Message}", $"对你执行了「{label}」：{result.Message}")
                    : LocalTestResult.Fail($"自定义触发器「{label}」：{result.Message}", $"尝试对你执行「{label}」：{result.Message}", code: RefusalCode.Other);
            }
            return NotUnderstood("\"customtrigger cast\" 格式错误，应为 \"cast \\\"<label>\\\" title=...;outfit=...;gesture=...;moodle=...;restraint=...;chat=<rest of line>\"（如有 chat，必须放在最后）.");
        }

        return NotUnderstood($"无法识别 \"customtrigger\" 子命令 \"{rest}\"，应为 \"[lockfor:<seconds>] cast \\\"<label>\\\" ...\".");
    }

    private LocalTestResult HandleForceTeleport(string rest, PairingState? sourcePairing)
    {
        if (!TeleportTarget.TryParse(rest, out var destination))
            return NotUnderstood($"无法识别 \"teleport\" 参数 \"{rest}\"，应为 \"world:\\\"<name>\\\" terr:<id> inst:<n> ward:<n> sub:<0|1> pos:<x>,<y>,<z>\"（主人可能使用了旧版 Oathbound）.");

        var (success, reason, code) = teleport.Apply(destination, sourcePairing, JourneyOrigin.Owner);
        if (!success && sourcePairing is { IsPaired: true, Direction: PairingDirection.SubSide })
            leashOffNotifier.NotifyTeleportRefused(sourcePairing, code);
        return success
            ? LocalTestResult.Ok($"正在前往「{destination.World}」的主人身边。", $"正在把你带到 {destination.World} 的主人身边")
            : LocalTestResult.Fail(reason ?? "传送失败。", $"尝试将你带到身边：{reason ?? "传送失败"}", code: code.ToRefusalCode());
    }

    /// Only acts while leashed to the sender; Teleport's guards apply and a refusal pauses the leash.
    private LocalTestResult HandleLeashTravel(string payload, PairingState? sourcePairing)
    {
        if (!TeleportTarget.TryParse(payload, out var destination))
            return NotUnderstood($"无法识别 leash travel 参数「{payload}」。");

        var wasLeashedToSender = sourcePairing is not null && follow.LeashedPairingId == sourcePairing.Id;
        var (success, reason) = follow.TravelTo(destination, sourcePairing);
        // The sender's client still thinks this Sub is leashed to them. A leash that did belong to them already sent its own notice.
        if (!success && !wasLeashedToSender)
            NotifyNotLeashed(sourcePairing);
        return success
            ? LocalTestResult.Ok($"牵引移动：正在跟随主人前往「{destination.World}」。", $"正牵引你前往 {destination.World}")
            : LocalTestResult.Fail(reason ?? "牵引移动失败。", $"尝试牵引你移动：{reason ?? "执行失败"}", code: RefusalCode.Other);
    }

    private void NotifyLeashRefused(PairingState? sourcePairing)
    {
        if (sourcePairing is { IsPaired: true, Direction: PairingDirection.SubSide })
            leashOffNotifier.NotifyRefused(sourcePairing);
    }

    private void NotifyNotLeashed(PairingState? sourcePairing)
    {
        if (sourcePairing is { IsPaired: true, Direction: PairingDirection.SubSide })
            leashOffNotifier.NotifyNotLeashed(sourcePairing);
    }

    private static (string First, string Remainder) SplitFirstToken(string text)
    {
        var trimmed = text.Trim();
        var spaceIndex = trimmed.IndexOf(' ');
        return spaceIndex < 0 ? (trimmed, "") : (trimmed[..spaceIndex], trimmed[(spaceIndex + 1)..].Trim());
    }

    private static string StripQuotes(string text) => text.Trim('"', '\'');

    /// A command the Sub's version can't read: malformed, or newer than this build.
    private static LocalTestResult NotUnderstood(string message) =>
        LocalTestResult.Fail(message, "发送了你的 Oathbound 版本无法识别的命令", RefusalCode.Unsupported);

    /// A failed apply whose plugin doesn't answer is reported as unavailable rather than failed.
    private RefusalCode FailedOr(DependencyId needs) => DependencyReady(needs) ? RefusalCode.Failed : RefusalCode.Unavailable;

    /// Follows "Penumbra couldn't apply it"; the Sub's own text only, the Owner's refusal stays generic.
    private static string PenumbraRefusalReason(Penumbra.Api.Enums.PenumbraApiEc? error) => error switch
    {
        Penumbra.Api.Enums.PenumbraApiEc.OptionMissing or Penumbra.Api.Enums.PenumbraApiEc.OptionGroupMissing
            => " · 上次扫描后模组已更改，请重新扫描动画",
        Penumbra.Api.Enums.PenumbraApiEc.TemporarySettingDisallowed => " · 其他插件正在控制此模组的设置",
        Penumbra.Api.Enums.PenumbraApiEc.ModMissing => " · 此模组已卸载",
        _ => "",
    };

    private RefusalCode RestraintCode() =>
        restraints.LastFailureCode != RefusalCode.Failed ? restraints.LastFailureCode
        : DependencyReady(DependencyId.Glamourer) && DependencyReady(DependencyId.Penumbra) ? RefusalCode.Failed : RefusalCode.Unavailable;

    private static LocalTestResult WithFeedback(LocalTestResult result, string done, string tried) =>
        result with { Feedback = $"{(result.Success ? done : tried)} - {result.Message}" };

    private LocalTestResult ResolveAlias(string alias, PairingState? sourcePairing)
    {
        var aliases = config.Aliases;
        var permissions = config.Permissions;

        // Fixed words every client understands, checked before the Sub's aliases so none can shadow them.
        if (Matches(alias, ControlWords.ClearTitle))
        {
            if (!permissions.Title)
                return LocalTestResult.Fail("未启用称号权限。", "尝试更改你的称号，但称号权限已关闭", code: RefusalCode.Permission);
            title.Clear();
            return LocalTestResult.Ok($"「{alias}」匹配到清除称号命令。", "清除了你的称号");
        }

        if (Matches(alias, ControlWords.Unlock))
        {
            if (!permissions.Outfit)
                return LocalTestResult.Fail("未启用套装权限。", "尝试更换你的套装，但套装权限已关闭", code: RefusalCode.Permission);
            outfit.Unlock();
            return LocalTestResult.Ok($"「{alias}」匹配到解锁套装命令。", "解锁了你的套装");
        }

        // `leash [style:..] [duty:pause] [length:N] [moodle:"..."]`: stripped from the end, moodle first.
        var leashRest = LeashLookOption.Strip(DutyPauseOption.Strip(LengthOption.Strip(MoodleOption.Strip(alias, out var leashMoodle), out var leashLength), out var leashDutyPause), out var leashLook);
        if (Matches(leashRest, ControlWords.Leash))
        {
            // A refused leash is reported back so the Owner's client doesn't show one that never engaged.
            if (!permissions.Follow)
            {
                NotifyLeashRefused(sourcePairing);
                return LocalTestResult.Fail("未启用跟随权限。", "尝试牵引你，但跟随权限已关闭", code: RefusalCode.Permission);
            }
            if (follow.Engage(sourcePairing, leashLength ?? LengthOption.DefaultYalms, leashMoodle, leashDutyPause, leashLook))
                return LocalTestResult.Ok($"「{alias}」匹配到牵引命令（{follow.EffectiveLength:0} 码）。", $"为你系上牵引绳（{follow.EffectiveLength:0} 码）");
            NotifyLeashRefused(sourcePairing);
            return LocalTestResult.Fail("牵引失败，移动锁定不可用或没有可跟随的主人。", "尝试牵引你，但未能系上牵引绳", code: RefusalCode.Failed);
        }

        if (Matches(alias, ControlWords.Unleash))
        {
            if (!permissions.Follow)
                return LocalTestResult.Fail("未启用跟随权限。", "尝试解除牵引，但跟随权限已关闭", code: RefusalCode.Permission);
            // An unleash from a different Owner still releases the leash; the holding Owner is told.
            follow.Release(sourcePairing is not null && follow.LeashedPairingId == sourcePairing.Id ? LeashEnd.OwnerUnleash : LeashEnd.Other);
            return LocalTestResult.Ok($"「{alias}」匹配到解除牵引命令。", "解除了你的牵引");
        }

        if (Matches(alias, ControlWords.ClearMoodle))
        {
            if (!permissions.Moodles)
                return LocalTestResult.Fail("未启用 Moodles 权限。", "尝试更改你的状态，但 Moodles 权限已关闭", code: RefusalCode.Permission);
            return moodles.Clear()
                ? LocalTestResult.Ok($"「{alias}」匹配到清除状态命令。", "清除了你的状态效果")
                : LocalTestResult.Fail($"「{alias}」匹配到清除状态命令，但 Moodles 可能不可用。", "尝试清除你的状态，但 Moodles 可能不可用", code: FailedOr(DependencyId.Moodles));
        }

        var titleAlias = aliases.Titles.FirstOrDefault(a => Matches(alias, a.Alias));
        if (titleAlias is not null)
        {
            if (!permissions.Title)
                return LocalTestResult.Fail("未启用称号权限。", "尝试更改你的称号，但称号权限已关闭", code: RefusalCode.Permission);
            title.Apply(titleAlias);
            return LocalTestResult.Ok($"别名「{alias}」匹配到称号。", $"更改了你的称号（「{alias}」）");
        }

        var outfitAlias = aliases.Outfits.FirstOrDefault(a => Matches(alias, a.Alias));
        if (outfitAlias is not null)
        {
            if (!permissions.Outfit)
                return LocalTestResult.Fail("未启用套装权限。", "尝试更换你的套装，但套装权限已关闭", code: RefusalCode.Permission);
            var (outfitApplied, outfitReason) = outfit.Apply(outfitAlias);
            return outfitApplied
                ? LocalTestResult.Ok($"别名「{alias}」匹配到套装。" + (outfitReason is null ? "" : $" {outfitReason}"), $"更换了你的套装（「{alias}」）")
                : LocalTestResult.Fail($"别名「{alias}」匹配到套装，但未应用：{outfitReason}", $"尝试更换你的套装（「{alias}」）：{outfitReason}", code: FailedOr(DependencyId.Glamourer));
        }

        var gestureAlias = aliases.Gestures.FirstOrDefault(a => Matches(alias, a.Alias));
        if (gestureAlias is not null)
        {
            if (!(permissions.Gesture && config.TosAcknowledged))
                return LocalTestResult.Fail("未启用动画权限或未确认自动化风险。", "尝试让你播放动画，但未启用动画权限或未确认自动化风险", code: RefusalCode.Permission);
            return gesture.Apply(gestureAlias, sourcePairing?.Id)
                ? LocalTestResult.Ok($"别名「{alias}」匹配到动作。", $"让你播放「{alias}」")
                : LocalTestResult.Fail($"别名「{alias}」匹配到动作，但播放失败。", $"尝试让你播放「{alias}」，但播放失败", code: FailedOr(DependencyId.Penumbra));
        }

        if (restraints.MatchesWord(alias))
        {
            if (!(permissions.Restraints && config.TosAcknowledged))
                return LocalTestResult.Fail("未启用束缚权限或未确认自动化风险。", "尝试束缚你，但未启用束缚权限或未确认自动化风险", code: RefusalCode.Permission);
            return restraints.ToggleByWord(alias)
                ? LocalTestResult.Ok($"「{alias}」匹配到束缚，已切换。", $"切换了你的束缚「{alias}」")
                : LocalTestResult.Fail($"「{alias}」匹配到束缚，但未切换：{restraints.LastFailureReason ?? "应用失败"}。", $"尝试切换你的束缚「{alias}」：{restraints.LastFailureReason ?? "应用失败"}", code: RestraintCode());
        }

        var moodleAlias = aliases.Moodles.FirstOrDefault(a => Matches(alias, a.Alias));
        if (moodleAlias is not null)
        {
            if (!permissions.Moodles)
                return LocalTestResult.Fail("未启用 Moodles 权限。", "尝试更改你的状态，但 Moodles 权限已关闭", code: RefusalCode.Permission);
            return moodles.Apply(moodleAlias)
                ? LocalTestResult.Ok($"别名「{alias}」匹配到 Moodles 状态。", $"为你添加了状态「{alias}」")
                : LocalTestResult.Fail($"别名「{alias}」匹配到 Moodles 状态，但应用失败。", $"尝试为你添加状态「{alias}」，但应用失败", code: FailedOr(DependencyId.Moodles));
        }

        // No permission gate: each bundled action checks its own.
        var customTrigger = aliases.CustomTriggers.FirstOrDefault(t => Matches(alias, t.Alias));
        if (customTrigger is not null)
            return WithFeedback(customTriggers.Apply(customTrigger.Actions, sourcePairingId: sourcePairing?.Id), $"对你使用了「{alias}」", $"尝试对你使用「{alias}」");

        return new LocalTestResult(false, $"「{alias}」未匹配任何别名或保留命令。", $"发送了「{alias}」，但它不在你的别名或命令中", Unmatched: true);
    }

    private static bool Matches(string received, string configured) =>
        !string.IsNullOrWhiteSpace(configured) && string.Equals(received, configured.Trim(), StringComparison.OrdinalIgnoreCase);
}
