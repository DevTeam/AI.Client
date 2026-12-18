---
name: app-status
description: Check the running AI.Client version, cached update availability and local model status.
allowed-tools: app_read
metadata:
  icon: 'monitor'
  kind: 'playbook'
  aliases: 'host-status'
  parameters: '{"type":"object","properties":{},"additionalProperties":false}'
---

Read `app_read` resource=HostStatus. Report the requested fields from the returned item.
Distinguish the running version and buildId from releaseVersion. Include updatePhase and
lastChecked when discussing updates. A missing or stale check cannot establish that the
installation is current. For local inference report localModel.state, its model, error and
canRetry when relevant. Reading status never starts a check, download, installation or retry.
