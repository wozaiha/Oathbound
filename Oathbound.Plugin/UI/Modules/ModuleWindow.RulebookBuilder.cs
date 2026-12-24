using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Utility.Raii;
using Oathbound.Plugin.Config;
using Oathbound.Plugin.Rulebook;
using static Oathbound.Plugin.UI.Layout;

namespace Oathbound.Plugin.UI;

/// The Owner's rulebook as three sections - Rules, Points, Rewards & Punishments - and the "+ Add rule" wizard.
public sealed partial class ModuleWindow
{
    public const string RulebookRulesTab = "规则";
    public const string RulebookPointsTab = "积分";
    public const string RulebookRewardsTab = "奖励与惩罚";

    /// Older tab names, from tours and links, open the section that now holds them.
    private static string SectionFor(string tab) => tab switch
    {
        RulebookOathsTab or RulebookPlacesTab or RulebookPresenceTab or RulebookScheduleTab => RulebookRulesTab,
        RulebookLedgerTab => RulebookPointsTab,
        RulebookDeckTab or RulebookShopTab => RulebookRewardsTab,
        _ => tab,
    };

    private sealed record RuleEntry(string Id, string Name, string Kind, object Rule, Action Remove, Action Duplicate, Action<EditorPart> Edit, string? Status);

    private static readonly string[] RuleKindFilters = ["全部规则", "誓约", "地点", "在线状态", "日程"];
    private int rbRuleFilter;
    private readonly ListDetail rbRulesList = new();

    private List<RuleEntry> RuleEntries(RulebookDocument draft, RulebookPairingState state)
    {
        var list = new List<RuleEntry>();
        void Dup<T>(List<T> into, T rule, Func<T, string> name, Action<T, string> setId, Action<T, string> setName)
        {
            var copy = JsonSerializer.Deserialize<T>(JsonSerializer.Serialize(rule))!;
            setId(copy, RuleIds.New());
            setName(copy, $"{name(rule)}（副本）".Trim());
            into.Add(copy);
            plugin.Configuration.Save();
        }
        if (rbRuleFilter is 0 or 1)
            foreach (var o in draft.Oaths)
                list.Add(new RuleEntry(o.Id, o.Name, "誓约", o, () => draft.Oaths.Remove(o),
                    () => Dup(draft.Oaths, o, x => x.Name, (x, v) => x.Id = v, (x, v) => x.Name = v), p => DrawOathEditor(o, p), StatusOf(state, o.Id)));
        if (rbRuleFilter is 0 or 2)
            foreach (var r in draft.Places)
                list.Add(new RuleEntry(r.Id, r.Name, "地点", r, () => draft.Places.Remove(r),
                    () => Dup(draft.Places, r, x => x.Name, (x, v) => x.Id = v, (x, v) => x.Name = v), p => DrawPlaceEditor(r, p), null));
        if (rbRuleFilter is 0 or 3)
            foreach (var r in draft.Presence)
                list.Add(new RuleEntry(r.Id, r.Name, "在线状态", r, () => draft.Presence.Remove(r),
                    () => Dup(draft.Presence, r, x => x.Name, (x, v) => x.Id = v, (x, v) => x.Name = v), p => DrawPresenceEditor(r, p), null));
        if (rbRuleFilter is 0 or 4)
            foreach (var t in draft.Times)
                list.Add(new RuleEntry(t.Id, t.Name, "日程", t, () => draft.Times.Remove(t),
                    () => Dup(draft.Times, t, x => x.Name, (x, v) => x.Id = v, (x, v) => x.Name = v), p => DrawTimeEditor(t, p), null));
        return list;
    }

