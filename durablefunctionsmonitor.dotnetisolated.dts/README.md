# DurableFunctionsMonitor.DotNetIsolated.Dts

> **Independent fork.** This project is a fork of [microsoft/DurableFunctionsMonitor](https://github.com/microsoft/DurableFunctionsMonitor), maintained independently. It is not affiliated with, endorsed by or supported by Microsoft. Report problems with it [here](https://github.com/ViswanathBalusu/DurableFunctionsMonitor/issues), not to Microsoft.

An incarnation of DurableFunctionsMonitor that can be "injected" into your [.NET Isolated](https://learn.microsoft.com/en-us/azure/azure-functions/dotnet-isolated-process-guide) Azure Function, that uses the [Durable Task Scheduler](https://learn.microsoft.com/azure/azure-functions/durable/durable-task-scheduler/durable-task-scheduler).

## What you get

The same Svelte UI ships in every DurableFunctionsMonitor package. It asks `/about` once and turns each screen and button on or off from what the backend reports it can do — see Capabilities below. Every JSON payload it shows is pretty-printed and fully expanded, never a truncated preview.

## Capabilities

The Durable Task Scheduler keeps its state in a managed service that is reached over gRPC, not in `XXXInstances`/`XXXHistory` tables, queues or a SQL schema. This package therefore reads everything through the `DurableTaskClient`, and what the client cannot tell is reported as unsupported rather than guessed:

* Listing and filtering instances, instance details, history (scheduled tasks and sub-orchestrations are merged with their completions, as for the other providers; suspend, resume and rewind are shown with their reason), the parent of a sub-orchestration, and every action on an instance (terminate, suspend, resume, rewind, restart, raise event, purge) come through the client.
* Stats and Failures are one bounded, filtered query of instances each (`DFM_STATS_CAP`, 50,000 by default, bounds it; a scan that hit the cap says so). A failure is grouped by orchestrator and by the exception's message, the way the other providers group it. Reading the reason means asking the scheduler for the instances' inputs and outputs, so Failures is the heavier of the two on a big hub.
* Children come from the history, which names every sub-orchestration the orchestrator started, whatever it called them: the list is complete (a child that was purged is not listed). The orchestrator lane of the Timeline (episode markers) comes from the history's orchestrator start and completion events.
* Restart in place (purge a failed instance and start it again, with its own input or an edited one; needs `DFM_DANGEROUS_OPERATIONS_ENABLED`) works. The history's events are numbered by their position, which is what it uses to find the event.
* Update input & rewind and Replay (truncate history) are unsupported, because the service does not let anyone edit a history; the corresponding endpoints answer `400`. Rewind itself (retry a failed instance from where it failed, with the same input) and restart in place cover the need.
* Storage health and the audit trail are unsupported: a scheduler has no queues, leases or tables to inspect, and DfMon keeps its audit log in an Azure Table, which this provider has no storage account for. (`/spans` still answers `200`, with no execution id or history size.)
* Task hubs: a connection goes to one task hub, the one named by `TaskHub=` in the connection string, else by `TASKHUB_NAME`, else `default`. `DFM_HUB_NAME` and host.json's `hubName` take precedence, as for every provider.

## Agents (MCP)

The task hub is also an MCP server for agents, at `.../durable-functions-monitor/a/p/i/--<hubName>/mcp`. Agents only read unless `DFM_MCP_WRITE_TOOLS_ENABLED=true` (and `DFM_DANGEROUS_OPERATIONS_ENABLED=true` for restart in place). There is no `get_storage_health`, `get_audit_log`, `update_input_and_rewind` or `replay_from_event` here, and what an agent changes is not recorded in an audit log. How to connect: [MCP server for agents](https://github.com/ViswanathBalusu/DurableFunctionsMonitor/blob/main/durablefunctionsmonitor.dotnetisolated.core/README.md#mcp-server-for-agents).

## How to use

* Install from NuGet:
   ```
   dotnet add package CkvBalusu.DurableFunctionsMonitor.DotNetIsolated.Dts
   ```
* Initialize by calling **.UseDurableFunctionsMonitorWithDurableTaskScheduler()** extension method during your Function's startup, like this:
   ```
  var host = new HostBuilder()
      .ConfigureFunctionsWebApplication((hostBuilderContext, workerAppBuilder) => {

          workerAppBuilder.UseDurableFunctionsMonitorWithDurableTaskScheduler();

      })
      .Build();
   ```

   DfMon's HTTP functions run on the [ASP.NET Core integration](https://learn.microsoft.com/azure/azure-functions/dotnet-isolated-process-guide#aspnet-core-integration) of the isolated worker: build the host with `ConfigureFunctionsWebApplication`, not `ConfigureFunctionsWorkerDefaults`.

   By default all settings are read from env variables ([the settings and environment variables of this version](https://github.com/ViswanathBalusu/DurableFunctionsMonitor/blob/main/docs/ui.md#settings-and-environment-variables) are supported), but those can be programmatically (re)configured by passing a callback: `UseDurableFunctionsMonitorWithDurableTaskScheduler(settings => settings.Mode = DfmMode.ReadOnly)`.

* Your host.json names the scheduler's connection string setting, as the [Durable Task Scheduler quickstart](https://learn.microsoft.com/azure/durable-task/scheduler/quickstart-durable-task-scheduler) describes:
   ```
   "extensions": {
     "durableTask": {
       "hubName": "%TASKHUB_NAME%",
       "storageProvider": {
         "type": "azureManaged",
         "connectionStringName": "DURABLE_TASK_SCHEDULER_CONNECTION_STRING"
       }
     }
   }
   ```
   This package reads `connectionStringName` from there (and falls back to `DURABLE_TASK_SCHEDULER_CONNECTION_STRING`).

## Environment variables

| Variable | Effect |
|---|---|
| `DFM_NONCE` | set to `i_sure_know_what_i_am_doing` to disable authentication entirely (local development only) |
| `DFM_MODE` | `ReadOnly` hides every write action; anything else (or unset) is normal read/write mode |
| `DFM_HUB_NAME` | the task hub(s) DfMon may show, overriding discovery |
| `DFM_STATS_CAP` | the most instances one Stats or Failures scan reads |
| `DFM_AGGREGATION_CACHE_SECONDS` | how long Stats may serve a previously computed answer for the same query instead of querying the scheduler again (default 30; 0 disables caching) |
| `DFM_DANGEROUS_OPERATIONS_ENABLED` | `true` turns on restart in place |

`DFM_TABLE_SCAN_PARALLELISM` and `DFM_AUDIT_ENABLED` have no effect on this package: the features they tune are unsupported here.
