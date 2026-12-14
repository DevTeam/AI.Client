namespace AI.Web.Skills;

using AI.Contracts.Skills;
using AI.Web.Settings;

public sealed class SkillImportPlanner : ISkillImportPlanner
{
    public SkillImportPlan Plan(SkillTransferParseResult parsed, IReadOnlyList<SkillTransferItem> current,
        IReadOnlyDictionary<string, SkillDefinition> builtIns) =>
        new([.. parsed.Skills.Select(item => PlanSkill(item, current, builtIns.GetValueOrDefault(item.Settings.Id)))], parsed.Skipped);

    public string UniqueId(string id, IEnumerable<string> taken)
    {
        var ids = taken.ToHashSet(StringComparer.Ordinal);
        var candidate = id;
        var index = 1;
        while (ids.Contains(candidate)) candidate = $"{id}-{++index}";
        return candidate;
    }

    private static SettingsImportCandidate<SkillTransferItem> PlanSkill(
        ImportedSettingsItem<SkillTransferItem> imported,
        IReadOnlyList<SkillTransferItem> current,
        SkillDefinition? builtIn)
    {
        var skill = imported.Settings;
        if (builtIn?.HasReservedId() == true)
            return new(imported, skill, null, null, SettingsImportMatch.Conflict, [], [], false, false);

        var existing = current.FirstOrDefault(item => item.Id == skill.Id);
        if (existing is null)
            return builtIn is null
                ? new(imported, skill, null, null, SettingsImportMatch.New, [], [], false, false)
                : new(imported, skill, null, skill, SettingsImportMatch.Conflict, [], [], false, false);

        var match = existing.Content == skill.Content && existing.Enabled == skill.Enabled
            ? SettingsImportMatch.Same
            : SettingsImportMatch.Conflict;
        return new(imported, skill, existing, skill, match, [], [], false, false);
    }
}
