using System;
using System.Linq;
using System.Numerics;
using Oathbound.Plugin.Commands;
using Oathbound.Plugin.Config;
using Oathbound.Plugin.Relay;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Dalamud.Interface.Utility;
using Dalamud.Interface.Utility.Raii;
using Dalamud.Interface.Windowing;

namespace Oathbound.Plugin.UI;

/// The main window: character/pairing header and the nav grid. Module content opens in ModuleWindow.
/// No panic button on purpose - panic is the typed /obpanic safeword, so it can't be hit by accident.
public class CollarWindow : Window, IDisposable
{
    private readonly Plugin plugin;
    private readonly ModuleWindow moduleWindow;

    public void OpenMainWindow() => IsOpen = true;


    /// Armed by the first click until this time; a second click before it sends.
    private DateTime revertAllConfirmUntil = DateTime.MinValue;
    private bool revealSafeword;

    private static readonly (string Id, FontAwesomeIcon Icon, string Tooltip)[] NavItems =
    [
        ("title", FontAwesomeIcon.Heading, "称号"),
        ("outfit", FontAwesomeIcon.Tshirt, "套装"),
        ("animation", FontAwesomeIcon.TheaterMasks, "动画"),
        ("moodles", FontAwesomeIcon.Smile, "Moodles"),
        ("restraints", FontAwesomeIcon.Handcuffs, "束缚"),
        ("toycontrol", FontAwesomeIcon.Plug, "玩具控制"),
        ("customtriggers", FontAwesomeIcon.BoltLightning, "自定义触发器"),
        ("collar", FontAwesomeIcon.Lock, "项圈"),
        ("follow", FontAwesomeIcon.Link, "跟随 / 牵引"),
        ("cage", FontAwesomeIcon.Dungeon, "笼子"),
        ("games", FontAwesomeIcon.Dice, "游戏"),
        ("rulebook", FontAwesomeIcon.Book, "规则手册"),
        ("reactions", FontAwesomeIcon.Magic, "反应"),
        ("sync", FontAwesomeIcon.CloudDownloadAlt, "同步"),
        ("achievements", FontAwesomeIcon.Trophy, "成就"),
        ("lookingforpair", FontAwesomeIcon.Heart, "寻找伙伴"),
    ];

    public CollarWindow(Plugin plugin, ModuleWindow moduleWindow) : base("Oathbound###CollarWindow")
    {
        this.plugin = plugin;
        this.moduleWindow = moduleWindow;

        TitleBarButtons.Add(new TitleBarButton
        {
            Icon = FontAwesomeIcon.Cog,
            Click = _ => plugin.ToggleSettingsUi(),
            ShowTooltip = () => ImGui.SetTooltip("设置"),
        });
        TitleBarButtons.Add(new TitleBarButton
        {
            Icon = FontAwesomeIcon.QuestionCircle,
            Click = _ => plugin.Tutorial.StartOverview(plugin.Configuration.ResolveActiveDirection()),
            ShowTooltip = () => ImGui.SetTooltip("Oathbound 使用指南"),
        });
        TitleBarButtons.Add(new TitleBarButton
        {
            Icon = FontAwesomeIcon.LifeRing,
            Click = _ => HelpLinks.RequestOpen(),
            ShowTooltip = () => ImGui.SetTooltip("帮助与问题反馈"),
        });
        // FavoritesWindow, not QuickAccessMenu's popup, whose links only make sense outside the main window.
        TitleBarButtons.Add(new TitleBarButton
        {
            Icon = FontAwesomeIcon.Star,
            Click = _ => plugin.FavoritesWindow.IsOpen = true,
            ShowTooltip = () => ImGui.SetTooltip("收藏夹"),
        });
    }

    public void Dispose() { }

    /// Where last frame's content ended, from the window's top edge (so it already includes the title bar); PreDraw
    /// adds the bottom padding.
    private float lastContentHeight = 400f;

    private const float MinWidth = 465f;

