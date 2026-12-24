using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Threading;
using Dalamud.Game.ClientState.Objects.SubKinds;
using Dalamud.Interface.ImGuiNotification;
using Oathbound.Plugin.Commands;
using Oathbound.Plugin.Config;
using Oathbound.Plugin.Relay;

namespace Oathbound.Plugin.Rulebook;

/// Runs accepted rulebooks on the Sub's own client and drives the Owner's publish/report side. Everything that
/// fires goes through the ConsequenceQueue and then the normal command dispatch, so every permission still applies.
/// Framework thread only, except where noted.
public sealed partial class RulebookService : IRulebookCommandSink, IDisposable
{
    public static readonly TimeSpan OfferLifetime = TimeSpan.FromDays(7);
    private const int MaxActivity = 100;
    private static readonly TimeSpan ArriveAfter = TimeSpan.FromSeconds(0.5);
    private static readonly TimeSpan DepartAfter = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan PresenceTickInterval = TimeSpan.FromMilliseconds(250);
    /// Leaving needs this much past the range, so standing on the edge doesn't flip arrive/leave back and forth.
    private const float DepartMarginFraction = 0.25f;
    private const float MinDepartMarginYalms = 1f;
    private static readonly TimeSpan ReportInterval = TimeSpan.FromSeconds(RelayProtocolConstants.RulebookReportMinUploadIntervalSeconds + 5);

    private readonly PluginConfig config;
    private readonly RulebookMailboxService mailbox;
    private readonly ChatCommandListener listener;
    private readonly CommandComposer composer;
    private readonly PeerMessenger messenger;
    private readonly RulebookGameEvents events;
    private readonly Safety.EmoteWatcher emotes;
    private readonly Commands.GestureCommand gesture;
    private readonly Commands.FollowCommand follow;
    private readonly Commands.OutfitCommand outfit;
    private readonly Ipc.GlamourerIpc glamourer;
    private readonly Safety.SlotLockManager slotLocks;
    /// The oath the Sub is performing; its own emote isn't counted on top, and it counts only once the hold completes.
    private (Guid PairingId, string OathId)? performing;
    private readonly Func<CancellationToken> backgroundToken;
    public ConsequenceQueue Queue { get; }

    private readonly Dictionary<(Guid, string), PresenceState> presence = new();
    private readonly HashSet<Guid> reportsInFlight = new();
    private readonly Dictionary<Guid, DateTime> reportRetryAfter = new();
    private readonly HashSet<Guid> wasRunning = new();
    /// AddressOwner: the last tell exchanged with each pairing's Owner, either direction. Not persisted, so the first
    /// tell after a reload or login always counts as starting a conversation.
    private readonly Dictionary<Guid, DateTime> lastOwnerTell = new();
    private DateTime nextSecondTick = DateTime.MinValue;
    private DateTime nextPresenceTick = DateTime.MinValue;

    private sealed class PresenceState
    {
        public bool Arrived;
        public DateTime? InRangeSince;
        public DateTime? OutOfRangeSince;
    }

    public RulebookService(PluginConfig config, RulebookMailboxService mailbox, ChatCommandListener listener, CommandComposer composer, PeerMessenger messenger, Safety.EmoteWatcher emotes,
        Commands.GestureCommand gesture, Commands.FollowCommand follow, Commands.OutfitCommand outfit, Ipc.GlamourerIpc glamourer, Safety.SlotLockManager slotLocks,
        Func<CancellationToken> backgroundToken)
    {
        this.config = config;
        this.gesture = gesture;
        this.follow = follow;
        this.outfit = outfit;
        this.glamourer = glamourer;
        this.slotLocks = slotLocks;
        this.mailbox = mailbox;
        this.listener = listener;
        this.composer = composer;
        this.messenger = messenger;
        this.backgroundToken = backgroundToken;
        this.emotes = emotes;
        events = new RulebookGameEvents();
        Queue = new ConsequenceQueue(RunCommand, OnCommandResult, RulebookGameEvents.ShouldHoldConsequences);

        // Accepting a version is the Sub's consent to every rule in it; switches from older builds no longer apply.
        foreach (var pairing in config.Pairings.Where(p => p.Rulebook.DisabledRuleIds.Count > 0))
            pairing.Rulebook.DisabledRuleIds.Clear();

        listener.RulebookSink = this;
        listener.GrantLeaveReceived += OnGrantLeave;
        listener.DecisionReceived += OnDecisionReceived;
        mailbox.RulebookReceived += OnRulebookReceived;
        mailbox.RulebookRejected += OnRulebookRejected;
        mailbox.ReportReceived += OnReportReceived;
        events.DutyStarted += OnDutyStarted;
        events.DutyWiped += OnDutyWiped;
        events.DutyCompleted += OnDutyCompleted;
        events.DutyAbandoned += OnDutyAbandoned;
        events.LocalDeath += OnLocalDeath;
        events.TerritoryEntered += OnTerritoryEntered;
        events.JobChanged += OnJobChanged;
        outfit.OwnerDesignApplied += OnOwnerDesignApplied;
        outfit.RevertedToBase += ForgetOwnerOutfits;
        Plugin.ChatGui.ChatMessage += OnChatMessage;
        Plugin.ClientState.Logout += OnLogout;
        GestureCommand.EmotePlayed += PluginOutput.RecordEmote;
    }

    public void Dispose()
    {
        listener.RulebookSink = null;
        listener.GrantLeaveReceived -= OnGrantLeave;
        listener.DecisionReceived -= OnDecisionReceived;
        mailbox.RulebookReceived -= OnRulebookReceived;
        mailbox.RulebookRejected -= OnRulebookRejected;
        mailbox.ReportReceived -= OnReportReceived;
        events.Dispose();
        outfit.OwnerDesignApplied -= OnOwnerDesignApplied;
        outfit.RevertedToBase -= ForgetOwnerOutfits;
        Plugin.ChatGui.ChatMessage -= OnChatMessage;
        Plugin.ClientState.Logout -= OnLogout;
        GestureCommand.EmotePlayed -= PluginOutput.RecordEmote;
    }

    // ---- Wiring ----

    public void OnPairStatus(PairingState pairing, PairEnvelope pair)
    {
        if (pair.RulebookMailbox is { } summary)
            Plugin.FireAndForget(mailbox.ApplyPairStatusAsync(pairing, summary, backgroundToken()));
    }

    public void CheckNow(PairingState pairing) => Plugin.FireAndForget(mailbox.CheckNowAsync(pairing, backgroundToken()));

    /// The Owner pressed Grant leave: every open "Ask before logging off" oath of that pairing lets the Sub go.
    private void OnGrantLeave(PairingState pairing)
    {
        if (!IsRunning(pairing))
            return;
        foreach (var (_, s, terms) in OpenOaths(pairing))
        {
            if (terms.Condition != OathCondition.AskBeforeLogoff)
                continue;
            s.LeaveGrantedUntilUnixSeconds = Now() + terms.LeaveWindowMinutes * 60L;
            var until = DateTimeOffset.FromUnixTimeSeconds(s.LeaveGrantedUntilUnixSeconds).ToLocalTime();
            Notify("已准许下线", $"{pairing.PeerName} 允许你在 {until:HH:mm} 前下线。", NotificationType.Success);
            config.Save();
        }
    }

    public void OnFrameworkUpdate()
    {
        if (!Plugin.ClientState.IsLoggedIn)
            return;
        events.OnFrameworkUpdate();
        // An animation this plugin played (an Owner's command, a reaction, a rulebook consequence) isn't a greeting.
        if (emotes.OwnThisTick is { } ownEmote && !PluginOutput.EmoteJustPlayed)
            OnOwnEmote(ownEmote.EmoteId, ownEmote.TargetObjectId);
        Queue.Pump();

        var now = DateTime.UtcNow;
        // Walking through a few yalms takes about a second, so presence can't wait for the once-a-second tick.
        if (now >= nextPresenceTick)
        {
            nextPresenceTick = now + PresenceTickInterval;
            foreach (var pairing in SubPairings())
                if (pairing.Rulebook.Accepted is not null && IsRunning(pairing))
                {
                    TickPresence(pairing, now);
                    TickSideOaths(pairing);
                }
        }

        if (now < nextSecondTick)
            return;
        nextSecondTick = now.AddSeconds(1);
        foreach (var pairing in SubPairings())
        {
            TrackRunningState(pairing);
            TickLadder(pairing);
            var state = pairing.Rulebook;
            if (state.Accepted is not null)
            {
                ExpireOffers(pairing);
                if (IsRunning(pairing))
                {
                    TickOaths(pairing);
                    TickKeepItOn(pairing);
                    TickTimeRules(pairing);
                }
            }
            // From the first version received, so the Owner also learns about a pending review, a decline,
            // the permission being off or a panic pause before anything was ever accepted.
            if (state.LastReceivedVersion > 0 || state.Accepted is not null)
                MaybeUploadReport(pairing, now);
        }
    }

    /// Panic: suspend, void open oaths, drop everything held. The ledger is left as is.
    public void OnPanic()
    {
        Queue.Clear();
        presence.Clear();
        ForgetOwnerOutfits();
        if (!config.RulebookSuspended)
        {
            config.RulebookSuspended = true;
            foreach (var pairing in SubPairings().Where(p => p.Rulebook.Accepted is not null))
            {
                VoidOpenOaths(pairing, "panic");
                Log(pairing, RulebookEventKind.Suspended, null, "紧急停止已暂停规则手册。");
            }
            config.SaveNow();
        }
    }

    public void Resume()
    {
        if (!config.RulebookSuspended)
            return;
        config.RulebookSuspended = false;
        foreach (var pairing in SubPairings().Where(p => p.Rulebook.Accepted is not null))
            Log(pairing, RulebookEventKind.Resumed, null, "已恢复规则手册。");
        config.SaveNow();
    }

    // ---- State helpers ----

    private IEnumerable<PairingState> SubPairings() =>
        config.Pairings.Where(p => p.IsPaired && p.Direction == PairingDirection.SubSide);

    public bool IsRunning(PairingState pairing) =>
        pairing is { IsPaired: true, Direction: PairingDirection.SubSide }
        && pairing.Rulebook.Accepted is not null
        && config.Permissions.Rulebook && config.RulebookAcknowledged && !config.RulebookSuspended;


