using System;
using System.Collections.Generic;
using System.Linq;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Dalamud.Interface.Utility.Raii;
using Glamourer.Api.Enums;
using Oathbound.Plugin.Config;
using Oathbound.Plugin.Games;

namespace Oathbound.Plugin.UI;

/// Games with the other person of the active pairing: the invite, the running game, and each player's own settings.
public sealed partial class ModuleWindow
{
    private static readonly GameKind[] GameKinds = [GameKind.Deathroll, GameKind.HighRoll, GameKind.HigherLower, GameKind.TwentyOne, GameKind.TruthOrDare];
    private static readonly LossRule[] LossRules = [LossRule.Strip, LossRule.Forfeit, LossRule.Both];
    private static readonly PromptRating[] PromptRatings = [PromptRating.Mild, PromptRating.Spicy, PromptRating.Explicit];
    private static readonly ApiEquipSlot[] StrippableSlots =
    [
        ApiEquipSlot.Head, ApiEquipSlot.Body, ApiEquipSlot.Hands, ApiEquipSlot.Legs, ApiEquipSlot.Feet,
        ApiEquipSlot.Ears, ApiEquipSlot.Neck, ApiEquipSlot.Wrists, ApiEquipSlot.RFinger, ApiEquipSlot.LFinger,
    ];

    private GameKind newGameKind;
    private string? gameInviteError;
    private string gamePromptText = "";
    private string gameForfeitText = "";
    private GameCommand? gamePromptCommand;
    private GameCommand? gameForfeitCommand;
    private GameCommand? newCardCommand;

    /// An Owner command to send with a dare or forfeit, composed as a favorite would be.
    private readonly record struct GameCommand(string Label, string Command);
    private static readonly string[] CardKindNames = ["真心话", "大冒险", "惩罚"];
    private GameCardKind newCardKind;
    private GameCardFor newCardFor;
    private PromptRating newCardRating;
    private string newCardText = "";

    private void DrawGamesModule()
    {
        IconGlyph.WrappedDisabled("与当前配对伙伴一起游戏。双方都可能输，惩罚只影响输家的角色。紧急停止会结束游戏并还原装备。");

        var games = plugin.Games;
        if (games.Penalty is { } penalty)
            Status.Line(StatusKind.Caution, $"你输掉了游戏，还需保持裸装 {TimeText.Duration(penalty.EndsAtUtc - DateTime.UtcNow)}。紧急停止可提前结束。");
        if (games.Session is { } session)
        {
            using (Section.Begin("gamesSession", $"与 {session.PeerName} 玩{GameWords.Name(session.Kind)}"))
                DrawGameSession(games, session);
        }
        else
        {
            using (Section.Begin("gamesInvite", "开始游戏"))
                DrawGameInvite(games);
        }

        using (Section.Begin("gamesStrip", "你的脱衣顺序"))
            DrawStripOrder();
        using (Section.Begin("gamesDecks", "你的卡牌"))
            DrawGameCards();
    }

