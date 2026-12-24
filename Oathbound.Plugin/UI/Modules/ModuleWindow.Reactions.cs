using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Dalamud.Interface.Utility.Raii;
using Oathbound.Plugin.Commands;
using Oathbound.Plugin.Config;
using Oathbound.Plugin.Ipc;
using Oathbound.Plugin.Safety;
using static Oathbound.Plugin.UI.Layout;

namespace Oathbound.Plugin.UI;

/// The Reactions module. Available to both roles; nothing here involves a paired peer.
public sealed partial class ModuleWindow
{
    private ReactionRule? reactionDraft;
    private string? reactionError;
    private string reactionEmoteSearch = "";
    private string reactionGestureSearch = "";
    private string reactionModSearch = "";
    private IReadOnlyList<MoodlesStatus>? reactionMoodles;
    private Dictionary<string, string>? reactionModList;

    private static readonly string[] ReactionTriggerNames = ["对我使用的情感动作", "触发词后的聊天短语"];
    private static readonly string[] ReactionDirectionNames = ["任意方向", "在我前方", "在我后方"];
    /// In GestureFacing order.
    private static readonly string[] GestureFacingNames = ["触发者", "我的当前目标", "不指定"];

    private static List<(uint Id, string Name, string Command)>? emoteRows;

    /// Cached once.
    private static List<(uint Id, string Name, string Command)> EmoteRows => emoteRows ??=
        Plugin.DataManager.GetExcelSheet<Lumina.Excel.Sheets.Emote>()
            .Where(e => e.RowId > 0 && e.Name.ExtractText().Length > 0)
            .Select(e => (e.RowId, Name: e.Name.ExtractText(), Command: e.TextCommand.ValueNullable?.Command.ExtractText() ?? ""))
            .Where(e => e.Command.Length > 0)
            .OrderBy(e => e.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();

    private static string EmoteLabel(uint id) =>
        EmoteRows.FirstOrDefault(e => e.Id == id) is { Name: not null } row && row.Id != 0 ? $"{row.Name} ({row.Command})" : "（未选择情感动作）";

    private void DrawReactionsModule()
    {
        var config = plugin.Configuration;
        var reactions = plugin.ReactionService;
        IconGlyph.WrappedDisabled("有人对你使用情感动作或说出指定短语时，让角色自动作出反应。仅在本机运行。");

        if (plugin.RuntimeState.ReactionsSuspended)
        {
            using (Section.Begin("reactionsSuspended"))
            {
                Status.Line(StatusKind.Caution, "紧急停止已暂停反应。手动恢复前，下方所有反应均不会触发。");
                if (ImGui.Button("恢复反应"))
                    plugin.RuntimeState.ReactionsSuspended = false;
            }
        }

        if (reactions.ActiveMods.Count > 0)
        {
            using (Section.Begin("reactionActiveMods", "由反应启用的模组"))
            {
                foreach (var mod in reactions.ActiveMods.ToList())
                {
                    ImGui.AlignTextToFramePadding();
                    ImGui.TextUnformatted(mod.Name.Length > 0 ? mod.Name : mod.Directory);
                    ContinueRowOrWrap(ButtonWidth("关闭"));
                    if (ImGui.Button($"关闭##reactionMod{mod.ReactionId}"))
                        reactions.TurnOff(mod);
                }
            }
        }

        var items = config.Reactions.Select(r => new ListDetailItem($"reaction:{r.Id}", ReactionLabel(r), null, r.Enabled ? null : "已暂停",
            Tooltip: ReactionSummary(r))).ToList();
        if (reactionList.Selected == NewReactionKey)
            items.Add(new ListDetailItem(NewReactionKey, "新建反应"));

        using (Section.Begin("reactionList", "你的反应"))
        {
            reactionList.Draw("reactions", items,
                () =>
                {
                    var newReaction = ImGui.Button("+ 新建##reaction");
                    TutorialService.Anchor(TutorialAnchors.ReactionNew);
                    if (!newReaction)
                        return;
                    reactionDraft = new ReactionRule();
                    reactionError = null;
                    reactionList.Select(NewReactionKey);
                },
                item => DrawReactionDetail(config, item),
                () => reactionDraft is { } d && (reactionList.Selected == NewReactionKey
                    ? d.HasAnyAction || d.Name.Trim().Length > 0
                    : config.Reactions.FirstOrDefault(r => r.Id == d.Id) is { } saved && JsonSerializer.Serialize(saved) != JsonSerializer.Serialize(d)),
                item =>
                {
                    reactionDraft = null;
                    reactionError = null;
                    if (config.Reactions.FirstOrDefault(r => $"reaction:{r.Id}" == item?.Key) is { } rule)
                        StartReactionEdit(rule);
                },
                "暂无反应。点击「+ 新建」添加。");
        }
    }

    private readonly ListDetail reactionList = new();
    private const string NewReactionKey = "new:reaction";

    private void DrawReactionDetail(PluginConfig config, ListDetailItem? item)
    {
        if (item is null)
        {
            IconGlyph.WrappedDisabled("选择反应或点击「+ 新建」。");
            return;
        }
        if (item.Key == NewReactionKey)
        {
            // On the "+ New" click frame the old selection's detail still draws and reloads its copy as the draft;
            // never let that copy stand in for the new reaction, or Add overwrites the saved one.
            if (reactionDraft is null || config.Reactions.Any(r => r.Id == reactionDraft.Id))
                reactionDraft = new ReactionRule();
            DrawReactionEditor(reactionDraft);
            return;
        }
        if (config.Reactions.FirstOrDefault(r => $"reaction:{r.Id}" == item.Key) is not { } rule)
            return;

        ImGui.PushID(rule.Id);
        ImGui.TextColored(Theme.AccentHover, ReactionLabel(rule));
        var enabled = rule.Enabled;
        if (ImGui.Checkbox("开启##reactionEnabled", ref enabled))
        {
            rule.Enabled = enabled;
            config.Save();
        }
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip(enabled ? "已启用，点击暂停此反应" : "已暂停，点击启用");
        ImGui.SameLine();
        if (ConfirmDelete.Button("delete", ReactionLabel(rule)))
        {
            config.Reactions.Remove(rule);
            config.Save();
            reactionDraft = null;
            reactionList.Deleted();
            ImGui.PopID();
            return;
        }
        IconGlyph.WrappedDisabled(ReactionSummary(rule) + LastFiredText(rule));
        // Save and Cancel end the edit; reopen it so the detail pane always shows the editor.
        if (reactionDraft?.Id != rule.Id)
            StartReactionEdit(rule);
        if (reactionDraft is { } draft)
            DrawReactionEditor(draft);
        ImGui.PopID();
    }

    private void StartReactionEdit(ReactionRule rule)
    {
        // Edited as a copy, so Cancel leaves the saved reaction untouched.
        reactionDraft = JsonSerializer.Deserialize<ReactionRule>(JsonSerializer.Serialize(rule));
        reactionError = null;
    }

    private string LastFiredText(ReactionRule rule)
    {
        if (plugin.ReactionService.LastFired(rule.Id) is not { } ticks)
            return "";
        var ago = TimeSpan.FromMilliseconds(Environment.TickCount64 - ticks);
        return ago.TotalMinutes < 1 ? $" · {(int)ago.TotalSeconds} 秒前触发" : ago.TotalHours < 1 ? $" · {(int)ago.TotalMinutes} 分钟前触发" : $" · {(int)ago.TotalHours} 小时前触发";
    }

    private static string ReactionLabel(ReactionRule rule) =>
        rule.Name.Trim().Length > 0 ? rule.Name.Trim()
        : rule.TriggerKind == ReactionTriggerKind.Emote ? EmoteLabel(rule.EmoteId)
        : rule.ChatPhrase.Trim().Length > 0 ? $"\"{rule.ChatPhrase.Trim()}\"" : "（未设置短语）";

    private string ReactionSummary(ReactionRule rule)
    {
        var when = rule.TriggerKind == ReactionTriggerKind.Emote
            ? $"当{(rule.AllowAnyone ? "任何人" : "配对玩家")}对我使用 {EmoteLabel(rule.EmoteId)} 时" +
              (rule.Direction == ReactionDirection.Any ? "" : rule.Direction == ReactionDirection.Behind ? " 从后方" : " 从前方")
            : $"当{(rule.AllowAnyone ? "任何人" : "配对玩家")}说出「{plugin.Configuration.TriggerPhrase.Trim()} {rule.ChatPhrase.Trim()}」时";

        var actions = new List<string>();
        if (rule.Gesture is { } g) actions.Add($"播放 {g.DisplayName}{rule.Facing switch { GestureFacing.TriggerSource => " （面向触发者）", GestureFacing.NoOne => " （不改变朝向）", _ => "" }}");
        if (rule.ItemId is > 0) actions.Add($"穿戴 {(rule.ItemLabel.Length > 0 ? rule.ItemLabel : "一件物品")}");
        if (!string.IsNullOrWhiteSpace(rule.ModDirectory)) actions.Add($"启用 {(rule.ModName.Length > 0 ? rule.ModName : rule.ModDirectory)}");
        if (rule.MoodleId is not null) actions.Add($"应用 {MoodlesTextFormat.StripMarkup(rule.MoodleLabel)}");
        if (rule.HasRestraint) actions.Add($"戴上 {ReactionRestraintName(rule) ?? $"{rule.RestraintLabel}（缺失）"}");
        if (!string.IsNullOrWhiteSpace(rule.ChatMessage)) actions.Add($"说出「{rule.ChatMessage.Trim()}」");
        return $"{when}：{(actions.Count == 0 ? "无操作" : string.Join(", ", actions))}（冷却 {rule.EffectiveCooldownSeconds} 秒）";
    }

    private void DrawReactionEditor(ReactionRule draft)
    {
        var config = plugin.Configuration;
        var isNew = config.Reactions.All(r => r.Id != draft.Id);
        using var editor = Section.Begin("reactionEditor", isNew ? "新建反应" : "编辑反应");

        var name = draft.Name;
        ItemWidth(260);
        if (ImGui.InputTextWithHint("名称（可选）##reaction", "在列表中显示", ref name, 64))
            draft.Name = name;

        Section.SubHeading("当");
        var kind = (int)draft.TriggerKind;
        ItemWidth(260);
        if (ImGui.Combo("触发条件##reaction", ref kind, ReactionTriggerNames, ReactionTriggerNames.Length))
            draft.TriggerKind = (ReactionTriggerKind)kind;

        if (draft.TriggerKind == ReactionTriggerKind.Emote)
        {
            if (DrawEmoteCombo("情感动作##reactionTrigger", draft.EmoteId, ref reactionEmoteSearch, out var picked))
                draft.EmoteId = picked.Id;
            IconGlyph.HelpMarker("其他玩家选中你并使用此情感动作时触发。");

            var direction = (int)draft.Direction;
            ItemWidth(260);
            if (ImGui.Combo("来自##reactionDirection", ref direction, ReactionDirectionNames, ReactionDirectionNames.Length))
                draft.Direction = (ReactionDirection)direction;
            IconGlyph.HelpMarker("相对于你的朝向，其他玩家必须站在哪一侧。");
        }
        else
        {
            var trigger = config.TriggerPhrase.Trim();
            if (trigger.Length == 0)
            {
                Status.Line(StatusKind.Caution, "尚未设置触发词，请先前往「设置 > 身份与配对」设置。");
                DrawOpenSettingsButton("打开设置##reactionTrigger", SettingsTab.Identity);
            }
            var phrase = draft.ChatPhrase;
            ItemWidth(260);
            if (ImGui.InputTextWithHint("短语##reaction", "例如 kneel", ref phrase, 64))
                draft.ChatPhrase = phrase;
            IconGlyph.HelpMarker("聊天消息以你的触发词和此短语开头时触发。");
            if (trigger.Length > 0 && phrase.Trim().Length > 0)
                IconGlyph.WrappedDisabled($"需要说出：{trigger} {phrase.Trim()}");
        }

        Section.SubHeading("允许触发的人");
        var anyone = draft.AllowAnyone ? 1 : 0;
        if (ImGui.RadioButton("仅配对伙伴##reactionWho", ref anyone, 0))
            draft.AllowAnyone = false;
        ImGui.SameLine();
        if (ImGui.RadioButton("任何人##reactionWho", ref anyone, 1))
            draft.AllowAnyone = true;
        IconGlyph.HelpMarker("配对伙伴包括你的主人和服从者。选择「任何人」后，陌生人也能触发此反应。");

        Section.SubHeading("然后执行（至少一项）");
        DrawReactionGesture(draft);
        DrawGatedReactionAction(DependencyId.Glamourer, () => DrawReactionItem(draft));
        DrawGatedReactionAction(DependencyId.Penumbra, () => DrawReactionMod(draft));
        DrawGatedReactionAction(DependencyId.Moodles, () => DrawReactionMoodle(draft));
        DrawReactionRestraint(draft);
        DrawReactionChat(draft);

        Section.SubHeading("冷却时间");
        var cooldown = draft.CooldownSeconds;
        ItemWidth(160);
        if (ImGui.SliderInt("秒##reactionCooldown", ref cooldown, ReactionRule.MinimumCooldownSeconds, 300))
            draft.CooldownSeconds = cooldown;
        IconGlyph.HelpMarker("上次触发后，需等待指定时间才能再次触发。");
        if (!string.IsNullOrWhiteSpace(draft.ChatMessage) && draft.CooldownSeconds < ReactionRule.MinimumChatCooldownSeconds)
            IconGlyph.WrappedDisabled($"含聊天回复的反应至少需等待 {ReactionRule.MinimumChatCooldownSeconds} 秒。");

        ImGui.Spacing();
        if (reactionError is { } error)
            Status.Line(StatusKind.Error, error);

        if (ImGui.Button(isNew ? "添加反应" : "保存反应"))
        {
            reactionError = ValidateReaction(draft);
            if (reactionError is null)
            {
                var index = config.Reactions.FindIndex(r => r.Id == draft.Id);
                if (index >= 0) config.Reactions[index] = draft;
                else config.Reactions.Add(draft);
                config.Save();
                reactionDraft = null;
                reactionList.Select($"reaction:{draft.Id}");
            }
        }
        ContinueRowOrWrap(ButtonWidth("取消"));
        if (ImGui.Button("取消##reaction"))
        {
            reactionDraft = null;
            reactionError = null;
            if (isNew)
                reactionList.Select(null);
        }
        ContinueRowOrWrap(ButtonWidth("测试操作"));
        using (ImRaii.Disabled(!draft.HasAnyAction))
        {
            if (ImGui.Button("测试操作##reaction"))
                plugin.ReactionService.Fire(draft, Plugin.TargetManager.Target);
        }
        IconGlyph.HelpMarker("立即对自己执行此反应。聊天消息会真实发送，当前目标将作为触发者。");
    }

    /// Null when the draft can be saved.
    private string? ValidateReaction(ReactionRule draft)
    {
        if (draft.TriggerKind == ReactionTriggerKind.Emote && draft.EmoteId == 0)
            return "请选择触发此反应的情感动作。";
        if (draft.TriggerKind == ReactionTriggerKind.ChatPhrase)
        {
            var phrase = draft.ChatPhrase.Trim();
            if (phrase.Length == 0)
                return "请输入触发此反应的短语。";
            if (PhraseCollision(phrase) is { } word)
                return $"「{word}」已是命令词，会同时执行相应命令。请改用其他短语。";
        }
        if (!draft.HasAnyAction)
            return "请至少选择一项操作。";
        return null;
    }

    /// Those words are read as commands by the same trigger word, so a reaction must never share one.
    private string? PhraseCollision(string phrase)
    {
        var config = plugin.Configuration;
        var words = new List<string>();
        words.AddRange(config.Aliases.Titles.Select(a => a.Alias));
        words.AddRange(config.Aliases.Outfits.Select(a => a.Alias));
        words.AddRange(config.Aliases.Gestures.Select(a => a.Alias));
        words.AddRange(config.Aliases.Moodles.Select(a => a.Alias));
        words.AddRange(config.Aliases.CustomTriggers.Select(a => a.Alias));
        words.AddRange(config.RestraintMapping.Devices.Values.Select(d => d.Name));
        words.AddRange(config.RestraintMapping.ConfiguredMods.Select(m => m.Alias));

        var first = phrase.Split(' ', StringSplitOptions.RemoveEmptyEntries)[0];
        foreach (var candidate in new[] { phrase, first })
        {
            if (IsReserved(candidate))
                return candidate;
            if (words.Any(w => w.Trim().Length > 0 && string.Equals(w.Trim(), candidate, StringComparison.OrdinalIgnoreCase)))
                return candidate;
        }
        return null;
    }

    /// Each plugin-backed action is gated on its own plugin; the rest stay usable.
    private void DrawGatedReactionAction(DependencyId required, Action draw)
    {
        var blocked = DependencyGates.FeatureBlockedReason(plugin, required);
        using (ImRaii.Disabled(blocked is not null))
            draw();
        if (blocked is not null)
            Status.Line(StatusKind.Error, blocked);
    }

    private void DrawReactionGesture(ReactionRule draft)
    {
        using var _ = ImRaii.PushId("reactionGesture");
        ImGui.TextUnformatted("播放动作");
        var current = draft.Gesture is { } g ? g.DisplayName : "无";
        ItemWidth(260);
        if (ImGui.BeginCombo("##gesture", current))
        {
            ImGui.SetNextItemWidth(-1);
            ImGui.InputTextWithHint("##search", "筛选情感动作…", ref reactionGestureSearch, 32);
            if (ImGui.Selectable("无", draft.Gesture is null))
                draft.Gesture = null;
            foreach (var row in FilterEmotes(reactionGestureSearch))
            {
                var command = row.Command.TrimStart('/');
                if (ImGui.Selectable($"{row.Name} ({row.Command})##{row.Id}", draft.Gesture?.SlashCommand == command))
                    draft.Gesture = new GestureTrigger { Kind = GestureTriggerKind.SlashCommand, SlashCommand = command };
            }
            ImGui.EndCombo();
        }

        var catalog = plugin.Configuration.GestureMapping.LocalCatalog;
        if (catalog.Count > 0 && DependencyGates.FeatureBlockedReason(plugin, DependencyId.Penumbra) is null)
        {
            ContinueRowOrWrap(ButtonWidth("从我的动画中选择…"));
            if (ImGui.Button("从我的动画中选择…"))
            {
                plugin.AnimationPickerWindow.Open(entry =>
                {
                    if (reactionDraft is not { } d || entry.Trigger is null) return;
                    // A modded animation needs its mod on to play, so picking one fills in both.
                    d.Gesture = entry.Trigger;
                    d.ModDirectory = entry.ModDirectory;
                    d.ModName = entry.ModName;
                    d.ModSelections = entry.GroupSelections.ToDictionary(x => x.Key, x => x.Value.ToList());
                });
            }
            IconGlyph.HelpMarker("触发反应时启用对应模组并播放此动画。");
        }

        if (draft.Gesture is not null)
        {
            var facing = (int)draft.Facing;
            ItemWidth(260);
            if (ImGui.Combo("面向##reactionFacing", ref facing, GestureFacingNames, GestureFacingNames.Length))
                draft.Facing = (GestureFacing)facing;
            IconGlyph.HelpMarker("指定动作目标。「触发者」指使用动作或说出短语的玩家，若不在附近则不指定目标。「不指定」会保持当前朝向。完成后会恢复原目标。");
        }
    }

    private void DrawReactionItem(ReactionRule draft)
    {
        using var _ = ImRaii.PushId("reactionItem");
        ImGui.AlignTextToFramePadding();
        ImGui.TextUnformatted("穿戴物品");
        ImGui.SameLine();
        IconGlyph.WrappedDisabled(draft.ItemId is > 0 ? $"{draft.ItemLabel} ({draft.ItemSlot})" : "无");
        if (ImGui.Button("选择物品…"))
        {
            plugin.ItemPickerWindow.Open((itemId, itemName) =>
            {
                if (reactionDraft is not { } d || GlamourerIpc.GetItemSlot(itemId) is not { } slot) return;
                d.ItemId = itemId;
                d.ItemSlot = slot;
                d.ItemLabel = itemName;
            });
        }
        if (draft.ItemId is > 0)
        {
            ContinueRowOrWrap(ButtonWidth("清除"));
            if (ImGui.Button("清除"))
            {
                draft.ItemId = null;
                draft.ItemSlot = null;
                draft.ItemLabel = "";
            }
        }
        IconGlyph.HelpMarker("通过 Glamourer 穿戴，不锁定。装备栏已被占用时跳过。");
    }

    private void DrawReactionMod(ReactionRule draft)
    {
        using var _ = ImRaii.PushId("reactionMod");
        ImGui.TextUnformatted("启用模组");
        var current = string.IsNullOrWhiteSpace(draft.ModDirectory) ? "无" : draft.ModName.Length > 0 ? draft.ModName : draft.ModDirectory!;
        ItemWidth(260);
        if (ImGui.BeginCombo("##mod", current))
        {
            reactionModList ??= plugin.PenumbraIpc.TryGetModList() ?? new Dictionary<string, string>();
            ImGui.SetNextItemWidth(-1);
            ImGui.InputTextWithHint("##search", "筛选模组…", ref reactionModSearch, 64);
            if (ImGui.Selectable("无", string.IsNullOrWhiteSpace(draft.ModDirectory)))
            {
                draft.ModDirectory = null;
                draft.ModName = "";
                draft.ModSelections = new();
            }
            if (reactionModList.Count == 0)
                ImGui.TextDisabled("Penumbra 不可用。");
            var search = reactionModSearch.Trim();
            foreach (var (directory, modName) in reactionModList
                         .Where(m => search.Length == 0 || m.Value.Contains(search, StringComparison.OrdinalIgnoreCase) || m.Key.Contains(search, StringComparison.OrdinalIgnoreCase))
                         .OrderBy(m => m.Value, StringComparer.OrdinalIgnoreCase).Take(200))
            {
                if (ImGui.Selectable($"{modName}##{directory}", draft.ModDirectory == directory))
                {
                    draft.ModDirectory = directory;
                    draft.ModName = modName;
                    draft.ModSelections = CurrentModOptions(directory);
                }
            }
            ImGui.EndCombo();
        }
        else
            reactionModList = null; // re-read the mod list next time the combo opens

        if (!string.IsNullOrWhiteSpace(draft.ModDirectory))
        {
            ContinueRowOrWrap(ButtonWidth("记录当前选项"));
            if (ImGui.Button("记录当前选项"))
                draft.ModSelections = CurrentModOptions(draft.ModDirectory!);
            var chosen = draft.ModSelections.Where(g => g.Value.Count > 0).Select(g => $"{g.Key}: {string.Join(", ", g.Value)}").ToList();
            IconGlyph.WrappedDisabled(chosen.Count == 0 ? "选项：模组默认值。" : $"选项：{string.Join("; ", chosen)}");
        }
        IconGlyph.HelpMarker("在 Penumbra 中设置选项，然后点击「记录当前选项」。模组将保持启用，直到你在上方关闭或执行紧急停止。");
    }

    private Dictionary<string, List<string>> CurrentModOptions(string directory)
    {
        if (plugin.PenumbraIpc.TryGetLocalPlayerCollectionId() is not { } collection)
            return new();
        var (_, selections) = plugin.PenumbraIpc.TryGetCurrentSettings(collection, directory);
        return selections?.ToDictionary(x => x.Key, x => x.Value.ToList()) ?? new();
    }

    private void DrawReactionMoodle(ReactionRule draft)
    {
        using var _ = ImRaii.PushId("reactionMoodle");
        ImGui.TextUnformatted("应用状态效果");
        var current = draft.MoodleId is null ? "无" : MoodlesTextFormat.StripMarkup(draft.MoodleLabel);
        ItemWidth(260);
        if (ImGui.BeginCombo("##moodle", current))
        {
            reactionMoodles ??= plugin.MoodlesIpc.GetOwnStatuses() is { Status: MoodlesScanStatus.Success } result ? result.Statuses : [];
            if (ImGui.Selectable("无", draft.MoodleId is null))
            {
                draft.MoodleId = null;
                draft.MoodleLabel = "";
            }
            if (reactionMoodles.Count == 0)
                ImGui.TextDisabled("Moodles 不可用或暂无状态。");
            foreach (var status in reactionMoodles.OrderBy(s => MoodlesTextFormat.StripMarkup(s.Name), StringComparer.OrdinalIgnoreCase))
            {
                if (ImGui.Selectable($"{MoodlesTextFormat.StripMarkup(status.Name)}##{status.Id}", draft.MoodleId == status.Id))
                {
                    draft.MoodleId = status.Id;
                    draft.MoodleLabel = status.Name;
                }
            }
            ImGui.EndCombo();
        }
        else
            reactionMoodles = null;
        IconGlyph.HelpMarker("你在 Moodles 中设置的状态，持续时间沿用 Moodles 设置。");
    }

    /// Null when the reaction's restraint no longer exists (or it has none).
    private string? ReactionRestraintName(ReactionRule rule) =>
        ReactionRestraintChoices().FirstOrDefault(c => c.Kind == rule.RestraintKind && c.Id == rule.RestraintId).Name;

    /// A configured mod restraint without an item or rules can't be put on, so it isn't offered.
    private IEnumerable<(OwnRestraintKind Kind, string Id, string Name)> ReactionRestraintChoices()
    {
        var mapping = plugin.Configuration.RestraintMapping;
        foreach (var device in mapping.Devices.Values.OrderBy(d => d.Name, StringComparer.OrdinalIgnoreCase))
            yield return (OwnRestraintKind.Device, device.Id, device.Name.Trim().Length > 0 ? device.Name.Trim() : "（未命名束缚）");
        foreach (var mod in mapping.ConfiguredMods.Where(m => m.ItemId is not null && m.Rules.Count > 0)
                     .OrderBy(m => m.Alias.Trim().Length > 0 ? m.Alias : m.Name, StringComparer.OrdinalIgnoreCase))
            yield return (OwnRestraintKind.ConfiguredMod, mod.CatalogId, mod.Alias.Trim().Length > 0 ? mod.Alias.Trim() : mod.Name);
    }

    private void DrawReactionRestraint(ReactionRule draft)
    {
        using var _ = ImRaii.PushId("reactionRestraint");
        ImGui.TextUnformatted("施加束缚");
        var choices = ReactionRestraintChoices().ToList();
        var name = ReactionRestraintName(draft);
        var current = !draft.HasRestraint ? "无" : name ?? $"{draft.RestraintLabel}（缺失）";
        ItemWidth(260);
        if (ImGui.BeginCombo("##restraint", current))
        {
            if (ImGui.Selectable("无", !draft.HasRestraint))
            {
                draft.RestraintKind = null;
                draft.RestraintId = "";
                draft.RestraintLabel = "";
            }
            if (choices.Count == 0)
                ImGui.TextDisabled("尚无束缚，请先在束缚模块创建。");
            foreach (var choice in choices)
            {
                if (ImGui.Selectable($"{choice.Name}##{choice.Kind}{choice.Id}", draft.RestraintKind == choice.Kind && draft.RestraintId == choice.Id))
                {
                    draft.RestraintKind = choice.Kind;
                    draft.RestraintId = choice.Id;
                    draft.RestraintLabel = choice.Name;
                }
            }
            ImGui.EndCombo();
        }
        IconGlyph.HelpMarker("穿戴自己的束缚，包含装备和全部限制，不上锁。持续至自行取下或紧急停止。已佩戴时不作更改。");
        if (draft.HasRestraint && name is null)
            Status.Line(StatusKind.Caution, $"你的束缚中已不存在「{draft.RestraintLabel}」，不会施加任何束缚。");
        if (draft.HasRestraint && !plugin.Configuration.TosAcknowledged)
        {
            Status.Line(StatusKind.Caution, "在设置中确认自动化风险后才能施加束缚。");
            DrawOpenSettingsButton("打开设置##reactionRestraintTos", SettingsTab.Tos);
        }
    }

    private static void DrawReactionChat(ReactionRule draft)
    {
        using var _ = ImRaii.PushId("reactionChat");
        ImGui.TextUnformatted("在聊天中回复");
        var text = draft.ChatMessage;
        ImGui.SetNextItemWidth(-1);
        if (ImGui.InputTextWithHint("##chat", "例如 /s 谢谢！或 /em 脸红了", ref text, 400))
            draft.ChatMessage = text;
        IconGlyph.HelpMarker("自动原样发送，与手动输入相同。以 /s、/p、/em 等开头可指定频道。游戏规则对自动聊天回复限制尤为严格，详见 README。");
    }

    private static IEnumerable<(uint Id, string Name, string Command)> FilterEmotes(string search)
    {
        var s = search.Trim();
        return EmoteRows.Where(e => s.Length == 0 || e.Name.Contains(s, StringComparison.OrdinalIgnoreCase) || e.Command.Contains(s, StringComparison.OrdinalIgnoreCase));
    }

    private static bool DrawEmoteCombo(string label, uint selected, ref string search, out (uint Id, string Name, string Command) picked)
    {
        picked = default;
        var changed = false;
        ItemWidth(260);
        if (ImGui.BeginCombo(label, selected == 0 ? "选择情感动作…" : EmoteLabel(selected)))
        {
            ImGui.SetNextItemWidth(-1);
            ImGui.InputTextWithHint("##search", "筛选情感动作…", ref search, 32);
            foreach (var row in FilterEmotes(search))
            {
                if (ImGui.Selectable($"{row.Name} ({row.Command})##{row.Id}", row.Id == selected))
                {
                    picked = row;
                    changed = true;
                }
            }
            ImGui.EndCombo();
        }
        return changed;
    }
}