    private void DrawRulesSection(PairingState pairing, RulebookDocument draft)
    {
        using var section = Section.Begin("rbRules", "规则");
        if (rbWizard is not null)
        {
            DrawRuleWizard(draft);
            return;
        }
        IconGlyph.WrappedDisabled("规定服从者需要做什么，以及完成或未完成时的结果。每项誓约均需对方单独同意。");
        DrawSimpleAdvancedToggle();
        if (draft.Times.Count > 0)
            Status.Line(StatusKind.Caution, $"定时或登录时执行的规则：{NewSubNote}");
        if (ShowTemplateCard(draft))
            DrawTemplateCard(draft);

        var entries = RuleEntries(draft, pairing.Rulebook);
        var items = entries.Select(e => new ListDetailItem(e.Id, string.IsNullOrWhiteSpace(e.Name) ? $"（未命名的{e.Kind.ToLowerInvariant()}）" : e.Name, e.Kind,
            Tooltip: RuleSentence.Of(e.Rule, "你"))).ToList();
        if (rbEditingId is { } editing && entries.Any(e => e.Id == editing) && rbRulesList.Selected != editing)
            rbRulesList.Select(editing);
        rbRulesList.Draw("rbRulesList", items, () =>
        {
            if (ImGui.Button("+ 添加规则"))
                rbWizard = new RuleWizardState();
            ContinueRowOrWrap(Scaled(140));
            ItemWidth(140);
            ImGui.Combo("##ruleFilter", ref rbRuleFilter, RuleKindFilters, RuleKindFilters.Length);
            ContinueRowOrWrap(ButtonWidth("模板…"));
            if (ImGui.Button("模板…"))
            {
                rbShowTemplates = !ShowTemplateCard(draft);
                rbTemplatesDismissed = !rbShowTemplates;
                rbTemplateConfirm = null;
            }
        }, item =>
        {
            if (item is null || entries.FirstOrDefault(e => e.Id == item.Key) is not { } entry)
            {
                IconGlyph.WrappedDisabled("选择规则或点击「+ 添加规则」。");
                return;
            }
            ImGui.PushID(entry.Id);
            ImGui.PushTextWrapPos(0);
            ImGui.TextColored(Theme.AccentHover, RuleSentence.Of(entry.Rule, "你"));
            ImGui.PopTextWrapPos();
            if (entry.Status is { } status)
                IconGlyph.WrappedColored(Theme.AccentHover, status);
            if (ImGui.Button("创建副本"))
                entry.Duplicate();
            ImGui.SameLine();
            if (ConfirmDelete.Button("delete", RuleSentence.Of(entry.Rule, "你")))
            {
                entry.Remove();
                rbEditingId = null;
                plugin.Configuration.Save();
                rbRulesList.Deleted();
                ImGui.PopID();
                return;
            }
            ImGui.Separator();
            entry.Edit(EditorPart.All);
            ImGui.PopID();
        }, null, item => rbEditingId = item?.Key, "暂无规则。可点击「+ 添加规则」或使用模板。");
    }

    private static int TotalRules(RulebookDocument d) =>
        d.Oaths.Count + d.Places.Count + d.Presence.Count + d.Times.Count + d.Deck.Count + d.Shop.Count + d.Thresholds.Count;

    private void DrawPointsSection(PairingState pairing, RulebookDocument draft)
    {
        DrawPointsPanel("rbOwnerPoints", PointsSummary.From(draft, pairing.PeerName ?? "你"), pairing.Rulebook.LastReport?.LedgerScore, sub: false);
        DrawLedgerTab(draft);
    }

    private void DrawRewardsSection(RulebookDocument draft)
    {
        DrawSimpleAdvancedToggle();
        DrawDeckTab(draft);
        DrawShopTab(draft);
        DrawLadderSection(draft);
    }

    // ---- Templates ----

    private RulebookTemplates.Template? rbTemplateConfirm;
    private bool rbShowTemplates;
    /// The empty-state card was closed with Start empty; Templates... brings it back.
    private bool rbTemplatesDismissed;

    private bool ShowTemplateCard(RulebookDocument draft) => rbShowTemplates || (TotalRules(draft) == 0 && !rbTemplatesDismissed);

    private void CloseTemplateCard()
    {
        rbShowTemplates = false;
        rbTemplatesDismissed = true;
        rbTemplateConfirm = null;
    }
    private bool rbTemplatesChecked;

    /// Fills the draft only; nothing reaches the Sub until the Owner publishes.
    private void ApplyTemplate(RulebookDocument draft, RulebookTemplates.Template template)
    {
        var built = template.Build();
        draft.Oaths = built.Oaths;
        draft.Deck = built.Deck;
        draft.Places = built.Places;
        draft.Presence = built.Presence;
        draft.Thresholds = built.Thresholds;
        draft.Times = built.Times;
        draft.Shop = built.Shop;
        draft.DrawOn = built.DrawOn;
        rbEditingId = null;
        plugin.Configuration.Save();
    }

