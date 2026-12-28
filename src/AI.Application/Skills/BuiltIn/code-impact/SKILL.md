---
name: code-impact
description: Trace C# callers, overrides, dependencies and affected tests before changing a .NET API with AI.Assist.
allowed-tools: tool_search sessions_list session_status session_load find_symbol get_symbol symbol_at find_references type_hierarchy impact call_graph find_unused_symbols overrides data_flow read_text_file grep_files search_files ask_user
metadata:
  icon: 'network'
  kind: 'playbook'
  parameters: '{"type":"object","properties":{"target":{"type":"string","description":"Symbol, source location or project to inspect"},"focus":{"type":"string","description":"Requested outcome and scope"}},"additionalProperties":false}'
---

Use tool_search to discover the optional AI.Assist server tools and their schemas. Match sessions_list to the requested project root and keep its session ID for all calls. Check session_status for available projects and freshness. Known source edits refresh automatically. When binding is required or results are stale, use session_load only for the relevant trusted project. Loading can execute MSBuild project code outside the sandbox. If trust is unclear, ask first. If tools or compilation are unavailable, report the limitation and restrict conclusions to source evidence.

Use status, code and nextAction to decide what to do. Treat reason as explanatory text. Check permissions before following nextAction. On refused or error, correct the cause before retrying. On partial, identify what succeeded and what remains uncertain. With beta03, status can be missing or inferred by the client. Check tier, stale and tool-specific fields before trusting an ok result.

For partial or load_incomplete, list missing projects and separate confirmed callers from gaps. Follow nextCursor while relevant results are truncated. A not_found target or an incomplete graph cannot establish that a change has no consumers. For ambiguous_region select one expression body at a time.

Resolve the proposed change to a specific declaration with find_symbol or symbol_at. Confirm its signature with get_symbol. Run impact for that identity and separate direct consumers from transitive dependencies.

Use call_graph to follow the relevant callers. Cross-check find_references for non-call uses, and inspect overrides and type_hierarchy for dispatch through interfaces or base types. For changes to a method body, use data_flow on the affected region to identify changed reads and writes.

Read representative consumers and search for affected tests. Check registration by name, serialization and reflection separately when applicable. Report affected contracts, concrete callers and a minimal verification plan. Identify unloaded projects and dynamic uses that limit coverage. Leave the sources unchanged.

Use incoming or both only when the call_graph schema offers direction. Otherwise cross-check callers with find_references. Confirm test coverage from the test sources even when impact returns zero tests.

Check the project generation of each affected consumer. Unchanged projects may have older generations. For expression bodies, data_flow returns the converted expression type, with no value for void or throw.
