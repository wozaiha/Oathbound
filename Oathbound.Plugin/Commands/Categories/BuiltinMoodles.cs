using System;
using System.Collections.Generic;
using System.Linq;

namespace Oathbound.Plugin.Commands;

public enum BuiltinMoodleKind { Collared, Leashed, Caged, Restrained, Gagged, Blindfolded }

/// Oathbound's own moodles, applied from data so nothing is added to the Sub's Moodles library. The IDs are fixed
/// forever: held IDs are persisted, and leftovers from an earlier session are found by them.
public static class BuiltinMoodles
{
    private const int Negative = 1;
    private const int Special = 2;

    private sealed record Definition(Guid Id, string Title, string Description, int Kind, int IconId);

    private static readonly Dictionary<BuiltinMoodleKind, Definition> Definitions = new()
    {
        [BuiltinMoodleKind.Collared] = new(new Guid("0a7b0a7b-0000-4c11-a0a0-000000000001"), "已戴项圈",
            "戴着无法自行取下的项圈。", Special, StatusIconIds.Prey),
        [BuiltinMoodleKind.Leashed] = new(new Guid("0a7b0a7b-0000-4c11-a0a0-000000000002"), "被牵引",
            "系着牵引绳，跟随牵引移动。", Special, StatusIconIds.Fetters),
        [BuiltinMoodleKind.Caged] = new(new Guid("0a7b0a7b-0000-4c11-a0a0-000000000003"), "已入笼",
            "被锁在笼中。", Negative, StatusIconIds.Heavy),
        [BuiltinMoodleKind.Restrained] = new(new Guid("0a7b0a7b-0000-4c11-a0a0-000000000004"), "受束缚",
            "受到束缚，无法挣脱。", Negative, StatusIconIds.Bind),
        [BuiltinMoodleKind.Gagged] = new(new Guid("0a7b0a7b-0000-4c11-a0a0-000000000005"), "已戴口塞",
            "戴着口塞，无法清楚说话。", Negative, StatusIconIds.Silence),
        [BuiltinMoodleKind.Blindfolded] = new(new Guid("0a7b0a7b-0000-4c11-a0a0-000000000006"), "已蒙眼",
            "双眼被蒙住，无法看见。", Negative, StatusIconIds.Blind),
    };

    private static readonly Dictionary<Guid, BuiltinMoodleKind> ById = Definitions.ToDictionary(d => d.Value.Id, d => d.Key);

    public static IEnumerable<Guid> AllIds => ById.Keys;

    public static Guid IdOf(BuiltinMoodleKind kind) => Definitions[kind].Id;

    public static bool IsBuiltin(Guid id) => ById.ContainsKey(id);

    public static bool TryGet(Guid id, out CustomMoodle moodle)
    {
        moodle = null!;
        if (!ById.TryGetValue(id, out var kind))
            return false;
        var d = Definitions[kind];
        moodle = new CustomMoodle { Id = d.Id, IconId = d.IconId, Kind = d.Kind, Seconds = 0, Title = d.Title, Description = d.Description };
        return true;
    }
}
