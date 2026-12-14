namespace AI.Acp.Agent;

using AI.Contracts.Resources;
using AI.Contracts.Skills;
using Host;
using Protocol;

public sealed class SkillCommands : ISkillCommands
{
    public async Task<IReadOnlyList<AvailableCommand>> ListAsync(IHostApi api, Guid projectId, CancellationToken cancellationToken) =>
        [.. Commands(await api.ListSkillsAsync(projectId, cancellationToken))
            .Select(command => new AvailableCommand(command.Name, command.Skill.Description,
                new AvailableCommandInput(command.Skill.ArgumentHint ?? "what to do")))];

    public async Task<(ChatResource Skill, string Text)?> ResolveAsync(IHostApi api, Guid projectId, string text,
        CancellationToken cancellationToken)
    {
        if (!text.StartsWith('/')) return null;
        var end = text.IndexOfAny([' ', '\t', '\r', '\n']);
        var name = end < 0 ? text[1..] : text[1..end];
        if (name.Length == 0) return null;
        var skill = Commands(await api.ListSkillsAsync(projectId, cancellationToken))
            .FirstOrDefault(command => string.Equals(command.Name, name, StringComparison.OrdinalIgnoreCase)).Skill;
        if (skill is null) return null;
        var rest = end < 0 ? string.Empty : text[end..].Trim();
        return (new ChatResource(Guid.CreateVersion7(), ChatResourceKind.Skill, skill.InvocationId, skill.Name), rest);
    }

    /// <summary>Each enabled skill under its id and its aliases; a name two skills share goes to the first.</summary>
    private static IEnumerable<(string Name, SkillDefinition Skill)> Commands(IReadOnlyList<SkillDefinition> skills)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var effective = skills.GroupBy(skill => skill.Id, StringComparer.Ordinal)
            .Select(group => group.MaxBy(skill => skill.ScopePriority())!).ToArray();
        var ids = effective.Select(skill => skill.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var skill in effective.Where(skill => skill.CanInvoke(userInitiated: true)))
        {
            foreach (var name in (IEnumerable<string>)[skill.Id, .. (skill.Aliases ?? []).Where(alias => !ids.Contains(alias))])
            {
                if (name.Length > 0 && !name.Any(char.IsWhiteSpace) && seen.Add(name)) yield return (name, skill);
            }
        }
    }
}
