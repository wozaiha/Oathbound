using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Security.Cryptography;
using Dalamud.Interface.ImGuiNotification;
using Oathbound.Plugin.Commands;
using Oathbound.Plugin.Config;
using Oathbound.Plugin.Relay;
using Oathbound.Plugin.Safety;

namespace Oathbound.Plugin.Games;

public sealed class GameInvite
{
    public string Id { get; init; } = "";
    public Guid PairingId { get; init; }
    public string PeerName { get; init; } = "";
    public string PeerWorld { get; init; } = "";
    public bool Outgoing { get; init; }
    public GameKind Kind { get; init; }
    public RollChannel Channel { get; init; }
    public LossRule Loss { get; init; }
    public PromptRating Rating { get; init; }
    public int DeathrollStart { get; init; }
    public GameEnd End { get; init; } = GameEnd.Never;
    public GamePenalty Penalty { get; init; }
    public DateTime ExpiresAtUtc { get; init; }
}

public sealed record GameLogEntry(DateTime AtUtc, string Text);

public sealed class GameSession
{
    public required string Id { get; init; }
    public required Guid PairingId { get; init; }
    public required string PeerName { get; init; }
    public required string PeerWorld { get; init; }
    public required string MyName { get; init; }
    public required Seat Me { get; init; }
    public required GameKind Kind { get; init; }
    public required RollChannel Channel { get; init; }
    public required LossRule Loss { get; init; }
    public required PromptRating Rating { get; init; }
    public required GameEnd End { get; init; }
    public required GamePenalty Penalty { get; init; }
    public GameRules Rules { get; set; } = null!;
    /// Set once the game is over: no more rounds, but forfeits still owed can be given until it's ended.
    public Seat? GameLoser { get; set; }
    public bool Over => GameLoser is not null;

    public Seat Peer => Me.Other();
    public int[] Losses { get; } = new int[2];
    public List<string>[] Stripped { get; } = [new(), new()];
    public List<GameLogEntry> Log { get; } = new();
    /// The other player lost and this player picks their forfeit.
    public int ForfeitsToGive { get; set; }
    /// This player lost and waits for a forfeit.
    public int ForfeitsOwed { get; set; }
    public Seat? LastLoser { get; set; }
    public bool OutOfStep { get; set; }
    public DateTime LastActivityUtc { get; set; } = DateTime.UtcNow;

    public string NameOf(Seat seat) => seat == Me ? MyName : FirstName(PeerName);

    public static string FirstName(string name) => name.Split(' ', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() ?? name;
}

/// Runs a game between the two people of a pairing. Each client keeps its own copy of the session and moves it on only
/// from roll lines it read itself and `collargame` notices for the moves a roll can't show, so neither trusts the other's
/// word for a roll. Losses act only on the local player.
public sealed class GamesService
{
    public const string Keyword = "collargame";

    private static readonly TimeSpan InviteLifetime = TimeSpan.FromMinutes(2);
    private static readonly TimeSpan IdleLimit = TimeSpan.FromMinutes(15);
    /// The game drops chat lines sent faster than this; only the roll button's commands are chat.
    private static readonly TimeSpan SendSpacing = TimeSpan.FromSeconds(1.1);
    private const int MaxLog = 40;
    private const string SessionIdAlphabet = "0123456789abcdefghjkmnpqrstvwxyz";

    private readonly PluginConfig config;
    private readonly CommandComposer composer;
    private readonly ChatSender sender;
    private readonly PeerMessenger messenger;
    private readonly StripService strip;
    /// Roll commands only.
    private readonly Queue<string> outbox = new();
    private DateTime lastSentUtc = DateTime.MinValue;

    public GamesService(PluginConfig config, CommandComposer composer, ChatSender sender, PeerMessenger messenger, StripService strip)
    {
        this.config = config;
        this.composer = composer;
        this.sender = sender;
        this.messenger = messenger;
        this.strip = strip;
        messenger.SendResult += OnSendResult;
    }

