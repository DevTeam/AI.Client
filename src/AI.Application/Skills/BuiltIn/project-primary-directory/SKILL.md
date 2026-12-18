---
name: project-primary-directory
description: Inspect, set or clear the default working directory of an AI.Client project while preserving folder access.
allowed-tools: app_read app_security ask_user
metadata:
  icon: 'folder'
  kind: 'playbook'
  aliases: 'primary-dir'
  parameters: '{"type":"object","properties":{"action":{"type":"string","enum":["show","set","clear"]},"path":{"type":"string","description":"Requested granted directory"}},"additionalProperties":false}'
---

Read `app_read` Project for primaryDirectory, directoryGrants and revision. A missing primary
means no default is selected. For inspection report the current path and stop.

For an explicit change call `app_security` with projectId, revision and a fresh operationId.
SetPrimaryDirectory takes primaryDirectory copied from the matched grant's canonicalRoot.
Ask about ambiguous matches. A subdirectory covered recursively is not itself a selectable
root. If the requested directory is absent, explain the missing grant without widening access.
Use ClearPrimaryDirectory to unset the default while retaining every grant.

Check current.primaryDirectory in the result. On conflict reread and verify the requested
root before retrying. The change applies to built-in tools from the next model step.
