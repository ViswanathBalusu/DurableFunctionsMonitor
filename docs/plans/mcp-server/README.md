# DfMon MCP server

Agents get the same view of a Task Hub that the UI has, and, when the operator allows it, the same buttons.
The MCP server is part of the backend: every DfMon deployment (the NuGet package injected into a Function App,
the standalone host, the container images, the backends inside the VS Code extension) serves it next to the API,
and the VS Code extension hands it to GitHub Copilot without any configuration.

## Decisions

| # | Decision | Why |
|---|---|---|
| M1 | The server is an HTTP-triggered DfMon function, one endpoint per Task Hub: `POST /durable-functions-monitor/a/p/i/{connName}-{hubName}/mcp`. | The route carries the hub, so the durable client binding, the Task Hub validation of the middleware and the audit log's hub all work exactly as for the API. One server per hub keeps every tool free of a hub argument. |
| M2 | Streamable HTTP, stateless, MCP revision `2026-07-28` (per-request `_meta`, `server/discover`, `Mcp-Method`/`Mcp-Name` headers). Older clients (`2025-03-26`, `2025-06-18`, `2025-11-25`) are served too: `initialize` is answered and no session is ever minted. | Functions scale out and recycle; a stateless server needs no affinity and no store. Copilot and most clients still speak the 2025 revisions. |
| M3 | Every tool runs the existing function in-process: a request is built for the API route the UI would call, the function's own method is invoked with it, and its response becomes the tool result. | No second implementation of anything. Filters, paging, provider extension points, capability gaps, error texts and the `/about` capabilities stay one code path. |
| M4 | The endpoint itself is a `Read` operation. Each tool call is authorized again, by the same `Auth.ValidateIdentityAndGetUserAsync`, against the tool's own `OperationKind`, and Write/Dangerous calls are written to the audit log with the route the UI would have used. | Read-only mode, read-only app roles, `DFM_DANGEROUS_OPERATIONS_ENABLED` and the audit trail apply to agents exactly as to people. |
| M5 | Write tools are listed only when `DFM_MCP_WRITE_TOOLS_ENABLED=true` (`DfmSettings.McpWriteToolsEnabled`), the caller is not read-only and the capability is there. Dangerous tools also need `DFM_DANGEROUS_OPERATIONS_ENABLED`. `delete-task-hub` is never a tool. `DFM_MCP_ENABLED=false` turns the endpoint off. | Reading is as safe as the API already is; letting an agent terminate or purge is an operator's decision. |
| M6 | The XSRF cookie check is skipped for the MCP endpoint when the call carries `Authorization: Bearer`. A call with a foreign `Origin` is refused (403). | Agents authenticate with a token, not with a browser cookie, so there is nothing to forge; a browser can't attach a bearer token cross-site, and the Origin check is what the MCP transport requires. A cookie-only call still needs the XSRF token. |
| M7 | Tool results carry the API's JSON as `structuredContent` (arrays wrapped as `{ "items": [...] }`) and the same JSON as a text block. Failures are `isError: true` results with the API's status and message. | Spec: structured content plus serialized text for older clients; tool failures are results, protocol failures are JSON-RPC errors. |
| M8 | The VS Code extension contributes an `mcpServerDefinitionProviders` entry and offers one `McpHttpServerDefinition` per attached Task Hub, carrying the nonce header. `durableFunctionsMonitor.mcp.enabled` (default on) and `durableFunctionsMonitor.mcp.writeTools` (default off, passed to the backend as `DFM_MCP_WRITE_TOOLS_ENABLED`). | Copilot sees the hubs the user is already monitoring, with no `mcp.json`. |

## Tools

Read (always, subject to the `/about` capability named):

| Tool | API | Capability |
|---|---|---|
| `get_task_hub_info` | `GET /about` | |
| `list_task_hubs` | `GET ../task-hub-names` | |
| `list_orchestrations` | `GET /orchestrations` (`$filter` built from typed arguments, `$orderby`, `$top` ≤ 500, `$skip`, `hidden-columns`) | |
| `get_orchestration` | `GET /orchestrations('{id}')` | |
| `get_orchestration_history` | `GET /orchestrations('{id}')/history` (`$top` ≤ 1000, `$skip`) | |
| `get_orchestration_children` | `GET /orchestrations('{id}')/children` | `children` |
| `get_orchestration_timeline` | `GET /orchestrations('{id}')/spans` | `spans` |
| `get_orchestration_input_events` | `GET /orchestrations('{id}')/input-events` | |
| `suggest_instance_ids` | `GET /id-suggestions(prefix='{prefix}')` | |
| `list_entities` | `GET /entities` | `entities` |
| `get_stats` | `GET /stats` | `stats` |
| `get_failures` | `GET /failures` | `failures` |
| `get_storage_health` | `GET /storage` | `storageHealth` |
| `get_audit_log` | `GET /audit` | `audit` |

Write (`DFM_MCP_WRITE_TOOLS_ENABLED`): `start_orchestration`, `terminate_orchestration`, `suspend_orchestration`,
`resume_orchestration`, `rewind_orchestration`, `restart_orchestration`, `raise_event`, `set_custom_status`,
`purge_orchestration`, `batch_operation` (`batch`), `purge_history` (`purgeHistory`), `clean_entity_storage`
(`cleanEntityStorage`), `update_input_and_rewind` (`updateInput`).

Dangerous (also `DFM_DANGEROUS_OPERATIONS_ENABLED`): `restart_in_place`, `replay_from_event` (`truncateHistory`).

## Protocol behaviour

- `POST` only; `GET` and `DELETE` answer 405. Notifications answer 202. Batches (JSON arrays) are refused.
- A request with `_meta["io.modelcontextprotocol/protocolVersion"]`, or with the `MCP-Protocol-Version: 2026-07-28`
  header, is a `2026-07-28` request: the version must be supported (else 400, `-32022`, `data.supported`), the
  `MCP-Protocol-Version`, `Mcp-Method` and (for `tools/call`) `Mcp-Name` headers must match the body (else 400,
  `-32020`), `clientCapabilities` must be present (else 400, `-32602`), results carry `resultType`, lists carry
  `ttlMs` and `cacheScope: "private"`. Unknown methods answer 404, `-32601`.
- Anything else is a legacy request: `initialize` negotiates one of the 2025 revisions, JSON-RPC errors travel in
  HTTP 200, `Mcp-Session-Id` is ignored and never issued.
- Methods: `server/discover`, `initialize`, `ping`, `tools/list`, `tools/call`.

## Tasks

| Id | Task | Test |
|---|---|---|
| M-T1 | `McpProtocol` (pure JSON-RPC/transport handling, both eras) | unit: versions, headers, errors, notifications, discover, initialize |
| M-T2 | `McpTools` catalog and in-process dispatch; `Mcp` function; settings; XSRF/Origin rule; audit of inner calls | unit: listing by mode/flags/capabilities, argument mapping to routes, auth refusal, audit record |
| M-T3 | Integration test against the Azurite hub: list, detail, history through `/mcp` | integration |
| M-T4 | VS Code provider, settings, env var, contract test | unit: definitions per hub, nonce header, write flag |
| M-T5 | READMEs (core package, extension) | — |

## Follow-ups (not in this change)

- OAuth protected-resource metadata (RFC 9728) and `WWW-Authenticate` on 401, so remote agents can sign in to an
  Easy Auth deployment by themselves instead of being handed a bearer token.
- MCP resources (an instance as a resource URI) and prompts ("investigate failures in the last hour").
