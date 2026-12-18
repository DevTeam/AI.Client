---
name: chat-schedule-delete
description: Remove or pause the selected branch's schedule while keeping its history, or delete the whole chat if explicitly requested and confirmed.
allowed-tools: app_schedule app_read app_chats ask_user
metadata:
  icon: 'chat-schedule-delete'
  aliases: 'unschedule'
  kind: 'playbook'
  parameters: '{"type":"object","properties":{"deleteChat":{"type":"boolean","description":"True when the user wants the whole chat deleted, not only its schedule"}},"additionalProperties":false}'
---

1. Take `projectId`, `chatId` and `branchId` from output.context, unless the user named another chat.
   For another target resolve its projectId, chatId and branchId with `app_read` Schedules.
   Include paused rows and clarify duplicate titles. Keep the selected ids on every call.
   Call `app_schedule` operation `Get` for that branch. Without a schedule, say the branch is not scheduled and stop.
2. Decide what the user asked for: removing only the schedule (the default meaning of "stop",
   "unschedule", "turn off the schedule"), or deleting the chat with its history (`deleteChat` or an
   explicit request). When that is ambiguous, ask in the confirmation below. If they asked to
   archive the chat, follow chat-archive: archiving skips a chat with any branch schedule unless
   the user explicitly asks to remove every schedule first. A schedule removed for archiving is
   not restored by UndoArchive.
3. Confirm with one `ask_user` (answerStyle='buttons') question that names the schedule in words, the next run and what
   stays: "Remove the schedule (Recommended)" keeps every message and branch and stops future runs;
   "Delete the chat" removes it with its history; "Pause instead" keeps the schedule for later.
   Skip the question when the user's request already says exactly which and that they are sure.
   A dismissed, expired, declined or interrupted question changes nothing.
4. Removing: `app_schedule` operation `Remove`. Pausing: `app_schedule` `Pause` with the revision.
   Deleting: read the chat's revision with `app_read` resource=Chat, then `app_chats` operation
   `Delete` with that revision and `dryRun` false; on a conflict, read again and repeat once.
5. Answer in one line what was done; a run already going keeps going and says so.