    /// Height is pinned to the content in both directions; a grow-only version let one bad first-frame
    /// measurement stick. Set explicitly because SizeConstraints doesn't resize a size persisted in imgui.ini.
    public override void PreDraw()
    {
        Theme.PushWindowStyle();
        var height = lastContentHeight + ImGui.GetStyle().WindowPadding.Y;
        // Dalamud multiplies SizeConstraints by the global scale, but `height` is already measured in screen pixels.
        var scale = ImGuiHelpers.GlobalScale;
        SizeConstraints = new WindowSizeConstraints { MinimumSize = new Vector2(MinWidth, height / scale), MaximumSize = new Vector2(float.MaxValue, height / scale) };

        var minWidth = MinWidth * scale;
        if (LastSize.Y > 0 && (Math.Abs(LastSize.Y - height) > 0.5f || LastSize.X < minWidth))
            ImGui.SetNextWindowSize(new Vector2(Math.Max(LastSize.X, minWidth), height), ImGuiCond.Always);
    }

    public override void PostDraw() => Theme.PopWindowStyle();

    /// Read by SubControlWindow to dock against this window.
    public Vector2 LastPosition { get; private set; }
    public Vector2 LastSize { get; private set; }

    public override void Draw()
    {
        LastPosition = ImGui.GetWindowPos();
        LastSize = ImGui.GetWindowSize();

        // Title-bar buttons aren't ImGui items, so their areas are reported by position: the close button and our four
        // (cog among them), and the star, added last and so drawn leftmost.
        var titleBarHeight = ImGui.GetFrameHeight();
        TutorialService.AnchorRect(TutorialAnchors.MainSettings, LastPosition + new Vector2(LastSize.X - titleBarHeight * 5f, 0), LastPosition + new Vector2(LastSize.X, titleBarHeight));
        TutorialService.AnchorRect(TutorialAnchors.NavFavorites, LastPosition + new Vector2(LastSize.X - titleBarHeight * 5f, 0), LastPosition + new Vector2(LastSize.X - titleBarHeight * 4f, titleBarHeight));

        HelpLinks.Draw(plugin);
        DrawCharacterHeader();
        moduleWindow.DrawStruggleRow("header");
        ImGui.Spacing();

        // Dependency gating is re-evaluated every frame so a tile re-enables once its plugin appears.
        var rulebookWaiting = plugin.RulebookService.NeedsAttention();
        var clicked = NavBar.Draw(NavItems, id => DependencyGates.ModuleBlockedReason(plugin, id),
            id => id == "achievements" ? TutorialAnchors.NavAchievements : null,
            id => id switch
            {
                "rulebook" when rulebookWaiting => ("!", "有新版规则手册或誓约邀请等待你答复。"),
                "lookingforpair" when plugin.LookingForPair.UnseenMatches is var n and > 0 => (n.ToString(), n == 1 ? "你有新的匹配。" : $"你有 {n} 个新匹配。"),
                _ => null,
            });
        TutorialService.Anchor(TutorialAnchors.MainNav);
        if (clicked is not null)
            moduleWindow.Show(clicked);

        // Not on the appearing frame: widths aren't settled, so wrapped text measures far too tall.
        // Minus the spacing ImGui leaves after the last item, which would otherwise show as a gap under the nav grid.
        if (!ImGui.IsWindowAppearing())
            lastContentHeight = ImGui.GetCursorPosY() - ImGui.GetStyle().ItemSpacing.Y;
    }

    /// Right-aligned on the name's line when it fits, else on its own line, so it never pushes the name aside.
    private void DrawRelayActivity()
    {
        var activity = plugin.RelayActivity;
        var online = activity.OnlineNow;
        if (online is null && activity.Current is null)
            return;
        var text = online is { } now ? $"{now} 人在线" : $"{activity.Current} 项生效中";
        var dot = ImGui.GetTextLineHeight() * 0.35f;
        var spacing = ImGui.GetStyle().ItemSpacing.X;
        var width = dot * 2 + spacing + ImGui.CalcTextSize(text).X;
        var right = ImGui.GetContentRegionMax().X;

        ImGui.SameLine();
        if (ImGui.GetCursorPosX() + spacing + width > right)
            ImGui.NewLine();
        ImGui.SetCursorPosX(right - width);

        var start = ImGui.GetCursorScreenPos();
        var center = start + new Vector2(dot, ImGui.GetTextLineHeight() / 2);
        ImGui.GetWindowDrawList().AddCircleFilled(center, dot, ImGui.GetColorU32(Theme.Ok));
        ImGui.Dummy(new Vector2(dot * 2, ImGui.GetTextLineHeight()));
        var hovered = ImGui.IsItemHovered();
        ImGui.SameLine(0, spacing);
        ImGui.TextDisabled(text);
        if (hovered || ImGui.IsItemHovered())
            ImGui.SetTooltip((online is not null ? "当前游戏中的 Oathbound 玩家数。此窗口打开期间每隔几分钟更新一次。" : "今天或昨天使用过中继服务器的 Oathbound 玩家。")
                + (online is not null && activity.Current is { } recent ? $"\n今天或昨天有 {recent} 人使用。" : "")
                + "\n仅统计安装数，不记录用户身份。");
    }