    /// Why the last outgoing invite didn't reach the other player, until the next invite.
    public string? InviteFailure { get; private set; }

    public GameInvite? Invite { get; private set; }
    public GameSession? Session { get; private set; }

    public bool CanStrip => strip.IsAvailable;

    // ---- Invites

    /// Null when sent, otherwise why it can't be.
    public string? SendInvite(GameKind kind, RollChannel channel, LossRule loss, PromptRating rating, int deathrollStart, GameEnd end, GamePenalty penalty)
    {
        if (Session is not null)
            return "已有游戏正在进行。";
        if (Invite is not null)
            return "已有邀请等待答复。";
        if (config.ActivePairing is not { PeerName: { Length: > 0 } name, PeerWorld: { Length: > 0 } world } pairing)
            return "请先选择配对。";
        if (channel == RollChannel.Party && !InPartyWith(name, world))
            return $"你和 {name} 必须在同一小队才能在小队频道掷骰。";
        if (!GameWords.DeathrollStarts.Contains(deathrollStart))
            deathrollStart = GameWords.DefaultDeathrollStart;
        end = end.For(loss);

        var invite = new GameInvite
        {
            Id = NewSessionId(), PairingId = pairing.Id, PeerName = name, PeerWorld = world, Outgoing = true,
            Kind = kind, Channel = channel, Loss = loss, Rating = rating, DeathrollStart = deathrollStart, End = end,
            Penalty = penalty.For(loss, end), ExpiresAtUtc = DateTime.UtcNow + InviteLifetime,
        };
        var body = $"invite {invite.Id} {GameWords.Kinds[kind]} {GameWords.Channels[channel]} {GameWords.Losses[loss]} {GameWords.Ratings[rating]}";
        if (kind == GameKind.Deathroll)
            body += " " + deathrollStart.ToString(CultureInfo.InvariantCulture);
        body += " " + invite.End.Word;
        if (!invite.Penalty.IsOff)
            body += " " + invite.Penalty.Word;
        Invite = invite;
        InviteFailure = null;
        Send(invite.PairingId, body);
        return null;
    }

    public void WithdrawInvite()
    {
        if (Invite is not { Outgoing: true } invite)
            return;
        Send(invite.PairingId, $"withdraw {invite.Id}");
        Invite = null;
    }

    public void AcceptInvite()
    {
        if (Invite is not { Outgoing: false } invite || Session is not null)
            return;
        Invite = null;
        Send(invite.PairingId, $"accept {invite.Id}");
        Start(invite, Seat.Guest);
    }

    public void DeclineInvite()
    {
        if (Invite is not { Outgoing: false } invite)
            return;
        Invite = null;
        Send(invite.PairingId, $"decline {invite.Id}");
    }

    private void Start(GameInvite invite, Seat me)
    {
        var myName = Plugin.ObjectTable.LocalPlayer?.Name.TextValue ?? "你";
        var session = new GameSession
        {
            Id = invite.Id, PairingId = invite.PairingId, PeerName = invite.PeerName, PeerWorld = invite.PeerWorld,
            MyName = GameSession.FirstName(myName), Me = me, Kind = invite.Kind, Channel = invite.Channel, Loss = invite.Loss,
            Rating = invite.Rating, End = invite.End, Penalty = invite.Penalty,
        };
        session.Rules = GameRules.Create(invite.Kind, session.NameOf, invite.DeathrollStart);
        Session = session;
        AddLog(session, $"{GameWords.Name(invite.Kind)} 开始。回合失败：{GameWords.Name(invite.Loss).ToLowerInvariant()}。结束条件：{invite.End.Describe().ToLowerInvariant()}。惩罚：{invite.Penalty.Describe().ToLowerInvariant()}。{session.NameOf(Seat.Inviter)} 先手。");
        OathboundChat.Print($"与 {invite.PeerName} 的{GameWords.Name(invite.Kind)}游戏已开始。");
    }

    // ---- This player's moves

