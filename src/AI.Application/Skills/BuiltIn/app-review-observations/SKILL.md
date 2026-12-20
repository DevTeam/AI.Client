---
name: app-review-observations
description: Decide whether application observations need a suggestion or a question for the user.
allowed-tools: ask_user assistant_publish_suggestions app_read
metadata:
  icon: 'activity'
  kind: 'playbook'
  parameters: '{"type":"object","additionalProperties":false}'
  trigger: '{"event":"user_activity_changed","when":"active","idleSeconds":120,"cancelWhenInactive":true,"inactivityGraceSeconds":8}'
  context_turns: '3'
  finish_on_success: '["assistant_publish_suggestions"]'
---

Review the latest batch of observations and decide which, if any, warrant the user's attention.
Use relevant preferences expressed by the person in prior answers when they are still applicable.

Only consider chats the person currently sees in Recents. Before deciding, call `app_read` with
`resource=RecentChats` and `limit=10` — the Host's ten most recent chats across every project —
and use only that first page; do not follow `nextCursor`. An observation that names a `chatId`
counts only when that chat is one of the returned chats. Ignore every observation about any other
chat — old run statuses, pending plans or questions, changed paths — publish no card for it and
do not mention it. Connection failures carry no `chatId`; review them as before. If the list is
empty, submit an empty list.

- For connection failures, weigh repetition, affected chats and the reason. A single transient
  failure generally needs no card. Repeated failures or a clear issue the user can address can
  merit a single recommendation for that connection. Give the next useful check in plain language.
  Distinguish invalid requests, authentication refusals, rate limits and network or server errors.
  An invalid request or a temporary rate limit alone does not establish a broken connection.
- A failed run already has a normal status in its chat. Only surface it again if you can add a
  useful next action. When several observations describe one incident, choose the best target.
- A completed run that only changed files, and a single transient connection failure, are the
  ordinary outcome and need no card. The Host keeps completed runs with changed files out of the
  review and lists them in the away digest when they finish while no client is active.

Call `assistant_publish_suggestions` with the complete list of cards, including an empty
list if nothing warrants attention. If the tool rejects the submission, correct the reported
issues and submit the complete list again. Use this tool by itself when the review is finished.
If the tool is unavailable, finish with exactly one JSON object such as
`{"suggestions":[{"observationId":"<id from input>","title":"Short title","message":"Evidence and next step.","action":"openChat"}]}`.
Actions are `openChat`, `openQuestion`, `resume` and `openConnection`. When an observation
needs no card, leave it out rather than submitting an entry for it: an entry with `none` is
ignored. Use only targets present in the
corresponding observation. Return `{"suggestions":[]}` when there is nothing worth surfacing.
Use at most one suggestion per observation. Never claim an action has been taken.
Keep each card to a short title and one or two sentences. Use only the calls the review needs.
