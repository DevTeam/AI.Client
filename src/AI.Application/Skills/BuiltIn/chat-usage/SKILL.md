---
name: chat-usage
description: Report AI.Client token usage, costs, rate limits or context window occupancy for a conversation, project or period.
allowed-tools: app_read
metadata:
  icon: 'chart'
  kind: 'playbook'
  aliases: 'usage'
  parameters: '{"type":"object","properties":{"chatId":{"type":"string","description":"Chat for lifetime totals"},"projectId":{"type":"string","description":"Project scope"},"from":{"type":"string","description":"Period start with offset"},"to":{"type":"string","description":"Period end with offset"}},"additionalProperties":false}'
---

1. For context size read `app_read` resource=Chat with the selected branchId. Use context for
   the last measured window and turnUsage for the live turn. For window occupancy sum instructionTokens,
   toolTokens, historyTokens, overheadTokens and reservedOutputTokens. Divide by positive
   contextWindowTokens and cap at 100%. The last two layers are reserves. The live widget
   can also include an unsent draft. Missing measurements mean unknown. Do not compact anything.
2. For a chat use resource=Usage with chatId and its projectId from output.context or the
   selected chat. For a chat outside the current project always supply its projectId.
   The first item gives lifetime totals, byPurpose and available rateLimits.
   Subsequent items are turns, newest first. Page with nextCursor as needed. Never add the
   turns to the totals. A turn can include routing, subtasks and compaction.
3. For a period omit chatId, supply from and to with explicit offsets, and include projectId
   only for project reports. Omitting projectId includes all projects. Without a range the report covers 30 days. Day buckets use UTC.
   A period report cannot isolate one chat. If grouping turns locally, label the result as a
   partial estimate by turn start, excluding requests outside turns.
4. State scope and dates. Distinguish estimated usage, priced requests and unknown costs.
   Use the reported total cost and never count cached tokens twice.
