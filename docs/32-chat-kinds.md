# Extensible chat kinds

Status: Implemented for Conversation, Guide, Demo, Team demo, Scheduled and Background assistant.

## Current contract

`ChatKind` is an open, stable identifier. A chat stores its kind, a version number, and an optional JSON state value alongside the common message and branch graph. `IChatKindPolicy` is the sole registration for the behavior of a kind. `IChatKindPolicyRegistry` rejects duplicate registrations and refuses an unregistered kind; it does not silently reinterpret one as a conversation. Policies are DI-resolved services. The shared chat service, run dispatcher, agent, tools, hosted service, and UI consume policy decisions or generic presentation fields instead of a switch over known kinds.

The current policies are:

| Kind | Behavior |
| --- | --- |
| `conversation` | Normal visible, durable chat and run behavior. |
| `guide` | Guide interaction surface, restricted tools and navigation, full context, overlay questions, hidden from the normal chat list, and host-start cleanup. |
| `demo` | Normal visible execution with guide-owned sample messages and cleanup while untouched. A same-title conversation is not a demo. |
| `scheduled` | Normal visible chat and runs; its versioned state is a schedule, and the policy starts and stops the dispatcher that runs it. See [Scheduled chats](35-scheduled-chats.md). |
| `background-assistant` | Hidden Host-lifetime chat for operational observations. It offers overlay questions and returns suggestions to Notifications. |

The chat and run repositories route by the policy's persistence choice. Durable storage uses the existing JSON repositories. Host-lifetime storage keeps chat documents and run state in memory. Both routes use the same chat and run APIs. An unattended submission is available to trusted host components; it is recorded with the queued message so a retry remains unattended. Such a run cannot wait for a user prompt or tool approval that requires a person.

The frontend receives generic visibility, navigation, and interaction-surface fields. The existing guide screen uses the `guide` interaction surface for its tour-specific UI. A kind that uses the ordinary chat surface needs no frontend branch. A new interaction surface with new controls is a separate UI feature, beyond registration of a chat kind.

Schema 9 writes kind and versioned state into full chat documents, and kind into summary documents. Reading older full documents maps `IsGuide` to Guide and `GuideMode=demo` to Demo. Older summary documents are rebuilt once from their full document because they did not record `GuideMode`. Unknown kinds remain readable as data, stay out of the ordinary chat list, and cannot be run until their policy is registered.

To add a kind that fits the existing chat and UI contracts, define its `ChatKind` value and `IChatKindPolicy`, then register that policy in the Pure.DI collection. The policy can select durable or host-lifetime storage, its model context and tools, user interaction, visibility, cleanup, and lifecycle callbacks. A kind may also provide its own creation source or typed state reader within its module. Common services, JSON serializers, repositories, and frontend kind lists do not change.

The tests register a fourth, test-only kind with versioned state and host-lifetime storage. They create it through `ChatService`, execute it through `ChatRunDispatcher` and `ChatAgent`, verify the reply, and verify that the chat disappears after a host restart. This exercises the extension path without a fourth-kind branch in the shared pipeline.

## Future project placement

Chat kind and project purpose are separate dimensions. A future Scheduled chat may belong to a **special Scheduled project**, which may be visible or hidden according to the project design. A future ephemeral chat may belong to a **special Temporary project** instead of a normal user project. Project identity must come from stable metadata, never from a display name. Project visibility and lifetime belong to the project layer; the chat policy chooses or requests placement through a project-placement boundary. The current project layer has no special-project implementation, so creating those projects remains future work.

## Changing the kind of a chat

`IChatService.ChangeKindAsync` reads a chat's kind and state and replaces them in one step under the chat's lease; `ChatThread.SetKind` keeps every message and branch. The new kind's policy validates the state, and a kind with another persistence route is refused, because the chat would be left behind in the old route. A conversation becomes `scheduled` and back this way.

## Scheduled

Scheduled is the first kind added through this contract after the migration: a policy, a versioned state shape (`ChatSchedule`), and a dispatcher the policy starts with the Host. It stays in the chat's own project and submits interactive runs, because a run that needs an approval or an answer waits for the person with the usual attention marker. No Scheduled branch was needed in `ChatService`, `ChatAgent`, `ChatRunDispatcher`, the chat repositories or the frontend chat list; the stopwatch icon reads `ChatSummary.Kind`. See [Scheduled chats](35-scheduled-chats.md).

## Background assistant

The Host supplies connection errors and branch observations. A branch observation can include a plan with its step and criterion statuses, the latest question's outcome, and paths changed during work on the branch. The hidden chat follows `app-assistant-conventions`, `app-review-observations`, and `app-review-pending-work`. The model interprets the facts and chooses which observations warrant a suggestion or a global `ask_user` question. The Host associates each suggestion with the observed target, validates the action against that target, and discards stale suggestions when the source state changes. A pending question opens the original chat so it can be answered there. The client stores deferrals and dismissals for the specific reminder on the current device.

Ordinary work stays quiet. A completed run that only changed files, and a single transient
connection failure, never reach the model as a card. When such a run finishes while no client is
active, the Host adds one line per branch to the away digest (`AssistantDigest` in the status):
the client shows it as a single unfoldable element of the notifications panel, titled "While you
were away", with the changed file count and a link to the chat. Closing the digest posts its id to
`/api/settings/background-assistant/digest/ack`; the next away period starts a new digest. Runs
recovered at startup are not added to it, because they are already listed as unfinished work. A
failure, an interruption, a pending question or a plan with open work still becomes a card, and an
incident the Host has already judged is not reviewed again.

The Host accumulates the latest run and connection observations per subject. The review skill's
`trigger` frontmatter declares `user_activity_changed`, `when: active`, the client idle interval
and whether to cancel an in-flight review when all clients become inactive. The client renews its
activity lease while focused and recently used. The Host combines leases for the same user and
starts a review when both an observation and an eligible client are present. A cancelled review
returns current observations to the queue. The switch under Settings → Chat → Model helpers
defaults to on. The `trigger_wait` tool observes time, file and process conditions within an existing
turn.

The assistant submits the full card list through `assistant_publish_suggestions`. The tool returns
validation issues to the model during the review. A valid submission replaces the previous staged
list, including when the list is empty. The Host publishes it once the review completes and
rechecks that each observation is current. Reviews without an accepted tool submission can still
return the list in their final JSON answer. The review skill declares which successful tool calls
finish the turn, how many recent turns the provider receives, and the inactivity grace before an
in-flight review is cancelled. The assistant uses the existing chat history, including prior tool
answers in that window. Requests keep the chat's existing provider cache key and standing skill
prefix.

Other possible chat kinds include ephemeral chat, task or automation chat, imported chat, and subtask chat.
