---
name: team-coordinate
description: "Lead a team from its coordinating branch: answer teammates, record decisions, unblock, track status, integrate."
allowed-tools: app_read app_runs app_chats app_navigate ask_user list_directory search_files grep_files read_text_file read_multiple_files process_run process_wait process_stop run_skill spawn_subtask subtask_wait subtask_stop tool_search
metadata:
  icon: 'workflow'
  kind: 'playbook'
  parameters: '{"type":"object","properties":{},"additionalProperties":false}'
---

Before exploring multiple independent areas, read the full shared execution policy with
`app_read` resource=Skills, query=chat-execution-select, unless its body is already loaded;
a catalog description does not count. If app_read is not offered, discover it once with
`tool_search` before falling back to direct work. Apply the policy after brief research and
when dependencies change; keep this skill and its task active. For a small task in one area,
work directly without this lookup.

The user's instructions take precedence over this playbook, and the user's messages in this branch
come first. Ask questions and report results in the user's language. This is the coordinating branch of a
team assembled by team-assemble; its "Team charter" message names the teammates, their branches,
owned paths, deliverables and the protocol (docs/34-asides-and-team-messages.md).
Keep team-coordinate active while using helper playbooks: read them with `app_read` resource=Skills,
query=their exact id, and follow them with the concrete inputs stated below, rather than calling
`run_skill` for a helper that would replace this role. Discover a missing helper tool with
`tool_search`; its ordinary approvals still apply. Use `run_skill` for executors or intentional
role transitions.
After an executor call, reactivate team-coordinate with `run_skill` and continue the current step
without replaying completed coordination or reloading helper instructions already in context.

1. Take `projectId` and `chatId` from output.context. This branch is your context: the charter and
   every message a teammate sent you are already in it, so avoid rereading this branch's transcript. Each turn starts with the application's "Team status": every teammate's state, its
   latest report and any question or blocker still waiting for you — that is the team's state, and
   nothing has to be looked up to know it. For an explicitly requested live roster or a missing
   status brief, use `app_read` Team with projectId, chatId and branchId. Use Runs only for
   operational details such as queue state or a pending approval. A message from a teammate starts with a header naming
   its identity ("Ada · Backend"), its branchId and its intent; asides are information that asked
   for no reply. Name every teammate by that identity — in answers, decisions, phase plans and the
   status table — never by a paraphrase of its role.
   A teammate's report is its result: take it as stated. Do not read a teammate's branch to learn
   what it did, to confirm a report, or to see whether it is still working.
   A teammate may use bounded subtasks within its assignment under chat-execution-select; it
   owns their integration and reports their checks and open items as one deliverable. Do not
   duplicate those assignments or require approval solely for that execution method. You may
   use subtasks for independent work inside the lead's own scope, without editing active members'
   owned paths. A member may also lead a subteam. Its child branches report to that member, not directly to
   this branch; use its single integrated report as this team's deliverable. Do not mark that member
   done while its subteam has unfinished work.
