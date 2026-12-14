namespace AI.Web.Skills;

/// <summary>
/// Matches imported skills to the ones in the scope being edited by id, which names the skill's
/// file, and works out what each choice would do.
/// </summary>
public interface ISkillImportPlanner
{
    /// <param name="current">The skills of the scope, as they would be exported now.</param>
    /// <param name="builtIns">Bundled skills that the import could override or whose IDs are reserved.</param>
    SkillImportPlan Plan(SkillTransferParseResult parsed, IReadOnlyList<SkillTransferItem> current,
        IReadOnlyDictionary<string, AI.Contracts.Skills.SkillDefinition> builtIns);

    /// <summary><paramref name="id"/>, or "id-2", "id-3" … when it is taken.</summary>
    string UniqueId(string id, IEnumerable<string> taken);
}
