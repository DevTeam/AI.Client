namespace AI.Contracts.Settings;

/// <summary>Conservative defaults for known Host tools; unknown and external tools require approval.</summary>
public sealed class ToolDefaultDecision : IToolDefaultDecision
{
    public string GetDecision(Guid serverId, string name)
    {
        if (serverId == DefaultMcpServer.Id && name is
            "list_allowed_directories" or "read_text_file" or "read_multiple_files" or "read_image_file"
            or "list_directory" or "directory_tree" or "search_files" or "grep_files" or "get_file_info"
            or "mcp_bundle" or "zip_list" or "zip_read" or "trigger_wait" or "process_wait" or "process_stop")
            return "Allow";

        // AI.Assist previews only prepare plans. Applying a plan writes files and session_load
        // can execute project code through MSBuild, so both retain Ask.
        if (serverId == McpComponents.Assist.Id && name is
            "sessions_list" or "session_status" or "find_symbol" or "get_symbol" or "symbol_at" or "outline"
            or "find_references" or "type_hierarchy" or "diagnostics" or "impact" or "resolve_at" or "check_code"
            or "infer_type" or "members" or "data_flow" or "usings" or "call_graph" or "overrides"
            or "validate_change" or "find_unused_symbols" or "extract_method_preview" or "move_type_preview"
            or "change_signature_preview" or "organize_usings_preview" or "rename_preview" or "format_preview" or "add_using_preview")
            return "Allow";

        // Only the explicitly sandboxed runner and C# scripts are confined to session grants.
        // The default process_run uses the host account and retains the ordinary Ask policy.
        if (serverId == DefaultMcpServer.Id && name is CommandRule.ProcessRunSandboxed or "cs_run")
            return "Allow";

        if (serverId == AppMcpServer.Id && AppMcpServer.BrowserTools.Contains(name))
            return "Allow";

        // Delegation counts as reading here: a worker inherits the caller's grants and approval mode,
        // cannot ask for approval itself, and its result is only a report the caller still has to use.
        if (serverId == AppMcpServer.Id && name is
            "app_read" or "tool_search" or "skill_search" or "ask_user" or "app_navigate" or "app_theme" or "plan_update"
            or "spawn_subtask" or "subtask_wait" or "subtask_stop" or "assistant_publish_suggestions")
            return "Allow";

        // The stand-in does nothing itself: the tool it names runs under that tool's own policy.
        if (serverId == AppMcpServer.Id && name == "call_tool")
            return "Allow";

        return "Ask";
    }
}
