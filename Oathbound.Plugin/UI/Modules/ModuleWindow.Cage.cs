using System;
using System.Linq;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Dalamud.Interface.Utility.Raii;
using Oathbound.Plugin.Commands;
using Oathbound.Plugin.Config;
using Oathbound.Plugin.Relay;

namespace Oathbound.Plugin.UI;

/// The Owner's saved cages and what their Sub's client last reported; the Sub's own cage.
public sealed partial class ModuleWindow
{
    private static readonly string[] CageLockModes = ["直到开笼", "定时"];
    private const int DefaultCageLockMinutes = 60;

    private string newCageName = "";
    private float newCageRadius = 2;
    private float newCageRadiusZ = 2;
    private bool newCagePinned;
    private string? cageSaveError;
    private Guid? cageViewedPairingId;
    private DateTime cagePreviewUntil;

    /// The Owner's Cage module was drawn in the last moment, so every saved cage here is previewed on the ground.
    public bool CagePreviewActive => DateTime.UtcNow < cagePreviewUntil;

    /// The half-size of the cage being made, drawn around where the Owner stands; null when not previewing.
    public System.Numerics.Vector2? NewCagePreviewHalf =>
        CagePreviewActive && plugin.Configuration.ShowCageBounds ? CageLimits.HalfExtents(newCagePinned ? 0 : newCageRadius, newCageRadiusZ) : null;

    private void DrawCageModule(bool isOwner, bool canSend)
    {
        if (isOwner)
            DrawOwnerCage(canSend);
        else
        {
            using (Section.Begin("cageSub", "你的笼子"))
                DrawSubCage();
        }
    }

    private void DrawOwnerCage(bool canSend)
    {
        var config = plugin.Configuration;
        cagePreviewUntil = DateTime.UtcNow.AddSeconds(0.5);
        IconGlyph.WrappedDisabled("在脚下保存笼子后发送。若服从者在场，会立即关笼并自动走到指定位置，否则会等待其到达。笼中无法离开或更改权限。仅已授权的操作生效，紧急停止始终可以开笼。");

        if (config.ActivePairing is { Direction: PairingDirection.OwnerSide } pairing)
        {
            // Opening a Sub's view checks their cage soon, at most once a minute.
            if (cageViewedPairingId != pairing.Id)
            {
                cageViewedPairingId = pairing.Id;
                plugin.OwnerCageStatus.RequestRefresh();
            }
            using (Section.Begin("cageStatus", "状态"))
                DrawOwnerCageStatus(pairing, canSend);
        }

        using (Section.Begin("cageSave", "在此保存笼子"))
        {
            DrawCageSaveForm();
            IconGlyph.WrappedDisabled("模块打开时，地面上会标出本区域已保存的笼子。已发送的笼子在等待或关押期间会持续显示边界。");
        }

        using (Section.Begin("cageSaved", "已保存的笼子"))
        {
            if (config.SavedCages.Count == 0)
                IconGlyph.WrappedDisabled("暂无笼子。请站在目标位置，在上方保存。");
            foreach (var cage in config.SavedCages.ToList())
            {
                ImGui.PushID($"cage_{cage.Id}");
                DrawSavedCage(cage, canSend);
                ImGui.PopID();
            }
        }
    }

    private void DrawOwnerCageStatus(PairingState pairing, bool canSend)
    {
        var status = plugin.OwnerCageStatus.For(pairing);
        var sent = plugin.OwnerCageStatus.LastSent(pairing);
        var name = pairing.PeerName ?? "你的服从者";
        if (status is null)
            IconGlyph.WrappedDisabled(sent is { Open: false }
                ? $"你已于 {TimeText.Ago(sent.At)} 发送「{sent.Name}」，正在等待 {name} 的客户端上报。"
                : $"{name} 的客户端尚未上报笼子状态。");
        else
        {
            var since = TimeText.Ago(status.StateAt);
            switch (status.State)
            {
                case CageStatusReporter.Caged:
                    Status.Line(StatusKind.Caution, status.EndsAt is { } end
                        ? $"{name} 自 {since} 起已入笼（{TimeText.Left(end - DateTimeOffset.UtcNow)}）。"
                        : $"{name} 自 {since} 起已入笼，直到你开笼。");
                    break;
                case CageStatusReporter.Armed:
                    IconGlyph.WrappedDisabled(status.EndsAt is { } wait
                        ? $"自 {since} 起等待 {name} 入笼，还将等待 {TimeText.Duration(wait - DateTimeOffset.UtcNow)}。"
                        : $"自 {since} 起等待 {name} 入笼。");
                    break;
                default:
                    IconGlyph.WrappedDisabled($"截至 {since}，{name} 不在笼中。");
                    break;
            }
            if (sent is { Open: false } s && s.At > status.StateAt.AddSeconds(5))
                IconGlyph.WrappedDisabled($"已于 {TimeText.Ago(s.At)} 发送「{s.Name}」，上报前每隔几分钟检查一次。");
        }

        if (plugin.OwnerCageStatus.RefusalFor(pairing) is { } refused)
            Status.Line(StatusKind.Error, refused.Open
                ? $"{name} 的客户端拒绝开笼（{TimeText.Ago(refused.At)}）：{refused.Code.ToOwnerText()}。"
                : $"{name} 的客户端拒绝「{refused.Name}」（{TimeText.Ago(refused.At)}）：{refused.Code.ToOwnerText()}。");

        SendButton.Draw(plugin, new SendSpec("cageOpen", "开笼") { Custom = SendNotice.Cage(() => CageSendAction.TryOpen(plugin)) });
        IconGlyph.HelpMarker("打开你关押服从者的笼子，或取消等待中的笼子。只有设置笼子的主人可以开笼。");
    }