    /// The support icons sit right-aligned under the relay count; the details wrap short of them.
    private static void DrawDetailsWithSupport(string details)
    {
        var start = ImGui.GetCursorPos();
        var right = ImGui.GetContentRegionMax().X;
        ImGui.SetCursorPosX(right - SupportLinks.Width);
        SupportLinks.Draw();

        ImGui.SetCursorPos(start);
        ImGui.PushTextWrapPos(right - SupportLinks.Width - ImGui.GetStyle().ItemSpacing.X);
        ImGui.TextDisabled(details);
        ImGui.PopTextWrapPos();

        var iconsBottom = start.Y + SupportLinks.Height + ImGui.GetStyle().ItemSpacing.Y;
        if (ImGui.GetCursorPosY() < iconsBottom)
            ImGui.SetCursorPosY(iconsBottom);
    }

    private void DrawCharacterHeader()
    {
        var config = plugin.Configuration;
        var character = CharacterHeaderModel.Current();

        ImGui.PushID("characterHeader");
        if (!ImGui.BeginTable("banner", 1, ImGuiTableFlags.Borders | ImGuiTableFlags.SizingStretchProp))
        {
            ImGui.PopID();
            return;
        }
        ImGui.TableNextRow();
        ImGui.TableSetBgColor(ImGuiTableBgTarget.RowBg0, ImGui.GetColorU32(Theme.CardBg));
        ImGui.TableNextColumn();

        ImGui.PushStyleColor(ImGuiCol.Text, Theme.AccentHover);
        IconGlyph.Text(FontAwesomeIcon.UserCircle, character.Name ?? "正在加载角色…");
        ImGui.PopStyleColor();
        TutorialService.Anchor(TutorialAnchors.MainCharacter);
        DrawRelayActivity();

        string details;
        if (character.IsAvailable)
        {
            details = character.HomeWorld is { Length: > 0 } ? character.HomeWorld : "无法获取所在服务器";
            if (character.FreeCompany is { Length: > 0 })
                details += $"  ·  «{character.FreeCompany}»";
        }
        else
        {
            details = "登录后将显示本地角色信息。配对和安全控制仍可使用。";
        }
        DrawDetailsWithSupport(details);

        ImGui.Spacing();
        ImGui.Separator();

        ImGui.BeginGroup();
        DrawPairingsList(config);
        ImGui.EndGroup();
        TutorialService.Anchor(TutorialAnchors.MainPairing);
        DrawCharacterPrompts(config);
        DrawSafewordWarnings(config);
        DrawCollarWarnings(config);
        DrawSubControlToggle();
        moduleWindow.DrawHeaderOaths();

        ImGui.Spacing();
        ImGui.Separator();
        ImGui.BeginGroup();
        IconGlyph.Text(FontAwesomeIcon.ShieldAlt, "安全词");
        SafewordEditor.Draw(config, "mainHeader", ref revealSafeword,
            "这里只设置手动输入的 /obpanic 命令。编辑不会触发紧急停止或更改配对。");
        ImGui.EndGroup();
        TutorialService.Anchor(TutorialAnchors.MainSafeword);

        DrawTeleportJourneyRow();
        DrawCageRow();

        if (config.ResolveActiveDirection() == PairingDirection.OwnerSide)
        {
            ImGui.Spacing();
            ImGui.Separator();
            DrawSendTarget(config);
            DrawTeleportHeaderAction();
        }

        ImGui.Spacing();
        ImGui.EndTable();
        ImGui.PopID();
    }

