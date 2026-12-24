using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Oathbound.Plugin.Commands;
using Oathbound.Plugin.Config;
using Oathbound.Plugin.Ipc;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Dalamud.Interface.Utility.Raii;
using Dalamud.Interface.Windowing;
using Glamourer.Api.Enums;
using static Oathbound.Plugin.UI.Layout;

namespace Oathbound.Plugin.UI;

public sealed partial class ModuleWindow
{
    /// A note only - the toggle stays usable so a permission can be set before installing the plugin.
    private void DrawPermissionDependencyNote(params DependencyId[] required)
    {
        if (DependencyGates.PermissionNote(plugin, required) is { } note)
            Status.Line(StatusKind.Error, note);
    }

    internal void DrawPermissionsCard()
    {
        var permissions = plugin.Configuration.Permissions;
        IconGlyph.Text(FontAwesomeIcon.ShieldAlt, "权限");
        ImGui.Separator();
        IconGlyph.WrappedDisabled("作为服从者时，你可以分别设置允许配对主人使用的各类命令。");
        DrawSharedStatusNote();
        if (plugin.CageService.IsCaged)
            Status.Line(StatusKind.Caution, "笼子打开前无法更改权限。紧急停止仍可开笼。");
        using var frozen = ImRaii.Disabled(plugin.CageService.IsCaged);
        var group = Section.Begin("permBasic", "日常");

        if (Layout.WrappedCheckbox("称号", permissions.Title, out var newTitle))
            SavePermission(() => permissions.Title = newTitle);
        IconGlyph.HelpMarker("允许配对主人设置或清除你的 Honorific 称号。");
        DrawPermissionDependencyNote(DependencyId.Honorific);

        if (Layout.WrappedCheckbox("套装 / 衣柜", permissions.Outfit, out var newOutfit))
            SavePermission(() => permissions.Outfit = newOutfit);
        IconGlyph.HelpMarker("允许配对主人应用或解锁 Glamourer 设计。");
        DrawPermissionDependencyNote(DependencyId.Glamourer);

        group.Dispose();
        group = Section.Begin("permAutomation", "自动操作（需先确认服务条款）");
        var config = plugin.Configuration;
        if (!config.TosAcknowledged)
            Status.Line(StatusKind.Caution, "请先在「服务条款」页确认风险，再启用动画、跟随、束缚或传送。");

        using (ImRaii.Disabled(!config.TosAcknowledged))
        {
            if (Layout.WrappedCheckbox("动画", permissions.Gesture, out var newGesture))
                SavePermission(() => permissions.Gesture = newGesture);
            IconGlyph.HelpMarker("允许主人让你的角色播放你分享的动画。");
            DrawPermissionDependencyNote(DependencyId.Penumbra);

            if (Layout.WrappedCheckbox("跟随 / 牵引", permissions.Follow, out var newFollow))
                SavePermission(() => permissions.Follow = newFollow);
            IconGlyph.HelpMarker("允许配对主人强制你跟随，解除前无法使用 WASD 移动。此功能比其他三项涉及更多自动操作，详见 README 的自动化风险章节。");

            if (Layout.WrappedCheckbox("束缚", permissions.Restraints, out var newRestraints))
                SavePermission(() => permissions.Restraints = newRestraints);
            IconGlyph.HelpMarker("允许配对主人施加或解除束缚。束缚可限制移动、强制步行、禁用技能、使聊天内容含混不清（口塞），或让角色保持指定动画（手铐、脚镣或全身束缚）。口塞会改写你实际输入的内容，自动化风险更高。详见「束缚」页和 README 的自动化风险章节。");
            DrawPermissionDependencyNote(DependencyId.Glamourer, DependencyId.Penumbra);

            if (Layout.WrappedCheckbox("传送", permissions.Teleport, out var newTeleport))
                SavePermission(() => permissions.Teleport = newTeleport);
            IconGlyph.HelpMarker("允许配对主人将你召唤到身边。客户端会跨服，传送至最近已激活的以太之光或前往对方的住宅区，再步行、骑乘或飞到对方身边。全程锁定移动，可点击顶部的「停止传送」或执行紧急停止。处于副本或战斗中，或对方在房屋内时会自动拒绝。需要 Lifestream 和 vnavmesh。");
            DrawPermissionDependencyNote(DependencyGates.Teleport);
        }

        group.Dispose();
        group = Section.Begin("permCollarMoodles", "项圈与 Moodles");
        if (Layout.WrappedCheckbox("项圈", permissions.Collar, out var newCollar))
            SavePermission(() => permissions.Collar = newCollar);
        IconGlyph.HelpMarker("接受配对时自动锁上项圈。");

        if (Layout.WrappedCheckbox("Moodles", permissions.Moodles, out var newMoodles))
            SavePermission(() => permissions.Moodles = newMoodles);
        IconGlyph.HelpMarker("允许主人添加或清除你的 Moodles 状态。");
        DrawPermissionDependencyNote(DependencyId.Moodles);
        ImGui.Indent();
        using (ImRaii.Disabled(!permissions.Moodles))
        {
            if (Layout.WrappedCheckbox("允许主人自定义状态效果", permissions.OwnerWrittenMoodles, out var newOwnerWritten))
                SavePermission(() => permissions.OwnerWrittenMoodles = newOwnerWritten);
        }
        IconGlyph.HelpMarker("主人可自行编写状态的名称、说明和图标并直接应用到你身上。其他玩家可通过同步工具看到这些状态。还需在 Moodles 设置中启用「Allow other plugins apply Moodles.」，并允许主人所在的分组（好友、队员或所有人）。");
        ImGui.Unindent();

        group.Dispose();
        group = Section.Begin("permCustomChat", "自定义聊天（需单独确认）");
        if (!config.CustomChatAcknowledged)
            Status.Line(StatusKind.Caution, "请先在「服务条款」页单独确认此项。");

        using (ImRaii.Disabled(!config.CustomChatAcknowledged))
        {
            if (Layout.WrappedCheckbox("自定义聊天消息", permissions.CustomChatMessages, out var newCustomChat))
                SavePermission(() => permissions.CustomChatMessages = newCustomChat);
            IconGlyph.HelpMarker("允许自定义触发器以你的角色身份向任意频道（包括公开频道）发送任意文本。其自动化范围比仅能对自己执行预设命令的动画功能更广，详见 README 的自动化风险章节。");
        }

        group.Dispose();
        group = Section.Begin("permToyControl", "玩具控制（需单独确认）");
        if (!config.ToyControlAcknowledged)
            Status.Line(StatusKind.Caution, "请先在「服务条款」页单独确认此项。");

        using (ImRaii.Disabled(!config.ToyControlAcknowledged))
        {
            if (Layout.WrappedCheckbox("玩具控制", permissions.ToyControl, out var newToyControl))
                SavePermission(() => permissions.ToyControl = newToyControl);
            IconGlyph.HelpMarker("允许配对主人远程控制通过 Intiface Central 连接的玩具，使其振动或运行指定模式，直到自动停止、你手动停止或达到时限。此功能直接控制实体设备，自动化风险在本插件中最高。详见 README 的自动化风险章节。");
        }

        group.Dispose();
        group = Section.Begin("permRulebook", "规则手册（需单独确认）");
        if (!config.RulebookAcknowledged)
            Status.Line(StatusKind.Caution, "请先在「服务条款」页单独确认此项。");

        using (ImRaii.Disabled(!config.RulebookAcknowledged))
        {
            if (Layout.WrappedCheckbox("规则手册", permissions.Rulebook, out var newRulebook))
                SavePermission(() => permissions.Rulebook = newRulebook);
            IconGlyph.HelpMarker("允许自动执行你接受的规则手册，包括誓约、抽牌、地点与在线状态规则以及积分。每项结果仍需相应权限。关闭此项将作废进行中的誓约。");
        }

        group.Dispose();
        group = Section.Begin("permCage", "笼子（需单独确认）");
        if (!config.CageAcknowledged)
            Status.Line(StatusKind.Caution, "请先在「服务条款」页单独确认此项。");

        using (ImRaii.Disabled(!config.CageAcknowledged))
        {
            if (Layout.WrappedCheckbox("笼子", permissions.Cage, out var newCage))
                SavePermission(() => permissions.Cage = newCage);
            IconGlyph.HelpMarker("允许配对主人使用已保存的笼子。角色会自动走入笼中，直到时间到或主人开笼，离开键盘也不例外。期间无法离开、更改权限、挣扎、使用钥匙、解除束缚或停止主人的操作。主人仍受你授予的权限限制。若尚未到达，笼子会等待，此时关闭权限可取消。紧急停止始终可以开笼。自动走入需要 vnavmesh。");
            DrawPermissionDependencyNote(DependencyId.Vnavmesh);
        }
        group.Dispose();
    }

    private void SavePermission(Action apply)
    {
        if (plugin.CageService.IsCaged)
            return;
        apply();
        plugin.Configuration.Save();
    }
}