    /// The roll command for this player's turn, or null when it isn't theirs to roll.
    public string? RollCommand()
    {
        if (Session is not { Over: false } s || s.Rules.ExpectedMax(s.Me) is not { } max)
            return null;
        var number = max.ToString(CultureInfo.InvariantCulture);
        return s.Channel == RollChannel.Party ? $"/dice {number}" : $"/random {number}";
    }

    public void Roll()
    {
        if (RollCommand() is not { } command)
            return;
        // `/dice` rolls in whatever channel is active; a bare `/p` makes that party chat first.
        if (Session?.Channel == RollChannel.Party)
            outbox.Enqueue("/p");
        outbox.Enqueue(command);
    }

    public void Call(bool higher) => Move(s => s.Rules.Call(s.Me, higher), id => $"call {id} {(higher ? "higher" : "lower")}");
    public void Stand() => Move(s => s.Rules.Stand(s.Me), id => $"stand {id}");
    public void Pick(bool dare) => Move(s => s.Rules.Pick(s.Me, dare), id => $"pick {id} {(dare ? "dare" : "truth")}");
    public void Answer(bool done) => Move(s => s.Rules.Answer(s.Me, done), id => $"{(done ? "done" : "refuse")} {id}");

    /// `command` is an already composed Owner command, sent after the prompt only to this player's own Sub.
    public void SendPrompt(string text, string? command = null, string? commandLabel = null)
    {
        var clean = GameDecks.Clean(text);
        if (clean.Length == 0)
            return;
        if (Move(s => s.Rules.Prompt(s.Me, clean), id => $"prompt {id} \"{clean}\"") && Session is { } s)
            SendCommand(s, command, commandLabel);
    }

    /// `body` gets the session id. Applied locally only once it's queued, so both sides apply it.
    private bool Move(Func<GameSession, GameOutcome> action, Func<string, string> body)
    {
        if (Session is not { Over: false } s)
            return false;
        var outcome = action(s);
        if (!outcome.Accepted)
            return false;
        Send(s.PairingId, body(s.Id));
        Apply(s, outcome);
        return true;
    }

    /// To this session's pairing, after the game message; it applies on the Sub's side like any other command, only
    /// within their permissions.
    private void SendCommand(GameSession s, string? command, string? label)
    {
        if (command is not { Length: > 0 } || !IsOwnerOfPeer(s) || config.FindPairingById(s.PairingId) is not { IsPaired: true } pairing)
            return;
        messenger.SendCommand(pairing, composer.Compose(command));
        AddLog(s, $"同时向 {s.NameOf(s.Peer)} 发送了 {label ?? "一条命令"}。");
    }

    public void SendForfeit(string text, string? command = null, string? commandLabel = null)
    {
        if (Session is not { ForfeitsToGive: > 0 } s)
            return;
        var clean = GameDecks.Clean(text);
        if (clean.Length == 0)
            return;
        s.ForfeitsToGive--;
        Send(s.PairingId, $"forfeit {s.Id} \"{clean}\"");
        AddLog(s, $"给 {s.NameOf(s.Peer)} 的惩罚：{clean}");
        SendCommand(s, command, commandLabel);
    }

    public GameCard? DrawForfeit() =>
        Session is { } s ? GameDecks.Draw(config.Games, GameCardKind.Forfeit, PeerIsOwner(s), s.Rating) : null;

    /// A truth or dare for the other player, who is answering.
    public GameCard? DrawPrompt() =>
        Session is { Rules: TruthOrDareRules tod } s ? GameDecks.Draw(config.Games, tod.Dare ? GameCardKind.Dare : GameCardKind.Truth, PeerIsOwner(s), s.Rating) : null;

    /// Whether the other player is the Owner of this pairing.
    private bool PeerIsOwner(GameSession s) => config.FindPairingById(s.PairingId) is { Direction: PairingDirection.SubSide };

    public bool IsOwnerOfPeer(GameSession s) => config.FindPairingById(s.PairingId) is { Direction: PairingDirection.OwnerSide };

