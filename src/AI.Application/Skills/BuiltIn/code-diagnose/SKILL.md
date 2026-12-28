---
name: code-diagnose
description: Investigate C# compiler diagnostics, inferred types, ambiguous calls and missing imports using AI.Assist without editing files.
allowed-tools: tool_search sessions_list session_status session_load diagnostics check_code infer_type resolve_at members usings symbol_at data_flow read_text_file grep_files search_files ask_user
metadata:
  icon: 'activity'
  kind: 'playbook'
  parameters: '{"type":"object","properties":{"target":{"type":"string","description":"Symbol, source location or project to inspect"},"focus":{"type":"string","description":"Requested outcome and scope"}},"additionalProperties":false}'
---

Use tool_search to discover the optional AI.Assist server tools and their schemas. Match sessions_list to the requested project root and keep its session ID for all calls. Check session_status for available projects and freshness. Known source edits refresh automatically. When binding is required or results are stale, use session_load only for the relevant trusted project. Loading can execute MSBuild project code outside the sandbox. If trust is unclear, ask first. If tools or compilation are unavailable, report the limitation and restrict conclusions to source evidence.

Use status, code and nextAction to decide what to do. Treat reason as explanatory text. Check permissions before following nextAction. On refused or error, correct the cause before retrying. On partial, identify what succeeded and what remains uncertain. With beta03, status can be missing or inferred by the client. Check tier, stale and tool-specific fields before trusting an ok result.

Separate tool failure from compiler diagnostics. An ok response can contain compiler errors. A refused tier, stale data or partial load cannot establish a clean build. For input_set_changed, build_input_changed or refresh_required check session_status and reload the trusted scope before comparing countsById and the introduced and resolved diagnostics from check_code.

Reproduce the reported diagnostic with diagnostics scoped to the affected project or file. Record its identifier, location and compilation state. Start with the earliest independent error and check whether later failures follow from it.

Use symbol_at and resolve_at at the failing expression, infer_type for its operands, members for the receiver and usings for namespace visibility. Inspect data_flow for definite assignment problems. Read the surrounding source to test the explanation.

When possible, try the smallest candidate correction with check_code and compare diagnostics with the baseline. Report the cause, evidence, proposed correction and remaining errors. A successful snippet check does not establish a successful solution build. Leave files unchanged.

Compare design-time results with the project build when available. Check target framework, NoWarn, generated code and analyzer differences before classifying a discrepancy. Never interpret stale or refused diagnostics as a clean build.
