---
name: code-map
description: Navigate a .NET codebase with AI.Assist. Locate C# declarations, implementations, overloads and references from a symbol or source location.
allowed-tools: tool_search sessions_list session_status session_load find_symbol get_symbol symbol_at outline find_references type_hierarchy resolve_at members read_text_file grep_files search_files ask_user
metadata:
  icon: 'map'
  kind: 'playbook'
  parameters: '{"type":"object","properties":{"target":{"type":"string","description":"Symbol, source location or project to inspect"},"focus":{"type":"string","description":"Requested outcome and scope"}},"additionalProperties":false}'
---

Use tool_search to discover the optional AI.Assist server tools and their schemas. Match sessions_list to the requested project root and keep its session ID for all calls. Check session_status for available projects and freshness. Known source edits refresh automatically. When binding is required or results are stale, use session_load only for the relevant trusted project. Loading can execute MSBuild project code outside the sandbox. If trust is unclear, ask first. If tools or compilation are unavailable, report the limitation and restrict conclusions to source evidence.

Use status, code and nextAction to decide what to do. Treat reason as explanatory text. Check permissions before following nextAction. On refused or error, correct the cause before retrying. On partial, identify what succeeded and what remains uncertain. With beta03, status can be missing or inferred by the client. Check tier, stale and tool-specific fields before trusting an ok result.

On not_found, verify the session, loaded projects, symbol ID and position before concluding a declaration is absent. For ambiguous_symbol inspect candidates and match the receiver and signature at the call site. Ask for clarification if multiple candidates remain.

Start with the cheapest lookup that answers the question. For a file use outline, for a position use symbol_at, and for a name use find_symbol. If the repository has .ai/MAP.md, use it to narrow a large solution to the owning project. Treat the generated map as an index and leave it untouched.

Disambiguate matches by project, namespace and signature. Use get_symbol for the selected identity, members for the available API and type_hierarchy for implementations. For overload binding use resolve_at on the actual call site. Follow find_references only as far as the question requires.

Read the relevant source before explaining behavior. Return the qualified symbol, its declaration and the most useful call sites with file and line references. Distinguish indexed matches from compiler-resolved references.

Use symbol_at for the containing declaration and resolve_at for the expression under the cursor. Verify extension method IDs with get_symbol. Read each partial declaration at its own file and span.

Use locations[] for all declarations of partial types. For top-level statements inspect the Program outline and use symbol_at for local declarations.
