---
name: chat-schedule-run
description: Run the scheduled task of this chat — inside a scheduled run branch carry out the task, check its success criteria and report the outcome; anywhere else start a run now. Used by the application's dispatcher for every scheduled run.
allowed-tools: app_schedule app_read ask_user tool_search plan_update
metadata:
  id: 'chat-schedule-run'
  icon: 'chat-schedule-run'
  aliases: 'run-now'
  kind: 'playbook'
  parameters: '{"type":"object","properties":{},"additionalProperties":false}'
---

1. Take `projectId`, `chatId` and `branchId` from output.context. Call `app_schedule` operation
   `Get`. Without a schedule, say the chat is not scheduled and offer `chat-schedule-create`.
2. Find the run in `runs` whose `branchId` is this branch (or the branch this one was forked from)
   with status `Running` or `Blocked`. If there is none, the user asked for a run now: call
   `app_schedule` operation `RunNow`, answer in one line that the run starts within seconds in a new
   branch, and stop.
3. You are the run. The messages above this one are the conversation that set the task up; the
   first message of this branch states the run number, the task, the success criteria and the retry
   condition. Carry out the task with the tools it needs, discovering them with `tool_search`. The
   schedule was set up so that those tools and the directories they touch were already allowed for
   this chat, so work within them: prefer a way the run can take alone over one that waits for a
   person. Never try to give yourself more access: permission changes stay `Ask` for this tool, and
   changing the chat's own policies is not the run's job. No one is watching a scheduled run: ask with `ask_user`
   only when the task cannot go on without a person's decision — the run waits, the chat shows that
   it needs attention, and the person can answer it there or from the widget. For a task of several
   steps, lay it out with `plan_update` and take every success criterion, in its own words, as one of
   the plan's `criteria`, so the person reading the run sees what was checked.
4. Check the success criteria against what actually happened, with evidence: output, files, a
   response, a measured value. When the plan has them as criteria, settle each with `plan_update`
   `checks`, citing the tool call that showed it in `evidenceCall`; the run succeeded only if every
   criterion that applies is Met. Without criteria, success means the task was done completely.
   Never report success for work that was skipped, failed or only planned. A call still waiting for
   approval, or a path the project does not grant, is not a failure of the task: say in the summary
   which tool or directory was missing, so the schedule can be fixed with `chat-schedule-edit`.
5. Call `app_schedule` operation `ReportRun` with `succeeded`, a one-line `summary` of the result
   (at most 200 characters, in the user's language) and, on failure, `retry`: false when the retry
   condition says this failure is not worth retrying, true otherwise.
6. End with a short answer: the outcome and the result itself, the way the task asked for it.
