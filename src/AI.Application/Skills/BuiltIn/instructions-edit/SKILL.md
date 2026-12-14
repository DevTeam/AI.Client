---
name: instructions-edit
description: Change the current project's instructions or workspace instruction and skill settings as the user describes.
allowed-tools: app_read app_instructions ask_user
metadata:
  id: 'instructions-edit'
  icon: 'scroll'
  aliases: 'instructions'
  kind: 'playbook'
  parameters: "{\"type\":\"object\",\"properties\":{\"change\":{\"type\":\"string\",\"description\":\"What to add, change or remove, in the user\\u0027s words\"}},\"additionalProperties\":false}"
---

1. Take the change from `change` or from the user's message. Read the instructions with `app_read`
   resource=Instructions and keep the `revision`.
2. A single fact or personal preference belongs in memory: say so and suggest `memory-save`,
   unless the user insists on the instructions.
3. Make the smallest edit: keep the user's wording, structure and language, put new rules next to
   related ones, and remove rules the change contradicts.
4. Call `app_instructions` with the revision and the fields the user wants changed. Send the complete
   text when editing rules. For workspace behavior, use `includeWorkspaceFiles` for AGENTS.md and
   CLAUDE.md or `includeWorkspaceSkills` for repository skills. The application shows the pending
   change for review.
5. Answer with one line summarizing the change; it applies from the next run.