    /// A "your peer ended this" notice is shown per pairing, active or not.
    private void DrawPairingsList(PluginConfig config)
    {
        var pairedEntries = config.Pairings.Where(p => p.IsPaired).ToList();
        var notices = plugin.ChatCommandListener.PeerUnpairedNotices;

        if (pairedEntries.Count == 0 && notices.Count == 0)
        {
            IconGlyph.WrappedColored(Theme.TextMuted, "未配对");
            IconGlyph.WrappedDisabled("准备好后，可在设置中配对。");
            return;
        }

        if (pairedEntries.Count > 1)
        {
            var activeIndex = Math.Max(0, pairedEntries.FindIndex(p => p.Id == config.ActivePairing?.Id));
            var labels = pairedEntries.Select(PairingLabel).ToArray();
            Layout.ItemWidth(320);
            if (ImGui.Combo("当前配对", ref activeIndex, labels, labels.Length))
            {
                config.ActivePairingId = pairedEntries[activeIndex].Id;
                config.Save();
            }
            IconGlyph.HelpMarker("发送的命令以此配对为目标，共用分类页将显示相应的主人或服从者视图。");
        }
        else if (pairedEntries.Count == 1)
        {
            Status.Line(StatusKind.Ok, PairingLabel(pairedEntries[0]));
        }

        foreach (var (pairingId, notice) in notices)
        {
            var pairing = config.FindPairingById(pairingId);
            ImGui.PushID(pairingId.GetHashCode());
            var peerLabel = notice.PeerRole == PluginRole.Owner ? "你的主人" : "你的服从者";
            Status.Line(StatusKind.Caution, $"{peerLabel}（{pairing?.PeerName}@{pairing?.PeerWorld}）已解除配对。");
            if (ImGui.Button("忽略##peerUnpairedNotice"))
                plugin.ChatCommandListener.DismissPeerUnpairedNotice(pairingId);
            ImGui.PopID();
        }
    }

    /// Linking the logged-in character, and (Sub side) confirming characters an Owner says are theirs.
    private void DrawCharacterPrompts(PluginConfig config)
    {
        var records = plugin.CharacterRecords;
        if (records.NeedsLinkPrompt && records.Current is { } current)
        {
            ImGui.PushID("linkCharacter");
            Status.Line(StatusKind.Caution, $"{current} 尚未关联到你的配对。要关联此角色，让伙伴能联系到你吗？");
            if (ImGui.Button("关联")) records.LinkCurrent();
            IconGlyph.HelpMarker("配对伙伴将知道这也是你的角色。无论是否关联，限制都会对所有角色生效。");
            ImGui.SameLine();
            if (ImGui.Button("暂不关联")) records.NotNowForCurrent();
            ImGui.SameLine();
            if (ImGui.Button("此角色永不关联")) records.NeverForCurrent();
            ImGui.PopID();
        }

        foreach (var (pairing, character) in CharacterRecordService.PendingOwnerCharacters(config).ToList())
        {
            ImGui.PushID($"pendingOwnerCharacter_{pairing.Id}_{character}");
            var owner = pairing.ConfirmedCharacters.FirstOrDefault()?.ToString() ?? "你的主人";
            Status.Line(StatusKind.Caution, $"{owner} 表示 {character} 也是其角色。确认前将忽略该角色的命令。");
            if (ImGui.Button("确认")) records.Confirm(pairing, character);
            IconGlyph.HelpMarker("此角色的命令将与主人发出的命令具有同等效力。可在设置中移除。");
            ImGui.SameLine();
            if (ImGui.Button("拒绝")) records.Reject(pairing, character);
            ImGui.PopID();
        }
    }

    /// Owner side: the Sub's current character and whether their Oathbound can be reached.
    private void DrawSendTarget(PluginConfig config)
    {
        if (config.ActivePairing is not { Direction: PairingDirection.OwnerSide, IsPaired: true } pairing) return;
        if (pairing.PeerRelayState == PeerRelayState.NeedsUpdate)
        {
            Status.Line(StatusKind.Caution, $"{pairing.PeerName} 需要更新 Oathbound，更新前无法收到你的命令。");
            PeerRelayStatus.DrawAskToUpdate(plugin, pairing);
            return;
        }
        if (pairing.ConfirmedCharacters.Count() < 2) return;
        IconGlyph.WrappedDisabled(SeenText(pairing));
    }

