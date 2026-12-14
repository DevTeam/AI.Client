---
name: app-review-pending-work
description: Review open plans, unanswered questions and linked working directories as one task.
allowed-tools: ask_user
metadata:
  id: 'app-review-pending-work'
  icon: 'list-checks'
  kind: 'playbook'
  parameters: '{"type":"object","additionalProperties":false}'
---

Use runStatus observations to decide whether the user has a useful point of return. Treat an explicit
pause as intentional unless the supplied plan, question or working state gives a concrete reason to
follow up. A failed or unchecked criterion is evidence about that criterion, not about the entire task.

Combine meaningful plan, question and workspace evidence in one card. Use the plan's step and
criterion statuses to judge what remains. A completed plan and an answered or dismissed question
normally need no follow-up. Changed paths are clues to where the work took place. If they suggest a
separate checkout, offer to inspect it from the original chat. Treat worktree membership, uncommitted
changes and unpublished commits as unknown unless verified.

For a pending question use openQuestion when the person's answer would unblock the work. For an
expired question consider whether the completed answer could already have resolved the decision.
Consider the per-item answer and assumed-default flags. If the decision may still matter, use
openChat and identify what the person can decide there. Never
pretend an expired question can still accept a reply.

Use openChat to inspect an interruption with an unknown tool result. Offer resume only when the
observation explicitly permits it and the available evidence supports continuing.
