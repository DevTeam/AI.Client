---
name: settings-sync
description: Reconcile selected AI Client settings from one data directory into another on Windows, Linux or macOS. Find installations, preview differences and resolve conflicts without deleting destination-only settings.
allowed-tools: run_skill ask_user
metadata:
  id: 'settings-sync'
  icon: 'link'
  aliases: 'sync-settings'
  kind: 'playbook'
  parameters: '{"type":"object","properties":{"source":{"type":"string","description":"Authoritative source instance, user directory, IDE workspace or default"},"destination":{"type":"string","description":"Destination instance, user directory, IDE workspace or default"},"searchRoots":{"type":"array","items":{"type":"string"},"description":"Directories to search for AI Client installations"},"categories":{"type":"array","items":{"type":"string","enum":["connections","mcp-servers","tool-policies","command-rules","skills","chat-automation","desktop-preferences"]},"uniqueItems":true},"preview":{"type":"boolean","description":"Compare selected settings without applying changes"}},"additionalProperties":false}'
---

Synchronize in the selected source-to-destination direction. If two directories are given
without a direction, use `ask_user` to let the user choose which supplies the values. No
answer leaves the files untouched. To apply selected
changes in the reverse direction, run a new comparison in that direction. Never infer an
authoritative copy from timestamps or skill revisions.

Call `run_skill` with skillId=settings-transfer and the supplied parameters, adding
`mode=reconcile`. Pass only supplied values so the transfer playbook can discover directories
and ask for missing selections. Follow its returned instructions in this turn. Use its
comparison to show identical items, source-only additions, differing items and destination-only
items. Ask which differing items take the source value when the request has not already settled
that choice. Keep unresolved and destination-only entries. Honor a preview request without
writing. When a second comparison with the same choices yields no changes, report that result
without writing or creating backups. Loading the playbook alone does not synchronize anything.