    private void DrawGameInvite(GamesService games)
    {
        var config = plugin.Configuration.Games;
        if (games.Invite is { Outgoing: false } incoming)
        {
            Status.Line(StatusKind.Caution, $"{incoming.PeerName} 邀请你玩{GameWords.Name(incoming.Kind)}。");
            IconGlyph.WrappedDisabled(DescribeTerms(incoming.Kind, incoming.Channel, incoming.Loss, incoming.Rating, incoming.DeathrollStart, incoming.End, incoming.Penalty));
            IconGlyph.WrappedDisabled("接受即同意本局的失败规则。每次脱衣会移除自己角色的一件装备，游戏结束或紧急停止时全部还原。");
            if (!incoming.Penalty.IsOff)
                Status.Line(StatusKind.Caution, $"惩罚：输家将按脱衣顺序移除所有列出的装备，游戏结束后仍保持裸装 {incoming.Penalty.DescribeLength()}。紧急停止可提前结束。");
            if (incoming.Loss != LossRule.Forfeit && !games.CanStrip)
                Status.Line(StatusKind.Error, "Glamourer 不可用，脱衣将改为接受惩罚。");
            if (ImGui.Button("接受"))
                games.AcceptInvite();
            ImGui.SameLine();
            if (ImGui.Button("拒绝"))
                games.DeclineInvite();
            ImGui.SameLine();
            IconGlyph.WrappedDisabled($"{Math.Max(0, (int)(incoming.ExpiresAtUtc - DateTime.UtcNow).TotalSeconds)} 秒后过期。");
            return;
        }
        if (games.Invite is { Outgoing: true } outgoing)
        {
            IconGlyph.WrappedDisabled($"等待 {outgoing.PeerName} 回应你的{GameWords.Name(outgoing.Kind)}邀请（{Math.Max(0, (int)(outgoing.ExpiresAtUtc - DateTime.UtcNow).TotalSeconds)} 秒）。");
            if (ImGui.Button("撤回"))
                games.WithdrawInvite();
            return;
        }

        if (plugin.Configuration.ActivePairing is not { } pairing)
        {
            Status.Line(StatusKind.Caution, "请先在顶部选择配对。");
            return;
        }

        var kind = (int)newGameKind;
        Layout.ItemWidth(180);
        if (ImGui.Combo("游戏##gameKind", ref kind, GameKinds.Select(GameWords.Name).ToArray(), GameKinds.Length))
            newGameKind = GameKinds[kind];
        IconGlyph.WrappedDisabled(GameRulesText(newGameKind));

        var save = false;
        var channel = (int)config.LastChannel;
        Layout.ItemWidth(180);
        if (ImGui.Combo("掷骰记录##gameChannel", ref channel, ["附近（/random）", "小队（/dice）"], 2))
        {
            config.LastChannel = (RollChannel)channel;
            save = true;
        }
        IconGlyph.HelpMarker("附近掷骰结果周围玩家可见。小队掷骰仅在队内显示，需要双方同队。点击掷骰会先切换至小队频道（/p）。手动输入 /dice 时也请使用小队频道。");
        if (newGameKind == GameKind.Deathroll)
        {
            var start = Array.IndexOf(GameWords.DeathrollStarts, config.LastDeathrollStart);
            if (start < 0)
                start = Array.IndexOf(GameWords.DeathrollStarts, GameWords.DefaultDeathrollStart);
            Layout.ItemWidth(180);
            if (ImGui.Combo("起始点数##deathrollStart", ref start, GameWords.DeathrollStarts.Select(n => n.ToString()).ToArray(), GameWords.DeathrollStarts.Length))
            {
                config.LastDeathrollStart = GameWords.DeathrollStarts[start];
                save = true;
            }
        }
        var loss = (int)config.LastLossRule;
        Layout.ItemWidth(180);
        if (ImGui.Combo("回合失败##gameLoss", ref loss, LossRules.Select(DescribeLoss).ToArray(), LossRules.Length))
        {
            config.LastLossRule = (LossRule)loss;
            save = true;
        }
        IconGlyph.HelpMarker("脱衣会按输家设定的顺序移除一件装备。惩罚由赢家选取角色扮演卡。无装备可脱时改为接受惩罚。");
        var rating = (int)config.LastRating;
        Layout.ItemWidth(180);
        if (ImGui.Combo("卡牌尺度上限##gameRating", ref rating, PromptRatings.Select(GameWords.Name).ToArray(), PromptRatings.Length))
        {
            config.LastRating = (PromptRating)rating;
            save = true;
        }
        IconGlyph.HelpMarker("双方在本局可以抽取的最大卡牌尺度。");
        var end = new GameEnd(config.LastEndKind, config.LastEndRounds).For(config.LastLossRule);
        var endChoices = GameEnd.Choices(config.LastLossRule);
        var endIndex = Math.Max(0, Array.IndexOf(endChoices, end));
        Layout.ItemWidth(180);
        if (ImGui.Combo("结束条件##gameEnd", ref endIndex, endChoices.Select(e => e.Describe()).ToArray(), endChoices.Length))
        {
            end = endChoices[endIndex];
            config.LastEndKind = end.Kind;
            config.LastEndRounds = end.Rounds;
            save = true;
        }
        IconGlyph.HelpMarker("无衣可脱：没有装备可脱时再输一轮即输掉游戏。无论哪种规则，结束前仍可指定最后一次惩罚。");
        var penalty = GamePenalty.Off;
        if (GamePenalty.Allowed(config.LastLossRule, end))
        {
            penalty = new GamePenalty(config.LastPenaltyMinutes).For(config.LastLossRule, end);
            var penaltyIndex = Math.Max(0, Array.IndexOf(GamePenalty.MinuteChoices, penalty.Minutes));
            Layout.ItemWidth(180);
            if (ImGui.Combo("惩罚##gamePenalty", ref penaltyIndex, GamePenalty.MinuteChoices.Select(m => new GamePenalty(m).Describe()).ToArray(), GamePenalty.MinuteChoices.Length))
            {
                penalty = new GamePenalty(GamePenalty.MinuteChoices[penaltyIndex]);
                config.LastPenaltyMinutes = penalty.Minutes;
                save = true;
            }
            IconGlyph.HelpMarker("输家将移除脱衣顺序中剩余的所有装备，游戏结束后仍保持裸装指定时长。离线期间继续计时，紧急停止可提前结束。");
        }
        if (save)
            plugin.Configuration.Save();

        if (ImGui.Button($"邀请 {pairing.PeerName}"))
            gameInviteError = games.SendInvite(newGameKind, config.LastChannel, config.LastLossRule, config.LastRating, config.LastDeathrollStart, end, penalty);
        if ((gameInviteError ?? games.InviteFailure) is { } inviteProblem)
            Status.Line(StatusKind.Error, inviteProblem);
    }