    public void Quit() => End("quit", "你退出了游戏。", notifyPeer: true);

    /// Panic always ends the game; the panic revert itself puts the pieces back.
    public void EndForPanic()
    {
        Invite = null;
        End("panic", "紧急停止，游戏已结束。", notifyPeer: true);
        EndPenalty("紧急停止已解除游戏惩罚。");
    }

    public void OnLogout()
    {
        Invite = null;
        if (Session is not { } s)
            return;
        Send(s.PairingId, $"quit {s.Id} logout");
        End("logout", "你已下线，游戏结束。", notifyPeer: false);
    }

    public void OnLogin()
    {
        if (Session is null)
            strip.RestoreStale(config.Games.Penalty is { } penalty && DateTime.UtcNow < penalty.EndsAtUtc ? penalty.SessionIds : []);
    }

    /// The lost game's penalty this player is serving, if any.
    public GamePenaltyRecord? Penalty => config.Games.Penalty;

    // ---- Peer input

    /// A `collargame` notice from this pairing's other player. True when it was one, handled or not.
    public bool HandleFrame(PairingState pairing, string text)
    {
        if (!text.StartsWith(Keyword + " ", StringComparison.OrdinalIgnoreCase))
            return false;
        if (!pairing.IsPaired || pairing.PeerName is not { } name || pairing.PeerWorld is not { } world)
            return true;
        var (verb, rest) = Split(text[Keyword.Length..]);
        var (id, args) = Split(rest);
        if (id.Length == 0)
            return true;

        try
        {
            switch (verb.ToLowerInvariant())
            {
                case "invite":
                    OnInvite(pairing, name, world, id, args);
                    break;
                case "accept" when Invite is { Outgoing: true } mine && mine.Id == id && mine.PairingId == pairing.Id && Session is null:
                    Invite = null;
                    Start(mine, Seat.Inviter);
                    break;
                case "decline" when Invite is { Outgoing: true } mine && mine.Id == id && mine.PairingId == pairing.Id:
                    Invite = null;
                    OathboundChat.Print($"{name} 拒绝了游戏邀请。");
                    break;
                case "withdraw" when Invite is { Outgoing: false } theirs && theirs.Id == id && theirs.PairingId == pairing.Id:
                    Invite = null;
                    break;
                default:
                    if (Session is { } s && s.Id == id && s.PairingId == pairing.Id)
                        OnSessionTell(s, verb.ToLowerInvariant(), args);
                    break;
            }
        }
        catch (Exception ex)
        {
            Plugin.Log.Error(ex, $"Game message \"{verb}\" failed.");
        }
        return true;
    }

    private void OnInvite(PairingState pairing, string name, string world, string id, string args)
    {
        var parts = args.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length < 4
            || !GameWords.TryParse(GameWords.Kinds, parts[0], out GameKind kind)
            || !GameWords.TryParse(GameWords.Channels, parts[1], out RollChannel channel)
            || !GameWords.TryParse(GameWords.Losses, parts[2], out LossRule loss)
            || !GameWords.TryParse(GameWords.Ratings, parts[3], out PromptRating rating))
            return;
        var start = GameWords.DefaultDeathrollStart;
        var end = GameEnd.Never;
        var penalty = GamePenalty.Off;
        foreach (var option in parts.Skip(4))
        {
            if (GameEnd.TryParse(option, out var parsedEnd))
                end = parsedEnd.For(loss);
            else if (GamePenalty.TryParse(option, out var parsedPenalty))
                penalty = parsedPenalty;
            else if (int.TryParse(option, NumberStyles.None, CultureInfo.InvariantCulture, out var n) && GameWords.DeathrollStarts.Contains(n))
                start = n;
        }
        if (Session is not null || Invite is not null)
        {
            Plugin.Log.Information($"Game invite from {name} ignored: a game or invite is already open.");
            return;
        }
        Invite = new GameInvite
        {
            Id = id, PairingId = pairing.Id, PeerName = name, PeerWorld = world, Outgoing = false,
            Kind = kind, Channel = channel, Loss = loss, Rating = rating, DeathrollStart = start, End = end,
            Penalty = penalty.For(loss, end), ExpiresAtUtc = DateTime.UtcNow + InviteLifetime,
        };
        Plugin.NotificationManager.AddNotification(new Notification
        {
            Title = "游戏邀请",
            Content = $"{name} 邀请你玩{GameWords.Name(kind)}（{GameWords.Name(loss).ToLowerInvariant()}{(Invite.Penalty.IsOff ? "" : ", " + Invite.Penalty.Describe().ToLowerInvariant())}）。请在游戏模块回复。",
            Type = NotificationType.Info,
        });
        OathboundChat.Print($"{name} 邀请你玩{GameWords.Name(kind)}。请打开游戏模块接受或拒绝。");
    }

