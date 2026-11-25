namespace AI.Acp.Agent;

using AI.Contracts.Resources;
using Host;
using Protocol;

/// <summary>A project's enabled skills as ACP slash commands, named by their ids and aliases.</summary>
public interface ISkillCommands
{
    Task<IReadOnlyList<AvailableCommand>> ListAsync(IHostApi api, Guid projectId, CancellationToken cancellationToken);

    /// <summary>
    /// For text that starts with <c>/command</c> naming a skill: the skill reference to attach and the
    /// text after the command; null for any other text.
    /// </summary>
    Task<(ChatResource Skill, string Text)?> ResolveAsync(IHostApi api, Guid projectId, string text, CancellationToken cancellationToken);
}
