# DurableFunctionsMonitor.DotNetIsolated.Core

> **Independent fork.** This project is a fork of [microsoft/DurableFunctionsMonitor](https://github.com/microsoft/DurableFunctionsMonitor), maintained independently. It is not affiliated with, endorsed by or supported by Microsoft. Report problems with it [here](https://github.com/ViswanathBalusu/DurableFunctionsMonitor/issues), not to Microsoft.

An incarnation of DurableFunctionsMonitor that can be "injected" into your [.NET 10 or .NET 11 Isolated](https://learn.microsoft.com/en-us/azure/azure-functions/dotnet-isolated-process-guide) Azure Function.

## What you get

The same Svelte UI ships in every DurableFunctionsMonitor package. Once wired into your Function App, it gives you:

* **Overview** — status tiles, a throughput histogram whose brush sets the time range, "needs attention" (failures in range, instances running or pending longer than your thresholds, a queue backing up, anything suspended), the top orchestrators with p50/p95 duration and failure rate, a storage backlog panel and recent activity.
* **Instances** — table, timeline and histogram views over the same OData-backed filters, saved views, and bulk actions (terminate, suspend, resume, rewind, raise event, purge) over the selection, 200 instances per call.
* **Instance workspace** — Timeline (a swimlane of activities, sub-orchestrations, timers and events), History, Inputs, a Sequence diagram, the function Graph, Raw JSON, a Summary of where the time went, and any custom Liquid tabs the hub publishes.
* **Failures** — failed instances grouped by orchestrator and by a normalised error signature (numbers, GUIDs, quoted values and hashes collapsed to `*`).
* **Entities** — the durable entities of the hub, filterable by name and key prefix.
* **Storage** — the tables, queues and control-queue partitions behind the task hub.
* **Activity** — an audit trail of every write and dangerous operation made through the UI.
* **Settings** — seven visual themes, light/dark/system mode, density, whether times are shown as UTC or local, and the "needs attention" thresholds.

The UI asks `/about` once and turns each screen and button on or off from what the backend reports it can do — see Capabilities below. Every JSON payload it shows is pretty-printed and fully expanded, never a truncated preview.

## Capabilities

This package is the reference implementation, backing a plain Azure Storage Task Hub: every capability `/about` can report is implemented.

* Stats, Failures, Children, Storage health, Update input & rewind, Replay (truncate history), and the orchestrator lane of the Timeline (episode markers) are all supported.
* The audit trail is supported once you set `DFM_AUDIT_ENABLED=true`.
* Spans, bulk instance operations, Entities, purge history and conditional GET (ETag, on instance details and history) are always on, independent of the storage provider.
* Purging entities (the entity branch of `/purge-history`), cleaning entity storage and deleting a task hub are not implemented by this backend yet, on any provider; those calls answer `400`.

## How to use

* Install from NuGet:
   ```
   dotnet add package CkvBalusu.DurableFunctionsMonitor.DotNetIsolated
   ```
* Initialize by calling **.UseDurableFunctionMonitor()** extension method during your Function's startup, like this:
   ```
  var host = new HostBuilder()
      .ConfigureFunctionsWebApplication((hostBuilderContext, workerAppBuilder) => {

          workerAppBuilder.UseDurableFunctionsMonitor();

      })
      .Build();
   ```

   DfMon's HTTP functions run on the [ASP.NET Core integration](https://learn.microsoft.com/azure/azure-functions/dotnet-isolated-process-guide#aspnet-core-integration) of the isolated worker, which this package brings along (`Microsoft.Azure.Functions.Worker.Extensions.Http.AspNetCore`): build the host with `ConfigureFunctionsWebApplication`, not `ConfigureFunctionsWorkerDefaults`. Your own HTTP functions keep working as they are, `HttpRequestData` and `HttpResponseData` included. The app then runs on the ASP.NET Core shared framework (`Microsoft.AspNetCore.App`), which the Azure Functions .NET isolated container images include. With `ConfigureFunctionsWorkerDefaults` the Functions SDK's analyzer may stop the build (`AZFW0014`); a host that runs that way serves the UI and the API, and its MCP endpoint answers `500` with what to change.


   By default all settings are read from env variables ([the settings and environment variables of this version](https://github.com/ViswanathBalusu/DurableFunctionsMonitor/blob/main/docs/ui.md#settings-and-environment-variables) are supported), but those can be programmatically (re)configured like this:
   ```
   var host = new HostBuilder()
       .ConfigureFunctionsWebApplication((hostBuilderContext, workerAppBuilder) => {
   
           workerAppBuilder.UseDurableFunctionsMonitor((settings, extensionPoints) => 
           {
               // Override DfMon's settings here, e.g.
               settings.Mode = DfmMode.ReadOnly;
               // ....
           });
   
       })
       .Build();
   ```
   
   By default DfMon's endpoint will appear at `http://localhost:7071/my-api-route-prefix/durable-functions-monitor`. To override that behavior (e.g. to have it served from the root) add a custom statics-serving function like this:
   ```
   namespace DurableFunctionsMonitor.DotNetIsolated
   {
       public class MyCustomDfMonEndpoint: ServeStatics
       {
           public MyCustomDfMonEndpoint(DfmSettings dfmSettings, DfmExtensionPoints extensionPoints, ILoggerFactory loggerFactory) : 
               base(dfmSettings, extensionPoints, loggerFactory)
           {
           }
   
           [Function(nameof(MyCustomDfMonEndpoint))]
           public Task<HttpResponseData> ServeDfMonStatics(
               [HttpTrigger(AuthorizationLevel.Anonymous, "get", Route = "/{p1?}/{p2?}/{p3?}")] HttpRequestData req,
               string p1,
               string p2,
               string p3
           )
           {
               return this.DfmServeStaticsFunction(req, p1, p2, p3);
           }
       }
   }
   ```

## Environment variables

| Variable | Effect |
|---|---|
| `DFM_NONCE` | set to `i_sure_know_what_i_am_doing` to disable authentication entirely (local development only) |
| `DFM_MODE` | `ReadOnly` hides every write action; anything else (or unset) is normal read/write mode |
| `DFM_DANGEROUS_OPERATIONS_ENABLED` | `true` allows Replay and Restart in place, which rewrite Task Hub storage and re-execute work that already ran |
| `DFM_MCP_ENABLED` | `false` turns the MCP server off (it answers `404`); on otherwise. See [MCP server for agents](#mcp-server-for-agents) |
| `DFM_MCP_WRITE_TOOLS_ENABLED` | `true` also gives agents the tools that change a Task Hub (start, terminate, purge, ...). Off by default: agents can only read |
| `DFM_AUDIT_ENABLED` | `true` records every write and dangerous call into the `{hub}DfmAudit` table, which the Activity screen and the `/audit` endpoint read |
| `DFM_CLIENT_CONFIG` | a JSON object with the UI's defaults, injected into `index.html` - for example `{"dfmTheme":"glass","theme":"dark","showTimeAs":"Local"}`. `dfmTheme` is one of `iris` (the default), `jade`, `ember`, `mono`, `poster`, `riso`, `memphis`, `blueprint`, `hazard`, `glass`, `neu`; the other keys are listed in [docs/ui.md](../docs/ui.md) |
| `DFM_STATS_CAP` | how many instance rows `/stats` and `/failures` scan before answering `partial: true` instead of scanning further (default 50000) |
| `DFM_AGGREGATION_CACHE_SECONDS` | how long `/stats`, `/failures` and `/storage` may serve a previously computed answer for the same query instead of scanning storage again (default 30; 0 disables caching) |
| `DFM_TABLE_SCAN_PARALLELISM` | how many PartitionKey ranges of the Instances or History table are read at once when the list of the Instances screen, `/stats`, `/failures` or the row counts of `/storage` have to scan a table that does not fit into one request (default 4, at most 16; 1 scans one request after another). A large Task Hub is scanned that much faster, with that many requests to the storage account at a time. Same as `settings.TableScanParallelism` |
| `DFM_CUSTOM_TEMPLATES_FOLDER` | load custom tab templates, Function Maps and the custom meta tag from this folder instead of Azure Storage. A folder name (`dfm-templates`) is resolved next to your app; an absolute path is used as is. Same as `settings.CustomTemplatesFolderName` |

This package implements every capability, so all of them apply.

Two flags in the host's own `AzureWebJobsFeatureFlags` list switch a storage shortcut off, should one ever get in the way (Azure Storage only):

| Flag | Effect |
|---|---|
| `DfMonDisableInstancesTableScan` | the Instances screen lists its instances through the Durable Task client again, instead of reading the `{hub}Instances` table itself (as PartitionKey ranges side by side, and without the inputs and outputs it does not show). The list is the same either way; through the client it is slower on a large Task Hub. Other storage providers always list through the client, or through their own `extensionPoints.ListInstancesRoutine` |
| `DfMonDisableNewParentIdResolutionAlgorithm` | the parent of an instance whose own row and history do not name one is not searched for in the `{hub}History` table |

## MCP server for agents

Every Task Hub DfMon serves is also an [MCP](https://modelcontextprotocol.io) server, so that an agent (GitHub Copilot, Claude, any MCP client) can look at it the way the UI does:

```
POST https://<your-app>/durable-functions-monitor/a/p/i/--<hubName>/mcp
```

(`<connName>-<hubName>` instead of `--<hubName>` for a named connection, as everywhere in the API.) It is served by the official [MCP C# SDK](https://github.com/modelcontextprotocol/csharp-sdk) (`ModelContextProtocol.AspNetCore`), as stateless Streamable HTTP: it speaks the `2026-07-28` revision of the protocol (`server/discover`, the per-request `_meta`, the `Mcp-Method` and `Mcp-Name` headers) and answers `initialize` from clients of the 2025 revisions, without ever handing out a session.

The tools are the API's routes, run in-process: what a tool answers is what the UI would have been answered, with the same filters, the same provider extension points and the same errors (a failed call is a tool result with `isError: true` and the API's status and message).

* Always: `get_task_hub_info`, `list_task_hubs`, `list_orchestrations`, `get_orchestration`, `get_orchestration_history`, `get_orchestration_children`, `get_orchestration_timeline`, `get_orchestration_input_events`, `suggest_instance_ids`, `list_entities`, `get_stats`, `get_failures`, `get_storage_health`, `get_audit_log` - each one only when `/about` says the storage provider can do it.
* With `DFM_MCP_WRITE_TOOLS_ENABLED=true` (`settings.McpWriteToolsEnabled`), and not in read-only mode: `start_orchestration`, `terminate_orchestration`, `suspend_orchestration`, `resume_orchestration`, `rewind_orchestration`, `restart_orchestration`, `purge_orchestration`, `raise_event`, `set_custom_status`, `batch_operation`, `purge_history`, `update_input_and_rewind` (where the provider can edit a history: Azure Storage).
* With `DFM_DANGEROUS_OPERATIONS_ENABLED=true` as well: `restart_in_place`, and `replay_from_event` (Azure Storage).

Which tools a provider serves follows the [capability matrix](https://github.com/ViswanathBalusu/DurableFunctionsMonitor/blob/main/docs/ui.md#what-the-backend-decides). On the [Durable Task Scheduler](https://github.com/ViswanathBalusu/DurableFunctionsMonitor/blob/main/durablefunctionsmonitor.dotnetisolated.dts/README.md), for one, there is no `get_storage_health`, `get_audit_log`, `update_input_and_rewind` or `replay_from_event`, and writes are not audited.

Deleting a Task Hub is never a tool. A caller gets in the way a person does: a read-only role reads, every write is authorized again for what it is and goes into the audit log (`DFM_AUDIT_ENABLED`) under the route the UI would have used. An agent sends a Microsoft Entra ID access token as `Authorization: Bearer <token>`, issued by `WEBSITE_AUTH_OPENID_ISSUER` for the `WEBSITE_AUTH_CLIENT_ID` audience (the app registration of your Easy Auth); a call with a bearer token needs no XSRF token, and a call from a browser page of another origin is refused (`403`). For example, in VS Code's `.vscode/mcp.json`:

```json
{
  "inputs": [ { "id": "dfmToken", "type": "promptString", "description": "Access token for DfMon", "password": true } ],
  "servers": {
    "dfmon-orders": {
      "type": "http",
      "url": "https://my-app.azurewebsites.net/durable-functions-monitor/a/p/i/--OrdersHub/mcp",
      "headers": { "Authorization": "Bearer ${input:dfmToken}" }
    }
  }
}
```

The VS Code extension needs none of this: it gives VS Code an MCP server for every Task Hub it is attached to by itself. What those agents may do is set by the extension's [feature settings](https://github.com/ViswanathBalusu/DurableFunctionsMonitor/blob/main/durablefunctionsmonitor-vscodeext/README.md#feature-settings), not by environment variables.

## Editing an instance's inputs

Besides what the UI offers, the backend can edit the inputs an orchestration instance received and re-run it from there. These endpoints live under `/a/p/i/{connName}-{hubName}/orchestrations('{instanceId}')/`, and take and return JSON. The UI's **Inputs** tab and the MCP tools use them.

* `GET input-events` lists the instance's input-bearing events (`ExecutionStarted` and every `EventRaised`) with their payloads, and says for each one which of the operations below applies, and why not otherwise. Send the returned `sequenceNumber` back to address an event.
* `POST input-events/update-input-and-rewind` with `{ "sequenceNumber": 27, "input": { ... }, "reason": "optional" }` replaces the input of the last input-bearing event of a **failed** instance and rewinds it. Only the failed steps run again, now seeing the edited input.
* `POST input-events/replay` with `{ "sequenceNumber": 27, "input": { ... }, "terminateIfRunning": false }` deletes the history from the last `EventRaised` event onward, reopens the instance and raises that event again with the same or an edited payload (`input` is optional), so that everything after the event runs again, activities and sub-orchestrations included. The instance must be in a terminal state, or `terminateIfRunning` must be set. It answers `409` when an activity or sub-orchestration scheduled before the event has no completion recorded before it (say, the event arrived while a `Task.WhenAll` activity was still running): after a replay the orchestrator would wait for that completion forever.
* `POST input-events/restart-in-place` with `{ "input": { ... } }` purges a **failed** instance that has not received any external events and starts it again under the same instance ID, with the same or an edited input (`input` is optional).

`replay` and `restart-in-place` rewrite Task Hub storage and re-execute work that already ran, so they are off by default and answer `403` until you enable them with `DFM_DANGEROUS_OPERATIONS_ENABLED=true` or `settings.DangerousOperationsEnabled = true`. They are never available in read-only mode or to read-only roles. When enabled, `/about` lists the `DurableFunctionsMonitor.DangerousOperations` permission.

Editing history is implemented for the default Azure Storage provider. Other providers get `400` from `update-input-and-rewind` and `replay` unless they supply `extensionPoints.GetHistoryEventInputRoutine`, `UpdateHistoryEventInputRoutine` and `TruncateHistoryRoutine`; `restart-in-place` works with any provider. Edited payloads must fit inline (60 KB). The design, the storage-engine behaviour it relies on and the risks (for one, a replayed instance can still receive late messages from its previous run) are written up in [docs/plans/input-events-restart-rewind-replay.md](https://github.com/ViswanathBalusu/DurableFunctionsMonitor/blob/main/docs/plans/input-events-restart-rewind-replay.md).

## Limitations

* Multiple Storage connection strings are not supported, only the default one (`AzureWebJobsStorage`).
* For non-default durability providers you'll need to provide custom routines for retrieving instance history etc. This should be done via **extensionPoints** parameter of **.UseDurableFunctionsMonitor()** configuration method. Code for MSSQL storage provider can be directly copied [from here](https://github.com/ViswanathBalusu/DurableFunctionsMonitor/blob/main/durablefunctionsmonitor.dotnetisolated.mssql/ExtensionMethods.cs), and for Netherite [from here](https://github.com/ViswanathBalusu/DurableFunctionsMonitor/blob/main/durablefunctionsmonitor.dotnetisolated.netherite/ExtensionMethods.cs). There are ready packages for MSSQL, Netherite and the Durable Task Scheduler: see [Storage providers](https://github.com/ViswanathBalusu/DurableFunctionsMonitor/blob/main/README.md#storage-providers).