    /// Turning the permission off voids open oaths and drops anything held, like panic minus the suspension.
    private void TrackRunningState(PairingState pairing)
    {
        var running = IsRunning(pairing);
        if (running)
        {
            wasRunning.Add(pairing.Id);
            return;
        }
        if (!wasRunning.Remove(pairing.Id))
            return;
        Queue.DropFor(pairing.Id);
        if (!config.Permissions.Rulebook)
            VoidOpenOaths(pairing, "规则手册权限已关闭");
    }

    private static long Now() => DateTimeOffset.UtcNow.ToUnixTimeSeconds();

    private void Log(PairingState pairing, RulebookEventKind kind, string? ruleId, string text)
    {
        var activity = pairing.Rulebook.Activity;
        activity.Add(new RulebookEvent { At = Now(), Kind = kind, RuleId = ruleId, Text = text });
        Logged?.Invoke(pairing, kind);
        if (activity.Count > MaxActivity)
            activity.RemoveRange(0, activity.Count - MaxActivity);
        config.Save();
    }

    private static void Notify(string title, string content, NotificationType type = NotificationType.Info) =>
        Plugin.NotificationManager.AddNotification(new Notification
        {
            Title = title,
            Content = content,
            Type = type,
            InitialDuration = TimeSpan.FromSeconds(8),
        });

    // ---- Consequences ----

    private (bool, string) RunCommand(Guid pairingId, string command)
    {
        if (config.FindPairingById(pairingId) is not { IsPaired: true } pairing)
            return (false, "配对已结束。");
        var result = listener.RunRulebookCommand(command, pairing);
        return (result.Success, result.Message);
    }

    private void OnCommandResult(Guid pairingId, ConsequenceQueue.Item item, string command, bool success, string message)
    {
        if (config.FindPairingById(pairingId) is not { IsPaired: true } pairing)
            return;
        if (success)
            Log(pairing, RulebookEventKind.ConsequenceRan, item.RuleId, $"{item.Label}: {ConsequenceText.Describe(command)}.");
        else
            Log(pairing, RulebookEventKind.ConsequenceSkipped, item.RuleId, $"{item.Label}：已跳过「{ConsequenceText.Describe(command)}」，{message}");
    }

    /// `cooldownKey` null for a drawn card, which its draw already paid for.
    /// `extra` runs alongside the commands when they're accepted (not cooling down): a presence rule's leash
    /// and message, which aren't commands any other rule may run.
    private void Fire(PairingState pairing, string ruleId, string label, IReadOnlyList<string> commands, string? cooldownKey, int cooldownSeconds, Action? extra = null)
    {
        if ((commands.Count == 0 && extra is null) || !IsRunning(pairing))
            return;
        var outcome = Queue.Enqueue(new ConsequenceQueue.Item(pairing.Id, ruleId, label, commands.ToList()), cooldownKey, cooldownSeconds);
        if (outcome is ConsequenceQueue.Outcome.Ran or ConsequenceQueue.Outcome.Held)
            extra?.Invoke();
        if (outcome == ConsequenceQueue.Outcome.CoolingDown)
            Log(pairing, RulebookEventKind.ConsequenceSkipped, ruleId, $"{label}：已跳过，冷却时间（{Math.Max(cooldownSeconds, RulebookLimits.MinCooldownSeconds)} 秒）尚未结束。");
    }

    // ---- Rulebook versions (Sub) ----

    private void OnRulebookReceived(PairingState pairing, RulebookDocument doc)
    {
        Log(pairing, RulebookEventKind.VersionReceived, null, $"已收到版本 {doc.Version}。");
        Notify("新规则手册", $"{pairing.PeerName} 发送了规则手册版本 {doc.Version}。请在规则手册中查看，接受前不会执行。");
    }

    /// Refused before it could be offered; the receipt tells the Owner why, so this isn't recorded as the Sub declining it.
    private void OnRulebookRejected(PairingState pairing, int version, string reason)
    {
        Log(pairing, RulebookEventKind.VersionDeclined, null, $"已自动拒绝版本 {version}：{reason}。");
        Notify("规则手册已被拒绝", $"已拒绝来自 {pairing.PeerName} 的规则手册版本 {version}：{reason}。", NotificationType.Warning);
    }

    public void AcceptPending(PairingState pairing)
    {
        var state = pairing.Rulebook;
        if (state.Pending is not { } doc)
            return;
        var previous = state.Accepted;
        if (doc.ResetCount > state.AppliedResetCount)
        {
            StartOver(pairing, doc.ResetCount);
            previous = null;
        }
        state.Accepted = doc;
        state.Pending = null;
        state.AcceptedUnixSeconds = Now();
        state.RemovedOnceCards.Clear();
        state.ThresholdsMet.RemoveWhere(id => doc.Thresholds.All(t => t.Id != id));
        ReconcileLadder(pairing, previous, doc);
        ReconcileOaths(pairing, previous, doc);
        Log(pairing, RulebookEventKind.VersionAccepted, null, $"已接受版本 {doc.Version}。");
        config.SaveNow();
        SendDecision(pairing, composer.ComposeRulebookDecision(true, doc.Version, null));
    }

    /// Clears everything the Sub's side built up, keeping only the relay plumbing (keys, sequences).
    private void StartOver(PairingState pairing, int resetCount)
    {
        var state = pairing.Rulebook;
        Queue.DropFor(pairing.Id);
        state.Accepted = null;
        state.LastDeclinedVersion = null;
        state.Oaths.Clear();
        state.LedgerScore = 0;
        state.ThresholdsMet.Clear();
        state.RemovedOnceCards.Clear();
        state.Activity.Clear();
        state.ShopLastBought.Clear();
        ResetLadder(pairing);
        state.AppliedResetCount = resetCount;
        Log(pairing, RulebookEventKind.VersionAccepted, null, $"{pairing.PeerName} 已重置规则手册，誓约、积分和历史记录已清空。");
    }

    /// `reason` is the Sub's optional note for the Owner; it goes only into the decision notice and the activity log.
    public void DeclinePending(PairingState pairing, string? reason = null)
    {
        var state = pairing.Rulebook;
        if (state.Pending is not { } doc)
            return;
        state.Pending = null;
        state.LastDeclinedVersion = doc.Version;
        var clean = CommandComposer.CleanDecisionReason(reason);
        Log(pairing, RulebookEventKind.VersionDeclined, null, clean is null ? $"已拒绝版本 {doc.Version}。" : $"已拒绝版本 {doc.Version}：{clean}");
        config.SaveNow();
        SendDecision(pairing, composer.ComposeRulebookDecision(false, doc.Version, clean));
    }

    /// Only the Sub's own click sends one; no retry, since the next report carries the same decision.
    private void SendDecision(PairingState pairing, string text)
    {
        if (pairing is { IsPaired: true, Direction: PairingDirection.SubSide })
            messenger.SendNotice(pairing, text);
    }

    /// Owner: the Sub's version or oath decision, ahead of the next report.
    private void OnDecisionReceived(PairingState pairing, string body)
    {
        var parts = body.Split(' ', 4, StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length < 3)
            return;
        var accepted = parts[1].Equals(CommandComposer.DecisionAcceptedWord, StringComparison.OrdinalIgnoreCase);
        if (!accepted && !parts[1].Equals(CommandComposer.DecisionDeclinedWord, StringComparison.OrdinalIgnoreCase))
            return;
        var who = pairing.PeerName ?? "你的服从者";
        var state = pairing.Rulebook;

        if (parts[0].Equals(CommandComposer.DecisionRulebookWord, StringComparison.OrdinalIgnoreCase))
        {
            if (!int.TryParse(parts[2], out var version) || version <= 0 || version > state.PublishedVersion)
                return;
            var reason = accepted || parts.Length < 4 ? null : CommandComposer.CleanDecisionReason(parts[3]);
            state.LastDecision = new RulebookDecisionNotice { Version = version, Accepted = accepted, Reason = reason, At = Now() };
            config.Save();
            var line = accepted ? $"{who} 已接受规则手册 v{version}。" : reason is null ? $"{who} 已拒绝规则手册 v{version}。" : $"{who} 已拒绝规则手册 v{version}：{reason}";
            OathboundChat.Print(line);
            Notify(accepted ? "已接受规则手册" : "已拒绝规则手册", line, accepted ? NotificationType.Success : NotificationType.Warning);
            return;
        }

        if (parts[0].Equals(CommandComposer.DecisionOathWord, StringComparison.OrdinalIgnoreCase))
        {
            var oathId = parts[2];
            if (oathId.Length > 64)
                return;
            var name = (state.PublishedDocument?.Oaths.FirstOrDefault(o => o.Id == oathId) ?? state.Draft.Oaths.FirstOrDefault(o => o.Id == oathId))?.Name;
            if (state.OathDecisions.Count >= 64 && !state.OathDecisions.ContainsKey(oathId))
                state.OathDecisions.Remove(state.OathDecisions.MinBy(kv => kv.Value.At).Key);
            state.OathDecisions[oathId] = new OathDecisionNotice { Accepted = accepted, At = Now() };
            config.Save();
            var what = string.IsNullOrWhiteSpace(name) ? "一项誓约" : $"誓约「{name}」";
            var line = $"{who} 已{(accepted ? "接受" : "拒绝")}{what}。";
            OathboundChat.Print(line);
            Notify(accepted ? "已接受誓约" : "已拒绝誓约", line, accepted ? NotificationType.Success : NotificationType.Info);
        }
    }

    // ---- Oaths ----

