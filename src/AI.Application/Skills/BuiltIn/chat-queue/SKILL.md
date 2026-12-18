---
name: chat-queue
description: Inspect and recover stalled AI.Client branch queues, send a waiting message now, discard a command or clear pending work.
allowed-tools: app_read app_runs ask_user
metadata:
  icon: 'list-checks'
  kind: 'playbook'
  aliases: 'queue'
  parameters: '{"type":"object","properties":{"action":{"type":"string","enum":["inspect","send-now","discard","clear-pending","clear-all","resume"]},"messageId":{"type":"string","description":"Prepared queue item id"}},"additionalProperties":false}'
---

1. Read `app_read` Runs for the target projectId, chatId and branchId. Resolve ambiguous
   branches before acting. Report pending approvals to the person. An inspection ends here.
2. Use `app_runs` on that exact branch. Resume continues interrupted work. ClearQueue drops
   pending messages only. RemoveQueued targets one messageId. Never infer permission to
   discard work from a request to diagnose a stalled run.
3. SendQueuedNow interrupts the current command and promotes a Prepared messageId. Discard
   abandons the current command and continues the queue. ClearAll stops and empties the branch.
   On the calling branch these three operations reject both preview and execution. Explain
   the chat controls instead. For another branch preview with dryRun=true and clarify any
   uncertainty about the affected work before applying.
4. Reread Runs before applying. Stop if the target or affected work changed. Pass dryRun=false
   for the previewed action. Use a fresh operationId per change, reusing it only for a retry.
   Verify the returned status and queue. Acceptance alone does not mean a message finished.