    private static string SeenText(PairingState pairing)
    {
        var target = pairing.FindPeerCharacter(pairing.PeerName, pairing.PeerWorld);
        var presence = target is not null && target.Is(pairing.PresenceName, pairing.PresenceWorld) ? pairing.PresenceAt : 0;
        var seen = Math.Max(presence, target?.LastSeenAt ?? 0);
        if (seen == 0) return $"{pairing.PeerName}@{pairing.PeerWorld}.";
        return $"正在使用 {pairing.PeerName}@{pairing.PeerWorld}，上次在线时间为 {TimeText.Ago(seen)}。";
    }

    /// Owner side: a Sub's safeword, shown until dismissed, for every Sub rather than only the active one.
    private void DrawSafewordWarnings(PluginConfig config)
    {
        foreach (var pairing in config.Pairings.Where(p => p.IsPaired && p.Direction == PairingDirection.OwnerSide && OwnerSafewordAlerts.IsShowing(p)).ToList())
        {
            ImGui.PushID($"safeword_{pairing.Id}");
            Layout.TextWithActions($"{pairing.PeerName} 使用了安全词 {TimeText.Ago(pairing.LastSafewordAt)}", Layout.ActionsWidth("忽略"),
                t => Status.Inline(StatusKind.Caution, t));
            if (ImGui.Button("忽略"))
                plugin.OwnerSafewordAlerts.Dismiss(pairing);
            ImGui.PopID();
        }
    }

    /// Owner side: what each Sub's client last reported about the collar, through the relay.
    private void DrawCollarWarnings(PluginConfig config)
    {
        foreach (var pairing in config.Pairings.Where(p => p.IsPaired && p.Direction == PairingDirection.OwnerSide))
        {
            if (plugin.OwnerCollarStatus.For(pairing) is not { } status)
                continue;

            if (status.State == Relay.CollarStatusReporter.Broken)
            {
                Status.Line(StatusKind.Caution, $"{pairing.PeerName} 的项圈已解锁");
                IconGlyph.HelpMarker($"你未执行解锁，但对方的项圈已解除（{TimeText.Date(status.StateAt)}）。再次锁定后此提示将消失。");
            }
            else if (status.State == Relay.CollarStatusReporter.Unlocked)
            {
                Status.Line(StatusKind.Caution, $"{pairing.PeerName} 的项圈已解锁");
                IconGlyph.HelpMarker($"你已解锁项圈（{TimeText.Date(status.StateAt)}）。再次锁定后此提示将消失。");
            }
            else if (OwnerCollarStatusStore.IsStale(status) && status.CheckinAt is { } checkin)
            {
                IconGlyph.WrappedDisabled($"自 {TimeText.Date(checkin)} 起无法获知 {pairing.PeerName} 的项圈状态");
                IconGlyph.HelpMarker("对方插件已一段时间未报告状态。可能是对方没有登录，也可能是插件已关闭。");
            }
        }
    }

    private static string PairingLabel(PairingState p) => p.Direction == PairingDirection.OwnerSide
        ? $"服从者：{p.PeerName}@{p.PeerWorld}"
        : $"主人：{p.PeerName}@{p.PeerWorld}";

