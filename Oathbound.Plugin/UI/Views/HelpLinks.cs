using Dalamud.Bindings.ImGui;

namespace Oathbound.Plugin.UI;

/// Plugin help: a popup with the GitHub issue tracker, the developer's Discord handle and the changelog.
public static class HelpLinks
{
    private const string PopupId = "oathbound_help";
    private const string IssuesUrl = "https://github.com/RaylaPetal/Oathbound/issues";
    private const string DiscordHandle = "raylapetal";

    /// Title-bar clicks run outside the window's ID stack, so the click only arms this and Draw opens the popup.
    private static bool openRequested;

    public static void RequestOpen() => openRequested = true;

    /// Called inside the window's Draw.
    public static void Draw(Plugin plugin)
    {
        if (openRequested)
        {
            openRequested = false;
            ImGui.OpenPopup(PopupId);
        }

        if (!ImGui.BeginPopup(PopupId))
            return;

        ImGui.TextUnformatted("需要帮助或发现问题？");
        ImGui.Spacing();

        if (ImGui.Button("在 GitHub 上报告问题"))
            Dalamud.Utility.Util.OpenLink(IssuesUrl);
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip("github.com/RaylaPetal/Oathbound/issues");

        if (ImGui.Button($"Discord：{DiscordHandle}"))
            ImGui.SetClipboardText(DiscordHandle);
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip("点击复制用户名，然后在 Discord 上添加好友或发送消息");

        ImGui.Spacing();
        if (ImGui.Button("更新内容"))
        {
            plugin.ChangelogWindow.IsOpen = true;
            ImGui.CloseCurrentPopup();
        }
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip("查看各版本的新增内容和修复记录");

        ImGui.EndPopup();
    }
}