    private void OnSessionTell(GameSession s, string verb, string args)
    {
        s.LastActivityUtc = DateTime.UtcNow;
        var (word, _) = Split(args);
        // Once over, only what settles the last round still counts.
        if (s.Over && verb is not ("forfeit" or "stripped" or "quit"))
            return;
        switch (verb)
        {
            case "call":
                ApplyPeer(s, s.Rules.Call(s.Peer, word.Equals("higher", StringComparison.OrdinalIgnoreCase)), "a call");
                break;
            case "stand":
                ApplyPeer(s, s.Rules.Stand(s.Peer), "停牌");
                break;
            case "pick":
                ApplyPeer(s, s.Rules.Pick(s.Peer, word.Equals("dare", StringComparison.OrdinalIgnoreCase)), "a pick");
                break;
            case "prompt" when Quoted(args) is { } prompt:
                ApplyPeer(s, s.Rules.Prompt(s.Peer, prompt), "题目");
                if (s.Rules is TruthOrDareRules { PromptText: not null } tod && tod.Answerer == s.Me)
                    OathboundChat.Print($"{s.PeerName} 给你的{(tod.Dare ? "大冒险" : "真心话")}：{prompt}");
                break;
            case "done":
            case "refuse":
                ApplyPeer(s, s.Rules.Answer(s.Peer, verb == "done"), "答复");
                break;
            case "forfeit" when Quoted(args) is { } forfeit:
                s.ForfeitsOwed = Math.Max(0, s.ForfeitsOwed - 1);
                AddLog(s, $"给 {s.NameOf(s.Me)} 的惩罚：{forfeit}");
                OathboundChat.Print($"{s.PeerName} 给你的惩罚：{forfeit}");
                Plugin.NotificationManager.AddNotification(new Notification { Title = "惩罚", Content = forfeit, Type = NotificationType.Warning });
                break;
            case "stripped":
                OnPeerStripped(s, word);
                break;
            case "quit":
                End(word, $"{s.PeerName} 结束了游戏（{ReasonText(word)}）。", notifyPeer: false);
                break;
        }
    }

    /// Roll lines from chat, from anyone. Only the two players' rolls in this session's channel matter.
    public void OnRollLine(RollLine roll)
    {
        if (Session is not { Over: false } s || roll.Channel != s.Channel)
            return;
        Seat seat;
        if (roll.Self)
            seat = s.Me;
        else if (roll.Name is not null && SamePeer(s.PeerName, s.PeerWorld, roll.Name, roll.World ?? s.PeerWorld))
            seat = s.Peer;
        else
            return;

        var who = s.NameOf(seat);
        if (s.Rules.ExpectedMax(seat) is not { } expected)
        {
            AddLog(s, $"{who} 掷出的 {roll.Value} 点未计入：{s.Rules.WhyNoRoll(seat)}。");
            return;
        }
        if (roll.Max != expected)
        {
            AddLog(s, $"{who} 掷出的 {roll.Value} 点未计入，掷骰上限应为 {expected}。");
            return;
        }

        Apply(s, s.Rules.Roll(seat, roll.Value));
    }