    /// New oaths are offered; changed or removed offers are withdrawn (a changed one is offered again). Accepting the
    /// version is the Sub's consent to its terms, so open oaths take the new terms and removed ones are voided.
    private void ReconcileOaths(PairingState pairing, RulebookDocument? previous, RulebookDocument doc)
    {
        var states = pairing.Rulebook.Oaths;
        var now = Now();
        OathState Offer(Oath oath) => new() { Status = OathStatus.Offered, OfferedUnixSeconds = now, ChangedUnixSeconds = now, OfferedTermsJson = RulebookJson.Serialize(oath) };

        foreach (var (id, s) in states.Where(kv => kv.Value.Status == OathStatus.Open && kv.Value.Terms is not null).ToList())
        {
            if (doc.Oaths.FirstOrDefault(o => o.Id == id) is not { } oath)
            {
                ResolveOath(pairing, id, s, OathStatus.Voided, "已由主人移除");
                continue;
            }
            var old = s.Terms!;
            if (RulebookJson.Serialize(old) == RulebookJson.Serialize(oath))
                continue;
            if (SameTermsIgnoringName(old, oath))
            {
                s.Terms = RulebookJson.Deserialize<Oath>(RulebookJson.Serialize(oath));
                s.OfferedTermsJson = RulebookJson.Serialize(oath);
                continue;
            }
            // Carried over without scoring again; the new terms run from today, so a shorter oath can't pay out before midnight.
            var carried = SameAction(old, oath) ? Math.Min(s.PeriodCount, RitualNeeded(oath)) : 0;
            StartOath(s, oath, now);
            s.PeriodCount = carried;
            // Logged as an acceptance: a new event kind would make an older Owner's report parse fail.
            Log(pairing, RulebookEventKind.OathAccepted, id, $"主人已更新誓约「{oath.Name}」：{OathText.Describe(oath)}。");
        }

        foreach (var (id, s) in states.Where(kv => kv.Value.Status == OathStatus.Offered && doc.Oaths.All(o => o.Id != kv.Key)).ToList())
        {
            s.Status = OathStatus.Withdrawn;
            s.ChangedUnixSeconds = now;
            Log(pairing, RulebookEventKind.OathWithdrawn, id, $"主人已撤回誓约「{previous?.Oaths.FirstOrDefault(o => o.Id == id)?.Name ?? "誓约"}」。");
        }

        foreach (var oath in doc.Oaths)
        {
            if (!states.TryGetValue(oath.Id, out var s))
            {
                states[oath.Id] = Offer(oath);
                continue;
            }
            // Open oaths were brought up to date above. Anything else is offered again once the Owner changes it.
            if (s.Status == OathStatus.Open)
                continue;
            var offered = s.OfferedTermsJson ?? (previous?.Oaths.FirstOrDefault(o => o.Id == oath.Id) is { } older ? RulebookJson.Serialize(older) : null);
            if (offered is null || Normalized(offered) == RulebookJson.Serialize(oath))
                continue;
            Log(pairing, RulebookEventKind.OathWithdrawn, oath.Id, s.Status == OathStatus.Offered
                ? $"主人已修改誓约「{oath.Name}」并重新发出邀请。"
                : $"誓约「{oath.Name}」已按新条款重新发出邀请。");
            states[oath.Id] = Offer(oath);
        }
    }

    /// Terms stored by an older build lack fields added since; read and written again they compare equal.
    private static string Normalized(string termsJson) =>
        RulebookJson.Deserialize<Oath>(termsJson) is { } terms ? RulebookJson.Serialize(terms) : termsJson;

    public void AcceptOath(PairingState pairing, string oathId)
    {
        var state = pairing.Rulebook;
        if (state.Accepted?.Oaths.FirstOrDefault(o => o.Id == oathId) is not { } terms ||
            !state.Oaths.TryGetValue(oathId, out var s) || s.Status != OathStatus.Offered)
            return;
        StartOath(s, terms, Now());
        Log(pairing, RulebookEventKind.OathAccepted, oathId, $"已接受誓约「{terms.Name}」：{OathText.Describe(terms)}。");
        config.SaveNow();
        SendOathDecision(pairing, true, oathId);
    }

    private void SendOathDecision(PairingState pairing, bool accepted, string oathId)
    {
        if (oathId.Length is > 0 and <= 64 && !oathId.Any(char.IsWhiteSpace))
            SendDecision(pairing, composer.ComposeOathDecision(accepted, oathId));
    }

    private void StartOath(OathState s, Oath terms, long now)
    {
        s.Status = OathStatus.Open;
        s.ChangedUnixSeconds = now;
        s.Terms = RulebookJson.Deserialize<Oath>(RulebookJson.Serialize(terms));
        s.OfferedTermsJson = RulebookJson.Serialize(terms);
        // A ritual's first repeat is the whole of today, however much of it is left.
        var ritual = OathConditions.IsRitual(terms.Condition);
        var today = RitualCalendar.StartOfLocalDay(now);
        s.ScopeEndsUnixSeconds = terms.Scope != OathScope.ForATime ? null
            : ritual ? RitualCalendar.ScopeEnd(today, terms.DurationMinutes)
            : now + terms.DurationMinutes * 60L;
        s.DutyEntered = false;
        s.DutyStartedUnixSeconds = null;
        s.CurfewArmed = !InCurfew(terms);
        s.PeriodStartUnixSeconds = ritual ? today : now;
        s.PeriodCount = 0;
        s.MissedPeriods = 0;
        s.LastMatchUnixSeconds = 0;
        s.StrikesUsed = 0;
        s.StopRenewing = false;
        s.GraceEndsUnixSeconds = null;
        s.LeaveGrantedUntilUnixSeconds = 0;
    }

    /// Equal apart from the name, so renaming a running oath doesn't restart it.
    public static bool SameTermsIgnoringName(Oath a, Oath b) => Unnamed(a) == Unnamed(b);

    private static string Unnamed(Oath oath)
    {
        var copy = RulebookJson.Deserialize<Oath>(RulebookJson.Serialize(oath))!;
        copy.Name = "";
        return RulebookJson.Serialize(copy);
    }

    /// Still asks for the same action, so what was done in the current period keeps counting after an edit.
    private static bool SameAction(Oath a, Oath b) =>
        a.Condition == b.Condition && a.EmoteId == b.EmoteId && a.AnimationId == b.AnimationId &&
        string.Equals(a.Phrase.Trim(), b.Phrase.Trim(), StringComparison.OrdinalIgnoreCase);

    public void DeclineOath(PairingState pairing, string oathId)
    {
        var state = pairing.Rulebook;
        if (!state.Oaths.TryGetValue(oathId, out var s) || s.Status != OathStatus.Offered)
            return;
        s.Status = OathStatus.Declined;
        s.ChangedUnixSeconds = Now();
        Log(pairing, RulebookEventKind.OathDeclined, oathId, $"已拒绝誓约「{OathName(pairing, oathId)}」。");
        config.SaveNow();
        SendOathDecision(pairing, false, oathId);
    }

    // ---- Attention badge (Sub) ----

    private static string OfferKey(string oathId, OathState s) => $"{oathId}:{s.OfferedUnixSeconds}";

    /// A version or oath offer waits on the Sub and they haven't opened the Rulebook module on it since it arrived.
    public bool NeedsAttention() => config.Pairings.Any(p => p is { IsPaired: true, Direction: PairingDirection.SubSide } && NeedsAttention(p));

    private static bool NeedsAttention(PairingState pairing)
    {
        var state = pairing.Rulebook;
        if (state.Pending is { } pending && state.SeenPendingVersion != pending.Version)
            return true;
        return state.Oaths.Any(kv => kv.Value.Status == OathStatus.Offered && !state.SeenOfferIds.Contains(OfferKey(kv.Key, kv.Value)));
    }

    /// The Sub's Rulebook module is showing this pairing; what it shows counts as seen.
    public void MarkSeen(PairingState pairing)
    {
        if (!NeedsAttention(pairing))
            return;
        var state = pairing.Rulebook;
        state.SeenPendingVersion = state.Pending?.Version ?? state.SeenPendingVersion;
        state.SeenOfferIds = state.Oaths.Where(kv => kv.Value.Status == OathStatus.Offered).Select(kv => OfferKey(kv.Key, kv.Value)).ToHashSet();
        config.Save();
    }

    private static string OathName(PairingState pairing, string oathId) =>
        (pairing.Rulebook.Oaths.TryGetValue(oathId, out var s) ? s.Terms?.Name : null)
        ?? pairing.Rulebook.Accepted?.Oaths.FirstOrDefault(o => o.Id == oathId)?.Name ?? "誓约";

    private void ExpireOffers(PairingState pairing)
    {
        var cutoff = Now() - (long)OfferLifetime.TotalSeconds;
        foreach (var (id, s) in pairing.Rulebook.Oaths.Where(kv => kv.Value.Status == OathStatus.Offered && kv.Value.OfferedUnixSeconds < cutoff).ToList())
        {
            s.Status = OathStatus.Expired;
            s.ChangedUnixSeconds = Now();
            Log(pairing, RulebookEventKind.OathExpired, id, $"誓约「{OathName(pairing, id)}」未获答复，已过期。");
        }
    }

    private IEnumerable<(string Id, OathState State, Oath Terms)> OpenOaths(PairingState pairing) =>
        pairing.Rulebook.Oaths
            .Where(kv => kv.Value.Status == OathStatus.Open && kv.Value.Terms is not null)
            .Select(kv => (kv.Key, kv.Value, kv.Value.Terms!))
            .ToList();

    /// A NextDuty oath only watches once its duty has started; a timed oath watches from acceptance.
    private static bool Watching(OathState s, Oath terms) => terms.Scope == OathScope.ForATime || s.DutyEntered;

    private void ResolveOath(PairingState pairing, string id, OathState s, OathStatus outcome, string why)
    {
        if (s.Status != OathStatus.Open || s.Terms is not { } terms)
            return;
        s.Status = outcome;
        s.ChangedUnixSeconds = Now();
        var name = string.IsNullOrWhiteSpace(terms.Name) ? "誓约" : terms.Name;
        switch (outcome)
        {
            case OathStatus.Kept:
                Log(pairing, RulebookEventKind.OathKept, id, $"已履行誓约「{name}」（{why}）。");
                Notify("履约成功", $"你履行了「{name}」。", NotificationType.Success);
                Fire(pairing, id, $"已履行誓约「{name}」", terms.Kept, null, 0);
                if (terms.KeptLedger != 0)
                    ChangeLedger(pairing, terms.KeptLedger, $"履行了「{name}」", notify: false);
                if (pairing.Rulebook.Accepted?.DrawOn.OathKept == true)
                    DrawForEvent(pairing, CardPile.Reward, $"已履行誓约「{name}」");
                break;
            case OathStatus.Broken:
                Log(pairing, RulebookEventKind.OathBroken, id, $"违反了誓约「{name}」（{why}）。");
                Notify("已违约", $"你违反了「{name}」：{why}。", NotificationType.Warning);
                Fire(pairing, id, $"已违反誓约「{name}」", terms.Broken, null, 0);
                if (terms.BrokenLedger != 0)
                    ChangeLedger(pairing, terms.BrokenLedger, $"违反了「{name}」", notify: false);
                if (pairing.Rulebook.Accepted?.DrawOn.OathBroken == true)
                    DrawForEvent(pairing, CardPile.Punishment, $"已违反誓约「{name}」");
                break;
            default:
                Log(pairing, RulebookEventKind.OathVoided, id, $"誓约「{name}」已作废（{why}）。");
                break;
        }
        if (outcome is OathStatus.Kept or OathStatus.Broken)
        {
            if (!OathConditions.IsRitual(terms.Condition) && terms.Recurrence != OathRecurrence.Once)
            {
                if (outcome == OathStatus.Kept)
                    CountStreak(pairing, id, s, terms);
                else
                    s.Streak = 0;
            }
            Recur(pairing, id, s);
        }
        config.SaveNow();
    }

