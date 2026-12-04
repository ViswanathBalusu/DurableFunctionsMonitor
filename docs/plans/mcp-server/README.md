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
| M9 | The protocol is the official MCP C# SDK's (`ModelContextProtocol.AspNetCore`, pinned exactly), not DfMon's own. Its endpoint is mapped (`MapMcp`, stateless) into a route builder and a service container of DfMon's own, and its POST request delegate runs with the `HttpContext` of the Functions invocation, which the worker has with its ASP.NET Core integration: so DfMon's hosts, and the apps the package is injected into, build the host with `ConfigureFunctionsWebApplication`. DfMon gives the SDK who the server is and the tools of the caller, per request (`McpSdkServer`, `IMcpToolHost`). | New protocol revisions, headers and error rules become an SDK update instead of DfMon code to write and keep right. The price is the ASP.NET Core shared framework in every DfMon app, and the extension installing the ASP.NET Core runtime where it is missing. Nothing goes into the app's own container, so an app with an MCP server of its own keeps it. |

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

The SDK owns it (M9). DfMon adds only the endpoint's own gate: `DFM_MCP_ENABLED` (404), the Origin check (403), and
`POST` only, `GET` and `DELETE` answering 405. What DfMon relies on is pinned by `McpSdkServerTests`:

- A client that does not accept `text/event-stream` is refused (406), a notification answers 202, malformed JSON 400.
- `initialize` agrees on a 2025 revision (`2025-03-26`, `2025-06-18`, `2025-11-25`) and no `Mcp-Session-Id` is ever issued.
- `2026-07-28` requests: `server/discover` says who the server is; `MCP-Protocol-Version`, `Mcp-Method` and (for
  `tools/call`) `Mcp-Name` must match the body (else 400, `-32020`); client capabilities are required (else 400);
  an unknown version is refused (400); an unknown method answers 404, `-32601`; `tools/list` carries `ttlMs` and
  `cacheScope: "private"`.
- An unknown tool is `-32602`, a failed tool an `isError: true` result, and the request id is echoed.
- Methods DfMon serves: `server/discover`, `initialize`, `ping`, `tools/list`, `tools/call`.

## Tasks

| Id | Task | Test |
|---|---|---|
| M-T1 | `McpProtocol` (pure JSON-RPC/transport handling, both eras); replaced by the SDK (M9) and `McpSdkServer` | unit: versions, headers, errors, notifications, discover, initialize |
| M-T2 | `McpTools` catalog and in-process dispatch; `Mcp` function; settings; XSRF/Origin rule; audit of inner calls | unit: listing by mode/flags/capabilities, argument mapping to routes, auth refusal, audit record |
| M-T3 | Integration test against the Azurite hub: list, detail, history through `/mcp` | integration |
| M-T4 | VS Code provider, settings, env var, contract test | unit: definitions per hub, nonce header, write flag |
| M-T5 | READMEs (core package, extension) | — |

## Follow-ups (not in this change)

- OAuth protected-resource metadata (RFC 9728) and `WWW-Authenticate` on 401, so remote agents can sign in to an
  Easy Auth deployment by themselves instead of being handed a bearer token.
- MCP resources (an instance as a resource URI) and prompts ("investigate failures in the last hour").
