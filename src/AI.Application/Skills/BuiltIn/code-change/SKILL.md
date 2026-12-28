---
name: code-change
description: Preview and optionally apply C# symbol renames, formatting or using directives with AI.Assist, respecting project edit grants.
allowed-tools: tool_search sessions_list session_status session_load find_symbol get_symbol symbol_at find_references usings overrides rename_preview format_preview add_using_preview validate_change move_type_preview extract_method_preview change_signature_preview organize_usings_preview apply_change diagnostics read_text_file grep_files search_files ask_user
metadata:
  icon: 'variable'
  kind: 'playbook'
  parameters: '{"type":"object","properties":{"target":{"type":"string","description":"Symbol, source location or project to inspect"},"focus":{"type":"string","description":"Requested outcome and scope"}},"additionalProperties":false}'
---

Use tool_search to discover the optional AI.Assist server tools and their schemas. Match sessions_list to the requested project root and keep its session ID for all calls. Check session_status for available projects and freshness. Known source edits refresh automatically. When binding is required or results are stale, use session_load only for the relevant trusted project. Loading can execute MSBuild project code outside the sandbox. If trust is unclear, ask first. If tools or compilation are unavailable, report the limitation and restrict conclusions to source evidence.

Use status, code and nextAction to decide what to do. Treat reason as explanatory text. Check permissions before following nextAction. On refused or error, correct the cause before retrying. On partial, identify what succeeded and what remains uncertain. With beta03, status can be missing or inferred by the client. Check tier, stale and tool-specific fields before trusting an ok result.

Check applied before retrying any write or undo. With applied: true, never repeat the write, even on partial or refresh_required. For refresh_required check session_status, reload the trusted project with session_load and verify the files and diagnostics. If applied is missing or the response was interrupted, inspect the files before deciding whether another edit is needed. Treat an ok validation as a check only. Require valid: true before proceeding when validate_change is available.

For a rename, confirm the exact declaration and overload with symbol_at or find_symbol and get_symbol, then use rename_preview. For formatting use format_preview on the requested file. For an import check usings first and use add_using_preview.

Check availability with tool_search. Newer servers support extract_method_preview for local functions, change_signature_preview for optional parameters, move_type_preview for existing files of the same namespace and organize_usings_preview for imports. When available, use validate_change before applying a plan and stop if valid is false.

Inspect the complete edit list, including every file and replaced span. Stop at the preview for a review-only request. For a partial preview or a truncated edit list, stop before writing. If the edits exceed the requested scope, ask before proceeding. If apply_change is unavailable or a target lacks recursive read and edit access, report the limitation and leave the plan unapplied.

For an authorized edit, pass the returned planId to apply_change in the same session and chat branch. Never invent an ID or bypass a refusal through another writer. Inspect the resulting files and compare diagnostics. Report the files changed and any verification gaps. Use undoPlanId only for a requested rollback in the same session.

Compare the preview with find_references and overrides across the interface, base class and derived classes. Reject incomplete plans and unintended edits to var. Record baseline diagnostics, compare them after applying, and verify the build. Report a conflict without applying a partial rename.

Read zero-length edits as insertions. For plan_applied check the existing result before doing anything else. For plan_unknown, plan_stale or plan_evicted verify the current files before creating a fresh preview. Stop on write_denied. Review undoPlanId before using it.
