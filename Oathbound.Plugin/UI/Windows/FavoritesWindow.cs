using System;
using Oathbound.Plugin.Commands;
using Oathbound.Plugin.Config;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Dalamud.Interface.Utility;
using Dalamud.Interface.Utility.Raii;
using Dalamud.Interface.Windowing;
using System.Numerics;

namespace Oathbound.Plugin.UI;

/// Persistent favorites window for the main window's nav entry. Shares QuickAccessMenu's data shaping so the two
/// never disagree about what's favorited.
public sealed class FavoritesWindow : Window, IDisposable
{
    private readonly Plugin plugin;

    public FavoritesWindow(Plugin plugin) : base("收藏夹###CollarFavoritesWindow")
    {
        this.plugin = plugin;
        SizeConstraints = new WindowSizeConstraints { MinimumSize = new Vector2(360, 240), MaximumSize = new Vector2(float.MaxValue, float.MaxValue) };
        TitleBarButtons.Add(new TitleBarButton
        {
            Icon = FontAwesomeIcon.QuestionCircle,
            Click = _ => plugin.Tutorial.Start("favorites", plugin.Configuration.ResolveActiveDirection() == PairingDirection.OwnerSide),
            ShowTooltip = () => ImGui.SetTooltip("收藏夹教程"),
        });
    }

    public void Dispose() { }

    public override void PreDraw() => Theme.PushWindowStyle();
    public override void PostDraw() => Theme.PopWindowStyle();

    public override void Draw()
    {
        // Title-bar buttons aren't ImGui items, so the ? button's area is reported by position.
        var windowPos = ImGui.GetWindowPos();
        var titleBarHeight = ImGui.GetFrameHeight();
        TutorialService.AnchorRect(TutorialAnchors.FavoritesHelp, windowPos + new Vector2(ImGui.GetWindowWidth() - titleBarHeight * 3f, 0),
            windowPos + new Vector2(ImGui.GetWindowWidth(), titleBarHeight));

        using var card = Card.Begin("favoritesCard");
        var isOwnerMode = plugin.Configuration.ResolveActiveDirection() == PairingDirection.OwnerSide;
        if (!isOwnerMode)
        {
            IconGlyph.WrappedDisabled("收藏夹仅限主人使用。以主人身份配对后，在任意模块中为命令添加星标。");
            return;
        }

        var favoritesByCategory = QuickAccessMenu.CategorizedFavorites(plugin.Configuration.QuickCommands);
        var teleportFavorited = plugin.Configuration.QuickCommands.FavoriteFixedActions.Contains(FixedActionIds.Teleport);

        if (favoritesByCategory.Count == 0 && !teleportFavorited)
        {
            IconGlyph.WrappedDisabled("暂无收藏。为任意模块快捷区的命令添加星标后即可在此查看。");
            return;
        }

        if (SendReadiness.For(plugin).BlockedReason is { } reason)
            Status.Line(StatusKind.Caution, reason);

        foreach (var (label, favorites) in favoritesByCategory)
        {
            if (!ImGui.CollapsingHeader($"{label} ({favorites.Count})###favCategory_{label}", ImGuiTreeNodeFlags.DefaultOpen))
                continue;

            ImGui.Indent();
            foreach (var cmd in favorites)
                DrawFavoriteRow(cmd);
            ImGui.Unindent();
            ImGui.Spacing();
        }

        if (teleportFavorited && ImGui.CollapsingHeader("传送###favTeleportGroup", ImGuiTreeNodeFlags.DefaultOpen))
        {
            ImGui.Indent();
            DrawTeleportRow();
            ImGui.Unindent();
        }
    }

    private void DrawFavoriteRow(QuickCommand cmd)
    {
        var pickAtSend = RestraintPieces.IsPickAtSend(cmd);
        ImGui.BeginGroup();
        // Drawn before the send button so its choice is what this frame sends.
        var piece = pickAtSend ? RestraintPieces.DrawCombo(plugin.Configuration, $"fav_{cmd.Label}", cmd, 180 * ImGuiHelpers.GlobalScale) : null;
        if (pickAtSend)
            ImGui.SameLine();
        var spec = new SendSpec($"fav_{cmd.Label}_{cmd.Command}", "发送")
        {
            Command = OwnerMoodleOverride.ForFavoriteSend(plugin.Configuration, piece ?? cmd),
            BlockedReason = pickAtSend && piece is null ? "请选择要发送的部件。" : null,
        };
        if (SendButton.Draw(plugin, spec) && piece is not null)
            RestraintPieces.Sent(plugin.Configuration, cmd, piece);
        ImGui.SameLine();
        ImGui.TextUnformatted(OwnerLockOption.DescribeFavorite(cmd) is { } favoriteLock ? $"{cmd.Label}  · {favoriteLock}" : cmd.Label);
        ImGui.EndGroup();
        TutorialService.Anchor(TutorialAnchors.FavoritesRow);
        SendGate.Tooltip(SendGate.Evaluate(plugin, spec));
    }

    /// Teleport has no static command text; resolved live via TeleportSendAction.
    private void DrawTeleportRow()
    {
        var spec = new SendSpec("favTeleport", "发送")
        {
            Help = "将配对的服从者传送到你当前的位置。",
            Custom = SendNotice.Teleport(plugin),
        };
        SendButton.Draw(plugin, spec);
        ImGui.SameLine();
        ImGui.TextUnformatted("传送");
        SendGate.Tooltip(SendGate.Evaluate(plugin, spec));
    }
}
