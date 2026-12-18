---
name: chat-schedule-list
description: List scheduled AI.Client chats across projects, upcoming branch runs and paused schedules without changing them.
allowed-tools: app_read app_schedule
metadata:
  icon: 'calendar'
  kind: 'playbook'
  aliases: 'schedules'
  parameters: '{"type":"object","properties":{"projectId":{"type":"string","description":"Optional project filter"},"chatId":{"type":"string","description":"Optional chat filter"}},"additionalProperties":false}'
---

1. Read `app_read` resource=Schedules, omitting projectId for an application-wide view.
   Narrow by projectId, chatId and branchId as requested. Follow nextCursor for the full list.
2. Use dueAt for pending work. Keep paused entries and finishedAt separate from upcoming
   occurrences. A missing due time alone does not establish that a task failed.
3. For details call `app_schedule` Get with all three ids from the matching row. Use its
   hostTimeZone and upcoming values for local times. Resolve project names through Projects.
   Report branch identity for duplicate titles. Listing never authorizes RunNow or edits.