    /// Always asks first: a template wipes the whole draft and there's no undo.
    private void DrawTemplateCard(RulebookDocument draft)
    {
        using var section = Section.Begin("rbTemplates", "使用模板");
        var empty = TotalRules(draft) == 0;
#if DEBUG
        if (!rbTemplatesChecked)
        {
            rbTemplatesChecked = true;
            foreach (var t in RulebookTemplates.All)
                if (RulebookValidation.Check(t.Build()) is { } problem)
                    Plugin.Log.Error($"Rulebook template \"{t.Name}\" doesn't validate: {problem}");
        }
#endif
        IconGlyph.WrappedDisabled(empty
            ? "选择模板即可载入预设的誓约、卡牌、商店和里程碑。可自由修改，发布前不会发送。"
            : "应用模板将替换草稿中的全部内容。发布前不会发送。");
        foreach (var template in RulebookTemplates.All)
        {
            ImGui.PushID(template.Name);
            if (ImGui.Button(template.Name))
                rbTemplateConfirm = template;
            ImGui.SameLine();
            IconGlyph.WrappedDisabled(template.Description);
            ImGui.PopID();
        }
        if (rbTemplateConfirm is null && ImGui.Button(empty ? "从空白开始##template" : "关闭##template"))
            CloseTemplateCard();
        if (rbTemplateConfirm is { } pending)
        {
            Status.Line(StatusKind.Caution, empty
                ? $"应用「{pending.Name}」模板吗？草稿中的商店、卡牌和里程碑设置会重置为模板内容。"
                : $"应用「{pending.Name}」模板吗？整个草稿将重置，所有誓约、规则、卡牌、商品和里程碑都会被删除并替换为模板内容。此操作无法撤销。");
            IconGlyph.WrappedDisabled("再次发布前，服从者仍使用上次发布的版本。");
            if (ImGui.Button("重置并应用##template"))
            {
                ApplyTemplate(draft, pending);
                CloseTemplateCard();
            }
            ImGui.SameLine();
            if (ImGui.Button("取消##template"))
                rbTemplateConfirm = null;
        }
    }

    // ---- Simple / Advanced ----

    private void DrawSimpleAdvancedToggle()
    {
        var advanced = plugin.Configuration.RulebookAdvanced;
        if (ImGui.Checkbox("显示高级设置", ref advanced))
        {
            plugin.Configuration.RulebookAdvanced = advanced;
            plugin.Configuration.Save();
        }
        IconGlyph.HelpMarker("包括警告、连续达成奖励、誓约重复与再次邀请、冷却时间和卡牌权重。关闭后新规则使用默认值，已有设置仍会显示。");
    }

    // ---- Wizard ----

    private sealed class RuleWizardState
    {
        public int Step;
        public object? Rule;
    }

    private RuleWizardState? rbWizard;

    private sealed record WizardChoice(string Group, string Label, string Help, Func<object> Make);

    private static readonly string[] WizardStepNames = ["对方需要做什么？", "详细设置", "触发结果", "检查规则"];

    private static IEnumerable<WizardChoice> WizardChoices()
    {
        foreach (var (group, items) in OathChoices)
        {
            var name = group == "仪式" ? "每日仪式" : group;
            foreach (var (condition, label, help) in items)
                yield return new WizardChoice(name, label, help, () => new Oath
                {
                    Name = label,
                    Condition = condition,
                    Scope = OathScope.ForATime,
                    DurationMinutes = 7 * 1440,
                });
            if (group == "地点与时间")
                yield return new WizardChoice(name, "进入或离开地点时", "对方每次进入或离开指定地点时执行操作。",
                    () => new PlaceRule { Name = "在城市中", Places = { new PlaceRef { Kind = PlaceKind.MainCity } } });
        }
        yield return new WizardChoice("我在附近时", "我靠近或离开时", "当你的角色靠近或远离对方时执行操作，例如牵引、问候或奖励积分。",
            () => new PresenceRule { Name = "我到达时" });
        yield return new WizardChoice("每天指定时间", "指定时刻", "按对方当地时间，在选定日期的指定时刻执行。",
            () => new TimeRule { Name = "就寝时间" });
        yield return new WizardChoice("每天指定时间", "每次登录时", "对方每次登录时执行操作。",
            () => new TimeRule { Name = "登录时", Trigger = TimeTrigger.OnLogin });
    }

