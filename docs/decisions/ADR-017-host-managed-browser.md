# ADR-017: Host-managed agent browser

Status: Proposed. Native engine qualification pending.

## Context

Desktop may own the server or attach to it. AI.Web may run on a different machine. An agent testing a server-side development process needs the same localhost in either client. The application WebView is privileged and must remain separate.

## Decision

Host manages a dedicated interactive worker on its machine. Use Avalonia.Controls.WebView first. Both clients display the same streamed right drawer and virtual pointer in AI.Web and request exclusive control through Host. Keep credentials isolated at a branch fork. Require a graphical user session for the initial release.

Follow [ADR-015](ADR-015-server-projects-by-layer.md). Keep transport DTOs in AI.Contracts, branch identity in AI.Domain, routing and policy interfaces in AI.Application, storage and process adapters in AI.Infrastructure, authenticated endpoints and composition in AI.Server. Keep native dependencies inside the proposed worker. Keep engine-specific behavior out of MCP schemas.

## Consequences

The remote user sees the Host network perspective. A service without a graphical user session is outside v1. An iframe cannot handle arbitrary external sites. A browser extension changes the execution machine. Bundled Chromium adds a dependency. Use only existing Avalonia WebView engines. If [native qualification](../43-browser-feasibility.md) fails, fix or withhold the affected path without adding a fallback engine. See [design](../44-browser-design.md) and [plan](../45-browser-plan.md).