    private void DrawCageSaveForm()
    {
        Layout.ItemWidth(200);
        ImGui.InputTextWithHint("##newCageName", "名称，例如宠物角", ref newCageName, CageLimits.MaxNameLength);
        Layout.ContinueRowOrWrap(Layout.Scaled(260));
        DrawRadiusFields("newCage", ref newCageRadius, ref newCageRadiusZ, ref newCagePinned);

        var valid = CageLimits.IsValidName(newCageName);
        using (ImRaii.Disabled(!valid))
        {
            if (ImGui.Button("在此保存笼子"))
            {
                if (CagePlaces.Capture(out var label, out var error) is { } place && Plugin.ObjectTable.LocalPlayer is { } player)
                {
                    plugin.Configuration.SavedCages.Add(new SavedCage
                    {
                        Name = newCageName.Trim(),
                        PlaceLabel = label,
                        Place = place,
                        Position = player.Position,
                        Radius = newCagePinned ? 0 : newCageRadius,
                        RadiusZ = newCageRadiusZ == newCageRadius ? null : newCageRadiusZ,
                    });
                    plugin.Configuration.Save();
                    newCageName = "";
                    cageSaveError = null;
                }
                else
                    cageSaveError = error ?? "无法读取当前位置。";
            }
        }
        IconGlyph.HelpMarker("保存脚下位置。室内会精确记录房屋或公寓，不会匹配其他同尺寸房屋。名称不能含引号。");
        ImGui.SameLine();
        DrawShowCageBounds();
        if (cageSaveError is not null)
            Status.Line(StatusKind.Error, cageSaveError);
    }

    private void DrawSavedCage(SavedCage cage, bool canSend)
    {
        var config = plugin.Configuration;
        ImGui.TextUnformatted(cage.Name);
        ImGui.SameLine();
        IconGlyph.WrappedDisabled($"{cage.PlaceLabel} - {CageLimits.DescribeSize(cage.Radius, cage.RadiusZ)}");

        var name = cage.Name;
        Layout.ItemWidth(160);
        if (ImGui.InputText("##name", ref name, CageLimits.MaxNameLength) && CageLimits.IsValidName(name))
        {
            cage.Name = name.Trim();
            config.Save();
        }
        Layout.ContinueRowOrWrap(Layout.Scaled(260));
        var radius = CageLimits.RoundSize(cage.Radius);
        var radiusZ = CageLimits.RoundSize(cage.RadiusZ ?? radius);
        var pinned = cage.Radius <= 0;
        if (DrawRadiusFields("saved", ref radius, ref radiusZ, ref pinned))
        {
            cage.Radius = pinned ? 0 : radius;
            cage.RadiusZ = radiusZ == radius ? null : radiusZ;
            config.Save();
        }

        var mode = cage.LockSeconds is null ? 0 : 1;
        Layout.ItemWidth(120);
        if (ImGui.Combo("##lockMode", ref mode, CageLockModes, CageLockModes.Length))
        {
            cage.LockSeconds = mode == 0 ? null : DefaultCageLockMinutes * 60;
            config.Save();
        }
        if (cage.LockSeconds is { } seconds)
        {
            Layout.ContinueRowOrWrap(Layout.Scaled(110));
            var minutes = seconds / 60;
            Layout.ItemWidth(80);
            if (ImGui.InputInt("分钟##lockMinutes", ref minutes, 5, 60))
            {
                cage.LockSeconds = (int)RestraintLock.Timed(TimeSpan.FromMinutes(Math.Max(1, minutes))).Duration!.Value.TotalSeconds;
                config.Save();
            }
        }
        IconGlyph.HelpMarker("直到开笼：由你开笼或对方紧急停止。定时：从实际入笼时开始计时，到期自动开笼，离线期间也会计时。");

        var armHours = CageLimits.ClampArmSeconds(cage.ArmSeconds) / 3600;
        Layout.ItemWidth(80);
        if (ImGui.InputInt("小时等待时间##armHours", ref armHours, 1, 24))
        {
            cage.ArmSeconds = CageLimits.ClampArmSeconds(Math.Max(1, armHours) * 3600);
            config.Save();
        }
        IconGlyph.HelpMarker("服从者不在场时等待其到达的时间（1 小时至 7 天），超时后取消。");

        SendButton.Draw(plugin, new SendSpec($"cageSend_{cage.Id}", "发送")
        {
            Help = "将服从者关在此处。在场时立即关笼，否则等对方到达。",
            Custom = SendNotice.Cage(() => CageSendAction.TrySend(plugin, cage)),
        });
        ImGui.SameLine();
        var apartment = CagePlaces.IsApartment(cage.Place);
        SendButton.Draw(plugin, new SendSpec($"cageBring_{cage.Id}", "带来并锁入")
        {
            Help = "需要传送权限。服从者会自动跨服、传送并走到此处，到达后锁入笼中。若在房屋内，还会自动进门走到笼边。",
            BlockedReason = apartment ? "无法自动前往公寓。请直接发送，服从者走入后会自动关笼。" : null,
            Custom = SendNotice.Cage(() => CageSendAction.TrySend(plugin, cage, bring: true)),
        });
        ImGui.SameLine();
        if (ImGui.Button("移至此处"))
        {
            if (CagePlaces.Capture(out var label, out var error) is { } place && Plugin.ObjectTable.LocalPlayer is { } player)
            {
                cage.Place = place;
                cage.PlaceLabel = label;
                cage.Position = player.Position;
                config.Save();
                cageSaveError = null;
            }
            else
                cageSaveError = error;
        }
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip("将此笼子移动到你脚下。");
        ImGui.SameLine();
        if (ConfirmDelete.Button("delete", cage.Name))
        {
            config.SavedCages.Remove(cage);
            config.Save();
        }
        ImGui.Separator();
    }