    private void DrawWizardEditor(object rule, EditorPart part)
    {
        switch (rule)
        {
            case Oath o: DrawOathEditor(o, part); break;
            case PlaceRule r: DrawPlaceEditor(r, part); break;
            case PresenceRule r: DrawPresenceEditor(r, part); break;
            case TimeRule t: DrawTimeEditor(t, part); break;
        }
    }

    private static void AddToDraft(RulebookDocument draft, object rule)
    {
        switch (rule)
        {
            case Oath o: draft.Oaths.Add(o); break;
            case PlaceRule r: draft.Places.Add(r); break;
            case PresenceRule r: draft.Presence.Add(r); break;
            case TimeRule t: draft.Times.Add(t); break;
        }
    }

    private static void RemoveFromDraft(RulebookDocument draft, object rule)
    {
        switch (rule)
        {
            case Oath o: draft.Oaths.Remove(o); break;
            case PlaceRule r: draft.Places.Remove(r); break;
            case PresenceRule r: draft.Presence.Remove(r); break;
            case TimeRule t: draft.Times.Remove(t); break;
        }
    }

    private void DrawRuleWizard(RulebookDocument draft)
    {
        var wizard = rbWizard!;
        ImGui.TextColored(Theme.TextMuted, $"第 {wizard.Step + 1} 步，共 {WizardStepNames.Length} 步");
        ImGui.SameLine();
        ImGui.TextUnformatted(WizardStepNames[wizard.Step]);
        ImGui.Separator();

        switch (wizard.Step)
        {
            case 0:
                foreach (var group in WizardChoices().GroupBy(c => c.Group))
                {
                    Section.SubHeading(group.Key);
                    foreach (var choice in group)
                    {
                        var full = choice.Make() is TimeRule && draft.Times.Count >= RulebookLimits.MaxTimeRules;
                        using (ImRaii.Disabled(full))
                        {
                            if (ImGui.Selectable($"{choice.Label}##wiz{choice.Group}{choice.Label}"))
                            {
                                wizard.Rule = choice.Make();
                                wizard.Step = 1;
                            }
                        }
                        if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
                            ImGui.SetTooltip(full ? "日程已满。" : choice.Help);
                    }
                }
                break;
            case 1:
                DrawWizardEditor(wizard.Rule!, EditorPart.Details);
                break;
            case 2:
                IconGlyph.WrappedDisabled("增减积分、抽牌或执行操作。任一侧都可以留空。");
                DrawWizardEditor(wizard.Rule!, EditorPart.Outcomes);
                break;
            case 3:
                ImGui.PushTextWrapPos(0);
                ImGui.TextColored(Theme.AccentHover, RuleSentence.Of(wizard.Rule!, "你"));
                ImGui.PopTextWrapPos();
                break;
        }

        ImGui.Spacing();
        ImGui.Separator();
        string? problem = null;
        if (wizard.Step == 3)
        {
            // Checked as part of the draft, the same way Publish checks it.
            AddToDraft(draft, wizard.Rule!);
            problem = RulebookValidation.Check(draft);
            RemoveFromDraft(draft, wizard.Rule!);
            if (problem is not null)
                Status.Line(StatusKind.Caution, $"请先修正：{problem}");
        }
        if (ImGui.Button("取消##wizard"))
        {
            rbWizard = null;
            return;
        }
        if (wizard.Step > 0)
        {
            ImGui.SameLine();
            if (ImGui.Button("上一步##wizard"))
                wizard.Step--;
        }
        if (wizard.Step is 1 or 2)
        {
            ImGui.SameLine();
            if (ImGui.Button("下一步##wizard"))
                wizard.Step++;
        }
        if (wizard.Step == 3)
        {
            ImGui.SameLine();
            using (ImRaii.Disabled(problem is not null))
            {
                if (ImGui.Button("添加规则##wizard"))
                {
                    AddToDraft(draft, wizard.Rule!);
                    rbEditingId = wizard.Rule switch { Oath o => o.Id, PlaceRule r => r.Id, PresenceRule r => r.Id, TimeRule t => t.Id, _ => null };
                    plugin.Configuration.Save();
                    rbWizard = null;
                }
            }
        }
    }
}
