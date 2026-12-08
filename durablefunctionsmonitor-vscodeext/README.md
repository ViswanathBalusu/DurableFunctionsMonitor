# Durable Functions Monitor as a VsCode Extension

List/monitor/debug your Azure Durable Functions inside VsCode.

> **Independent fork.** This project is a fork of [microsoft/DurableFunctionsMonitor](https://github.com/microsoft/DurableFunctionsMonitor), maintained independently. It is not affiliated with, endorsed by or supported by Microsoft. Report problems with it [here](https://github.com/ViswanathBalusu/DurableFunctionsMonitor/issues), not to Microsoft.

![Overview](https://raw.githubusercontent.com/ViswanathBalusu/DurableFunctionsMonitor/main/readme/screenshots/dfm-overview.png)

## What's new in 8.1.0

* **The Durable Task Scheduler.** Attach with its connection string, or open a project that uses it: see [Durable Task Scheduler](#durable-task-scheduler).

## What's new in 8.0.1

* **A setting for every feature of the backend.** Read-only mode, dangerous operations (Replay and Restart in place), the audit trail, the scan and cache limits and the custom templates folder, next to the MCP ones: see [Feature settings](#feature-settings).
* **Settings apply at once.** The running backends and their MCP servers are restarted and open monitor tabs are loaded again; there is no need to detach and attach the Task Hub.
* **Agents can be allowed to fix things.** Turn on `mcp.writeTools`, and `dangerousOperations` for Replay and Restart in place: see [Agents](#agents).
* **The environment no longer decides** dangerous operations and audit: `DFM_DANGEROUS_OPERATIONS_ENABLED` and `DFM_AUDIT_ENABLED` of the environment VS Code was started in are replaced by the settings.

## Features

* Get a bird's eye view of any Azure Functions project in form of a graph - **Command Palette -> Visualize Functions as a Graph...**. 
* List your Orchestrations and/or Durable Entities, with sorting, infinite scrolling and auto-refresh.
* Monitor the status of a certain Orchestration/Durable Entity. Restart, Purge, Rewind, Terminate, Raise Events.
* Start new orchestration instances - **Durable Functions Monitor activity bar icon -> DURABLE FUNCTIONS -> [right-click on your TaskHub] -> Start New Orchestration Instance...**
* Quickly navigate to an Orchestration/Entity instance by its ID - **Command Palette -> Durable Functions Monitor: Go to instanceId...** or **Durable Functions Monitor activity bar icon -> DURABLE FUNCTIONS -> [right-click on your TaskHub] -> Go to instanceId...**
* Purge Orchestrations/Durable Entities history - **Command Palette -> Durable Functions Monitor: Purge History...**
* Cleanup deleted Durable Entities - **Command Palette -> Durable Functions Monitor: Clean Entity Storage...**
* Observe all Task Hubs in your Azure Subscription and connect to them - **Durable Functions Monitor activity bar icon -> DURABLE FUNCTIONS**
* Delete Task Hubs - **Command Palette -> Delete Task Hub...**
* Ask GitHub Copilot about your Task Hubs - every Task Hub you attach to is an MCP server in Copilot's agent mode (`Durable Functions Monitor: <hub>`), with nothing to configure. See [Agents](#agents).

See the [complete tour of the UI](https://github.com/ViswanathBalusu/DurableFunctionsMonitor/blob/main/docs/ui.md).

## The monitoring UI

<img src="https://raw.githubusercontent.com/ViswanathBalusu/DurableFunctionsMonitor/main/readme/screenshots/dfm-instances.png" width="800px" style="display:block; margin:auto"/>

The webview hosts the same UI the standalone and "injected" backends serve: an Overview of the hub,
Instances as a table, a timeline or a histogram with bulk actions over the selection, a per-instance
workspace (timeline, history, inputs, sequence, function graph, raw), Failures grouped by error
signature, Entities, Storage, the audit trail, eleven themes in light and dark (the modern Iris by default), and a `Ctrl`/`Cmd` `K`
command palette. Screens and buttons follow the capabilities the connected backend reports, so a
Task Hub on MSSQL, Netherite or the Durable Task Scheduler shows what that provider can actually do.

The full tour, the keyboard map, the capability matrix and every setting are in
[docs/ui.md](https://github.com/ViswanathBalusu/DurableFunctionsMonitor/blob/main/docs/ui.md).

## How to run

After installing this extension from the Marketplace or from a VSIX-file, a **Durable Functions Monitor** icon appears in the Activity Bar, with the **DURABLE FUNCTIONS** view behind it. It is there on its own: no other extension is needed for it to show up.

The first time you open a Task Hub, the monitor starts its backend, and for that it needs [Azure Functions Core Tools](https://learn.microsoft.com/azure/azure-functions/functions-run-local) and the .NET runtime. If they are not on your machine, the extension gets them: see [Prerequisites](#prerequisites). Nothing has to be installed by hand before you start.

**DURABLE FUNCTIONS** tab shows Task Hubs automatically discovered from:
* Your Azure Subscription(s), if you're signed in into Azure. To sign in into Azure click **Sign in to Azure...** in the view. If you have the [Azure Resources](https://marketplace.visualstudio.com/items?itemName=ms-azuretools.vscode-azureresourcegroups) extension, its `Azure: Select Subscriptions` filter is respected.
* Your currently opened project, if it is an Azure Functions project (and the workspace is [trusted](https://code.visualstudio.com/docs/editor/workspace-trust): the connection strings of `local.settings.json` are not read from a workspace that is not).
* Local Storage Emulator, if it is running. On Windows, Hyper-V and WSL may reserve the default Azurite ports (10000-10002) for themselves, and then Azurite fails with `EACCES`. Start it on other ports, and tell the extension which: **Durable Functions Monitor: Configure Storage Emulator...** (also in the `...` menu of the view, and under the emulator when it lists nothing) asks for the first port and writes the `durableFunctionsMonitor.storageEmulatorConnectionString` setting for you.

In addition to that you can also connect to arbitrary Storage accounts or Microsoft SQL Server/Azure SQL databases. Either click the plug button in the title bar of the view (**Attach to Task Hub...**) or use `Attach to Task Hub...` command. You will be asked for a Connection String (it can be either Azure Storage or Microsoft SQL Server connection string) and a Task Hub name to connect to. The entered Connection Strings are persisted with [VsCode SecretStorage API](https://code.visualstudio.com/api/references/vscode-api#SecretStorage) (On Windows you should be able to see them in Windows Credential Manager). 

### Durable Task Scheduler

**Attach to Task Hub...** takes a scheduler's connection string too:

```
Endpoint=http://localhost:8080;Authentication=None
Endpoint=https://<scheduler>.<region>.durabletask.io;Authentication=DefaultAzure
```

Name the Task Hub in it (`;TaskHub=<name>`), or you are asked. A project whose host.json uses the `azureManaged` storage provider is picked up like any other. A scheduler cannot be asked for its Task Hubs, so the ones you attach to are remembered under it, and no Storage account or emulator is needed.

For a scheduler in Azure the backend signs in the way the connection string says, not with VsCode's own sign-in: `DefaultAzure` picks up an `az login`, and the account needs the `Durable Task Data Contributor` role (`Durable Task Data Reader` is enough with the `readOnly` setting). Storage health, the audit trail, Update input & rewind, Replay and deleting a Task Hub are not available ([details](https://github.com/ViswanathBalusu/DurableFunctionsMonitor/blob/main/durablefunctionsmonitor.dotnetisolated.dts/README.md#capabilities)).

### Listing Orchestrations/Durable Entities

To connect to a Task Hub just click on it. This shows the main page with all Orchestrations/Durable Entities in that Task Hub:

<img src="https://raw.githubusercontent.com/ViswanathBalusu/DurableFunctionsMonitor/main/readme/screenshots/dfm-instances.png" width="600px" style="display:block; margin:auto"/>

The list of instances is filterable/searchable/sortable/scrollable with infinite scroll. Other ways to visualize search results are:
* **Time Histogram**:

  <img src="https://raw.githubusercontent.com/ViswanathBalusu/DurableFunctionsMonitor/main/readme/screenshots/dfm-instances-histogram.png" width="600px" style="display:block; margin:auto"/>

* **Gantt Chart**:

  <img src="https://raw.githubusercontent.com/ViswanathBalusu/DurableFunctionsMonitor/main/readme/screenshots/dfm-instances-timeline.png" width="600px" style="display:block; margin:auto"/>

* **Interactive (clickable) Functions Graph** ([how to publish a function map](https://github.com/microsoft/DurableFunctionsMonitor/wiki/How-to-generate-and-use-Function-Graphs), in the original project's wiki):

  <img src="https://raw.githubusercontent.com/ViswanathBalusu/DurableFunctionsMonitor/main/readme/screenshots/dfm-functions.png" width="600px" style="display:block; margin:auto"/>

### Monitoring/managing Orchestration/Durable Entity instances

Clicking on an Orchestration/Entity instance show its **Details** page:

  <img src="https://raw.githubusercontent.com/ViswanathBalusu/DurableFunctionsMonitor/main/readme/screenshots/dfm-instance-timeline.png" width="600px" style="display:block; margin:auto"/>

Orchestration's Execution History can be observed in form of:

* **Filterable List**:

  <img src="https://raw.githubusercontent.com/ViswanathBalusu/DurableFunctionsMonitor/main/readme/screenshots/dfm-instance-history.png" width="500px" style="display:block; margin:auto"/>

* **Sequence Diagram**:

  <img src="https://raw.githubusercontent.com/ViswanathBalusu/DurableFunctionsMonitor/main/readme/screenshots/dfm-instance-sequence.png" width="500px" style="display:block; margin:auto"/>

* **Interactive (clickable) Functions Graph**, with the path this instance took:

  <img src="https://raw.githubusercontent.com/ViswanathBalusu/DurableFunctionsMonitor/main/readme/screenshots/dfm-instance-graph.png" width="500px" style="display:block; margin:auto"/>

To **Suspend/Resume/Restart/Rewind/Terminate/Raise Event/Set Custom Status/Purge** an instance use the relevant buttons in the header of the instance.

It is also possible to create/configure custom details tabs using [Liquid templates](https://shopify.github.io/liquid/). [Learn here how to do that](https://github.com/microsoft/DurableFunctionsMonitor/wiki/How-to-create-custom-Orchestration%5CEntity-status-tabs-with-Liquid-Templates) (a page of the original project's wiki, which still applies).

### Other tools

To **Purge Orchestration History/Clean Entity Storage/Delete a Task Hub** right-click on a Task Hub in the **DURABLE FUNCTIONS** view, and follow the flow.


### Setup

The last node of the tree, **Setup**, checks what the backend needs from your machine and says what it found, one row each:

* **Azure Functions Core Tools**: which one would run the backend (the one your settings point to, the one the extension downloaded, or one that is installed), or that there is none. A click on the row downloads them.
* **.NET runtime**: whether the runtimes the backend was built for are installed: .NET, and ASP.NET Core, which the backend runs on. A click opens their download page.
* **Storage emulator**: the ports the extension looks for the emulator on, and whether something is listening there. A click opens **Configure Storage Emulator...**, which asks for the port of the blob service (the queue and the table are expected on the two after it, which is how Azurite numbers them) and tells you how to start Azurite there, if it is not running.

The toolbar of the view has a gear for the settings of this extension. Its `...` menu has **Configure Storage Emulator...**, **Download Azure Functions Core Tools** and **Show Log**.

## Agents

Every Task Hub the extension is attached to is also an MCP server that VS Code hands to GitHub Copilot (and to any other agent in VS Code), the way the extensions of other databases do: no `mcp.json`, no token. It appears as **Durable Functions Monitor: <hub>** in the agent's tools once the Task Hub is attached, and goes away when it is detached. Ask Copilot "which orchestrations failed in the last hour, and why?" and it lists them, reads their histories and timelines, and groups the failures, through the same backend the monitor's page uses.

By default the agents can only read. What more they may do is up to the [feature settings](#feature-settings):

| You want an agent to | Turn on |
|---|---|
| start, terminate, suspend, resume, rewind, restart, raise events, purge, **update input and rewind** | `mcp.writeTools` |
| also **replay** and **restart in place** | `mcp.writeTools` and `dangerousOperations` |

Which tools there are also depends on the storage provider (Update input & rewind needs Azure Storage). The tools are listed in the [backend's README](https://github.com/ViswanathBalusu/DurableFunctionsMonitor/blob/main/durablefunctionsmonitor.dotnetisolated.core/README.md#mcp-server-for-agents). This needs VS Code 1.101 or later; in an editor without the API the monitor works as before, without the MCP servers.

## Feature settings

These turn features of the backend on and off, for the monitor's page and for the agents alike. All are under `durableFunctionsMonitor.` in the settings (the gear on the view's toolbar). When one changes, the running backends are restarted, their MCP servers with them, and open monitor tabs are loaded again.

| Setting | Default | What it does |
|---|---|---|
| `readOnly` | `false` | refuses every operation that changes a Task Hub |
| `dangerousOperations` | `false` | allows Replay and Restart in place, which rewrite storage and cannot be undone |
| `audit` | `false` | records every change in an audit table, shown on the Activity screen |
| `mcp.enabled` | `true` | offers the attached Task Hubs to agents as MCP servers |
| `mcp.writeTools` | `false` | gives the agents the tools that change a Task Hub |
| `aggregationCacheSeconds` | `30` | how long Overview, Failures and Storage may reuse an answer (`0`: never) |
| `statsScanCap` | `50000` | the most instances one Overview or Failures scan reads |
| `tableScanParallelism` | `4` | how many parts of a table a full scan reads at once (1 to 16) |
| `customTemplatesFolder` | empty | a folder with custom tab templates and Function Maps, instead of the Storage account |

`readOnly`, `dangerousOperations`, `audit`, `mcp.writeTools` and `customTemplatesFolder` are machine settings, so a workspace cannot change them. The settings take the place of the `DFM_*` environment variables of the same meaning, whatever the environment VS Code was started in says; only a `DFM_MODE=ReadOnly` or a `DFM_CUSTOM_TEMPLATES_FOLDER` there still applies while the setting is off or empty.

## Prerequisites

The backend the monitor starts for you is an Azure Functions app, built for .NET 10. It needs two things, and the extension takes care of both:

* **Azure Functions Core Tools** (`func`), version 4.1.2 or newer. The extension looks, in this order, at:
  1. the executable the `durableFunctionsMonitor.customPathToAzureFunctionsHost` setting points to;
  2. the copy it downloaded earlier;
  3. an Azure Functions Core Tools that is installed on your machine (`PATH`, the Windows installer, Homebrew, npm);
  4. and if there is none, it **downloads** the release it was tested with from [github.com/Azure/azure-functions-core-tools](https://github.com/Azure/azure-functions-core-tools/releases), the first time you open a Task Hub. A progress notification shows it. The download is checked against a SHA-256 checksum that is part of the extension, so a file that is not the one that was tested is not run. It is about 70 MB on Windows, and 240 to 620 MB on Linux and macOS, where there is no smaller package. It is kept in the extension's global storage, so it is downloaded once. The command **Durable Functions Monitor: Download Azure Functions Core Tools** does it on demand.

  The `durableFunctionsMonitor.coreTools.download` setting says what happens when there is none: `always` (the default), `prompt` (ask first) or `never`.

* The **ASP.NET Core 10 runtime** (it brings the .NET 10 runtime along). If it is missing, the monitor says so, and offers to install it with the [.NET Install Tool](https://marketplace.visualstudio.com/items?itemName=ms-dotnettools.vscode-dotnet-runtime) extension, which keeps it apart from the .NET of your machine.

Signing in to Azure, to list the Task Hubs of your subscriptions, uses the Microsoft sign-in that is built into VsCode. No other extension is needed.

## Troubleshooting

Run **Durable Functions Monitor: Show Log**: everything the extension does, and every line its backend writes, is there.

* *"The backend could not listen on its port"*: something uses the port, or Windows has reserved it. The monitor picks a free port from `durableFunctionsMonitor.backendBaseUrl` (by default 37072 to 38000, `http://localhost:{portNr}`) by trying to listen on it, and tries another one if that fails. If all of them are taken, give it another range: `http://localhost:[8080-9080]`.
* *"No response within 60 seconds"*: the backend did not come up. The last lines it wrote are in the message. A firewall that blocks `localhost`, or a slow disk, can be the reason: `durableFunctionsMonitor.backendTimeoutInSeconds` gives it more time.
* *"Windows cannot start a program from a path of ... characters"*: the path to `func.exe` is longer than the 259 characters Windows allows for starting a program. Put Azure Functions Core Tools in a shorter folder, and set `durableFunctionsMonitor.customPathToAzureFunctionsHost` to it.
* *The Task Hub of the local Storage Emulator is not listed*: see the note about Azurite ports above.

The settings that decide what is executed (`customPathToAzureFunctionsHost`, `customPathToBackendBinaries`, `backendBaseUrl`, `coreTools.download`) can only be set in your user settings, not in a workspace, so that a project you open cannot make the extension run a program of its own.

## How to compile and run this project locally

This project is a typical [VsCode extension](https://code.visualstudio.com/api/get-started/your-first-extension): TypeScript, bundled into a single file by [esbuild](https://esbuild.github.io/), tested with [Vitest](https://vitest.dev/) and with a real VsCode. Everything below is run in the **durablefunctionsmonitor-vscodeext** folder.

1. `npm install`
2. The backends the extension starts are shipped as *published binaries*, so they have to be published once, and again whenever the backend changes. **F5 runs what is in these folders, so a stale copy is what you will be debugging.** From the repo root:
   * `dotnet publish durablefunctionsmonitor.dotnetisolated -c Release -f net10.0 --output durablefunctionsmonitor-vscodeext/backend`
   * `dotnet publish custom-backends/dotnetIsolated-mssql -c Release -f net10.0 --output durablefunctionsmonitor-vscodeext/custom-backends/dotnetIsolated-mssql`
   * `dotnet publish custom-backends/dotnetIsolated-netherite -c Release -f net10.0 --output durablefunctionsmonitor-vscodeext/custom-backends/dotnetIsolated-netherite`
   * `dotnet publish custom-backends/dotnetIsolated-dts -c Release -f net10.0 --output durablefunctionsmonitor-vscodeext/custom-backends/dotnetIsolated-dts`

   The UI the backends serve is in their **DfmStatics** folder, which `npm run build-and-copy` in **durablefunctionsmonitor.svelte** refreshes.
3. Press F5. This starts a sandbox VsCode instance with the extension running in it from sources, and rebuilds it whenever you save.

| | |
|---|---|
| `npm run compile` | type check, then bundle |
| `npm run lint` | ESLint |
| `npm test` | the unit tests, which need no VsCode |
| `npm run test:integration` | tests inside a real VsCode (`npm run build` first; set `DFM_VSCODE_PATH` to the `Code` executable to use the one you have instead of downloading one) |
| `npm run package` | the VSIX |
| `npm run update-core-tools [version]` | pins another release of Azure Functions Core Tools: the file names, sizes and checksums go to `src/coreTools/manifest.json` |

The unit tests include a *contract test*, which reads the C# source of the backend and fails when the routes, the header or the environment variables it uses are not those the extension uses. When the backend changes its routes, that is the test that says so, and the constants to change are in `src/constants.ts`.