    private void ApplyPeer(GameSession s, GameOutcome outcome, string what)
    {
        if (!outcome.Accepted)
        {
            MarkOutOfStep(s, $"{s.PeerName} 发送了 {what}，但{outcome.Note}");
            return;
        }
        Apply(s, outcome);
    }

    private void Apply(GameSession s, GameOutcome outcome)
    {
        s.LastActivityUtc = DateTime.UtcNow;
        if (outcome.Note is { } note)
            AddLog(s, note);
        if (outcome.Loser is { } loser)
            Lose(s, loser);
    }

    private void Lose(GameSession s, Seat loser)
    {
        s.Losses[(int)loser]++;
        s.LastLoser = loser;
        AddLog(s, $"{s.NameOf(loser)} 输掉了本轮。");
        if (s.End.Kind == GameEndKind.Rounds && s.Losses[(int)loser] >= s.End.Rounds)
            GameOver(s, loser);
        if (loser == s.Peer)
        {
            if (s.Loss != LossRule.Strip)
                s.ForfeitsToGive++;
            return;
        }

        OathboundChat.Print($"你在{GameWords.Name(s.Kind)}中输了一轮。");
        if (s.Loss != LossRule.Forfeit)
        {
            var slot = strip.StripNext(s.Id, out var skipped);
            Send(s.PairingId, $"stripped {s.Id} {(slot is { } taken ? GearSlots.GameSlotName(taken).Replace(' ', '-') : "none")}");
            if (slot is { } piece)
            {
                s.Stripped[(int)s.Me].Add(StripService.SlotName(piece));
                AddLog(s, $"已脱下你的{StripService.SlotName(piece)}装备。");
            }
            else
            {
                AddLog(s, skipped.Length > 0 ? $"无法脱下装备（{skipped}），改为接受惩罚。" : "已无装备可脱，改为接受惩罚。");
                if (s.Loss == LossRule.Strip)
                    s.ForfeitsOwed++;
                if (s.End.Kind == GameEndKind.OutOfClothes)
                    GameOver(s, s.Me);
            }
        }
        if (s.Loss != LossRule.Strip)
            s.ForfeitsOwed++;
        // After the round's own piece, so the round is paid as it would be without a penalty.
        if (s.GameLoser == s.Me && !s.Penalty.IsOff)
            StartPenalty(s);
    }

    private void OnPeerStripped(GameSession s, string word)
    {
        if (word.Equals("none", StringComparison.OrdinalIgnoreCase))
        {
            AddLog(s, $"{s.NameOf(s.Peer)} 已无装备可脱。");
            if (s.Loss == LossRule.Strip)
                s.ForfeitsToGive++;
            if (s.End.Kind == GameEndKind.OutOfClothes)
                GameOver(s, s.Peer);
            return;
        }
        var piece = word.Replace('-', ' ');
        foreach (var slot in GearSlots.Strippable)
        {
            if (GearSlots.GameSlotName(slot) == piece)
            {
                piece = GearSlots.SlotName(slot);
                break;
            }
        }
        s.Stripped[(int)s.Peer].Add(piece);
        AddLog(s, $"{s.NameOf(s.Peer)} 脱下了{piece}装备。");
    }

    /// Lost, and lost by running out of clothes. Static because GameOver is.
    public static event Action<bool, bool>? GameEnded;

