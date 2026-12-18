---
name: settings-image-input
description: Inspect, test or configure image input for a saved AI.Client model connection.
allowed-tools: app_read app_security ask_user
metadata:
  icon: 'image'
  kind: 'playbook'
  aliases: 'image-input'
  parameters: '{"type":"object","properties":{"connectionId":{"type":"string","description":"Saved connection id"},"mode":{"type":"string","enum":["Automatic","Enabled","Disabled"]}},"additionalProperties":false}'
---

1. Read `app_read` Settings. Match the exact connection id or name. For the active branch
   use Chat.effectiveBranchSettings to resolve overrides. Report imageInput as configuration.
   A configured mode alone cannot prove the provider accepts images.
2. For an explicitly requested test use `app_security` TestImageInput with serverId set to
   the saved connection id and a fresh operationId. It sends a small synthetic image to the
   configured provider and may cost tokens. Ask before testing if the request only concerns
   configuration. Never supply an API key or override the URL. Read current.supported and
   current.detail. Completed with applied=false means the probe ran without changing settings.
   Reuse the id only for retries. A fresh test needs a new id. A transport or authentication failure leaves capability unknown.
3. Only change the mode when requested. Reread Settings and call UpsertConnection with the
   current expectedConnection and a copy of its writable fields changing only imageInput.
   Use a new operationId. Preserve prices, reasoning effort, limits and defaults. Stop on a
   conflict and verify the result through Settings. A successful probe never changes the mode.