    /// A violation is a strike while the oath has strikes left, and breaks it after that.
    private void Violate(PairingState pairing, string id, OathState s, Oath terms, string why)
    {
        if (s.StrikesUsed >= terms.Strikes)
        {
            ResolveOath(pairing, id, s, OathStatus.Broken, why);
            return;
        }
        s.StrikesUsed++;
        var name = string.IsNullOrWhiteSpace(terms.Name) ? "誓约" : terms.Name;
        var left = terms.Strikes - s.StrikesUsed;
        // A ritual-progress line: a new event kind would make an older Owner's report unreadable.
        Log(pairing, RulebookEventKind.RitualDone, id, $"「{name}」：第 {s.StrikesUsed} / {terms.Strikes} 次警告（{why}）。");
        if (terms.LedgerPerStrike != 0)
            ChangeLedger(pairing, terms.LedgerPerStrike, $"「{name}」收到警告", notify: false);
        Notify("警告", left == 0 ? $"「{name}」：{why}。再次失误即违约。" : $"「{name}」：{why}。还剩 {left} 次警告。", NotificationType.Warning);
        config.Save();
    }

    /// Repeats done in full (rituals) or runs kept (other recurring oaths); pays at every multiple of the streak.
    private void CountStreak(PairingState pairing, string id, OathState s, Oath terms)
    {
        s.Streak++;
        if (terms.StreakEvery <= 0 || s.Streak % terms.StreakEvery != 0)
            return;
        var name = string.IsNullOrWhiteSpace(terms.Name) ? "誓约" : terms.Name;
        Log(pairing, RulebookEventKind.RitualDone, id, $"「{name}」：连续达成 {s.Streak} 次，获得连续奖励。");
        Notify("连续次数", $"「{name}」：已连续达成 {s.Streak} 次！", NotificationType.Success);
        if (terms.StreakLedger != 0)
            ChangeLedger(pairing, terms.StreakLedger, $"「{name}」连续达成 {s.Streak} 次", notify: false);
        if (terms.StreakDrawReward)
            DrawForEvent(pairing, CardPile.Reward, $"「{name}」连续达成 {s.Streak} 次");
    }

    /// After a kept or broken run, under the latest accepted terms, so the Owner's edits apply to the next one.
    private void Recur(PairingState pairing, string id, OathState s)
    {
        if (s.StopRenewing || pairing.Rulebook.Accepted?.Oaths.FirstOrDefault(o => o.Id == id) is not { } latest
            || latest.Recurrence is OathRecurrence.Once or OathRecurrence.Unknown)
            return;
        var name = string.IsNullOrWhiteSpace(latest.Name) ? "誓约" : latest.Name;
        var now = Now();
        if (latest.Recurrence == OathRecurrence.Renew)
        {
            StartOath(s, latest, now);
            // Logged as an acceptance: the Sub swore to the renewals along with the oath.
            Log(pairing, RulebookEventKind.OathAccepted, id, $"誓约「{name}」已续约：{OathText.Describe(latest)}。");
            return;
        }
        s.Status = OathStatus.Offered;
        s.OfferedUnixSeconds = now;
        s.ChangedUnixSeconds = now;
        s.OfferedTermsJson = RulebookJson.Serialize(latest);
        Log(pairing, RulebookEventKind.OathWithdrawn, id, $"已再次邀请接受誓约「{name}」。");
        Notify("誓约", $"你再次收到「{name}」的邀请，请前往规则手册查看。");
    }

    /// Lets the current run be the last; it's still judged as usual.
    public void StopRenewing(PairingState pairing, string oathId)
    {
        if (!pairing.Rulebook.Oaths.TryGetValue(oathId, out var s) || s.Status != OathStatus.Open || s.StopRenewing)
            return;
        s.StopRenewing = true;
        Log(pairing, RulebookEventKind.RitualDone, oathId, $"本轮结束后「{OathName(pairing, oathId)}」不再续约。");
        config.SaveNow();
    }

    private void VoidOpenOaths(PairingState pairing, string why)
    {
        foreach (var (id, s) in pairing.Rulebook.Oaths.Where(kv => kv.Value.Status == OathStatus.Open).ToList())
            ResolveOath(pairing, id, s, OathStatus.Voided, why);
    }

    private void TickOaths(PairingState pairing)
    {
        var now = Now();
        foreach (var (id, s, terms) in OpenOaths(pairing))
        {
            if (terms.Condition == OathCondition.Curfew)
            {
                var inside = InCurfew(terms);
                if (!inside)
                    s.CurfewArmed = true;
                else if (s.CurfewArmed && Watching(s, terms))
                {
                    // A strike re-arms only once the Sub is seen outside the window again.
                    s.CurfewArmed = false;
                    Violate(pairing, id, s, terms, "宵禁期间在线");
                    continue;
                }
            }
            if (terms.Condition == OathCondition.DutyTimeLimit && s.DutyStartedUnixSeconds is { } started && events.InStartedDuty
                && now - started > terms.TimeLimitMinutes * 60L)
            {
                ResolveOath(pairing, id, s, OathStatus.Broken, $"副本用时超过 {terms.TimeLimitMinutes} 分钟");
                continue;
            }
            if (OathConditions.IsRitual(terms.Condition))
            {
                // Periods that ended while offline are judged first, then being logged in checks in for this one.
                CloseMissedPeriods(pairing, id, s, terms, now);
                var over = s.ScopeEndsUnixSeconds is { } end && now >= end;
                if (terms.Condition == OathCondition.CheckIn && s.PeriodCount == 0 && !over)
                    CountRitual(pairing, id, s, terms, "已签到");
            }
            if (terms.Scope == OathScope.ForATime && s.ScopeEndsUnixSeconds is { } ends && now >= ends)
            {
                if (s.MissedPeriods > 0)
                    ResolveOath(pairing, id, s, OathStatus.Broken, $"漏做 {s.MissedPeriods} 次");
                else
                    ResolveOath(pairing, id, s, OathStatus.Kept, "时间已到");
            }
        }
    }

    public static int RitualNeeded(Oath terms) => terms.Condition == OathCondition.CheckIn ? 1 : terms.TimesPerPeriod;

    /// Walks every period that has ended since the last tick, up to the oath's own end; a short period is
    /// recorded as missed and scored, and the oath keeps running. The final period ends together with the oath,
    /// so it's judged before the oath resolves.
    private void CloseMissedPeriods(PairingState pairing, string id, OathState s, Oath terms, long now)
    {
        var needed = RitualNeeded(terms);
        var name = string.IsNullOrWhiteSpace(terms.Name) ? "誓约" : terms.Name;
        while (RitualCalendar.RepeatEnd(s.PeriodStartUnixSeconds, terms.PeriodDays) is var periodEnd && now >= periodEnd &&
               (s.ScopeEndsUnixSeconds is not { } ends || periodEnd <= ends))
        {
            if (s.PeriodCount < needed)
            {
                var missed = terms.Condition switch
                {
                    OathCondition.GreetOwner => "未及时向主人问候",
                    OathCondition.MessageOwner => "未及时给主人发消息",
                    OathCondition.DutyQuota => "未按时完成足够数量的副本",
                    _ => "未及时登录",
                };
                s.MissedPeriods++;
                s.Streak = 0;
                Log(pairing, RulebookEventKind.RitualDone, id, $"「{name}」：{missed}（本次 {s.PeriodCount}/{needed}）。");
                if (terms.LedgerPerMissed != 0)
                    ChangeLedger(pairing, (needed - s.PeriodCount) * terms.LedgerPerMissed, $"错过了「{name}」", notify: true);
                else
                    Notify("誓约", $"你本次错过了「{name}」。", NotificationType.Warning);
            }
            s.PeriodStartUnixSeconds = periodEnd;
            s.PeriodCount = 0;
        }
    }

    private void CountRitual(PairingState pairing, string id, OathState s, Oath terms, string what)
    {
        var needed = RitualNeeded(terms);
        if (s.PeriodCount >= needed)
            return;
        s.PeriodCount++;
        var name = string.IsNullOrWhiteSpace(terms.Name) ? "誓约" : terms.Name;
        Log(pairing, RulebookEventKind.RitualDone, id, $"「{name}」：{what}（本次 {s.PeriodCount}/{needed}）。");
        if (terms.LedgerPerDone != 0)
            ChangeLedger(pairing, terms.LedgerPerDone, $"\"{name}\"", notify: false);
        var ledger = terms.LedgerPerDone == 0 ? "" : $" ({(terms.LedgerPerDone > 0 ? "+" : "")}{terms.LedgerPerDone} {ConsequenceText.Points(terms.LedgerPerDone)})";
        if (s.PeriodCount == needed)
            Notify("誓约", $"「{name}」本周期已完成{ledger}。", NotificationType.Success);
        else if (ledger.Length > 0)
            Notify("誓约", $"「{name}」：已完成 {s.PeriodCount}/{needed}{ledger}。");
        if (s.PeriodCount == needed)
            CountStreak(pairing, id, s, terms);
        config.Save();
    }

    private void OnOwnEmote(uint emoteId, ulong targetObjectId)
    {
        foreach (var pairing in SubPairings().Where(IsRunning))
        {
            if (FindOwner(pairing) is not { } owner || owner.GameObjectId != targetObjectId)
                continue;
            foreach (var (id, s, terms) in OpenOaths(pairing))
                if (terms.Condition == OathCondition.GreetOwner && terms.EmoteId == emoteId && performing != (pairing.Id, id))
                    CountRitual(pairing, id, s, terms, $"用 {OathText.EmoteName(emoteId)} 向 {pairing.PeerName} 问候");
        }
    }

    public bool IsPerforming(PairingState pairing, string oathId) => performing == (pairing.Id, oathId);

    public double? PerformSecondsLeft => performing is null ? null : gesture.HoldSecondsLeft;