    /// Right-aligned: chat, then (Owner side) Revert all and the Sub Control toggle. Read lazily through `plugin`
    /// because SubControlWindow is constructed after this window.
    private void DrawSubControlToggle()
    {
        const float size = 24f;
        var showChat = plugin.Configuration.Pairings.Any(p => p.IsPaired) || plugin.Chat.History.All.Any(c => c.Messages.Count > 0);
        if (plugin.Configuration.ResolveActiveDirection() != PairingDirection.OwnerSide)
        {
            if (!showChat) return;
            ImGui.SetCursorPosX(ImGui.GetCursorPosX() + ImGui.GetContentRegionAvail().X - size);
            DrawChatIcon(size);
            return;
        }

        var isOpen = plugin.SubControlWindow.IsOpen;
        var icon = isOpen ? FontAwesomeIcon.ArrowLeft : FontAwesomeIcon.ArrowRight;

        // Two clicks - it undoes a lot at once, so a stray click shouldn't.
        var confirming = DateTime.UtcNow < revertAllConfirmUntil;
        var revertLabel = confirming ? "再次点击确认还原" : "全部还原";
        var revertWidth = ImGui.CalcTextSize(revertLabel).X + ImGui.GetStyle().FramePadding.X * 2f;
        var revertSpec = new SendSpec("revertAll", "全部还原")
        {
            Command = "revert all",
            Help = "还原当前服从者的束缚、套装（恢复原外观）、称号、牵引、动画、玩具和状态效果。\n项圈和配对不受影响。仅对服从者已授权的类别生效。",
        };
        var gate = SendGate.Evaluate(plugin, revertSpec);
        var spacing = ImGui.GetStyle().ItemSpacing.X;
        var chatWidth = showChat ? size + spacing : 0f;
        ImGui.SetCursorPosX(ImGui.GetCursorPosX() + ImGui.GetContentRegionAvail().X - size - spacing - revertWidth - chatWidth);
        if (showChat)
        {
            DrawChatIcon(size);
            ImGui.SameLine();
        }
        using (ImRaii.Disabled(!gate.Enabled))
        using (ImRaii.PushColor(ImGuiCol.Button, Theme.Destructive, confirming))
        {
            if (ImGui.Button($"{revertLabel}##revertAll", new Vector2(revertWidth, size)) && gate.Enabled)
            {
                if (confirming)
                {
                    SendGate.Run(plugin, revertSpec);
                    revertAllConfirmUntil = DateTime.MinValue;
                }
                else
                {
                    revertAllConfirmUntil = DateTime.UtcNow.AddSeconds(5);
                }
            }
        }
        TutorialService.Anchor(TutorialAnchors.MainRevertAll);
        SendGate.Tooltip(gate);
        ImGui.SameLine();

        if (IconGlyph.Button(icon, new Vector2(size, size)))
            plugin.SubControlWindow.IsOpen = !isOpen;
        TutorialService.Anchor(TutorialAnchors.MainSubControl);
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip(isOpen ? "关闭服从者控制面板" : "打开服从者控制面板，集中查看所有已配置的命令");
    }

    /// Opens chat on a conversation with unread messages, else the active pairing's; a badge counts what's unread.
    private void DrawChatIcon(float size)
    {
        var chat = plugin.Chat;
        var unread = chat.TotalUnread;
        var clicked = IconGlyph.CenteredButton("openChat", FontAwesomeIcon.Comments, size, unread > 0 ? Theme.AccentHover : ImGui.GetStyle().Colors[(int)ImGuiCol.Text]);
        TutorialService.Anchor(TutorialAnchors.MainChat);
        if (clicked)
        {
            var target = chat.Conversations().FirstOrDefault(c => c.Conversation.Unread > 0).Conversation?.PairingId
                ?? plugin.Configuration.ActivePairing?.Id
                ?? plugin.Configuration.Pairings.FirstOrDefault(p => p.IsPaired)?.Id;
            if (target is { } id) chat.RequestOpen(id);
            else plugin.ChatWindow.IsOpen = !plugin.ChatWindow.IsOpen;
        }
        if (unread > 0)
            Badge.OnLastItem(unread > 99 ? "99+" : unread.ToString());
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip(unread > 0
                ? $"聊天 · {unread} 条未读消息"
                : "与伙伴跨服、跨数据中心聊天。离线消息会在对方上线后送达。");
    }

    /// Shown while any journey runs, whatever the active pairing. No confirmation: it's the way out of a stuck navigation.
    private void DrawTeleportJourneyRow()
    {
        var teleport = plugin.TeleportCommand;
        if (!teleport.IsInProgress)
            return;

        ImGui.Spacing();
        ImGui.Separator();
        var stuck = teleport.Stage == TeleportStage.Stuck;
        IconGlyph.Text(FontAwesomeIcon.Route, "正在传送到主人身边");
        IconGlyph.WrappedColored(stuck ? Theme.Caution : Theme.TextMuted, TeleportStageLabel(teleport));

        using (ImRaii.PushColor(ImGuiCol.Button, Theme.Destructive))
            if (ImGui.Button("停止传送##teleportStop"))
                teleport.StopBySub("已通过顶部按钮停止");
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip("立即停止导航并恢复移动控制。");
    }

