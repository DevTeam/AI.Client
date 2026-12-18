---
name: chat-context-compact
description: Preview, compact or reset the current turn or earlier branch history in place without changing the visible transcript.
allowed-tools: context_compact
metadata:
  icon: 'archive'
  kind: 'playbook'
  aliases: 'compact'
  parameters: '{"type":"object","properties":{"action":{"type":"string","enum":["compact","reset","preview"]},"scope":{"type":"string","enum":["Turn","History"]},"target_tokens":{"type":"integer","minimum":256,"maximum":4000,"description":"Summary size, only if the user named one; 1500 by default"}},"additionalProperties":false}'
---

1. Default to `Turn` for /compact. It covers completed work since the last user message and
   ends with this run. For earlier turns in the same branch choose `History`, which preserves
   the current and previous turns and saves a summary for later requests. Neither edits the
   transcript. Use chat-compact only for continuing in a new chat.
2. For reset call `context_compact` action=Reset with the requested scope and report applied.
   History reset removes the active saved checkpoint. For a specific older summary or a list
   of checkpoints use chat-history-checkpoints.
3. Otherwise call `context_compact` action=Preview with the chosen scope. Stop for
   preview-only requests or when coveredMessages is zero. Otherwise call action=Compact
   with the same scope. Map target_tokens to targetTokens only when supplied.
4. Report applied, coveredMessages and summaryCharacters or the returned guidance. Continue
   the requested work. Never switch scope automatically when one scope has nothing to compact.