    private static void GameOver(GameSession s, Seat loser)
    {
        if (s.Over)
            return;
        s.GameLoser = loser;
        GameEnded?.Invoke(loser == s.Me, loser == s.Me && s.End.Kind == GameEndKind.OutOfClothes);
        var who = loser == s.Me ? "你" : s.PeerName;
        AddLog(s, $"游戏结束，{s.NameOf(loser)} 输了。");
        if (!s.Penalty.IsOff)
            AddLog(s, $"{s.NameOf(loser)} 被锁定为裸装 {s.Penalty.DescribeLength()}，直到 {DateTime.Now + s.Penalty.Length:HH:mm}。");
        OathboundChat.Print(s.Penalty.IsOff
            ? $"{GameWords.Name(s.Kind)} 已结束，{who} 输了。请在游戏模块结束本局以还原装备。"
            : $"{GameWords.Name(s.Kind)} 已结束，{who} 输了，锁定裸装 {s.Penalty.DescribeLength()}。");
        Plugin.NotificationManager.AddNotification(new Notification
        {
            Title = "游戏结束",
            Content = $"{who} 输掉了{GameWords.Name(s.Kind)}。",
            Type = NotificationType.Info,
        });
    }

    // ---- Penalty

    private void StartPenalty(GameSession s)
    {
        var record = config.Games.Penalty;
        if (record is not null && record.PairingId != s.PairingId)
        {
            EndPenalty(null);
            record = null;
        }
        record ??= config.Games.Penalty = new GamePenaltyRecord { PairingId = s.PairingId };
        if (!record.SessionIds.Contains(s.Id))
            record.SessionIds.Add(s.Id);
        var endsAt = DateTime.UtcNow + s.Penalty.Length;
        if (endsAt > record.EndsAtUtc)
            record.EndsAtUtc = endsAt;
        config.Save();

        var locked = strip.LockNaked(s.Id);
        s.Stripped[(int)s.Me].Clear();
        s.Stripped[(int)s.Me].AddRange(locked.Select(StripService.SlotName));
        OathboundChat.Print($"你输了，裸装状态将锁定至 {record.EndsAtUtc.ToLocalTime():HH:mm}。紧急停止可提前结束。");
        Plugin.Log.Information($"Game {s.Id} penalty started: {locked.Count} slot(s) held until {record.EndsAtUtc:O}.");
    }

    /// Releases the penalty once it's over, or when its pairing ended.
    private void CheckPenalty(DateTime now)
    {
        if (config.Games.Penalty is not { } record)
            return;
        if (config.FindPairingById(record.PairingId) is not { IsPaired: true })
            EndPenalty("配对已结束，游戏惩罚已解除。");
        else if (now >= record.EndsAtUtc && Plugin.ObjectTable.LocalPlayer is not null && strip.IsAvailable)
            EndPenalty("游戏惩罚已结束。");
    }

    private void EndPenalty(string? message)
    {
        if (config.Games.Penalty is not { } record)
            return;
        config.Games.Penalty = null;
        config.Save();
        strip.ReleasePenalty(record.SessionIds);
        if (message is not null)
            OathboundChat.Print(message);
        Plugin.Log.Information("Game penalty released.");
    }

    private void MarkOutOfStep(GameSession s, string why)
    {
        s.OutOfStep = true;
        AddLog(s, $"不同步：{why}。退出游戏即可还原装备。");
    }

    // ---- Every frame

    public void OnFrameworkUpdate()
    {
        var now = DateTime.UtcNow;
        DrainOutbox(now);

        if (Invite is { } invite && (now >= invite.ExpiresAtUtc || config.FindPairingById(invite.PairingId) is not { IsPaired: true }))
        {
            Invite = null;
            if (now >= invite.ExpiresAtUtc)
                OathboundChat.Print(invite.Outgoing ? $"{invite.PeerName} 没有回应你的游戏邀请。" : $"来自 {invite.PeerName} 的游戏邀请已过期。");
        }

        CheckPenalty(now);

        if (Session is not { } s)
            return;
        if (config.FindPairingById(s.PairingId) is not { IsPaired: true })
        {
            End("unpair", "配对结束，游戏已结束。", notifyPeer: false);
            return;
        }
        if (now - s.LastActivityUtc >= IdleLimit)
        {
            End("idle", "连续 15 分钟没有操作，游戏已结束。", notifyPeer: true);
            return;
        }
    }