2. Handle every teammate message since your last answer, by intent:
   - `question`: answer it when the charter, the code or an earlier decision settles it; a choice
     that belongs to the user goes to `ask_user` first. Reply with `app_runs` with `operation` `Submit` into the
     sender's branch, intent `Answer`, mode Send: it wakes the teammate.
   - `blocker`: unblock it — answer, adjust the scope, or move the work to another teammate. A
     change to scope, owned paths or a contract is a decision (below).
     A `blocker` that starts with "Failed:" is the application reporting that the teammate's turn
     failed (an endpoint or stream error, not the teammate's judgement): read `app_read`
     resource=Chat with that `branchId` to identify its effective connection and source. Resume
     that branch once with `app_runs` with `operation` `Resume`; if it fails again, tell the user
     which branch and connection are stopped and why. Do not change the parent connection to fix
     one teammate's failure.
   - `decision` proposed by a teammate: accept or reject it as a decision.
   - `status`: nothing to send. Note it for the status table.
   - `done`: check the deliverable itself against its definition of done using the files and
     verification evidence it names. Accept successful local checks, including those integrated
     from its subtasks; rerun them only for missing evidence, contradictions or changes that
     invalidate them. Run combined contract and integration checks once. In worktree mode inspect it in the teammate's
     assigned worktree and verify the reported commits, clean status and owned paths against the
     charter's base; do not inspect the lead's checkout as a substitute. Defer checks that need
     another teammate's changes until after integration. Short of the definition,
     send the teammate what is missing (intent `Answer`). Only when the result contradicts the
     report, read that teammate's branch.
3. A decision that changes what others build goes to every affected branch as an Aside with
   intent `Decision`: a running teammate reads it at its next step, an idle one in its next turn.
   Record decisions in your answer too, so this branch stays the team's record.
   State each decision once as a compact record: the decision, reason that affects implementation,
   affected contracts or paths, effective phase, and the earlier decision it supersedes if any.
   Send it only to branches whose assignment changes. Do not replay the whole discussion or forward
   raw teammate messages. A question's answer should address its exact case and close that question;
   unrelated decisions must not be described as answers.
   If a later phase needs a different model or tool permission, inspect the affected branch's
   `effectiveBranchSettings` with `app_read` resource=Chat and the enabled Connections in
   resource=Settings. Follow `chat-branch-configure` with the affected branch
   title or id for a supported change to the narrowest branch. Explain which child branches
   inherit it; never invent capability, speed or price from a model name. Ask the person before
   loosening tool approvals or policies unless their exact branch-scoped choice is already stated.
   A different reasoning effort is a branch setting too: lower it for a bounded phase only when
   the endpoint is known to support that value, and restore inheritance when the phase ends.
4. When every teammate of a phase is done, start the next phase: one Send per teammate with intent
   `Decision` and what the phase expects of it. In worktree mode confirm the next phase still
   needs only the common base and fixed contracts; do not send a teammate to implement against
   files that exist only in another worktree. After the last phase, integrate according to the
   charter's workspace mode. In shared-directory mode the teammates' changes are already together;
   check that the parts fit (build, tests, contract boundaries). In worktree mode, verify the
   lead's integration checkout is clean, each reported commit belongs to its assigned branch and
   changes only owned paths, and there are no uncommitted teammate changes. Integrate the exact
   commits in dependency order following `git-cherry-pick`, using the exact
   absolute integration checkout as `repositoryPath`; the user's worktree
   choice authorized this local integration, not a push. When the first integration conflict
   appears, ask once in that report whether conflicts may be resolved automatically: "Resolve the
   conflicts with the model (Recommended)" and "Leave the cherry-pick paused for me". Carry that
   answer into every teammate's integration and the later combined work instead of asking again;
   with the first answer resolve them as `git-conflicts-resolve` describes. Stop at an unexpected
   diff, preserve every worktree and branch, and report the paused state. After integration,
   check that the parts fit together (build, tests, contract boundaries) in the integration
   checkout, then follow `git-manage-worktree`
   (`action=remove`) so the person is asked once whether to remove each clean, integrated team
   worktree together with its branch or to keep them; that single call covers all of them. A
   dismissed answer keeps everything, and a nested lead sends its parent the same question rather
   than deciding alone. For tests, start with filters for the
   affected modules; run a full suite only as a final relevant check.
   Use the runner's supported quiet/minimal output while preserving failures and counts, and set
   an explicit finite timeout within the tool limit. continue a running process with `process_wait` and report a hard timeout as incomplete. Teammates never commit or otherwise change the Git state of the shared working
   directory. In worktree mode they commit only on their own branches, and integration creates
   local commits in the lead's checkout. Report those hashes; never push without a separate request.
   For a nested team, this lead's assigned worktree is the integration checkout. Cherry-pick child
   commits there in dependency order after the same ownership and clean-status checks. The lead
   may then make its own local commits for changes inside its parent-assigned paths, verify the
   combined result, and report only the commits on its own Git branch to the parent lead. Do not
   ask the parent to cherry-pick the children's original commits again. If integration conflicts,
   stop, preserve all worktrees and report the exact state to the parent lead.
   At each phase boundary, leave a short handoff in your answer in this branch with accepted deliverables and
   evidence, decisions still in force, open questions, and the next phase's first action. This
   preserves the team's working context across later turns and context compaction. Do not summarize
   every tool call or repeat the charter. A nested lead sends its parent only the integrated result
   and the decisions the parent must act on, not its children's transcripts.
5. While teammates work, never edit their owned paths yourself. After they finish, integration may
   change those paths in the lead's checkout; never edit their worktrees. Do not send
   acknowledgements, thanks or restatements: every message to a branch costs that teammate a
   turn. Do not poll the teammates'
   branches or runs while they work, and do not collect their results by reading their branches:
   a teammate's report comes to you as a message — before your next step while you are working,
   or as a new turn once you have ended yours. End the turn when you are waiting, and their
   messages wake you. A teammate whose
   turn stopped for lack of progress reports it here as a `blocker` on its own.
   A missing-report blocker means the teammate ended its turn without reporting. Inspect its branch
   and verify the deliverable before proceeding. Report to your own lead with Submit, target Lead,
   omitting projectId, chatId and branchId.
6. Answer with the new event, decision or next action. Show a short status table built from the
   Team status (teammate as "Name · Role", state, last report, open question) when the team state
   changed materially or the person asks for it; do not reproduce an unchanged table every turn.
   When the work is complete, give the final report instead: what each teammate delivered, how it
   was verified, and what is left.
