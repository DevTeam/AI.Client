---
name: project-directory-remove
description: Revoke the current project's access to directories the user picks from its grants.
allowed-tools: app_read ask_user app_security
metadata:
  icon: 'folder-minus'
  aliases: 'remove-dir'
  kind: 'playbook'
  parameters: '{"type":"object","properties":{"paths":{"type":"array","items":{"type":"string"},"description":"Granted directories the user already named"}},"additionalProperties":false}'
---

1. Read the current project with `app_read` resource=Project and keep its `revision` and grants.
   With no grants, say so and stop.
2. Match `paths` to grants by their canonical root. When nothing was named, or a name matched no
   grant, call `ask_user` with one `multiSelect` question labelled "Revoke": one option per grant,
   the display name as label and "<root> · read only" or "<root> · read and write" as description,
   with `allowOther` off. Dismissed, expired or interrupted: change nothing.
3. Say in the question text when the last grant would go: the project could no longer use files.
4. For each chosen grant, `app_security` RemoveDirectoryGrant with the project id, the current
   revision and its `grantId`. Use each result's revision for the next.
5. If the primary was removed, check the returned primaryDirectory. A single remaining grant
   becomes primary automatically. If several remain, report that a new primary can be chosen.
   List the revoked directories.
