---
name: settings-tools-reset
description: Reset selected MCP tool permission overrides and command rules in a requested branch, chat, project or global scope to inherited policies; use when the user requests reset, not recommended configuration.
allowed-tools: app_read app_security ask_user
metadata:
  id: 'settings-tools-reset'
  icon: 'shield'
  kind: 'playbook'
  parameters: '{"type":"object","properties":{"scope":{"type":"string","enum":["branch","chat","project","global"]},"servers":{"type":"array","items":{"type":"string"}},"tools":{"type":"array","items":{"type":"string"}}},"additionalProperties":false}'
---

1. Resolve scope from parameters or the user's request; use the current chat if unspecified, and
   the current branch for "this branch" (on the main branch, branch scope is chat scope). Read
   `app_read` resources Settings and, for project/chat/branch scope, Project and Chat (with
   `branchId` for a branch; its own rules are in `branches[].settings.toolPolicies`), following
   every page. Match exact supplied server and tool names to existing policies in that scope.
   With no names, reset all overrides in that scope only when the user requested all; otherwise
   use `ask_user` to request the missing selection. Dismissal or no answer leaves policies unchanged.
   No tool discovery is needed: existing records supply serverId, name and schemaHash, including
   obsolete schemas and disabled servers. Never remove policies from another scope.
   Read `app_read` resource=CommandRules too: command rules decide `process_run` and `process_run_sandboxed` by command and
   the file tools by path, at global, project or chat scope. A reset of all overrides in a global,
   project or chat scope includes that scope's command rules; with names, include the rules of the
   named tools or the exact patterns the user named. A branch has no command rules of its own: a
   branch reset leaves the chat's rules, and says that they still apply on the branch.
2. Work out the fallback before removing each override. A branch inherits its parent branches,
   nearest first, then the chat; chat inherits project then global;
   project inherits global; global falls back to Ask, 56535 calls and 600 seconds. Decision,
   limit and timeout inherit independently, and disabled/denied servers remain denied.
   Without a command rule the tool's own policy, or a broader rule still standing, decides the call.
   Reset can increase access: if removing Deny exposes Allow/Ask, or removes tighter limits,
   explain the exact effect and ask only when that increase was not already authorized by the
   user's request. Do not interpret an unanswered question as permission.
3. Re-read the selected scope before writing. For each still-present selected override, call
   `app_security` RemoveBranchToolPolicy (projectId, chatId and branchId), RemoveChatToolPolicy
   (projectId and chatId), RemoveProjectToolPolicy (projectId)
   or RemoveGlobalToolPolicy as appropriate, with its exact serverId, name and schemaHash and a
   fresh operationId per distinct removal. Remove each selected command rule with `app_security`
   RemoveCommandRule and its `ruleId`. Use these narrow operations, never whole-document
   replacements. Check Applied and Error; stop on refusal. On an uncertain outcome read before
   retrying, reusing operationId for the same payload; do not loop on failures.
4. Read the affected scope again to verify removal. Report reset overrides, inherited decisions
   and limits, unchanged and failed items in the user's language. Call the action Reset, not Delete.
   State that a global reset affects every project/chat inheriting it; narrower overrides remain.
   A branch reset also reaches the branches below it that set no rule of their own.