    /// Shown while a cage is armed or closed, whatever the active pairing. No way out but panic, by design.
    private void DrawCageRow()
    {
        if (plugin.CageService.Cage is not { } cage)
            return;

        ImGui.Spacing();
        ImGui.Separator();
        var caged = cage.Phase == CagePhase.Caged;
        IconGlyph.Text(FontAwesomeIcon.Lock, caged ? $"已入笼：{cage.Name}" : $"等待入笼：{cage.Name}");
        string detail;
        if (caged)
            detail = cage.EndsAtUtc is { } end ? $"{cage.OwnerName} 将你留在这里，{TimeText.Left(end)}。" : $"{cage.OwnerName} 将你留在这里，直到对方开笼。";
        else if (cage.HasClosed)
            detail = $"你已离开笼子。回到 {CagePlaces.Describe(cage.Place)}{(cage.EndsAtUtc is { } left ? $" ({TimeText.Left(left)})" : "")} 时将再次锁上。";
        else
            detail = $"{cage.OwnerName} 在 {CagePlaces.Describe(cage.Place)} 设置了笼子。你到达时会自动上锁，还将等待 {TimeText.Duration(cage.ArmExpiresAtUtc - DateTime.UtcNow)}。";
        if (caged && plugin.CageService.IsWalkingIn)
            detail += " 正在自动走入笼中…";
        IconGlyph.WrappedColored(caged ? Theme.Caution : Theme.TextMuted, detail);
        if (caged)
            IconGlyph.WrappedDisabled("开笼前权限已锁定。紧急停止仍可开笼。");
    }

    private static string TeleportStageLabel(TeleportCommand teleport) => teleport.Stage switch
    {
        TeleportStage.ChangingWorld => "正在跨服…",
        TeleportStage.TravelingToWard => "正在前往主人所在的住宅区…",
        TeleportStage.Teleporting => "传送中…",
        TeleportStage.ChangingInstance => "正在切换分区…",
        TeleportStage.PreparingNav => teleport.NavBuildProgress is var p and >= 0f and < 1f
            ? $"正在准备本区域的导航（{p * 100f:0}%），移动仍被锁定。"
            : "正在准备导航…",
        TeleportStage.Mounting => "正在骑乘…",
        TeleportStage.Navigating => "正在导航至主人身边…",
        TeleportStage.Stuck => "导航似乎卡住了，正在重试。移动仍被锁定，如未恢复请点击停止。",
        TeleportStage.Arriving => "即将到达…",
        _ => "",
    };

    /// Send logic lives in TeleportSendAction, shared with the quick-access menu.
    private void DrawTeleportHeaderAction()
    {
        // No Lifestream/vnavmesh check: the Owner only reports its location.
        IconGlyph.Text(FontAwesomeIcon.MapMarkerAlt, "传送");
        if (SendReadiness.For(plugin).BlockedReason is { } reason)
            Status.Line(StatusKind.Caution, reason);
        SendButton.Draw(plugin, new SendSpec("headerTeleport", "将服从者传送到我身边")
        {
            Help = "将配对的服从者传送到你当前的位置。",
            Custom = SendNotice.Teleport(plugin),
        });
        ImGui.SameLine();
        DrawFavoriteFixedActionToggle(FixedActionIds.Teleport);
    }

    /// Duplicated from ModuleWindow for the header's Teleport action.
    private void DrawFavoriteFixedActionToggle(string favoriteId)
    {
        var favorites = plugin.Configuration.QuickCommands.FavoriteFixedActions;
        var isFavorite = favorites.Contains(favoriteId);
        if (IconGlyph.Star($"##fav_{favoriteId}", isFavorite, isFavorite ? "取消收藏" : "添加到收藏夹"))
        {
            if (isFavorite) favorites.Remove(favoriteId);
            else favorites.Add(favoriteId);
            plugin.Configuration.Save();
        }
    }
}