    /// Null when Perform can be used right now, otherwise why not.
    public string? PerformBlocker(PairingState pairing, string oathId)
    {
        if (!IsRunning(pairing))
            return "你的规则手册未运行。";
        if (performing is not null)
            return "你正在执行动作。";
        if (!pairing.Rulebook.Oaths.TryGetValue(oathId, out var s) || s.Status != OathStatus.Open || s.Terms is not { Condition: OathCondition.GreetOwner } terms)
            return "此誓约尚未生效。";
        if (s.PeriodCount >= RitualNeeded(terms))
            return "本周期已完成。";
        if (string.IsNullOrEmpty(terms.AnimationId) && !OathText.EmoteName(terms.EmoteId).StartsWith('/'))
            return "此动作只能手动执行。";
        if (FindOwner(pairing) is not { } owner || Plugin.TargetManager.Target?.GameObjectId != owner.GameObjectId)
            return $"请先选中 {pairing.PeerName}。";
        return null;
    }

    /// The Sub's own button: plays the oath's gesture or animation at the Owner and holds them for the oath's time.
    /// Returns why it couldn't start, or null.
    public string? Perform(PairingState pairing, string oathId)
    {
        if (PerformBlocker(pairing, oathId) is { } blocked)
            return blocked;
        var terms = pairing.Rulebook.Oaths[oathId].Terms!;
        var pairingId = pairing.Id;
        performing = (pairingId, oathId);

        void Ended(bool completed)
        {
            performing = null;
            var name = string.IsNullOrWhiteSpace(terms.Name) ? "誓约" : terms.Name;
            if (!completed)
            {
                Notify("誓约", $"「{name}」未达到保持时间就停止了，本次不计入。", NotificationType.Warning);
                return;
            }
            if (config.FindPairingById(pairingId) is not { } current || !IsRunning(current) ||
                !current.Rulebook.Oaths.TryGetValue(oathId, out var st) || st.Status != OathStatus.Open || st.Terms is not { } now)
                return;
            CountRitual(current, oathId, st, now, $"用 {OathText.Greeting(now)} 向 {current.PeerName} 问候，保持 {OathText.Hold(now)}");
        }

        if (!string.IsNullOrEmpty(terms.AnimationId))
        {
            var result = gesture.PlayHeld(terms.AnimationId, pairingId, terms.HoldSeconds, Ended);
            if (result.Success)
                return null;
            performing = null;
            return result.Status == Commands.GestureCommand.ApplyStatus.Missing
                ? "你的动画列表中没有该动画。请重新扫描动画或让主人重新选择。"
                : "无法播放动画，Penumbra 未接受设置。";
        }

        var command = OathText.EmoteName(terms.EmoteId).TrimStart('/');
        gesture.PlayHeld(new GestureTrigger { Kind = GestureTriggerKind.SlashCommand, SlashCommand = command }, pairingId, terms.HoldSeconds, Ended);
        return null;
    }

    private static readonly Dalamud.Game.Text.XivChatType[] PublicChannels =
        [Dalamud.Game.Text.XivChatType.Say, Dalamud.Game.Text.XivChatType.Shout, Dalamud.Game.Text.XivChatType.Yell];

    private static readonly Dalamud.Game.Text.XivChatType[] SpokenChannels =
    [
        Dalamud.Game.Text.XivChatType.Say, Dalamud.Game.Text.XivChatType.Shout, Dalamud.Game.Text.XivChatType.Yell,
        Dalamud.Game.Text.XivChatType.TellOutgoing, Dalamud.Game.Text.XivChatType.Party, Dalamud.Game.Text.XivChatType.CrossParty,
        Dalamud.Game.Text.XivChatType.Alliance, Dalamud.Game.Text.XivChatType.FreeCompany, Dalamud.Game.Text.XivChatType.CustomEmote,
        Dalamud.Game.Text.XivChatType.Ls1, Dalamud.Game.Text.XivChatType.Ls2, Dalamud.Game.Text.XivChatType.Ls3, Dalamud.Game.Text.XivChatType.Ls4,
        Dalamud.Game.Text.XivChatType.Ls5, Dalamud.Game.Text.XivChatType.Ls6, Dalamud.Game.Text.XivChatType.Ls7, Dalamud.Game.Text.XivChatType.Ls8,
        Dalamud.Game.Text.XivChatType.CrossLinkShell1, Dalamud.Game.Text.XivChatType.CrossLinkShell2, Dalamud.Game.Text.XivChatType.CrossLinkShell3,
        Dalamud.Game.Text.XivChatType.CrossLinkShell4, Dalamud.Game.Text.XivChatType.CrossLinkShell5, Dalamud.Game.Text.XivChatType.CrossLinkShell6,
        Dalamud.Game.Text.XivChatType.CrossLinkShell7, Dalamud.Game.Text.XivChatType.CrossLinkShell8,
    ];

    /// Only the Sub's own lines count: an outgoing tell (whose sender field names the recipient), or a line in a
    /// spoken channel sent by the local player. OriginalMessage, so a gag's rewrite doesn't hide what they typed.
    private void OnChatMessage(Dalamud.Game.Chat.IChatMessage message)
    {
        var kind = message.LogKind;
        if (kind == Dalamud.Game.Text.XivChatType.TellIncoming)
        {
            OnIncomingTell(message);
            return;
        }
        if (Array.IndexOf(SpokenChannels, kind) < 0 || Plugin.ObjectTable.LocalPlayer is not { } me)
            return;
        var text = message.OriginalMessage.ExtractText();
        var outgoingTell = kind == Dalamud.Game.Text.XivChatType.TellOutgoing;
        var (name, world) = SenderOf(message.Sender);
        if (!outgoingTell && !string.Equals(name, me.Name.TextValue, StringComparison.OrdinalIgnoreCase))
            return;
        // Lines this plugin sent by itself (the update reminder, a reaction's reply, an Owner's Custom Trigger chat)
        // are neither the Sub keeping nor the Sub breaking an oath.
        if (PluginOutput.ConsumeEcho(text))
            return;

        var utcNow = DateTime.UtcNow;
        foreach (var pairing in SubPairings().Where(IsRunning))
        {
            var toOwner = outgoingTell && string.Equals(name, pairing.PeerName, StringComparison.OrdinalIgnoreCase)
                && (world is null || string.Equals(world, pairing.PeerWorld, StringComparison.OrdinalIgnoreCase));
            var startsConversation = toOwner && (!lastOwnerTell.TryGetValue(pairing.Id, out var lastTell)
                || utcNow - lastTell >= TimeSpan.FromMinutes(RulebookLimits.ConversationGapMinutes));
            foreach (var (id, s, terms) in OpenOaths(pairing))
            {
                var phrase = terms.Phrase.Trim();
                var hasPhrase = phrase.Length == 0 || text.Contains(phrase, StringComparison.OrdinalIgnoreCase);
                switch (terms.Condition)
                {
                    case OathCondition.MessageOwner when toOwner && hasPhrase:
                        CountRitual(pairing, id, s, terms, $"已向 {pairing.PeerName} 发送消息");
                        break;
                    case OathCondition.SayGoodnight when toOwner && hasPhrase:
                        s.LastMatchUnixSeconds = Now();
                        config.Save();
                        break;
                    case OathCondition.AddressOwner when startsConversation && !text.Contains(phrase, StringComparison.OrdinalIgnoreCase):
                        Violate(pairing, id, s, terms, $"与 {pairing.PeerName} 开始交谈时未称呼对方为「{phrase}」");
                        break;
                    case OathCondition.ForbiddenWord when phrase.Length > 0 && text.Contains(phrase, StringComparison.OrdinalIgnoreCase):
                        Violate(pairing, id, s, terms, $"说出了「{phrase}」");
                        break;
                    case OathCondition.QuietInPublic when Array.IndexOf(PublicChannels, kind) >= 0:
                        Violate(pairing, id, s, terms, "在公共频道发言");
                        break;
                }
            }
            if (toOwner)
                lastOwnerTell[pairing.Id] = utcNow;
        }
    }

    /// The Owner's tell keeps a conversation going for the manners oaths; it never grants leave.
    private void OnIncomingTell(Dalamud.Game.Chat.IChatMessage message)
    {
        var (name, world) = SenderOf(message.Sender);
        if (name is null)
            return;
        foreach (var pairing in SubPairings().Where(IsRunning))
        {
            if (string.Equals(name, pairing.PeerName, StringComparison.OrdinalIgnoreCase)
                && (world is null || string.Equals(world, pairing.PeerWorld, StringComparison.OrdinalIgnoreCase)))
                lastOwnerTell[pairing.Id] = DateTime.UtcNow;
        }
    }

    private static (string? Name, string? World) SenderOf(Dalamud.Game.Text.SeStringHandling.SeString sender)
    {
        var player = sender.Payloads.OfType<Dalamud.Game.Text.SeStringHandling.Payloads.PlayerPayload>().FirstOrDefault();
        if (player is not null)
            return (player.PlayerName, player.World.Value.Name.ExtractText());
        var text = sender.TextValue.Trim();
        var at = text.IndexOf('@');
        return at >= 0 ? (text[..at].Trim(), text[(at + 1)..].Trim()) : (text.Length > 0 ? text : null, null);
    }

    /// Only a normal logout is seen; closing the game outright can't be told apart from a crash, so it never breaks.
    private void OnLogout(int type, int code)
    {
        lastOwnerTell.Clear();
        var cutoff = Now() - RulebookLimits.GoodnightWindowMinutes * 60L;
        foreach (var pairing in SubPairings().Where(IsRunning))
            foreach (var (id, s, terms) in OpenOaths(pairing))
            {
                if (terms.Condition == OathCondition.SayGoodnight && s.LastMatchUnixSeconds < cutoff)
                    Violate(pairing, id, s, terms, $"下线前未向 {pairing.PeerName} 道晚安");
                else if (terms.Condition == OathCondition.AskBeforeLogoff && Now() >= s.LeaveGrantedUntilUnixSeconds)
                    Violate(pairing, id, s, terms, $"未经 {pairing.PeerName} 许可就下线");
            }
    }

    private static bool InCurfew(Oath terms)
    {
        var local = DateTime.Now;
        var minute = local.Hour * 60 + local.Minute;
        var start = terms.CurfewStartMinutes;
        var end = terms.CurfewEndMinutes;
        return start < end ? minute >= start && minute < end : minute >= start || minute < end;
    }

