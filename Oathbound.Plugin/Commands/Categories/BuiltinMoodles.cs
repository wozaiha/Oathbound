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
        [BuiltinMoodleKind.Collared] = new(new Guid("0a7b0a7b-0000-4c11-a0a0-000000000001"), "Collared",
            "Wearing a collar that isn't theirs to take off.", Special, StatusIconIds.Prey),
        [BuiltinMoodleKind.Leashed] = new(new Guid("0a7b0a7b-0000-4c11-a0a0-000000000002"), "Leashed",
            "On a leash, following where it leads.", Special, StatusIconIds.Fetters),
        [BuiltinMoodleKind.Caged] = new(new Guid("0a7b0a7b-0000-4c11-a0a0-000000000003"), "Caged",
            "Locked in a cage.", Negative, StatusIconIds.Heavy),
        [BuiltinMoodleKind.Restrained] = new(new Guid("0a7b0a7b-0000-4c11-a0a0-000000000004"), "Restrained",
            "Bound and unable to get free.", Negative, StatusIconIds.Bind),
        [BuiltinMoodleKind.Gagged] = new(new Guid("0a7b0a7b-0000-4c11-a0a0-000000000005"), "Gagged",
            "Gagged and unable to speak clearly.", Negative, StatusIconIds.Silence),
        [BuiltinMoodleKind.Blindfolded] = new(new Guid("0a7b0a7b-0000-4c11-a0a0-000000000006"), "Blindfolded",
            "Blindfolded and unable to see.", Negative, StatusIconIds.Blind),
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
