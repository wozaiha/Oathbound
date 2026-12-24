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
    private StatusMessage? importResult;
    private string? resetImportsResult;
    private StatusMessage? subExportResult;
    private string penumbraFolderSearch = "";
    private string newWardrobeAllowlistFolder = "";

    /// A gap means the tab was just (re)opened.
    private int lastSyncTabFrame = -10;

    private System.Threading.Tasks.Task<string?>? getLatestTask;
    private StatusMessage? getLatestResult;

    private void DrawPicturesNotShared()
    {
        var failed = plugin.RestraintThumbnailWorker.Failed(plugin.RestraintCommand.ThumbnailTargetBytes());
        if (failed.Count > 0)
            Status.Line(StatusKind.Error, $"图片无法压缩到要求大小，已不带图片分享：{string.Join(", ", failed)}。");
        var pending = plugin.RestraintCommand.PicturesLeftOut.Except(failed).ToList();
        if (pending.Count > 0)
            IconGlyph.WrappedDisabled($"正在准备共享图片：{string.Join(", ", pending)}。");
    }

    private void DrawSyncTab(bool ownerMode)
    {
        if (!ownerMode)
        {
            DrawSubExportSection();
            DrawPicturesNotShared();
            return;
        }

        // Checks once when the tab becomes visible, skipped if the last success was under a minute ago.
        var frame = ImGui.GetFrameCount();
        if (frame - lastSyncTabFrame > 1 && plugin.Configuration.ActivePairing is { Direction: PairingDirection.OwnerSide } openedPairing)
            plugin.CatalogAutoSync.RequestOwnerCheck(openedPairing, force: false);
        lastSyncTabFrame = frame;

        TwoColumns("syncColumns", () =>
            {
                using (Section.Begin("catalogRelay"))
                    DrawCatalogRelaySection();
            },
            () =>
            {
                using (Section.Begin("catalogFileFallback"))
                {
                    if (ImGui.CollapsingHeader("离线 / 旧版文件导入##catalogFileFallback"))
                    {
                        IconGlyph.WrappedDisabled("仅用于手动导入目录文件。通常会自动同步。");
                        DrawImportCommandsButton();
                    }
                }
            });
    }

    private void DrawSubExportSection()
    {
        var config = plugin.Configuration;
        using (Section.Begin("subRelayInfo", "云端目录同步"))
            DrawSubAutoSyncInfo(config);

        var scanBox = Section.Begin("subScan", "扫描");
        IconGlyph.WrappedDisabled("扫描可更新与主人共享的内容，之后会自动分享。");

        if (ImGui.Button("全部扫描"))
        {
            plugin.OutfitCommand.Rescan();
            plugin.GestureCommand.Rescan();
            plugin.MoodlesCommand.Rescan();
            plugin.RestraintCommand.RescanCatalog();
        }
        IconGlyph.HelpMarker("重新扫描设计、动画、状态和共享束缚文件夹。");
        scanBox.Dispose();

        using (Section.Begin("scanWardrobe"))
            DrawGatedScan(DependencyId.Glamourer, () => DrawWardrobeScanBody(config));
        using (Section.Begin("scanGesture"))
            DrawGatedScan(DependencyId.Penumbra, () => DrawGestureScanBody(config));
        using (Section.Begin("scanRestraint"))
            DrawGatedScan(DependencyId.Penumbra, () => DrawRestraintScanBody(config));
        using (Section.Begin("scanMoodles"))
            DrawGatedScan(DependencyId.Moodles, () => DrawMoodlesScanBody(config));

        // A trigger with an action too long for a single message can't be shared.
        var tooLong = config.Aliases.CustomTriggers.Where(t => SharedPresetCommands.IsTooLongToShare(t, config)).Select(t => t.Alias).ToList();
        if (tooLong.Count > 0)
        {
            using (Section.Begin("subShareLimits", "未分享"))
                Status.Line(StatusKind.Caution, $"有 {tooLong.Count} 个自定义触发器过长，无法分享：{string.Join(", ", tooLong)}。每项操作必须能放进一条聊天消息。请缩短束缚、动画、预设名称或聊天文本后再分享。");
        }

        using var exportBox = Section.Begin("subExport", "离线 / 手动导出");
        IconGlyph.WrappedDisabled("仅在自动同步不可用时需要。");

        var hasAnythingToExport = plugin.OutfitCommand.LastScanTotalDesigns is not null || plugin.GestureCommand.LastScanTotalMods is not null ||
            plugin.MoodlesCommand.LastScanTotalStatuses is not null || config.RestraintMapping.Devices.Count > 0;
        using (ImRaii.Disabled(!hasAnythingToExport))
        {
            if (ImGui.Button("导出…"))
            {
                plugin.FileDialogManager.SaveFileDialog("导出 Oathbound 目录", ".txt", "collar-export", ".txt", (ok, path) =>
                {
                    if (!ok)
                        return;
                    try
                    {
                        System.IO.File.WriteAllText(path, plugin.CatalogSyncService.BuildExport());
                        subExportResult = StatusMessage.Ok($"已导出至 {path}，请将文件发送给主人。");
                    }
                    catch (Exception ex)
                    {
                        subExportResult = StatusMessage.Error($"导出失败：{ex.Message}");
                    }
                });
            }
        }
        if (!hasAnythingToExport)
            IconGlyph.HelpMarker("导出前请先扫描上方至少一个类别，或标记一个束缚设备。");
        Status.Line(subExportResult);
    }

    private void DrawSubAutoSyncInfo(PluginConfig config)
    {
        IconGlyph.WrappedDisabled("目录变更时会自动分享给主人。");

        if (Layout.WrappedCheckbox("每 15 分钟自动重新扫描", config.AutoRescanCatalogs, out var autoRescan))
        {
            config.AutoRescanCatalogs = autoRescan;
            config.Save();
        }
        IconGlyph.HelpMarker("登录时及每隔 15 分钟重新扫描，自动将新增内容分享给主人。");

        foreach (var pairing in config.Pairings.Where(p => p is { Direction: PairingDirection.SubSide, IsPaired: true }))
        {
            var name = pairing.PeerName ?? "你的主人";
            if (pairing.LastPublishedCatalogUnixSeconds > 0)
                IconGlyph.WrappedDisabled($"上次分享给 {name}：{TimeText.Date(pairing.LastPublishedCatalogUnixSeconds)}。");
            else
                IconGlyph.WrappedDisabled($"尚未分享给 {name}，下次扫描后会自动发送。");
            DrawSubPublishStatus(pairing, name);
        }
    }

    private void DrawSubPublishStatus(PairingState pairing, string name)
    {
        var delivery = pairing.CatalogDelivery;
        switch (Relay.MailboxStatusService.Evaluate(delivery, pairing.LastPublishedMailboxSnapshotId))
        {
            case Relay.MailboxSentState.Delivered:
                Status.Line(StatusKind.Ok, $"已送达，{name} 的插件已于 {TimeText.Date(delivery.PeerReceiptAt)} 确认。");
                break;
            case Relay.MailboxSentState.PickedUp:
                IconGlyph.WrappedDisabled($"{name} 的插件已接收。");
                break;
            case Relay.MailboxSentState.AwaitingConfirmation:
                IconGlyph.WrappedDisabled($"已接收，等待 {name} 的插件确认。");
                break;
            case Relay.MailboxSentState.Waiting:
                IconGlyph.WrappedDisabled($"等待 {name} 的插件接收。");
                break;
            case Relay.MailboxSentState.Rejected:
                var resending = Relay.MailboxStatusService.ShouldResend(delivery, pairing.LastPublishedMailboxSnapshotId);
                Status.Line(StatusKind.Error, $"{name} 的插件无法读取你上次的目录：{MailboxStatusText.Reject(delivery.PeerReceiptCode)}。 "
                    + (resending ? "正在重新发送。" : "目录变更后才会重新发送。"));
                break;
            case Relay.MailboxSentState.Lost:
                IconGlyph.WrappedDisabled($"上次的目录未送达 {name}，正在重发。");
                break;
        }

        var retry = pairing.NextPublishRetryUnixSeconds > 0 ? TimeText.Date(pairing.NextPublishRetryUnixSeconds) : null;
        if (pairing.LastPublishError is { } error)
        {
            if (pairing.LastPublishOutcome == Relay.MailboxPublishOutcome.NotReady)
                IconGlyph.WrappedDisabled(error);
            else
                Status.Line(StatusKind.Error, $"上次自动分享给 {name} 时失败：{error}{(retry is { } failRetry ? $" 预计 {failRetry} 重试。" : "")}");
        }
        else if (pairing.LastPublishOutcome == Relay.MailboxPublishOutcome.NotReady)
        {
            IconGlyph.WrappedDisabled($"等待 {name} 的插件设置自动同步。");
        }
        if (pairing.LastPublishOutcome == Relay.MailboxPublishOutcome.RateLimited && retry is { } r)
        {
            IconGlyph.WrappedDisabled($"等待中继服务器的上传间隔结束，预计 {r} 发送更改。");
            return;
        }
        var (pending, opensAtUtc) = plugin.CatalogAutoSync.PendingChange(pairing);
        if (pending && opensAtUtc > DateTime.UtcNow)
            IconGlyph.WrappedDisabled($"等待中继服务器的上传间隔结束，预计 {TimeText.Date(opensAtUtc)} 发送更改。");
        else if (pending)
            IconGlyph.WrappedDisabled("几分钟后将发送更改。");
    }

    /// One missing plugin disables only its own source's section.
    private void DrawGatedScan(DependencyId required, Action draw)
    {
        var blocked = DependencyGates.FeatureBlockedReason(plugin, required);
        using (ImRaii.Disabled(blocked is not null))
            draw();
        if (blocked is not null)
            Status.Line(StatusKind.Error, blocked);
    }

    private void DrawWardrobeScanBody(PluginConfig config)
    {
        IconGlyph.Text(FontAwesomeIcon.Tshirt, "衣柜设计白名单与扫描");
        ImGui.Separator();
        IconGlyph.WrappedDisabled("未添加文件夹时共享全部设计。添加文件夹可限制共享范围。");
        IconGlyph.HelpMarker("仅共享以下 Glamourer 文件夹中的设计。");

        DrawAllowlistBody(config.WardrobeFolderAllowlist, ref newWardrobeAllowlistFolder, "wardrobe");

        ImGui.Spacing();
        if (ImGui.Button("重新扫描衣柜"))
            plugin.OutfitCommand.Rescan();
        IconGlyph.HelpMarker("重新读取 Glamourer 设计。");

        DrawWardrobeScanFeedback();
    }

    private void DrawWardrobeScanFeedback()
    {
        var wardrobe = plugin.Configuration.WardrobeMapping;
        var lastScanTotal = plugin.OutfitCommand.LastScanTotalDesigns;

        if (plugin.OutfitCommand.LastScanError is { } scanError)
            Status.Line(StatusKind.Error, scanError);

        if (lastScanTotal is null)
        {
            IconGlyph.WrappedDisabled("本次会话尚未扫描。");
            return;
        }

        var matched = wardrobe.LocalDesigns.Count;
        var color = matched > 0 ? Theme.Ok : Theme.Caution;
        var scope = plugin.Configuration.WardrobeFolderAllowlist.Count == 0 ? "全部设计" : "按文件夹筛选";
        IconGlyph.WrappedColored(color, $"找到 {lastScanTotal} 个已保存设计，{matched} 个可用（{scope}）。");

        if (matched == 0)
            return;

        if (ImGui.Button("复制名称##wardrobe"))
            ImGui.SetClipboardText(string.Join("\n", wardrobe.LocalDesigns.Values.Select(d => d.Name)));
        IconGlyph.HelpMarker("将列表复制为文本，方便把名称发送给主人。");

        using var _ = ImRaii.Child("wardrobeCatalog", new Vector2(0, Scaled(80)), true);
        foreach (var entry in wardrobe.LocalDesigns.Values)
            ImGui.BulletText(entry.Name);
    }

    private void DrawGestureScanBody(PluginConfig config)
    {
        IconGlyph.Text(FontAwesomeIcon.TheaterMasks, "要扫描的动画模组");
        ImGui.Separator();
        IconGlyph.WrappedDisabled("未选择文件夹或模组时扫描全部。");
        DrawPenumbraFolderPicker("动画文件夹", config.SelectedGestureFolders, config);
        ImGui.InputTextWithHint("##gestureModSearch", "搜索模组名称…", ref gestureModSearch, 128);
        var installed = plugin.GestureCommand.GetInstalledMods();
        using (ImRaii.Child("gestureModPicker", new Vector2(0, Scaled(180)), true))
        {
            foreach (var mod in installed.Where(m =>
                         (config.SelectedGestureFolders.Count == 0 || (m.SortPath is { } path && config.SelectedGestureFolders.Any(f =>
                             path.Equals(f, StringComparison.OrdinalIgnoreCase) || path.StartsWith(f + "/", StringComparison.OrdinalIgnoreCase)))) &&
                         (string.IsNullOrWhiteSpace(gestureModSearch) || m.Name.Contains(gestureModSearch.Trim(), StringComparison.OrdinalIgnoreCase))))
            {
                var selected = config.SelectedGestureMods.Contains(mod.Directory);
                if (ImGui.Checkbox($"{mod.Name}##gestureMod_{mod.Directory}", ref selected))
                {
                    if (selected) config.SelectedGestureMods.Add(mod.Directory); else config.SelectedGestureMods.Remove(mod.Directory);
                    config.Save();
                }
                if (mod.SortPath != null) { ImGui.SameLine(); IconGlyph.WrappedDisabled(mod.SortPath); }
            }
        }

        ImGui.Spacing();
        if (ImGui.Button("重新扫描动画"))
            plugin.GestureCommand.Rescan();
        IconGlyph.HelpMarker("读取所有已安装模组，或仅读取你选中的模组。");

        DrawGestureScanFeedback();
    }

    private void DrawRestraintScanBody(PluginConfig config)
    {
        IconGlyph.Text(FontAwesomeIcon.Lock, "共享的 Penumbra 束缚");
        ImGui.Separator();
        IconGlyph.WrappedDisabled("仅与主人共享以下文件夹中的束缚模组。");
        DrawPenumbraFolderPicker("束缚文件夹", config.SelectedRestraintFolders, config);
        if (ImGui.Button("重新扫描束缚")) plugin.RestraintCommand.RescanCatalog();
        var command = plugin.RestraintCommand;
        if (command.LastScanError is { } error) Status.Line(StatusKind.Error, error);
        else if (command.LastScanTotalMods is not null)
            IconGlyph.WrappedColored(config.RestraintMapping.LocalCatalog.Count > 0 ? Theme.Ok : Theme.Caution,
                $"匹配 {command.LastScanMatchedMods} 个模组，找到 {config.RestraintMapping.LocalCatalog.Count} 个束缚选项。");
        if (config.SelectedRestraintFolders.Count == 0)
            Status.Line(StatusKind.Caution, "未选择文件夹，Penumbra 共享束缚目录为空。");
        using var child = ImRaii.Child("restraintCatalogPreview", new Vector2(0, Scaled(100)), true);
        foreach (var entry in config.RestraintMapping.LocalCatalog.Values.OrderBy(x => x.ModName))
            ImGui.BulletText(entry.ModName);
    }

    private void DrawPenumbraFolderPicker(string label, List<string> selected, PluginConfig config)
    {
        var installed = plugin.GestureCommand.GetInstalledMods();
        var folders = installed.Select(x => x.SortPath).Where(x => !string.IsNullOrWhiteSpace(x))
            .SelectMany(x => ParentFolders(x!)).Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(x => x, StringComparer.OrdinalIgnoreCase).ToList();
        var preview = selected.Count == 0 ? "无" : $"已选择 {selected.Count} 项";
        if (ImGui.BeginCombo($"{label}##{label}", preview))
        {
            ImGui.InputTextWithHint($"##folderSearch{label}", "搜索文件夹…", ref penumbraFolderSearch, 128);
            foreach (var folder in folders.Where(x => string.IsNullOrWhiteSpace(penumbraFolderSearch) || x.Contains(penumbraFolderSearch, StringComparison.OrdinalIgnoreCase)))
            {
                var chosen = selected.Contains(folder, StringComparer.OrdinalIgnoreCase);
                if (ImGui.Selectable(folder, chosen, ImGuiSelectableFlags.DontClosePopups))
                {
                    if (chosen) selected.RemoveAll(x => x.Equals(folder, StringComparison.OrdinalIgnoreCase)); else selected.Add(folder);
                    config.Save();
                }
                if (ImGui.IsItemHovered()) ImGui.SetTooltip(folder);
            }
            ImGui.EndCombo();
        }
        foreach (var folder in selected.ToList())
        {
            var missing = !folders.Contains(folder, StringComparer.OrdinalIgnoreCase);
            TextWithActions(missing ? $"{folder}（缺失）" : folder, ButtonWidth("移除"));
            if (ImGui.Button($"移除##{label}{folder}")) { selected.Remove(folder); config.Save(); }
            if (ImGui.IsItemHovered()) ImGui.SetTooltip(folder);
        }
    }

    private static IEnumerable<string> ParentFolders(string path)
    {
        var normalized = path.Replace('\\', '/').Trim('/');
        var parts = normalized.Split('/', StringSplitOptions.RemoveEmptyEntries);
        for (var i = 1; i < parts.Length; i++) yield return string.Join('/', parts.Take(i));
    }

    private void DrawGestureScanFeedback()
    {
        var gestureMapping = plugin.Configuration.GestureMapping;
        var lastScanTotal = plugin.GestureCommand.LastScanTotalMods;

        if (lastScanTotal is null)
        {
            IconGlyph.WrappedDisabled("本次会话尚未扫描。");
            return;
        }

        if (plugin.GestureCommand.LastScanError is { } error)
        {
            Status.Line(StatusKind.Error, error);
            return;
        }
        var matched = gestureMapping.LocalCatalog.Count;
        var color = matched > 0 ? Theme.Ok : Theme.Caution;
        var selectionCount = plugin.Configuration.SelectedGestureMods.Count;
        var scope = selectionCount == 0 ? "全部模组" : $"已手动选择 {selectionCount} 项";
        IconGlyph.WrappedColored(color, $"找到 {lastScanTotal} 个已安装模组，{scope}，发现 {matched} 个动画触发动作。");

        if (matched == 0 && lastScanTotal > 0)
        {
            ImGui.TextWrapped("当前扫描范围内未找到可播放的动画选项。");
            return;
        }

        if (matched == 0)
            return;

        if (ImGui.Button("复制名称##gesture"))
        {
            ImGui.SetClipboardText(plugin.GestureCommand.ExportCatalog());
        }
        IconGlyph.HelpMarker("复制这些动画，方便主人从剪贴板添加。");

        using var _ = ImRaii.Child("gestureCatalog", new Vector2(0, Scaled(80)), true);
        foreach (var entry in gestureMapping.LocalCatalog.Values)
        {
            ImGui.BulletText(entry.DisplayLabel);
        }
    }

    /// Reads individual statuses rather than presets, so the Owner can command a single status.
    private void DrawMoodlesScanBody(PluginConfig config)
    {
        IconGlyph.Text(FontAwesomeIcon.TheaterMasks, "扫描 Moodles 状态");
        ImGui.Separator();
        IconGlyph.WrappedDisabled("直接读取你的 Moodles 状态，无需额外设置。");

        if (ImGui.Button("重新扫描 Moodles 状态"))
            plugin.MoodlesCommand.Rescan();
        IconGlyph.HelpMarker("重新读取 Moodles 状态。添加新状态后请重新扫描。");

        DrawMoodlesScanFeedback();
    }

    private void DrawMoodlesScanFeedback()
    {
        var moodlesMapping = plugin.Configuration.MoodlesMapping;
        var lastScanTotal = plugin.MoodlesCommand.LastScanTotalStatuses;

        if (plugin.MoodlesCommand.LastScanStatus is MoodlesScanStatus.Unavailable or MoodlesScanStatus.Failed)
        {
            Status.Line(StatusKind.Error, plugin.MoodlesCommand.LastScanError ?? "扫描 Moodles 状态失败。");
            if (moodlesMapping.LocalCatalog.Count > 0)
                IconGlyph.WrappedDisabled($"已保留上次成功扫描的 {moodlesMapping.LocalCatalog.Count} 个状态。");
            return;
        }

        if (lastScanTotal is null)
        {
            IconGlyph.WrappedDisabled("本次会话尚未扫描。");
            return;
        }

        Status.Line(StatusKind.Ok, $"扫描成功，找到 {lastScanTotal} 个已注册状态。");

        if (lastScanTotal == 0)
            return;

        if (ImGui.Button("复制名称##moodles"))
            ImGui.SetClipboardText(string.Join("\n", moodlesMapping.LocalCatalog.Values.Select(s => s.Name).Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(x => x)));
        IconGlyph.HelpMarker("将列表复制为文本，方便把名称发送给主人。");

        using var _ = ImRaii.Child("moodlesCatalog", new Vector2(0, Scaled(80)), true);
        foreach (var entry in moodlesMapping.LocalCatalog.Values)
        {
            ImGui.PushID(entry.StatusId);
            ImGui.BulletText(entry.Name);
            ImGui.PopID();
        }
    }

    /// "Empty = all"; prefix matching when narrowed.
    private void DrawAllowlistBody(List<string> allowlist, ref string newFolderInput, string idSuffix)
    {
        for (var i = 0; i < allowlist.Count; i++)
        {
            ImGui.PushID(i);
            ImGui.Bullet();
            ImGui.SameLine();
            TextWithActions(allowlist[i], ButtonWidth("移除"));
            if (ImGui.Button("移除"))
            {
                allowlist.RemoveAt(i);
                plugin.Configuration.Save();
                ImGui.PopID();
                break;
            }
            ImGui.PopID();
        }

        ImGui.InputText($"##newFolder_{idSuffix}", ref newFolderInput, 128);
        ContinueRowOrWrap(ButtonWidth("添加文件夹"));
        if (ImGui.Button($"添加文件夹##{idSuffix}") && newFolderInput.Length > 0)
        {
            allowlist.Add(newFolderInput);
            plugin.Configuration.Save();
            newFolderInput = "";
        }
    }

    private void DrawImportCommandsButton()
    {
        const string importLabel = "导入命令";
        const string resetLabel = "重置导入内容";
        var importWidth = ImGui.CalcTextSize(importLabel).X + ImGui.GetStyle().FramePadding.X * 2f;
        var resetWidth = ImGui.CalcTextSize(resetLabel).X + ImGui.GetStyle().FramePadding.X * 2f;
        var totalWidth = importWidth + ImGui.GetStyle().ItemSpacing.X + resetWidth;
        var avail = ImGui.GetContentRegionAvail().X;
        if (avail > totalWidth)
            ImGui.SetCursorPosX(ImGui.GetCursorPosX() + (avail - totalWidth) / 2f);

        if (ImGui.Button(importLabel))
        {
            plugin.FileDialogManager.OpenFileDialog("导入 Oathbound 目录", ".txt", (ok, path) =>
            {
                if (!ok)
                    return;
                try
                {
                    var text = System.IO.File.ReadAllText(path);
                    // Paired with this Sub: re-importing their file replaces what they shared before, like a relay refresh.
                    if (plugin.CatalogSyncService.TryApplyFileAsPairSnapshot(text, plugin.Configuration.ActivePairing) is { } shared)
                    {
                        var whose = shared.From?.PeerName is { } peer ? $"{peer}'s" : "服从者的";
                        importResult = shared.Error is { } sharedError ? StatusMessage.Error(sharedError)
                            : shared.Skipped ? StatusMessage.Ok($"已有 {whose[..^2]} 的更新版本目录，未作更改。")
                            : StatusMessage.Ok($"已从 {whose} 的文件更新：新增 {shared.Added} 项，更新 {shared.Updated} 项，移除 {shared.Removed} 项。你自己的命令保持不变。");
                        resetImportsResult = null;
                        return;
                    }
                    var result = plugin.CatalogSyncService.ParseImport(text);
                    var duplicateNote = result.Duplicates > 0 ? $" 已跳过 {result.Duplicates} 个重复项。" : "";
                    importResult = result.Error is { } parseError ? StatusMessage.Error(parseError) : StatusMessage.Ok(result.TotalAdded == 0
                        ? $"没有新内容，文件中的所有项目都已导入或重复。{duplicateNote}"
                        : $"已导入 {result.TotalAdded} 条新命令：称号 {result.Title}、套装 {result.Wardrobe}、动画 {result.Gesture}、状态 {result.Moodles}、束缚 {result.Restraints}、组合 {result.Bundles}。{duplicateNote}");
                    resetImportsResult = null;
                }
                catch (Exception ex)
                {
                    importResult = StatusMessage.Error($"导入失败：{ex.Message}");
                }
            });
        }

        ImGui.SameLine();

        /// Removes only Imported-sourced entries. The Custom Trigger list mixes imported and manual bundles, so it's cleared whole.
        if (ImGui.Button(resetLabel))
        {
            var quick = plugin.Configuration.QuickCommands;
            RemoveImportedEntries(quick.Titles);
            RemoveImportedEntries(quick.Outfits);
            RemoveImportedEntries(quick.Gestures);
            RemoveImportedEntries(quick.Moodles);
            RemoveImportedEntries(quick.Restraints);
            quick.Aliases.Clear();
            // Only the shown Sub's: the others' imports aren't in these lists.
            plugin.Configuration.GestureMapping.PeerCatalogs.Remove(quick.ShownPairIdHash ?? "");
            plugin.Configuration.RestraintMapping.PeerCatalogs.Remove(quick.ShownPairIdHash ?? "");
            plugin.CatalogStore.Save(plugin.Configuration);
            plugin.Configuration.Save();
            ownerRestraintDraft = null;
            resetImportsResult = "所有导入内容已清空。";
            importResult = null;
        }
        IconGlyph.HelpMarker("清空从服从者导入的全部内容，包括所有组合。你自己添加的命令会保留。");

        Status.Line(importResult);
        if (resetImportsResult is not null)
            Status.Line(StatusKind.Ok, resetImportsResult);
    }

    private static void RemoveImportedEntries(List<QuickCommand> list) =>
        list.RemoveAll(cmd => cmd.Source == ImportSource.Imported);

    private void DrawCatalogRelaySection()
    {
        var mailbox = plugin.CatalogMailboxService;
        var pairing = plugin.Configuration.ActivePairing;
        IconGlyph.Text(FontAwesomeIcon.CloudDownloadAlt, "云端目录同步");
        IconGlyph.WrappedDisabled("服从者的目录变更后会自动同步到这里。");
        if (pairing is not { Direction: PairingDirection.OwnerSide })
        {
            IconGlyph.WrappedDisabled("当前没有主人身份的配对。请在上方选择或前往设置配对。");
            return;
        }

        var (stateColor, stateText) = DescribeCatalogSyncState(pairing, mailbox);
        IconGlyph.WrappedColored(stateColor, stateText);
        if (pairing.LastMailboxCheckError is { Length: > 0 } checkError)
            Status.Line(StatusKind.Error, $"上次检查：{checkError}");

        if (getLatestTask is { IsCompleted: true } done)
        {
            // GetLatestAsync returns null once it has asked, so anything it returns is why it couldn't.
            getLatestResult = !done.IsCompletedSuccessfully ? StatusMessage.Error("检查时出现意外错误，详见 /xllog。")
                : done.Result is { } latestError ? StatusMessage.Error(latestError) : null;
            getLatestTask = null;
        }
        var busy = getLatestTask is not null || mailbox.IsChecking(pairing.Id);
        using (ImRaii.Disabled(busy))
        {
            if (ImGui.Button(busy ? "检查中…" : "获取最新内容"))
            {
                getLatestResult = null;
                getLatestTask = mailbox.GetLatestAsync(pairing, System.Threading.CancellationToken.None);
            }
        }
        IconGlyph.HelpMarker("先接收待处理的内容，然后请求服从者的插件立即发送目录。若对方离线，将在下次登录时发送。");
        Status.Line(getLatestResult);

        if (pairing.SubLastPublishedUnixSeconds is { } published)
            IconGlyph.WrappedDisabled($"服从者上次分享更改：{TimeText.Date(published)}。");
        if (pairing.LastAcceptedCatalogSyncUnixSeconds > 0)
            IconGlyph.WrappedDisabled($"上次导入：{TimeText.Date(pairing.LastAcceptedCatalogSyncUnixSeconds)}。");
        if (pairing.LastMailboxCheckOkUnixSeconds > 0)
            IconGlyph.WrappedDisabled($"上次检查：{TimeText.Date(pairing.LastMailboxCheckOkUnixSeconds)}。");

        if (mailbox.LastAutoImport is { } auto && auto.PairingId == pairing.Id && auto.Result is { Error: null } result && result.Added + result.Updated + result.Removed > 0)
            Status.Line(StatusKind.Ok, $"上次同步：新增 {result.Added} 项，更新 {result.Updated} 项，移除 {result.Removed} 项。");
    }

    /// Priority order: Syncing > Last sync failed > Sub can't share > Asked for latest > Out of date (no successful
    /// check in ~2h) > No catalog yet > Up to date.
    private static (Vector4 Color, string Text) DescribeCatalogSyncState(PairingState pairing, Relay.CatalogMailboxService mailbox)
    {
        if (mailbox.IsSyncing(pairing.Id))
            return (Theme.Info, "同步中：服从者的目录已更改，正在导入…");
        if (pairing.LastSyncFailure is { Length: > 0 } failure)
            return (Theme.Error, $"上次同步失败：{failure}");
        if (MailboxStatusText.IsProblem(pairing.CatalogDelivery.PeerSenderCode))
        {
            var code = pairing.CatalogDelivery.PeerSenderCode;
            var fix = code switch
            {
                Relay.MailboxStatusCodes.KeyUnverified => " 点击「获取最新内容」可替换。",
                Relay.MailboxStatusCodes.NotScanned => " 对方扫描后会自动分享。",
                _ => "",
            };
            return (Theme.Error, $"服从者无法分享，对方插件{MailboxStatusText.SenderProblem(code, "目录")}。{fix}");
        }
        if (pairing.CatalogRefreshRequestedUnixSeconds > Math.Max(pairing.SubLastPublishedUnixSeconds ?? 0, pairing.LastAcceptedCatalogSyncUnixSeconds))
            return (Theme.Caution, $"已于 {TimeText.Date(pairing.CatalogRefreshRequestedUnixSeconds)} 请求最新目录，正在等待服从者的插件发送。");

        var lastOk = pairing.LastMailboxCheckOkUnixSeconds;
        if (lastOk == 0)
            return (Theme.Caution, "已过期：本次更新后尚未检查，即将检查。");
        var sinceOk = DateTimeOffset.UtcNow - DateTimeOffset.FromUnixTimeSeconds(lastOk);
        if (sinceOk > TimeSpan.FromHours(2))
            return (Theme.Error, $"已过期：自 {TimeText.Date(lastOk)} 起无法检查更新。");
        // A key replacement clears the relay's upload time, so a past import also counts as having heard from them.
        if (pairing.SubLastPublishedUnixSeconds is null && pairing.LastAcceptedCatalogSyncUnixSeconds == 0)
            return (Theme.Caution, "尚未收到服从者的目录。对方插件扫描后会自动发送，也可点击「获取最新内容」立即请求。");
        return (Theme.Ok, "已是最新。");
    }
}