    private void OnDutyStarted(uint territory)
    {
        foreach (var pairing in SubPairings().Where(IsRunning))
        {
            foreach (var (_, s, terms) in OpenOaths(pairing))
            {
                if (terms.Scope == OathScope.NextDuty && !s.DutyEntered)
                    s.DutyEntered = true;
                if (terms.Condition == OathCondition.DutyTimeLimit && Watching(s, terms))
                    s.DutyStartedUnixSeconds = Now();
            }
            config.Save();
        }
        CheckJobLocks();
    }

    private void OnDutyWiped()
    {
        foreach (var pairing in SubPairings().Where(IsRunning))
        {
            foreach (var (id, s, terms) in OpenOaths(pairing))
                if (terms.Condition == OathCondition.NoWipes && Watching(s, terms))
                    Violate(pairing, id, s, terms, "队伍团灭");
            if (pairing.Rulebook.Accepted?.DrawOn.Wipe == true)
                DrawForEvent(pairing, CardPile.Punishment, "团灭");
        }
    }

    private void OnDutyCompleted()
    {
        var now = Now();
        foreach (var pairing in SubPairings().Where(IsRunning))
        {
            foreach (var (id, s, terms) in OpenOaths(pairing))
            {
                if (!Watching(s, terms))
                    continue;
                if (terms.Condition == OathCondition.DutyTimeLimit && s.DutyStartedUnixSeconds is { } started)
                {
                    s.DutyStartedUnixSeconds = null;
                    if (now - started > terms.TimeLimitMinutes * 60L)
                    {
                        ResolveOath(pairing, id, s, OathStatus.Broken, $"副本用时超过 {terms.TimeLimitMinutes} 分钟");
                        continue;
                    }
                }
                if (terms.Condition == OathCondition.DutyQuota && (terms.Places.Count == 0 || RulebookPlaces.MatchesAny(terms.Places, events.CurrentTerritory))
                    && !(s.ScopeEndsUnixSeconds is { } ends && now >= ends))
                    CountRitual(pairing, id, s, terms, $"完成了 {RulebookPlaces.TerritoryName(events.CurrentTerritory)}");
                if (terms.Scope == OathScope.NextDuty)
                    ResolveOath(pairing, id, s, OathStatus.Kept, "已完成副本");
            }
        }
    }

    private void OnJobChanged(uint job)
    {
        if (events.InStartedDuty)
            CheckJobLocks();
    }

    /// Checked at duty start and on a job change inside the duty.
    private void CheckJobLocks()
    {
        var job = events.CurrentJob;
        foreach (var pairing in SubPairings().Where(IsRunning))
            foreach (var (id, s, terms) in OpenOaths(pairing))
                if (terms.Condition == OathCondition.JobLock && Watching(s, terms) && !Jobs.IsAllowed(terms.JobIds, job))
                    Violate(pairing, id, s, terms, $"以 {Jobs.Name(job)} 进入副本");
    }

    private void OnDutyAbandoned()
    {
        foreach (var pairing in SubPairings().Where(IsRunning))
            foreach (var (id, s, terms) in OpenOaths(pairing))
            {
                if (terms.Scope == OathScope.NextDuty && s.DutyEntered)
                    ResolveOath(pairing, id, s, OathStatus.Voided, "未完成就离开副本");
                else
                    s.DutyStartedUnixSeconds = null;
            }
    }

    private void OnLocalDeath()
    {
        foreach (var pairing in SubPairings().Where(IsRunning))
        {
            foreach (var (id, s, terms) in OpenOaths(pairing))
                if (terms.Condition == OathCondition.NoDeaths && Watching(s, terms))
                    Violate(pairing, id, s, terms, "你的角色死亡");
            if (pairing.Rulebook.Accepted?.DrawOn.Death == true)
                DrawForEvent(pairing, CardPile.Punishment, "角色死亡");
        }
    }

    // ---- Places ----

    private void OnTerritoryEntered(uint from, uint to)
    {
        foreach (var pairing in SubPairings().Where(IsRunning))
        {
            if (from == 0)
                foreach (var rule in pairing.Rulebook.Accepted!.Times.Where(t => t.Trigger == TimeTrigger.OnLogin))
                    Fire(pairing, rule.Id, $"{RuleName(rule.Name, "时间规则")}（登录）", rule.Consequence, rule.Id, rule.CooldownSeconds);

            foreach (var (id, s, terms) in OpenOaths(pairing))
            {
                if (!Watching(s, terms) || from == 0)
                    continue;
                if (terms.Condition == OathCondition.StayInPlaces && !RulebookPlaces.MatchesAny(terms.Places, to))
                    Violate(pairing, id, s, terms, $"进入 {RulebookPlaces.TerritoryName(to)}");
                else if (terms.Condition == OathCondition.AvoidPlaces && RulebookPlaces.MatchesAny(terms.Places, to))
                    Violate(pairing, id, s, terms, $"进入 {RulebookPlaces.TerritoryName(to)}");
            }

            foreach (var rule in pairing.Rulebook.Accepted!.Places)
            {
                var wasIn = from != 0 && RulebookPlaces.MatchesAny(rule.Places, from);
                var isIn = RulebookPlaces.MatchesAny(rule.Places, to);
                var name = string.IsNullOrWhiteSpace(rule.Name) ? "地点规则" : rule.Name;
                if (!wasIn && isIn)
                    Fire(pairing, rule.Id, $"{name}（进入）", rule.Enter, rule.Id + ":enter", rule.CooldownSeconds);
                else if (wasIn && !isIn)
                    Fire(pairing, rule.Id, $"{name}（离开）", rule.Leave, rule.Id + ":leave", rule.CooldownSeconds);
            }
        }
    }

    private static string RuleName(string name, string fallback) => string.IsNullOrWhiteSpace(name) ? fallback : name;

    // ---- Time rules ----

