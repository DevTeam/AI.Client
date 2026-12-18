---
name: team-status
description: Show the AI.Client team roster, branch progress, blockers and latest reports without coordinating or messaging teammates.
allowed-tools: app_read
metadata:
  icon: 'users'
  kind: 'playbook'
  aliases: 'roster'
  parameters: '{"type":"object","properties":{"chatId":{"type":"string","description":"Chat hosting the team"},"projectId":{"type":"string","description":"Project hosting that chat"},"branchId":{"type":"string","description":"Branch to mark as current"}},"additionalProperties":false}'
---

Read `app_read` Team for the selected projectId, chatId and branchId, using output.context
for the current team. Report the task and each member's name, role, state and latest report.
Distinguish a member waiting for work from one blocked on a person. Treat reported progress
as a report, not proof of verification.

When asked about a stopped or waiting branch, use Runs filtered to that branch to identify
the error, pending question or approval. Describe the next decision without answering for
the user. Do not launch a team, resume work, change the queue or send status messages.