    private void DrawGameSession(GamesService games, GameSession s)
    {
        IconGlyph.WrappedDisabled(DescribeTerms(s.Kind, s.Channel, s.Loss, s.Rating, null, s.End, s.Penalty));
        ImGui.TextUnformatted($"失败回合数 · {s.NameOf(s.Me)}：{s.Losses[(int)s.Me]}，{s.NameOf(s.Peer)}：{s.Losses[(int)s.Peer]}");
        if (s.Loss != LossRule.Forfeit)
        {
            IconGlyph.WrappedDisabled($"{s.NameOf(s.Me)} 脱下了 {Pieces(s, s.Me)}，{s.NameOf(s.Peer)} 脱下了 {Pieces(s, s.Peer)}。");
        }

        ImGui.Spacing();
        if (s.GameLoser is { } gameLoser)
            Status.Line(StatusKind.Caution, s.Penalty.IsOff
                ? $"游戏结束，{s.NameOf(gameLoser)} 输了。结束游戏即可还原全部装备。"
                : $"游戏结束，{s.NameOf(gameLoser)} 输了，还需保持裸装 {s.Penalty.DescribeLength()}。");
        else
        {
            IconGlyph.WrappedColored(s.Rules.IsTurnOf(s.Me) ? Theme.AccentHover : Theme.TextMuted, s.Rules.Status());
            if (s.OutOfStep)
                Status.Line(StatusKind.Caution, $"你和 {s.PeerName} 的游戏进度不同步。退出游戏即可还原全部装备。");
            DrawGameActions(games, s);
        }
        DrawForfeits(games, s);
        DrawGameFollowUp(games, s);

        ImGui.Spacing();
        using (var log = ImRaii.Child("gameLog", new System.Numerics.Vector2(-1, Layout.Scaled(140)), true))
        {
            if (log)
            {
                foreach (var entry in s.Log)
                    IconGlyph.WrappedDisabled(entry.Text);
                if (ImGui.GetScrollY() >= ImGui.GetScrollMaxY())
                    ImGui.SetScrollHereY(1f);
            }
        }
        if (ImGui.Button(s.Over ? "结束游戏" : "退出游戏"))
            games.Quit();
        IconGlyph.HelpMarker(s.Penalty.IsOff
            ? "为双方结束游戏并还原所有移除的装备。"
            : "为双方结束游戏并还原装备，但输家会保持裸装直至惩罚结束。");
    }