    /// Fires once per chosen day, when logged in within the window after its time; a missed day isn't made up.
    private void TickTimeRules(PairingState pairing)
    {
        if (pairing.Rulebook.Accepted is not { Times.Count: > 0 } doc || Plugin.ObjectTable.LocalPlayer is null)
            return;
        var local = DateTime.Now;
        var minute = local.Hour * 60 + local.Minute;
        var today = local.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);
        var lastFired = pairing.Rulebook.TimeRuleLastFired;
        foreach (var rule in doc.Times)
        {
            if (rule.Trigger != TimeTrigger.AtTime || !TimeRules.On(rule.Weekdays, local.DayOfWeek)
                || minute < rule.Minutes || minute >= rule.Minutes + RulebookLimits.TimeRuleWindowMinutes
                || (lastFired.TryGetValue(rule.Id, out var date) && date == today))
                continue;
            lastFired[rule.Id] = today;
            Fire(pairing, rule.Id, $"{RuleName(rule.Name, "时间规则")} ({OathText.Clock(rule.Minutes)})", rule.Consequence, rule.Id, rule.CooldownSeconds);
            config.Save();
        }
    }

    // ---- Shop ----

    /// Null when the item can be bought now, otherwise why not.
    public string? BuyBlocker(PairingState pairing, ShopItem item)
    {
        if (!IsRunning(pairing))
            return "你的规则手册未运行。";
        var state = pairing.Rulebook;
        if (state.LedgerScore < item.Price)
            return $"还需 {item.Price - state.LedgerScore} 积分。";
        if (ShopCooldownLeft(pairing, item) is { } left)
            return $"{RestraintLock.Format(left)} 后可再次使用。";
        if (item.DrawReward && !HasCards(pairing, CardPile.Reward))
            return "奖励牌已用完。";
        return null;
    }

    public TimeSpan? ShopCooldownLeft(PairingState pairing, ShopItem item)
    {
        if (item.CooldownSeconds <= 0 || !pairing.Rulebook.ShopLastBought.TryGetValue(item.Id, out var last))
            return null;
        var left = last + item.CooldownSeconds - Now();
        return left > 0 ? TimeSpan.FromSeconds(left) : null;
    }

    private static bool HasCards(PairingState pairing, CardPile pile) =>
        pairing.Rulebook.Accepted?.Deck.Any(c => c.Pile == pile && !pairing.Rulebook.RemovedOnceCards.Contains(c.Id)) == true;

    /// The Sub's own Buy click is the only caller; nothing that arrives by chat or runs from a rule reaches this.
    /// Every check happens before the points are taken.
    public string? Buy(PairingState pairing, string itemId)
    {
        if (pairing.Rulebook.Accepted?.Shop.FirstOrDefault(i => i.Id == itemId) is not { } item)
            return "此商品已下架。";
        if (BuyBlocker(pairing, item) is { } blocked)
            return blocked;
        var name = RuleName(item.Name, "商品");
        pairing.Rulebook.ShopLastBought[item.Id] = Now();
        ChangeLedger(pairing, -item.Price, $"购买了「{name}」", notify: false);
        if (item.DrawReward)
            Draw(pairing, CardPile.Reward, $"购买「{name}」");
        else
            Fire(pairing, item.Id, $"已购买「{name}」", item.Consequence, null, 0);
        Notify("已购买", $"花费 {item.Price} 积分购买「{name}」。", NotificationType.Success);
        config.SaveNow();
        Bought?.Invoke();
        return null;
    }

    // ---- Presence ----

    private void TickPresence(PairingState pairing, DateTime now)
    {
        var rules = pairing.Rulebook.Accepted!.Presence;
        if (rules.Count == 0)
            return;
        var distance = OwnerDistance(pairing);
        var inDuty = RulebookPlaces.IsDuty(Plugin.ClientState.TerritoryType);
        foreach (var rule in rules)
        {
            var key = (pairing.Id, rule.Id);
            if (!presence.TryGetValue(key, out var p))
                presence[key] = p = new PresenceState();
            if (rule.SkipInDuties && inDuty)
            {
                // Forgotten rather than paused, so being together once the duty ends counts as a fresh arrival.
                presence[key] = new PresenceState();
                continue;
            }
            var inRange = distance is { } d && d <= rule.RangeYalms;
            var margin = Math.Max(MinDepartMarginYalms, rule.RangeYalms * DepartMarginFraction);
            var gone = distance is not { } far || far > rule.RangeYalms + margin;
            var name = string.IsNullOrWhiteSpace(rule.Name) ? "在线状态规则" : rule.Name;
            if (inRange)
            {
                p.OutOfRangeSince = null;
                p.InRangeSince ??= now;
                if (!p.Arrived && now - p.InRangeSince >= ArriveAfter)
                {
                    p.Arrived = true;
                    var label = $"{name}（{pairing.PeerName} 到达）";
                    Fire(pairing, rule.Id, label, rule.Arrive, rule.Id + ":arrive", rule.CooldownSeconds,
                        rule.LeashOnArrive || !string.IsNullOrWhiteSpace(rule.ArriveTell) ? () => PresenceExtras(pairing, rule, arrived: true, label) : null);
                }
            }
            else
            {
                p.InRangeSince = null;
                if (!p.Arrived)
                    continue;
                if (!gone)
                {
                    p.OutOfRangeSince = null;
                    continue;
                }
                p.OutOfRangeSince ??= now;
                if (now - p.OutOfRangeSince >= DepartAfter)
                {
                    p.Arrived = false;
                    p.OutOfRangeSince = null;
                    var label = $"{name}（{pairing.PeerName} 离开）";
                    Fire(pairing, rule.Id, label, rule.Depart, rule.Id + ":depart", rule.CooldownSeconds,
                        rule.UnleashOnDepart || !string.IsNullOrWhiteSpace(rule.DepartTell) ? () => PresenceExtras(pairing, rule, arrived: false, label) : null);
                }
            }
        }
    }

    /// Judged only while the Owner is loaded nearby; anywhere else there's nothing to stay beside.
    private void TickSideOaths(PairingState pairing)
    {
        var distance = OwnerDistance(pairing);
        var inDuty = RulebookPlaces.IsDuty(Plugin.ClientState.TerritoryType);
        var now = Now();
        foreach (var (id, s, terms) in OpenOaths(pairing))
        {
            if (terms.Condition != OathCondition.StayAtSide || !Watching(s, terms))
                continue;
            if (distance is not { } d || !events.Settled || (terms.SkipInDuties && inDuty) || d <= terms.RangeYalms)
            {
                s.GraceEndsUnixSeconds = null;
                continue;
            }
            var name = string.IsNullOrWhiteSpace(terms.Name) ? "誓约" : terms.Name;
            if (s.GraceEndsUnixSeconds is not { } graceEnds)
            {
                s.GraceEndsUnixSeconds = now + terms.GraceSeconds;
                Notify("誓约", $"「{name}」：请在 {OathText.Grace(terms)} 内回到 {pairing.PeerName} 身边 {terms.RangeYalms:0} 码以内。", NotificationType.Warning);
            }
            else if (now >= graceEnds)
            {
                s.GraceEndsUnixSeconds = null;
                Violate(pairing, id, s, terms, $"远离了 {pairing.PeerName}");
            }
        }
    }

    // ---- Keep it on ----

    /// Remembers the slots the Owner's outfit set, read back once Glamourer has applied it.
    private void OnOwnerDesignApplied(Guid pairingId, Guid designId, string designName)
    {
        if (config.FindPairingById(pairingId) is not { Direction: PairingDirection.SubSide } pairing)
            return;
        var slots = glamourer.GetDesignEquipSlots(designId);
        Plugin.Framework.RunOnTick(() =>
        {
            var snapshot = new OwnerOutfitSnapshot { DesignId = designId, DesignName = designName };
            foreach (var slot in slots)
                if (glamourer.GetEquipSlotValue(slot) is { } value)
                    snapshot.Slots[(int)slot] = value.ItemId;
            pairing.Rulebook.OwnerOutfit = snapshot;
            foreach (var (_, s, _) in OpenOaths(pairing))
                s.GraceEndsUnixSeconds = null;
            config.Save();
        }, OutfitSettleDelay);
    }

    private static readonly TimeSpan OutfitSettleDelay = TimeSpan.FromSeconds(2);

    /// Panic and revert all take the outfit off on purpose; until the Owner sends another there's nothing to keep on.
    private void ForgetOwnerOutfits()
    {
        foreach (var pairing in SubPairings())
        {
            pairing.Rulebook.OwnerOutfit = null;
            foreach (var (_, s, _) in OpenOaths(pairing))
                s.GraceEndsUnixSeconds = null;
        }
        config.Save();
    }

    /// Slots another lock holds (a restraint, the collar) are Oathbound's own doing, not the Sub's.
    private List<Glamourer.Api.Enums.ApiEquipSlot> OutfitSlotsOff(OwnerOutfitSnapshot snapshot)
    {
        var off = new List<Glamourer.Api.Enums.ApiEquipSlot>();
        foreach (var (slotNumber, itemId) in snapshot.Slots)
        {
            var slot = (Glamourer.Api.Enums.ApiEquipSlot)slotNumber;
            if (slotLocks.LockOwner(slot) is { } owner && owner != Commands.OutfitCommand.SlotLockOwner)
                continue;
            if (glamourer.GetEquipSlotValue(slot) is { } current && current.ItemId != itemId)
                off.Add(slot);
        }
        return off;
    }

    private void TickKeepItOn(PairingState pairing)
    {
        if (pairing.Rulebook.OwnerOutfit is not { } snapshot)
            return;
        List<Glamourer.Api.Enums.ApiEquipSlot>? off = null;
        var now = Now();
        foreach (var (id, s, terms) in OpenOaths(pairing))
        {
            if (terms.Condition != OathCondition.KeepItOn || !Watching(s, terms) || !events.Settled)
                continue;
            off ??= OutfitSlotsOff(snapshot);
            if (off.Count == 0)
            {
                s.GraceEndsUnixSeconds = null;
                continue;
            }
            var name = string.IsNullOrWhiteSpace(terms.Name) ? "誓约" : terms.Name;
            if (s.GraceEndsUnixSeconds is not { } graceEnds)
            {
                s.GraceEndsUnixSeconds = now + terms.GraceSeconds;
                Notify("誓约", $"「{name}」：{snapshot.DesignName} 已脱下。请在 {OathText.Grace(terms)} 内穿回（规则手册 > 你的誓约）。", NotificationType.Warning);
                config.Save();
            }
            else if (now >= graceEnds)
            {
                s.GraceEndsUnixSeconds = null;
                Violate(pairing, id, s, terms, $"脱下了 {snapshot.DesignName}");
            }
        }
    }

    /// Null when the outfit could be applied again, otherwise why not.
    public string? PutBackOn(PairingState pairing)
    {
        if (pairing.Rulebook.OwnerOutfit is not { } snapshot)
            return "没有主人指定的套装可穿回。";
        return outfit.Reapply(snapshot.DesignId) ? null : "Glamourer 无法应用此设计。";
    }

    /// Each part needs the Sub's own permission for it, exactly as if the Owner had sent it; a missing one is logged, not run.
    private void PresenceExtras(PairingState pairing, PresenceRule rule, bool arrived, string label)
    {
        if (arrived && rule.LeashOnArrive)
        {
            if (!config.Permissions.Follow)
                Log(pairing, RulebookEventKind.ConsequenceSkipped, rule.Id, $"{label}：跟随权限已关闭，跳过牵引。");
            else if (follow.LeashedPairingId == pairing.Id)
            {
                // Already on: nothing to tell the Owner, but the rule's duty pause still applies to that leash.
                if (rule.LeashPauseInDuties)
                    follow.PauseInDuties();
            }
            else if (follow.Engage(pairing, Math.Clamp(rule.LeashLengthYalms, LengthOption.MinYalms, LengthOption.MaxYalms), pauseInDuties: rule.LeashPauseInDuties))
            {
                Log(pairing, RulebookEventKind.ConsequenceRan, rule.Id, $"{label}：已由 {pairing.PeerName} 牵引（{rule.LeashLengthYalms} 码）。");
                messenger.SendNotice(pairing, composer.ComposeLeashOnNotice());
            }
            else
                Log(pairing, RulebookEventKind.ConsequenceSkipped, rule.Id, $"{label}：无法开始牵引。");
        }
        if (!arrived && rule.UnleashOnDepart && follow.LeashedPairingId == pairing.Id)
        {
            if (!config.Permissions.Follow)
                Log(pairing, RulebookEventKind.ConsequenceSkipped, rule.Id, $"{label}：跟随权限已关闭，跳过解除牵引。");
            else
            {
                follow.Release(LeashEnd.Rule);
                Log(pairing, RulebookEventKind.ConsequenceRan, rule.Id, $"{label}：已解除牵引。");
            }
        }
        var text = (arrived ? rule.ArriveTell : rule.DepartTell).Trim();
        if (text.Length > 0)
        {
            // Shown only on the Owner's client, never as game chat.
            messenger.SendNotice(pairing, composer.ComposePresenceMessage(text));
            Log(pairing, RulebookEventKind.ConsequenceRan, rule.Id, $"{label}：已向 {pairing.PeerName} 发送「{text}」。");
        }
    }

    /// Matched by name and home world, never by name alone.
    private static float? OwnerDistance(PairingState pairing) =>
        Plugin.ObjectTable.LocalPlayer is { } me && FindOwner(pairing) is { } owner ? Vector3.Distance(me.Position, owner.Position) : null;

    /// Matched by name and home world, never by name alone.
    private static IPlayerCharacter? FindOwner(PairingState pairing)
    {
        if (Plugin.ObjectTable.LocalPlayer is not { } me)
            return null;
        foreach (var obj in Plugin.ObjectTable)
        {
            if (obj is not IPlayerCharacter pc || pc.GameObjectId == me.GameObjectId)
                continue;
            if (string.Equals(pc.Name.TextValue, pairing.PeerName, StringComparison.OrdinalIgnoreCase)
                && string.Equals(pc.HomeWorld.ValueNullable?.Name.ExtractText(), pairing.PeerWorld, StringComparison.OrdinalIgnoreCase))
                return pc;
        }
        return null;
    }

    // ---- Deck ----

    private void DrawForEvent(PairingState pairing, CardPile pile, string reason)
    {
        if (pairing.Rulebook.Accepted is not { } doc)
            return;
        // The draw itself is what the cooldown limits; the card's consequence then runs without a second check.
        if (!TryReserveCooldown(pairing, DrawOnSettings.RuleId, doc.DrawOn.CooldownSeconds))
            return;
        Draw(pairing, pile, reason);
    }

    private readonly Dictionary<(Guid, string), DateTime> drawCooldowns = new();

    private bool TryReserveCooldown(PairingState pairing, string key, int seconds)
    {
        var now = DateTime.UtcNow;
        if (drawCooldowns.TryGetValue((pairing.Id, key), out var last) && now - last < TimeSpan.FromSeconds(Math.Max(seconds, RulebookLimits.MinCooldownSeconds)))
            return false;
        drawCooldowns[(pairing.Id, key)] = now;
        return true;
    }

    /// Weighted by card weight over the pile's cards still in the deck. Null when that pile is empty.
    public DeckCard? Draw(PairingState pairing, CardPile pile, string reason)
    {
        if (!IsRunning(pairing) || pairing.Rulebook.Accepted is not { } doc)
            return null;
        var state = pairing.Rulebook;
        var cards = doc.Deck.Where(c => c.Pile == pile && !state.RemovedOnceCards.Contains(c.Id)).ToList();
        if (cards.Count == 0)
        {
            Log(pairing, RulebookEventKind.DeckEmpty, null, $"尝试为 {reason} 抽取{CardPiles.DisplayName(pile)}牌，但牌堆为空。");
            return null;
        }
        var roll = Random.Shared.Next(cards.Sum(c => c.Weight));
        var card = cards[^1];
        foreach (var c in cards)
        {
            if (roll < c.Weight) { card = c; break; }
            roll -= c.Weight;
        }
        if (card.Once)
            state.RemovedOnceCards.Add(card.Id);
        Log(pairing, RulebookEventKind.CardDrawn, card.Id, $"已为 {reason} 抽中「{card.Name}」：{ConsequenceText.Describe(card.Consequence)}。");
        Notify("已抽牌", $"\"{card.Name}\": {ConsequenceText.Describe(card.Consequence)}");
        Fire(pairing, card.Id, $"卡牌「{card.Name}」", card.Consequence, null, 0);
        config.SaveNow();
        return card;
    }

    // ---- Ledger ----

    private void ChangeLedger(PairingState pairing, int delta, string reason, bool notify)
    {
        var state = pairing.Rulebook;
        var before = state.LedgerScore;
        state.LedgerScore = Math.Clamp(before + delta, RulebookLimits.MinLedger, RulebookLimits.MaxLedger);
        var text = $"{(delta > 0 ? "+" : "")}{delta}" + (reason.Length > 0 ? $": {reason}" : "");
        Log(pairing, RulebookEventKind.LedgerChanged, null, $"积分 {text}（当前 {state.LedgerScore}）。");
        if (notify)
            Notify("积分", $"{text}（当前 {state.LedgerScore}）");
        EvaluateThresholds(pairing);
        config.SaveNow();
    }

    /// A threshold fires on the change that makes it met, and again only after it stopped being met.
    private void EvaluateThresholds(PairingState pairing)
    {
        var state = pairing.Rulebook;
        if (state.Accepted is not { } doc)
            return;
        // Bounded: a reset can make another threshold met, but never loop forever.
        for (var pass = 0; pass < 3; pass++)
        {
            var reset = false;
            foreach (var t in doc.Thresholds)
            {
                var met = t.Direction == ThresholdDirection.AtOrAbove ? state.LedgerScore >= t.Score : state.LedgerScore <= t.Score;
                if (!met)
                {
                    state.ThresholdsMet.Remove(t.Id);
                    continue;
                }
                if (!state.ThresholdsMet.Add(t.Id))
                    continue;
                var name = string.IsNullOrWhiteSpace(t.Name) ? $"积分 {(t.Direction == ThresholdDirection.AtOrAbove ? "达到或高于" : "达到或低于")} {t.Score}" : t.Name;
                Log(pairing, RulebookEventKind.ThresholdCrossed, t.Id, $"达到 {state.LedgerScore} 积分，触发里程碑「{name}」。");
                Fire(pairing, t.Id, $"里程碑「{name}」", t.Consequence, t.Id, t.CooldownSeconds);
                if (t.DrawCard)
                    Draw(pairing, t.Pile, $"里程碑「{name}」");
                if (t.ResetTo is { } to)
                {
                    state.LedgerScore = to;
                    state.ThresholdsMet.Remove(t.Id);
                    Log(pairing, RulebookEventKind.LedgerChanged, t.Id, $"积分已重置为 {to}。");
                    reset = true;
                    break;
                }
            }
            if (!reset)
                return;
        }
    }

    // ---- Owner commands arriving on the Sub ----

    public LocalTestResult DeckDraw(string rest, PairingState? sourcePairing)
    {
        if (!CardPiles.TryParseDraw(rest, out var pile))
            return LocalTestResult.Fail("请使用「deck draw reward」或「deck draw punishment」。");
        if (sourcePairing is null || !IsRunning(sourcePairing))
            return LocalTestResult.Fail("此配对没有正在运行的规则手册。");
        return Draw(sourcePairing, pile, $"{sourcePairing.PeerName} 抽牌") is { } card
            ? LocalTestResult.Ok($"抽中「{card.Name}」。")
            : LocalTestResult.Fail($"没有可抽取的{CardPiles.DisplayName(pile)}牌。");
    }

    public LocalTestResult Ledger(string rest, PairingState? sourcePairing)
    {
        if (!LedgerCommand.TryParse(rest, out var delta, out var reason))
            return LocalTestResult.Fail("请使用「ledger +n」或「ledger -n」（n 为 1 至 99）。");
        if (sourcePairing is null || !IsRunning(sourcePairing))
            return LocalTestResult.Fail("此配对没有正在运行的规则手册。");
        ChangeLedger(sourcePairing, delta, reason, notify: true);
        return LocalTestResult.Ok($"当前积分为 {sourcePairing.Rulebook.LedgerScore}。");
    }

    // ---- Owner side actions ----

    public async System.Threading.Tasks.Task<string?> PublishAsync(PairingState pairing)
    {
        var error = await mailbox.PublishRulebookAsync(pairing, CancellationToken.None);
        if (error is null)
            await Plugin.Framework.RunOnFrameworkThread(() => Published?.Invoke());
        return error;
    }

    /// Shared with achievements, so duty and area events are only hooked once.
    public RulebookGameEvents GameEvents => events;

    public event Action<PairingState, RulebookEventKind>? Logged;
    public event Action? Published;
    public event Action? Bought;

    /// Owner's Grant leave button: one grant notice to the Sub, only on that click.
    public void SendGrantLeave(PairingState pairing)
    {
        if (pairing is { Direction: PairingDirection.OwnerSide, IsPaired: true })
            messenger.SendNotice(pairing, composer.ComposeGrantLeave());
    }

    /// Owner: send `deck draw <pile>` or `ledger ±n reason` to the active Sub like any other command.
    public void SendOwnerCommand(string command)
    {
        if (config.GetActivePairing() is { Direction: PairingDirection.OwnerSide, IsPaired: true } pairing)
            messenger.SendCommand(pairing, composer.Compose(command));
    }

    private void OnReportReceived(PairingState pairing, RulebookReport report)
    {
        Plugin.Log.Debug($"Rulebook report from {pairing.PeerName}: version {report.AcceptedVersion}, ledger {report.LedgerScore}.");
    }

    // ---- Reports (Sub) ----

    public RulebookReport BuildReport(PairingState pairing)
    {
        var state = pairing.Rulebook;
        return new RulebookReport
        {
            GeneratedAt = Now(),
            AcceptedVersion = state.Accepted?.Version ?? 0,
            PendingVersion = state.Pending?.Version,
            DeclinedVersion = state.LastDeclinedVersion,
            PermissionOn = config.Permissions.Rulebook && config.RulebookAcknowledged,
            Suspended = config.RulebookSuspended,
            LedgerScore = state.LedgerScore,
            LadderStage = state.Accepted?.Ladder is { Stages.Count: > 0 } ? state.Ladder.Stage : null,
            LadderStageName = state.Accepted?.Ladder is { Stages.Count: > 0 } reportedLadder ? LadderStageName(reportedLadder, state.Ladder.Stage) : null,
            DisabledRuleIds = state.DisabledRuleIds.OrderBy(x => x, StringComparer.Ordinal).ToList(),
            Oaths = state.Oaths.Select(kv => new ReportedOath
            {
                Id = kv.Key,
                Name = OathName(pairing, kv.Key),
                Status = kv.Value.Status,
                ChangedAt = kv.Value.ChangedUnixSeconds,
                ScopeEndsAt = kv.Value.ScopeEndsUnixSeconds,
            }).OrderBy(o => o.Id, StringComparer.Ordinal).ToList(),
            Events = state.Activity.ToList(),
        };
    }

    private static string ReportDigest(RulebookReport report)
    {
        var generated = report.GeneratedAt;
        report.GeneratedAt = 0;
        var digest = RelayCrypto.Sha256Hex(RulebookJson.Serialize(report));
        report.GeneratedAt = generated;
        return digest;
    }

    private void MaybeUploadReport(PairingState pairing, DateTime now)
    {
        var state = pairing.Rulebook;
        if (reportsInFlight.Contains(pairing.Id))
            return;
        if (reportRetryAfter.TryGetValue(pairing.Id, out var retry) && now < retry)
            return;
        if (state.LastReportUploadUnixSeconds > 0 && now - DateTimeOffset.FromUnixTimeSeconds(state.LastReportUploadUnixSeconds).UtcDateTime < ReportInterval)
            return;
        var report = BuildReport(pairing);
        var digest = ReportDigest(report);
        if (digest == state.LastUploadedReportDigest)
            return;

        reportsInFlight.Add(pairing.Id);
        Plugin.FireAndForget(UploadAsync());

        async System.Threading.Tasks.Task UploadAsync()
        {
            string? error = "发送时出现意外错误，详见 /xllog。";
            try
            {
                error = await mailbox.UploadReportAsync(pairing, report, backgroundToken()).ConfigureAwait(false);
            }
            finally
            {
                await Plugin.Framework.RunOnFrameworkThread(() =>
                {
                    reportsInFlight.Remove(pairing.Id);
                    if (error is null)
                    {
                        pairing.Rulebook.LastUploadedReportDigest = digest;
                        pairing.Rulebook.ReportUploadError = null;
                        reportRetryAfter.Remove(pairing.Id);
                    }
                    else
                    {
                        // Kept until the next upload, so the Rulebook window shows why reports aren't arriving.
                        pairing.Rulebook.ReportUploadError = error;
                        reportRetryAfter[pairing.Id] = DateTime.UtcNow.AddMinutes(5);
                    }
                    config.Save();
                }).ConfigureAwait(false);
            }
        }
    }
}
