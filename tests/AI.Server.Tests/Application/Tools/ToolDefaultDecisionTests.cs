namespace AI.Application.Tests.Tools;

using AI.Contracts.Settings;
using Shouldly;
using Xunit;

public sealed class ToolDefaultDecisionTests
{
    private readonly ToolDefaultDecision _defaults = new();

    [Theory]
    [InlineData("list_allowed_directories")]
    [InlineData("read_text_file")]
    [InlineData("read_multiple_files")]
    [InlineData("read_image_file")]
    [InlineData("list_directory")]
    [InlineData("directory_tree")]
    [InlineData("search_files")]
    [InlineData("grep_files")]
    [InlineData("get_file_info")]
    [InlineData("mcp_bundle")]
    [InlineData("zip_list")]
    [InlineData("zip_read")]
    [InlineData("trigger_wait")]
    [InlineData("process_wait")]
    [InlineData("sessions_list")]
    [InlineData("session_status")]
    [InlineData("find_symbol")]
    [InlineData("get_symbol")]
    [InlineData("symbol_at")]
    [InlineData("outline")]
    [InlineData("find_references")]
    [InlineData("type_hierarchy")]
    [InlineData("diagnostics")]
    [InlineData("impact")]
    [InlineData("resolve_at")]
    [InlineData("check_code")]
    [InlineData("infer_type")]
    [InlineData("members")]
    [InlineData("data_flow")]
    [InlineData("usings")]
    [InlineData("call_graph")]
    [InlineData("overrides")]
    [InlineData("validate_change")]
    [InlineData("find_unused_symbols")]
    [InlineData("extract_method_preview")]
    [InlineData("move_type_preview")]
    [InlineData("change_signature_preview")]
    [InlineData("organize_usings_preview")]
    [InlineData("rename_preview")]
    [InlineData("format_preview")]
    [InlineData("add_using_preview")]
    public void BuiltInReadToolsRunWithoutApproval(string name) =>
        _defaults.GetDecision(McpComponents.Owner(DefaultMcpServer.Id, name), name).ShouldBe("Allow");

    [Theory]
    [InlineData("app_read")]
    [InlineData("tool_search")]
    [InlineData("skill_search")]
    [InlineData("ask_user")]
    [InlineData("app_navigate")]
    // A theme only paints the window; Save and Activate are agreed with the person by the playbook.
    [InlineData("app_theme")]
    [InlineData("plan_update")]
    [InlineData("spawn_subtask")]
    [InlineData("subtask_wait")]
    [InlineData("subtask_stop")]
    public void AppReadAndNavigationToolsRunWithoutApproval(string name) =>
        _defaults.GetDecision(AppMcpServer.Id, name).ShouldBe("Allow");

    [Theory]
    [InlineData("write_file")]
    [InlineData("delete_directory")]
    [InlineData("process_run")]
    [InlineData("fetch")]
    [InlineData("session_load")]
    [InlineData("apply_change")]
    public void BuiltInToolsWithSideEffectsOrNetworkAccessStillAsk(string name) =>
        _defaults.GetDecision(McpComponents.Owner(DefaultMcpServer.Id, name), name).ShouldBe("Ask");

    [Theory]
    [InlineData("app_security")]
    [InlineData("app_chats")]
    [InlineData("run_skill")]
    public void AppMutationsStillAsk(string name) =>
        _defaults.GetDecision(AppMcpServer.Id, name).ShouldBe("Ask");

    [Fact]
    public void UnknownAndExternalToolsStillAsk()
    {
        _defaults.GetDecision(DefaultMcpServer.Id, "new_tool").ShouldBe("Ask");
        _defaults.GetDecision(Guid.NewGuid(), "rename_preview").ShouldBe("Ask");
        _defaults.GetDecision(Guid.NewGuid(), "read_text_file").ShouldBe("Ask");
        _defaults.GetDecision(Guid.NewGuid(), "cs_run").ShouldBe("Ask");
        _defaults.GetDecision(Guid.NewGuid(), "process_wait").ShouldBe("Ask");
        _defaults.GetDecision(Guid.NewGuid(), "process_stop").ShouldBe("Ask");
    }

    /// <summary>
    /// Explicitly sandboxed commands and scripts run unasked; the default process runner asks.
    /// </summary>
    [Theory]
    [InlineData("process_run_sandboxed")]
    [InlineData("cs_run")]
    [InlineData("process_stop")]
    public void SandboxedCommandsAndScriptsRunWithoutApproval(string name) =>
        _defaults.GetDecision(McpComponents.Owner(DefaultMcpServer.Id, name), name).ShouldBe("Allow");
}