    private void DrawGameActions(GamesService games, GameSession s)
    {
        var command = games.RollCommand();
        // Truth or Dare only rolls between rounds; its other buttons stand in for it the rest of the time.
        if (command is not null || s.Kind != GameKind.TruthOrDare)
        {
            using (ImRaii.Disabled(command is null))
            {
                if (ImGui.Button(command is null ? "掷骰" : $"掷骰（{command}）"))
                    games.Roll();
            }
            if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
                ImGui.SetTooltip("为当前回合掷骰，也可手动输入同一命令。");
        }

        switch (s.Rules)
        {
            case HigherLowerRules hilo when hilo.CanCall(s.Me):
                ImGui.SameLine();
                if (ImGui.Button("更高"))
                    games.Call(true);
                ImGui.SameLine();
                if (ImGui.Button("更低"))
                    games.Call(false);
                break;
            case TwentyOneRules twentyOne:
                IconGlyph.WrappedDisabled($"{s.NameOf(s.Me)}: {twentyOne.Total(s.Me)}{(twentyOne.HasStood(s.Me) ? " （已停牌）" : "")}. {s.NameOf(s.Peer)}: {twentyOne.Total(s.Peer)}{(twentyOne.HasStood(s.Peer) ? " （已停牌）" : "")}.");
                using (ImRaii.Disabled(!twentyOne.CanStand(s.Me)))
                {
                    if (ImGui.Button("停牌"))
                        games.Stand();
                }
                break;
            case TruthOrDareRules tod:
                DrawTruthOrDare(games, s, tod);
                break;
        }
    }

    private void DrawTruthOrDare(GamesService games, GameSession s, TruthOrDareRules tod)
    {
        if (tod.CanPick(s.Me))
        {
            if (ImGui.Button("真心话"))
                games.Pick(false);
            ImGui.SameLine();
            if (ImGui.Button("大冒险"))
                games.Pick(true);
        }
        else if (tod.CanPrompt(s.Me))
        {
            Layout.ItemWidth(320);
            ImGui.InputTextWithHint("##gamePrompt", tod.Dare ? "编写大冒险" : "编写问题", ref gamePromptText, GameDecks.MaxTextLength);
            ImGui.SameLine();
            if (ImGui.Button("抽牌##gamePromptDraw") && games.DrawPrompt() is { } card)
            {
                gamePromptText = card.Text;
                gamePromptCommand = CardCommand(card);
            }
            if (ImGui.IsItemHovered())
                ImGui.SetTooltip($"从自己的卡牌中随机选择符合本局尺度的{(tod.Dare ? "大冒险" : "真心话")}。");
            ImGui.SameLine();
            var command = tod.Dare ? DrawSendWithCommand(games, s, "gamePromptCommand", gamePromptCommand, v => gamePromptCommand = v) : null;
            using (ImRaii.Disabled(GameDecks.Clean(gamePromptText).Length == 0 || command is { Fits: false }))
            {
                if (ImGui.Button("发送##gamePromptSend"))
                {
                    games.SendPrompt(gamePromptText, command?.Command, gamePromptCommand?.Label);
                    gamePromptText = "";
                    gamePromptCommand = null;
                }
            }
        }
        else if (tod.CanAnswer(s.Me))
        {
            if (ImGui.Button("已完成"))
                games.Answer(true);
            ImGui.SameLine();
            if (ImGui.Button("拒绝"))
                games.Answer(false);
            IconGlyph.HelpMarker("拒绝则本回合判负。");
        }
    }

    private void DrawForfeits(GamesService games, GameSession s)
    {
        if (s.ForfeitsOwed > 0)
            Status.Line(StatusKind.Caution, $"{s.PeerName} 正在为你选择惩罚。");
        if (s.ForfeitsToGive <= 0)
            return;
        ImGui.Spacing();
        IconGlyph.WrappedColored(Theme.AccentHover, $"为 {s.PeerName} 选择惩罚{(s.ForfeitsToGive > 1 ? $" （尚欠 {s.ForfeitsToGive} 次）" : "")}。");
        Layout.ItemWidth(320);
        ImGui.InputTextWithHint("##gameForfeit", "编写惩罚", ref gameForfeitText, GameDecks.MaxTextLength);
        ImGui.SameLine();
        if (ImGui.Button("抽牌##gameForfeitDraw") && games.DrawForfeit() is { } card)
        {
            gameForfeitText = card.Text;
            gameForfeitCommand = CardCommand(card);
        }
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip("从自己的卡牌中随机选择符合本局尺度的惩罚。");
        ImGui.SameLine();
        var command = DrawSendWithCommand(games, s, "gameForfeitCommand", gameForfeitCommand, v => gameForfeitCommand = v);
        using (ImRaii.Disabled(GameDecks.Clean(gameForfeitText).Length == 0 || command is { Fits: false }))
        {
            if (ImGui.Button("发送##gameForfeitSend"))
            {
                games.SendForfeit(gameForfeitText, command?.Command, gameForfeitCommand?.Label);
                gameForfeitText = "";
                gameForfeitCommand = null;
            }
        }
    }