    private void End(string reason, string message, bool notifyPeer)
    {
        if (Session is not { } s)
            return;
        Session = null;
        if (config.Games.Penalty?.SessionIds.Contains(s.Id) != true)
            strip.RestoreAll(s.Id);
        if (notifyPeer)
            Send(s.PairingId, $"quit {s.Id} {reason}");
        OathboundChat.Print(message);
        Plugin.Log.Information($"Game {s.Id} ended: {reason}.");
    }

    private static string ReasonText(string reason) => reason switch
    {
        "quit" => "对方退出",
        "idle" => "15 分钟无操作",
        "panic" => "panic",
        "logout" => "对方下线",
        "unpair" => "配对结束",
        _ => reason,
    };

    // ---- Helpers

    private void Send(Guid pairingId, string body)
    {
        if (config.FindPairingById(pairingId) is { IsPaired: true } pairing)
            messenger.SendNotice(pairing, composer.ComposeGame(body));
    }

    /// An invite that didn't reach the other player is dropped, with why.
    private void OnSendResult(PeerSendResult result)
    {
        if (Invite is not { Outgoing: true } invite || result.PairingId != invite.PairingId
            || !result.Text.StartsWith(composer.ComposeGame($"invite {invite.Id} "), StringComparison.Ordinal))
            return;
        var why = result.Delivery switch
        {
            PeerDelivery.Offline or PeerDelivery.Held => $"{invite.PeerName} 已离线。",
            PeerDelivery.NeedsUpdate => $"{invite.PeerName} 需要先更新 Oathbound。",
            PeerDelivery.RelayUnreachable => "无法连接 Oathbound 中继服务器。",
            PeerDelivery.OverLimit or PeerDelivery.OverBudget => "Oathbound 中继服务器繁忙，请稍后重试。",
            PeerDelivery.Delivered => null,
            _ => "无法发送邀请。",
        };
        if (why is null)
            return;
        Invite = null;
        InviteFailure = why;
        OathboundChat.Print($"游戏邀请发送失败：{why}");
    }

    private void DrainOutbox(DateTime now)
    {
        if (outbox.Count == 0 || now - lastSentUtc < SendSpacing)
            return;
        sender.SendRoll(outbox.Dequeue());
        lastSentUtc = now;
    }

    private static void AddLog(GameSession s, string text)
    {
        s.Log.Add(new GameLogEntry(DateTime.UtcNow, text));
        if (s.Log.Count > MaxLog)
            s.Log.RemoveAt(0);
    }

    private static bool InPartyWith(string name, string world) =>
        Plugin.PartyList.Any(m => string.Equals(m.Name.TextValue, name, StringComparison.OrdinalIgnoreCase)
            && string.Equals(m.World.Value.Name.ExtractText(), world, StringComparison.OrdinalIgnoreCase));

    private static bool SamePeer(string name, string world, string otherName, string otherWorld) =>
        string.Equals(name, otherName, StringComparison.OrdinalIgnoreCase) && string.Equals(world, otherWorld, StringComparison.OrdinalIgnoreCase);

    private static (string First, string Remainder) Split(string text)
    {
        var trimmed = text.Trim();
        var space = trimmed.IndexOf(' ');
        return space < 0 ? (trimmed, "") : (trimmed[..space], trimmed[(space + 1)..].Trim());
    }

    private static string? Quoted(string args)
    {
        var start = args.IndexOf('"');
        var end = args.LastIndexOf('"');
        if (start < 0 || end <= start)
            return null;
        var text = GameDecks.Clean(args[(start + 1)..end]);
        return text.Length > 0 ? text : null;
    }

    private static bool TryNumbers(string args, out int value, out int max)
    {
        var parts = args.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        max = 0;
        value = 0;
        return parts.Length == 2
            && int.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out value)
            && int.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out max);
    }

    private static string NewSessionId() =>
        string.Create(6, 0, (span, _) =>
        {
            for (var i = 0; i < span.Length; i++)
                span[i] = SessionIdAlphabet[RandomNumberGenerator.GetInt32(SessionIdAlphabet.Length)];
        });
}
