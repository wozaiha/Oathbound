using System.Linq;
using Oathbound.Plugin.Config;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Utility.Raii;
using static Oathbound.Plugin.UI.Layout;

namespace Oathbound.Plugin.UI;

/// The Owner's own saved items that use an animation or restraint the active Sub no longer shares. Imported rows are
/// replaced by the next sync; these belong to the Owner, so they're listed to fix, never removed for them.
public partial class ModuleWindow
{
    private void DrawStaleAnimationReferences()
    {
        var config = plugin.Configuration;
        var catalog = config.PeerGestureCatalog;
        // Before the first import everything would look missing.
        if (catalog.Count == 0)
            return;

        var quick = config.QuickCommands.Gestures;
        var commands = quick.Where(c => c.SourcePairIdHash is null && c.Target is { } t && !catalog.ContainsKey(t)).ToList();
        var oaths = config.ActivePairing?.Rulebook.Draft.Oaths
            .Where(o => o.AnimationId.Length > 0 && !catalog.ContainsKey(o.AnimationId)).ToList() ?? [];
        if (commands.Count == 0 && oaths.Count == 0)
            return;

        using (Section.Begin("staleAnimations", $"不在 {SubName()} 的目录中"))
        {
            Status.Line(StatusKind.Caution, $"这些项目使用了 {SubName()} 不再分享的动画，发送后无法在对方客户端执行。");
            foreach (var cmd in commands)
            {
                using var id = ImRaii.PushId($"staleGesture_{cmd.Target}_{cmd.Label}");
                ImGui.AlignTextToFramePadding();
                ImGui.TextUnformatted(cmd.Label);
                ContinueRowOrWrap(ButtonWidth("删除"));
                if (ConfirmDelete.Button("delete", cmd.Label))
                {
                    quick.Remove(cmd);
                    CancelQuickCommandEdit();
                    config.Save();
                    break;
                }
            }
            foreach (var oath in oaths)
                IconGlyph.WrappedDisabled($"誓约「{oath.Name}」使用 {(oath.AnimationLabel.Length > 0 ? oath.AnimationLabel : "一个动画")} 问候，请在规则手册中重新选择。");
        }
    }

    private void DrawStaleRestraintReferences()
    {
        var config = plugin.Configuration;
        var animations = config.PeerGestureCatalog;
        var restraints = config.PeerRestraintCatalog;
        if (animations.Count == 0 && restraints.Count == 0)
            return;

        var stale = config.QuickCommands.Restraints.Where(c =>
            c.RestraintRules?.Any(r => r.AnimationId is { } a && animations.Count > 0 && !animations.ContainsKey(a)) == true ||
            c.SourcePairIdHash is null && c.RestraintCatalogId is { } id && restraints.Count > 0 && !restraints.ContainsKey(id)).ToList();
        if (stale.Count == 0)
            return;

        using (Section.Begin("staleRestraints", $"不在 {SubName()} 的目录中"))
        {
            Status.Line(StatusKind.Caution, $"这些项目使用了 {SubName()} 不再分享的束缚模组或动画。请在上方修改规则或删除。");
            foreach (var cmd in stale)
                ImGui.BulletText(cmd.Label);
        }
    }

    private string SubName() => plugin.Configuration.ActivePairing?.PeerName ?? "你的服从者";
}