    private const string CardCommandPurpose = "以对方主人的身份抽到此牌时一并发送，仅在对方授权范围内生效。";

    private static GameCommand? CardCommand(GameCard card) =>
        card.Command is { Length: > 0 } command ? new GameCommand(card.CommandLabel ?? command, command) : null;

    /// The Owner's command picker beside Send, and the command to send with it. Null for a Sub, or with no command
    /// picked. It goes to the session's pairing.
    private (string Command, bool Fits)? DrawSendWithCommand(GamesService games, GameSession s, string id, GameCommand? attached, Action<GameCommand?> set)
    {
        if (!games.IsOwnerOfPeer(s))
        {
            if (attached is not null)
                set(null);
            return null;
        }
        DrawGameCommandPicker(id, attached, set, $"一并发送给 {s.PeerName}，仅在对方授权范围内生效。");
        ImGui.SameLine();
        if (attached is not { } picked)
            return null;
        return (picked.Command, Commands.CommandSelector.Fits(picked.Command));
    }

    /// A button naming the attached command that opens the command picker, and a clear button once one is attached.
    private void DrawGameCommandPicker(string id, GameCommand? current, Action<GameCommand?> set, string purpose)
    {
        var label = current is { } attached ? $"+ {attached.Label}" : "+ 命令…";
        var maxWidth = Layout.Scaled(180);
        var text = label;
        while (text.Length > 4 && ImGui.CalcTextSize(text).X + ImGui.GetStyle().FramePadding.X * 2 > maxWidth)
            text = text[..^2];
        if (text != label)
            text = text.TrimEnd() + "...";
        if (ImGui.Button($"{text}##{id}"))
            plugin.CommandPickerWindow.Open(purpose, cmd => set(new GameCommand(cmd.Label, OwnerMoodleOverride.ForFavoriteSend(plugin.Configuration, cmd))));
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip(current is { } shown ? $"{shown.Label}\n\n{purpose}\n点击更改。" : $"可选：附加一条已保存的命令。\n{purpose}");
        if (current is null)
            return;
        ImGui.SameLine(0, ImGui.GetStyle().ItemInnerSpacing.X);
        using (ImRaii.PushId($"clear_{id}"))
        {
            if (IconGlyph.Button(FontAwesomeIcon.Times, new System.Numerics.Vector2(ImGui.GetFrameHeight(), ImGui.GetFrameHeight())))
                set(null);
        }
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip("移除命令");
    }

    /// The Owner's favorites after their Sub loses, applied like from any other module: only within permissions.
    private void DrawGameFollowUp(GamesService games, GameSession s)
    {
        if (s.LastLoser != s.Peer || !games.IsOwnerOfPeer(s))
            return;
        var favorites = QuickAccessMenu.CategorizedFavorites(plugin.Configuration.QuickCommands);
        if (favorites.Count == 0 || !ImGui.CollapsingHeader("追加命令##gameFollowUp"))
            return;
        var pairing = plugin.Configuration.FindPairingById(s.PairingId);
        foreach (var (label, commands) in favorites)
        {
            ImGui.TextDisabled(label);
            foreach (var cmd in commands)
            {
                SendButton.Draw(plugin, new SendSpec($"gameFollow{label}{cmd.Command}", cmd.Label)
                {
                    Command = OwnerMoodleOverride.ForFavoriteSend(plugin.Configuration, cmd),
                    Pairing = pairing,
                    BlockedReason = pairing is null ? SendReadiness.NoSubReason : null,
                });
                ImGui.SameLine();
            }
            ImGui.NewLine();
        }
    }

