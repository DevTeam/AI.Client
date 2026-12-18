---
name: project-organize
description: Pin, unpin or reorder AI.Client projects in the sidebar without changing their contents.
allowed-tools: app_read app_projects ask_user
metadata:
  icon: 'project'
  kind: 'playbook'
  aliases: 'organize-projects'
  parameters: '{"type":"object","properties":{"action":{"type":"string","enum":["pin","unpin","reorder"]}},"additionalProperties":false}'
---

1. Read every page of `app_read` Projects. Resolve names to ids, using primaryDirectory
   to distinguish similar names. Ask only about unresolved targets or order.
2. For a requested pin or unpin use `app_projects` Pin with projectId and isPinned. Skip
   unchanged pins. Pinned projects stay first in pin order. Reorder cannot move a project
   ahead of pinned entries. Do not unpin anything implicitly.
3. For Reorder send projectIds containing every current id exactly once. Preserve the relative
   order of unaffected entries. Use a fresh operationId for each change. On a changed list
   reread and recalculate rather than dropping newly discovered projects.
4. Read Projects again and report the resulting visible order or any unresolved constraint.