    /// Returns whether any changed.
    private static bool DrawRadiusFields(string id, ref float radius, ref float radiusZ, ref bool pinned)
    {
        var changed = ImGui.Checkbox($"固定在原地##{id}Pinned", ref pinned);
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip("固定时完全无法移动，否则可在矩形范围内自由移动。");
        if (pinned)
            return changed;
        ImGui.SameLine();
        Layout.ItemWidth(80);
        if (ImGui.SliderFloat($"X##{id}Radius", ref radius, CageLimits.MinRadius, CageLimits.MaxRadius, "%.1f"))
        {
            radius = CageLimits.RoundSize(radius);
            changed = true;
        }
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip("沿 X 轴（东西）可偏离中心的距离，单位为码。按住 Ctrl 点击可输入精确值。");
        ImGui.SameLine();
        Layout.ItemWidth(80);
        if (ImGui.SliderFloat($"Z 轴（码）##{id}RadiusZ", ref radiusZ, CageLimits.MinRadius, CageLimits.MaxRadius, "%.1f"))
        {
            radiusZ = CageLimits.RoundSize(radiusZ);
            changed = true;
        }
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip("沿 Z 轴（南北）可偏离中心的距离，单位为码。两轴相同时为正方形。按住 Ctrl 点击可输入精确值。");
        return changed;
    }

    private void DrawShowCageBounds()
    {
        var config = plugin.Configuration;
        var show = config.ShowCageBounds;
        if (ImGui.Checkbox("显示笼子边界", ref show))
        {
            config.ShowCageBounds = show;
            config.Save();
        }
        IconGlyph.HelpMarker("在脚下预览所设尺寸的笼子，保存前会随你移动。");
    }

    private void DrawSubCage()
    {
        var config = plugin.Configuration;
        if (!config.Permissions.Cage || !config.CageAcknowledged)
        {
            Status.Line(StatusKind.Caution, "笼子权限已关闭，主人无法将你关入笼中。请先在「设置 > 服务条款」中确认风险，再前往「设置 > 权限」启用。");
            DrawOpenPermissionButton(config.CageAcknowledged, "cagePerm");
        }

        if (plugin.CageService.Cage is not { } cage)
        {
            IconGlyph.WrappedDisabled("你目前不在笼中。");
            return;
        }

        var caged = cage.Phase == CagePhase.Caged;
        IconGlyph.WrappedColored(caged ? Theme.Caution : Theme.Muted,
            caged ? $"{cage.OwnerName} 将你关在「{cage.Name}」中。" : $"{cage.OwnerName} 设置了「{cage.Name}」，到达 {CagePlaces.Describe(cage.Place)} 时会自动关笼。");
        if (caged)
            IconGlyph.WrappedDisabled(cage.EndsAtUtc is { } end ? $"{TimeText.Left(end)}." : "直到对方开笼。");
        else if (!cage.HasClosed)
            IconGlyph.WrappedDisabled($"还会等待你 {TimeText.Duration(cage.ArmExpiresAtUtc - DateTime.UtcNow)}。关闭笼子权限即可取消。");
        IconGlyph.WrappedDisabled(cage.Post ? $"你被拴在柱子上，可在 {cage.Radius:0} 码内移动。" : cage.IsPinned ? "已固定，关笼期间无法移动。" : CageLimits.HalfExtents(cage.Radius, cage.RadiusZ) is var half && half.X == half.Y
            ? $"可在中心点 {half.X:0.#} 码内移动。"
            : $"沿 X 轴（东西）可移动 {half.X:0.#} 码，沿 Z 轴（南北）可移动 {half.Y:0.#} 码。");
        IconGlyph.WrappedDisabled("笼中无法离开、更改权限、挣扎、使用钥匙或解除束缚。紧急停止始终可以开笼。");
    }
}