    private void DrawStripOrder()
    {
        var games = plugin.Configuration.Games;
        IconGlyph.WrappedDisabled("输掉脱衣回合时，会按列表顺序脱下你正在穿戴的第一件装备。受束缚、锁定或项圈占用的部位会跳过。");
        if (!plugin.Games.CanStrip)
            Status.Line(StatusKind.Error, "Glamourer 不可用，脱衣将改为接受惩罚。");
        var changed = false;
        for (var i = 0; i < games.StripOrder.Count; i++)
        {
            var slot = games.StripOrder[i];
            using var id = ImRaii.PushId($"strip{i}");
            using (ImRaii.Disabled(i == 0))
            {
                if (ImGui.ArrowButton("##up", ImGuiDir.Up))
                {
                    (games.StripOrder[i - 1], games.StripOrder[i]) = (slot, games.StripOrder[i - 1]);
                    changed = true;
                }
            }
            ImGui.SameLine();
            using (ImRaii.Disabled(i == games.StripOrder.Count - 1))
            {
                if (ImGui.ArrowButton("##down", ImGuiDir.Down))
                {
                    (games.StripOrder[i + 1], games.StripOrder[i]) = (slot, games.StripOrder[i + 1]);
                    changed = true;
                }
            }
            ImGui.SameLine();
            ImGui.TextUnformatted($"{i + 1}. {StripService.SlotName(slot)}");
            ImGui.SameLine();
            if (ImGui.SmallButton("移除"))
            {
                games.StripOrder.RemoveAt(i);
                changed = true;
                break;
            }
        }
        var missing = StrippableSlots.Where(s => !games.StripOrder.Contains(s)).ToArray();
        if (missing.Length > 0)
        {
            Layout.ItemWidth(160);
            using var combo = ImRaii.Combo("##stripAdd", "添加部件");
            if (combo)
            {
                foreach (var slot in missing)
                {
                    if (ImGui.Selectable(StripService.SlotName(slot)))
                    {
                        games.StripOrder.Add(slot);
                        changed = true;
                    }
                }
            }
        }
        if (changed)
            plugin.Configuration.Save();
    }

    private void DrawGameCards()
    {
        var games = plugin.Configuration.Games;
        IconGlyph.WrappedDisabled("在游戏中抽取真心话、大冒险或惩罚卡。卡牌仅自己可见，抽取并发送后对方才能看到内容。主人可在大冒险或惩罚中附加已保存的命令。");
        var changed = false;

        if (ImGui.CollapsingHeader($"你的卡牌（{games.Cards.Count}）##gameOwnCards"))
        {
            Layout.ItemWidth(100);
            var kind = (int)newCardKind;
            if (ImGui.Combo("##newCardKind", ref kind, CardKindNames, CardKindNames.Length))
                newCardKind = (GameCardKind)kind;
            ImGui.SameLine();
            Layout.ItemWidth(100);
            var who = (int)newCardFor;
            if (ImGui.Combo("##newCardFor", ref who, ["不限身份", "仅主人", "仅服从者"], 3))
                newCardFor = (GameCardFor)who;
            ImGui.SameLine();
            Layout.ItemWidth(100);
            var rating = (int)newCardRating;
            if (ImGui.Combo("##newCardRating", ref rating, PromptRatings.Select(GameWords.Name).ToArray(), PromptRatings.Length))
                newCardRating = (PromptRating)rating;
            Layout.ItemWidth(320);
            ImGui.InputTextWithHint("##newCardText", "卡牌文本", ref newCardText, GameDecks.MaxTextLength);
            var takesCommand = newCardKind != GameCardKind.Truth;
            if (takesCommand)
            {
                ImGui.SameLine();
                DrawGameCommandPicker("newCardCommand", newCardCommand, v => newCardCommand = v, CardCommandPurpose);
            }
            ImGui.SameLine();
            using (ImRaii.Disabled(GameDecks.Clean(newCardText).Length == 0))
            {
                if (ImGui.Button("添加##newCard"))
                {
                    var attached = takesCommand ? newCardCommand : null;
                    games.Cards.Add(new GameCard
                    {
                        Kind = newCardKind, For = newCardFor, Rating = newCardRating, Text = GameDecks.Clean(newCardText),
                        Command = attached?.Command, CommandLabel = attached?.Label,
                    });
                    newCardText = "";
                    newCardCommand = null;
                    changed = true;
                }
            }

            foreach (var card in games.Cards.ToList())
            {
                using var id = ImRaii.PushId(card.Id);
                ImGui.TextDisabled($"{CardKindNames[(int)card.Kind]}，{GameWords.Name(card.Rating).ToLowerInvariant()}{ForText(card.For)}");
                ImGui.SameLine();
                var text = card.Text;
                Layout.ItemWidth(300);
                if (ImGui.InputText("##cardText", ref text, GameDecks.MaxTextLength))
                {
                    card.Text = GameDecks.Clean(text);
                    changed = true;
                }
                if (card.Kind != GameCardKind.Truth)
                {
                    ImGui.SameLine();
                    var config = plugin.Configuration;
                    DrawGameCommandPicker("cardCommand", CardCommand(card), v =>
                    {
                        card.Command = v?.Command;
                        card.CommandLabel = v?.Label;
                        config.Save();
                    }, CardCommandPurpose);
                }
                ImGui.SameLine();
                if (ConfirmDelete.Button("deleteCard", card.Text.Length > 40 ? card.Text[..40] + "…" : card.Text, small: true))
                {
                    games.Cards.Remove(card);
                    changed = true;
                }
            }
        }

        if (ImGui.CollapsingHeader($"初始卡牌（{GameDecks.Starter.Count}）##gameStarterCards"))
        {
            IconGlyph.WrappedDisabled("取消勾选后不会抽到此牌。");
            foreach (var card in GameDecks.Starter)
            {
                var on = !games.DisabledStarterCards.Contains(card.Id);
                if (ImGui.Checkbox($"##{card.Id}", ref on))
                {
                    if (on)
                        games.DisabledStarterCards.Remove(card.Id);
                    else
                        games.DisabledStarterCards.Add(card.Id);
                    changed = true;
                }
                ImGui.SameLine();
                ImGui.TextDisabled($"{CardKindNames[(int)card.Kind]}，{GameWords.Name(card.Rating).ToLowerInvariant()}{ForText(card.For)}:");
                ImGui.SameLine();
                ImGui.TextWrapped(card.Text);
            }
        }
        if (changed)
            plugin.Configuration.Save();
    }

