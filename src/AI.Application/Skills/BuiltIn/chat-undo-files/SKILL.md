---
name: chat-undo-files
description: Preview or undo saved file changes from an AI.Client assistant message, including a single affected file.
allowed-tools: app_read app_resources ask_user
metadata:
  icon: 'diff'
  kind: 'playbook'
  aliases: 'undo-files'
  parameters: '{"type":"object","properties":{"sourceMessageId":{"type":"string","description":"Assistant message containing saved changes"},"path":{"type":"string","description":"Exact path from the saved change set"},"action":{"type":"string","enum":["preview","undo"]}},"additionalProperties":false}'
---

1. Identify the project, chat, branch and completed assistant message. Read `app_read`
   Messages for workspaceChanges.undoId. TurnActivity takes the starting user message id
   when the intermediate work needs inspection. UndoWorkspace takes the assistant message
   id as sourceMessageId. Never substitute a turn id, undo id or Git revision for it.
2. Call `app_resources` UndoWorkspace with projectId, chatId, sourceMessageId, a fresh
   operationId and dryRun=true. For one file match its exact path in the preview and preview
   again with path. Omitting path applies to every file in this snapshot.
3. Report conflicts, unavailable and already restored files. Stop for a preview request.
   Resolve ambiguous scope before applying. Only apply an authorized restore with dryRun=false
   and the same target. Active generation anywhere in that project blocks restoration,
   including this run. If blocked, direct the user to Undo after generation ends.
4. Inspect current.files, appliedCount and error for partial outcomes. Never work around a
   conflict with a forced overwrite, deletion or Git reset.
