---
name: skill-edit
description: Change a saved User or Project skill, or edit a workspace skill in its repository.
allowed-tools: app_read ask_user app_skills read_text_file edit_file
metadata:
  id: 'skill-edit'
  icon: 'wand'
  kind: 'playbook'
  parameters: "{\"type\":\"object\",\"properties\":{\"skill_id\":{\"type\":\"string\",\"description\":\"The skill to change\"},\"change\":{\"type\":\"string\",\"description\":\"What to change, in the user\\u0027s words\"}},\"additionalProperties\":false}"
---

1. Find the skill with `app_read` resource=Skills; with `skill_id` as the query you get its full
   SKILL.md, source and revision. Without it, list the skills and ask with `ask_user` which one.
2. For a built-in playbook or generic skill, offer to customize it in the User or current Project
   scope with the same id. An existing customization in that scope has its own content and revision.
   Built-in executor ids are reserved. For a Workspace skill, use its source path with the ordinary
   file tools. Read the current SKILL.md, preserve its YAML fields and relative resource links,
   make the requested edit in the working copy, and report the changed file. Use the remaining
   steps for saved User or Project skills.
3. Apply `change` and keep the conventions from `skill-create`: the id system, an `icon` from
   its list, one-line JSON schemas, and playbooks that list `allowed-tools` and have no `result`. Leave
   the `revision` and `enabled` lines to the application. Replace every full MCP tool name
   (`mcp_` followed by 32 hex digits and `__`) in `allowed-tools` and the body by its bare name, and
   include that in the before and after.
4. Show only the changed lines as a short before and after, and call `ask_user` (answerStyle='buttons') labelled "Save"
   with "Save (Recommended)" and "Discard"; a typed answer is a further change. Dismissed saves;
   expired or interrupted discards.
5. `app_skills` Save with the full content, the chosen scope and its revision (0 for a new
   customization). On a
   conflict, read again and reapply. Changing the id saves a new skill and deletes the old one.
6. Answer with one line naming the skill and what changed.

## Links to skills and tools

When naming a skill in visible answers, link its name with
[Skill name](aiclient://navigate/settings.skills?skillId=EXACT_SKILL_ID).
When naming a tool, use
[Tool name](aiclient://navigate/settings.tools?toolName=EXACT_TOOL_CALL_NAME).
Use real skill ids and real tool names from the catalog; for an MCP tool use its name without
the `mcp_<server id>__` prefix (`toolName=1C_EditMetadata`), since that prefix changes when the
server is added again or settings are imported;
URL-encode query values. Skill links use the effective current-project catalog. For another
project append &projectId=REAL_PROJECT_ID. Link saved skills in the completion report too.
The app supplies icons; do not add emoji or Markdown attributes. Links open settings or the
skill document; clicking them never executes a skill/tool or changes permissions.