    private static string ForText(GameCardFor who) => who switch
    {
        GameCardFor.Owner => "，仅主人",
        GameCardFor.Sub => "，仅服从者",
        _ => "",
    };

    private static string Pieces(GameSession s, Seat seat) =>
        s.Stripped[(int)seat].Count == 0 ? "暂无" : string.Join(", ", s.Stripped[(int)seat]);

    private static string DescribeLoss(LossRule rule) => rule switch
    {
        LossRule.Strip => "脱下一件装备",
        LossRule.Forfeit => "接受惩罚",
        _ => "脱下一件装备并接受惩罚",
    };

    private static string DescribeTerms(GameKind kind, RollChannel channel, LossRule loss, PromptRating rating, int? deathrollStart, GameEnd end, GamePenalty penalty)
    {
        var parts = new System.Collections.Generic.List<string>();
        parts.Add(channel == RollChannel.Party ? "在小队频道掷骰" : "在附近掷骰");
        if (kind == GameKind.Deathroll && deathrollStart is { } start)
            parts.Add($"起始点数 {start}");
        parts.Add($"回合失败：{DescribeLoss(loss).ToLowerInvariant()}");
        parts.Add($"卡牌尺度上限 {GameWords.Name(rating).ToLowerInvariant()}");
        parts.Add($"ends: {end.Describe().ToLowerInvariant()}");
        if (!penalty.IsOff)
            parts.Add($"本局输家：{penalty.Describe().ToLowerInvariant()}");
        return string.Join(", ", parts) + ".";
    }

    private static string GameRulesText(GameKind kind) => kind switch
    {
        GameKind.Deathroll => "轮流掷骰，上次点数为本次上限。掷出 1 的一方输掉本轮。",
        GameKind.HighRoll => "双方掷骰，上限 999。点数低的一方输，平局重掷。",
        GameKind.HigherLower => "猜下一次掷骰（上限 100）比当前点数高还是低。猜错则输，猜对则交给对方并增加连续次数。",
        GameKind.TwentyOne => "要牌可增加最多 10 点，也可停牌。超过 21 点立即判负，否则总点数较低者输。",
        _ => "双方掷骰，上限 999。点数低的一方选真心话或大冒险，赢家出题或抽牌。拒绝则输掉本轮。",
    };
}
