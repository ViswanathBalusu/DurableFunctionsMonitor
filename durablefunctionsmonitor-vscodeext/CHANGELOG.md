# Change Log

Version 6.9.0 and later are this fork's. The versions before it were released by the original project,
[microsoft/DurableFunctionsMonitor](https://github.com/microsoft/DurableFunctionsMonitor), and the issue numbers in them refer to its tracker.

# Version 8.1.4

- **Dependencies are brought up to date**, in the backends, the UI and the extension, and they are now built with Node 26.

# Version 8.1.3

- **Built and tested with Node 24.** A change to how the extension and the images are built; nothing you use behaves differently from 8.1.2.

# Version 8.1.2

- **Dependencies are brought up to date** again, in the backends, the UI and the extension, among them the MCP C# SDK (2.5.0) and the Durable Task extension of the Functions worker (1.24.0).

# Version 8.1.1

- **Dependencies are brought up to date**, in the backends, the UI and the extension. The backends and packages now ask for a `Microsoft.Bcl.Cryptography` without the known denial of service (GHSA-jhxf-6qff-p2jg). The Azure Functions Core Tools the extension downloads, when none is installed, are now 4.17.0.

# Version 8.1.0

- **The extension attaches to the Durable Task Scheduler.** Give **Attach to Task Hub...** the scheduler's connection string (`Endpoint=...;Authentication=...`), or open a project whose host.json uses the `azureManaged` provider. The Task Hubs you attach to are remembered under the scheduler, since a scheduler cannot be asked for them, and each is an MCP server for agents like any other. No Storage account is needed. What the scheduler cannot do (Storage health, the audit trail, Update input & rewind, Replay, deleting a Task Hub) is hidden, disabled or refused.

# Version 8.0.1

- **The Durable Task Scheduler is supported.** The new `CkvBalusu.DurableFunctionsMonitor.DotNetIsolated.Dts` package injects DfMon into an app that uses the scheduler, and there is a container image for it. Instances, history, every action on an instance, Stats, Failures, Children and Restart in place work. Storage health, the audit trail, Update input & rewind and Replay do not exist there, so the UI hides or disables them. This is for apps and containers: the extension itself does not attach to a scheduler.

- **Every feature of the backend has a setting.** New: `readOnly`, `dangerousOperations` (Replay and Restart in place), `audit`, `aggregationCacheSeconds`, `statsScanCap`, `tableScanParallelism` and `customTemplatesFolder`, next to the `mcp.*` ones. `DFM_DANGEROUS_OPERATIONS_ENABLED` and `DFM_AUDIT_ENABLED` of the environment VS Code was started in are no longer passed through: use the settings.

- **A changed setting applies at once.** The running backends are restarted, with their MCP servers, and open monitor tabs are loaded again. There is no need to detach and attach the Task Hub.

# Version 8.0.0

- **The MCP server is the official MCP C# SDK.** The protocol of the `/mcp` endpoint (its revisions, headers, errors and statuses) is now served by `ModelContextProtocol.AspNetCore` instead of code of DfMon's own, so new revisions of the protocol come with SDK updates. The tools are the same.

- **Breaking: DfMon runs on the ASP.NET Core integration of the Functions worker.** The SDK serves ASP.NET Core requests, so an app that injects the `CkvBalusu.DurableFunctionsMonitor.DotNetIsolated*` packages builds its host with `ConfigureFunctionsWebApplication` instead of `ConfigureFunctionsWorkerDefaults` (the `UseDurableFunctionsMonitor*(IHostBuilder)` shortcuts do that themselves), and runs on the ASP.NET Core shared framework. HTTP functions with `HttpRequestData` keep working. The VS Code extension checks for the ASP.NET Core runtime too, and has the .NET Install Tool install it where it is missing.

# Version 7.1.0

- **Every Task Hub is an MCP server for agents.** `POST .../a/p/i/<connName>-<hubName>/mcp` speaks stateless Streamable HTTP (the `2026-07-28` revision of the protocol, and `initialize` for clients of the 2025 revisions), so GitHub Copilot, Claude or any MCP client can list, look into and diagnose orchestrations the way the UI does. Its tools are the API's routes, run in-process, with the same filters, providers, roles and audit log. Agents only read by default: `DFM_MCP_WRITE_TOOLS_ENABLED=true` adds the tools that change a Task Hub, `DFM_DANGEROUS_OPERATIONS_ENABLED=true` adds Replay and Restart in place, deleting a Task Hub is never a tool, and `DFM_MCP_ENABLED=false` turns the server off.

- **VS Code offers the attached Task Hubs to Copilot.** Every Task Hub the extension is attached to shows up as an MCP server in VS Code, with no configuration. `durableFunctionsMonitor.mcp.enabled` turns that off, and `durableFunctionsMonitor.mcp.writeTools` lets agents change a Task Hub. The extension now needs VS Code 1.101 or newer.

- **Said plainly: this is an independent fork.** The READMEs, `SECURITY.md`, `SUPPORT.md` and the code of conduct now say that this project is a fork of microsoft/DurableFunctionsMonitor, maintained independently and not affiliated with, endorsed or supported by Microsoft, and send reports here. The deploy buttons and ARM templates use this repository and the `CkvBalusu.*` packages, and the file headers credit the code written for the fork to its author, while keeping Microsoft's notice on the code that comes from the original project.

# Version 7.0.0

- **The NuGet packages target .NET 11 as well as .NET 10.** Each package now has a `lib/net10.0` and a `lib/net11.0` assembly, with the dependencies of each, so a Function App on .NET 11 gets DfMon compiled for it. The backends inside the extension, the container images and the package root stay on .NET 10, which is the long-term support release; all of the backend tests run on both.

- **Custom tabs are rendered by Fluid 3.** Liquid templates read an instance's input, output, custom status and history as before. Fluid 3 prints a date the way Liquid does in Ruby (`2026-03-04 18:00:00 UTC` where Fluid 2 printed `2026-03-04 18:00:00Z`), which shows in a custom tab that prints a date without a `date` filter.

- **Dependencies updated.** Microsoft.Data.SqlClient 8, which no longer needs the explicit `System.Security.Cryptography.Pkcs` reference the MSSQL package carried for a vulnerability, the Durable Task SQL provider 1.9.0, the Azure Storage clients, `Azure.Functions.Sdk` 1.1.0, and the npm packages of the UI and of the extension (`npm audit` reports nothing in either). The `custom-backends/dotnetIsolated` sample now builds against this repository's own package instead of the upstream 6.8.1, which brought the deprecated `WindowsAzure.Storage` with it.

# Version 6.18.0

- **Opening an instance no longer scans the history table.** To tell whether an instance is a sub-orchestration, the backend read the `ParentInstanceId` column of its row, and took an empty one for "not known". The Durable Task Framework writes an empty one for every instance that is not a sub-orchestration, so each look at a top-level orchestration went on to scan the whole `History` table for the event that created it, found none, and gave up after 15 seconds. On a large Task Hub that was 15 seconds, and a table scan, for every instance opened. An empty column is now the answer it is: one read of one row. Rows written before the framework had the column are answered from the first event of the instance's own history, and the tables are scanned only when neither says anything - with a time limit, for one row, and for nothing but its keys.

- **A long history is read a page at a time.** The History tab asks for 200 events at a time, and for each such page the backend read every row and every column of the instance's history, plus every task completion in it once more. It now asks the table only for the rows that are shown as events (the markers of every episode, more than a third of any history, stay where they are), only for the columns an event is made of, and for the completions of the tasks on the page rather than of the whole instance. The events themselves are the same, row for row.

- **The Instances screen reads a large hub faster.** The list is sorted by a column of your choosing, and Table Storage sorts by nothing but its keys, so every page of the screen is every instance of the time range, read and then sorted. That went through the Durable Task client: one query from the first row of the table to the last, a thousand rows a request, each request waiting for the one before it, and each row handed from the storage account to the Functions host and from the host to the backend. The backend now reads the `Instances` table itself, with the filter the Durable Task Framework uses, as PartitionKey ranges side by side, and without the inputs and outputs the list does not show - on a hub of 20,000 instances in the storage emulator the default list took about half the time, and the ranges should count for more on a real storage account, where a request has farther to go. The list is the same, row for row. A sorted list is still read whole for every page, so a narrower time range is still what makes a large hub quick. A request that does not sort (the Histogram view walks the list that way, a thousand instances at a time) reads only as far as it asks, one request to the table after another, and is spared the trip through the host as well. A list that shows inputs and outputs, or is filtered on an input, goes through the client as before (a large one lives in a blob, which only the client fetches), as does every storage provider other than Azure Storage; `DfMonDisableInstancesTableScan` in `AzureWebJobsFeatureFlags` brings the old way back for everything.

- **Find instance asks for one page of suggestions.** The field shows six instance ids that start with what was typed, and asks again on every pause in the typing. The backend answered with every id that starts with it - on a large hub two characters of a GUID are one instance in 256 - read fifty to a request, each request waiting for the one before it. It now reads the first fifty and stops; the six on screen are the same six.

- **Statistics, failures and row counts read a large hub as several ranges at once.** `/stats`, `/failures` and the row counts of `/storage` have to look at every row of a table: Table Storage has no index for "created in this range" or "failed". A table that does not fit into one request is now cut into PartitionKey ranges that are read side by side - 4 at a time by default, `DFM_TABLE_SCAN_PARALLELISM` (1 to 16) changes it, and `1` is the old way. The cap (`DFM_STATS_CAP`) holds as before, a capped result is the same rows every time, and a hub small enough for one request still costs one request.

- **Less is read of an instance's row.** Its input, output and custom status can be tens of kilobytes each; the lookups that only need the execution id of the instance no longer fetch them.

- **The function graph is built by the extension itself.** *Visualize Functions as a Graph* and the Graph tab used the `az-func-as-a-graph.core` package to read a project's source; that package is no longer maintained, and its code now lives in this repository, rewritten. It reads every file of a project once instead of once per function, which on this repository is 0.6 seconds instead of 17. It also gets a few things right that the package did not: an output of the in-process model (`out`, `ICollector`, `IAsyncCollector`) is drawn as an output, a function that returns `Task` is not given the bindings of an unrelated class whose name starts with `Task`, a Python function is found by its whole name (`hello` is not `hello_orchestrator`), a function name with a dot in it is matched as written, and the order of the functions no longer depends on the file system. Giving it a link to a GitHub repository clones only the branch of the link, and no longer passes the link through a shell.

- **Fewer packages.** `az-func-as-a-graph.core` is gone from the extension, and `ncp`, `rimraf` and the unused `@tanstack/table-core` from the UI, with what they brought along.

# Version 6.17.0

- **A new look, and a new default.** Four new themes - **Iris** (indigo), **Jade** (teal), **Ember** (warm grey, with the ember kept to buttons and links) and **Mono** (black and white, with blue for focus and links) - each with a light and a dark face, and Iris is now the default. They share one modern system: calm neutral surfaces, hairline lines, rounded panels, one accent colour, status shown as a tinted pill with a dot, and Mona Sans for the interface (bundled, so it works offline and behind a strict content security policy). The Overview's six coloured tiles become one status strip. A theme you picked before keeps working: the seven earlier themes are all still in the menu.

- **Tidier layout in every theme.** The top bar stays on one row on a desktop-width window instead of wrapping its tools onto a second one; on a narrower window it steps down in order - the account keeps its avatar, the danger badge shortens to "Dangerous ops", and only then do the tools take a row of their own - rather than squeezing the hub name to an empty box. The product mark is no longer repeated next to the side nav's own. The instance header puts its actions in one row, with Terminate and Purge set apart at the end. On the timeline, a label that does not fit its bar - a short step, or "Timeout 4 s" on a brief failed retry - is drawn beside the bar instead of cut off inside it. A table wider than its frame fades out at the edge it scrolls past, and its footer stays in view while it scrolls. On a phone, the Overview's Needs attention links stay at the end of their rows. The Instances filter row no longer points at a "table menu" that does not exist (row density is in the theme menu and Settings).

# Version 6.16.1

- **The audit log names the user behind Easy Auth again.** A Function App that is protected by Easy Auth and runs DfMon with its own authentication turned off (`DFM_NONCE=i_sure_know_what_i_am_doing`) recorded every change as `anonymous`, although the account menu showed who had signed in. The backend now reads the identity Easy Auth vouched for and records it like any other: user name, display name, object id, tenant id, app roles and `easyauth` as the way the call was authenticated. Nothing else changes with authentication off: nobody is rejected and the allow-lists are not applied, and the Easy Auth header is trusted only on a site that has Easy Auth configured, so a header sent to a local run still counts for nothing. An identity without the user-name claim is named by its email address, then its display name. Records written before this version keep `anonymous`.

# Version 6.16.0

- **The signed-in user shows up again.** The user menu named nobody for a person signed in through Easy Auth or Microsoft Entra ID: it read the name from the host's client configuration (`DFM_CLIENT_CONFIG`), not from the identity that signed in. It now shows the display name and the user name, and a new **Account details** item opens everything that is known about the account: for a browser signed in through MSAL its ID token claims, the scopes and expiry of the access token; for an Easy Auth login the claims the backend validated.

- **The audit log records who made a call, not just a name.** Every audited call now stores the display name, email, object id, tenant id, app roles and how it was authenticated (`easyauth`, `bearer`, `vscode` or `anonymous`), next to the user name. The backend reads them from the identity it validated for the call, never from what the browser says about itself, and a call that is refused (not on the allow-list, read-only) is recorded under the name of the one who made it. On the Activity screen a click on the user opens these details. `/audit` rows and `easyauth-config` carry the new fields; records written by older versions keep the user name only, and no existing field changed.

- **A new logo and favicon.** A bold bolt on the poster-yellow tile with its echo behind it, in the sidebar, the top bar, the sign-in screen, the browser tab, the web app manifest, the extension's icon and its Activity Bar icon. The sidebar logo was an empty yellow square.

# Version 6.15.0

- **The backends are built with `Azure.Functions.Sdk`**, Microsoft's replacement for the `Microsoft.Azure.Functions.Worker.Sdk` package. What they publish is the same: the same files, the same extensions, the same behaviour. The NuGet package `DurableFunctionsMonitor.DotNetIsolated` no longer depends on `Microsoft.Azure.Functions.Worker.Sdk`: an MSBuild SDK is chosen in the project file of the Function App that uses the package (`<Project Sdk="Azure.Functions.Sdk/...">`), and a package cannot depend on one. A Function App that moves to the new SDK and still gets the old one from this package has both, and the build warns (MSB4011, AZFW0110).

- **Updated dependencies.** The Durable Task extension of the backends is 1.20.1, the UI libraries are at their current patch releases, and the test tooling no longer pulls in the deprecated `glob` 10. `System.Security.Cryptography.Pkcs` in the MSSQL backend is 10.0.14 (SqlClient still asks for a 9.0.x version with two known advisories, so the pin stays). There are no deprecated or vulnerable packages left that this project can remove: the one that remains, `@azure/ms-rest-azure-env`, comes with the Azure sign-in library.

# Version 6.14.0

- **A Setup group in the tree** says what the backend needs from your machine and what it found: which Azure Functions Core Tools would run it (your settings, the copy the extension downloaded, or one that is installed), the .NET runtime, and where the local Storage emulator is looked for and whether something listens there. A row that is not fine can be clicked to fix it.

- **Configure Storage Emulator...** writes the `storageEmulatorConnectionString` setting for you: you give the first port, and the queue and the table follow it, the way Azurite numbers them. It was a long connection string to edit by hand, and you had to, wherever Windows reserves the default ports. The command is in the menu of the view, and under the emulator when it lists no Task Hubs.

- **The toolbar of the view has a gear** that opens the settings of this extension, and its `...` menu has **Configure Storage Emulator...**, **Download Azure Functions Core Tools** and **Show Log**.

# Version 6.13.0

- **The extension starts again.** Every route of the backend lives under `/durable-functions-monitor/` since the backend was made hostable at any path, but the extension kept waiting for it on `/a/p/i/...`. The backend came up, the extension never saw it, and gave up after 60 seconds with "No response". The extension now asks where the backend serves, and a test reads the backend's source to keep it that way.

- **Azure Functions Core Tools are downloaded when there are none.** The first time a Task Hub is opened on a machine that has no Core Tools (or only one older than 4.1.2), the extension downloads the release it was tested with - about 70 MB on Windows, 240 to 620 MB elsewhere - checks it against a SHA-256 that ships with the extension, and keeps it in its global storage. The new setting `durableFunctionsMonitor.coreTools.download` (`always`, `prompt`, `never`) controls it, and the new command **Durable Functions Monitor: Download Azure Functions Core Tools** does it on demand.

- **A missing .NET runtime is said so.** The backends are built for .NET 10, and without the runtime func starts and its worker never does, with nothing to point to why. The extension checks first, and offers to install the runtime with the .NET Install Tool.

- **The Durable Functions view has an Activity Bar icon of its own.** It was contributed to the Azure view container, which does not exist without another extension, so VsCode put the view into the Explorer, collapsed, at the bottom.

- **A backend that cannot be started says why.** Anything func writes to stderr used to fail the start, and a process that could not be spawned, or that died, was noticed by nobody. Now the start fails when the process dies, or when it says that it cannot work (a bad connection string, a missing runtime, a port it cannot listen on), with the last lines it wrote, and `Durable Functions Monitor: Show Log` shows all of them.

- **Ports are picked by listening on them.** Windows reserves ranges of ports (Hyper-V, WSL), and nothing answers on those, so a probe that only asks whether something answers on a port picked them, and the backend then failed with `EACCES`. A port that turns out to be unavailable is retried on another one. Stopping the backend now stops what it started as well, so a closed VsCode no longer leaves a worker holding a port.

- **The webview is hardened.** It has a Content Security Policy with a nonce per view, the instance id and the Task Hub name are written into the page as JSON that cannot close the script (`</script>`, line separators), and the UI can only ask the backend for what is below its own Task Hub. The settings that decide what is executed (`customPathToAzureFunctionsHost`, `customPathToBackendBinaries`, `backendBaseUrl`) are machine settings: a workspace cannot set them. A workspace that is not trusted is not read for connection strings.

- **Smaller fixes.** A message sent to a view that was not ready yet (a command from the tree, for a hidden view) is queued until the UI says it is, instead of being lost. `Save as JSON` of the function graph works in the monitor as well. The UI gets an answer to every request it makes of the extension. Event Hub and Service Bus navigation sends the access token, not the object that holds it, and picks the topic when the queue is not the one. A hub name that host.json takes from an app setting (`"%TaskHubName%"`) is read from local.settings.json. A `local.settings.json` with a byte order mark is read. What is typed into **Go to instanceId...**, which goes into the route of the request for suggestions, is encoded.

- **Packaged the way extensions are packaged today.** One bundled file instead of 32 MB of `node_modules` (the VSIX is 48 MB, nearly all of it the backends), no activation events that VsCode makes up from the contributions, commands that only make sense in the context menu are out of the Command Palette, and the dependencies that carried 22 known vulnerabilities (the deprecated `@azure/ms-rest-*`, `adal-node`, `axios`, `crypto-js`, `portscanner`, `rimraf`, `open`) are gone. Requires VsCode 1.100 or newer.

- **Updated dependencies, with no known vulnerabilities left.** The UI the extension shows is built with current versions of its libraries (the Vite dev-server advisories and four transitive ones are gone), and the backends carry current Azure SDK packages. The MSSQL backend no longer ships a `System.Security.Cryptography.Pkcs` with two known denial-of-service advisories.

# Version 6.12.0

- **Custom time ranges are picked on a calendar**, two months side by side with the window drawn across them, and the two time fields below it still set the time of day on each end.

- **The shared time range is held to the 92 days the backend aggregates.** `/stats`, `/failures` and `/audit` refuse a longer window with a 400, which used to turn the Overview into an empty screen behind a toast. The picker will not set one now, and the Overview says on the screen why the numbers are missing, with "Use last 24 hours" beside it.

- **The instance Graph tab no longer needs a published function map.** Without one it draws the graph the instance's own history describes - what this execution actually called, rather than what the code can call - and says which of the two is on screen.

- Long labels no longer spill out of the boxes that draw them: the time range and auto-refresh selects, the theme tiles on the Settings screen, and a child orchestration's name in the instance workspace.

# Version 6.11.0

- **Glass and Neu themes**: two more themes in the theme menu, on the Settings screen and in the command palette, each in light and dark, selectable like the five papers and accepted by `DFM_CLIENT_CONFIG` as `"dfmTheme": "glass"` or `"neu"`. Glass is frosted, translucent panes over a soft colour backdrop; Neu is one soft material with every surface raised from it by a pair of shadows and inputs sunk into it.

# Version 6.10.2

- The extension is now displayed as **Durable Functions Monitor Reimagined**. The VsCode Marketplace requires `displayName` to be unique across every publisher, exactly as it requires `name` to be - 6.10.1 renamed only the latter and was rejected with "This extension display name is taken". Nothing about the extension itself changes.

# Version 6.10.1

- The extension now publishes under the Marketplace id `durablefunctionsmonitor-reimagined`. The VsCode Marketplace requires an extension name to be unique across every publisher, not only within one, so this fork could not publish under the upstream `durablefunctionsmonitor` name - the 6.10.0 Marketplace publish was rejected with "The extension durablefunctionsmonitor already exists in the Marketplace". The displayed name, the commands and the settings are all unchanged; only the id you would use with `code --install-extension` differs.

# Version 6.10.0

- The time range control - the one on Overview, Instances, Failures, Functions and Activity - now offers **Custom range…**, which opens a picker for the exact window instead of leaving a custom range to a chart brush or a hand-edited URL. It opens on the window in force, shows times in whichever clock you picked (UTC or local), and what you apply goes into the URL, so it holds across every screen and survives a copied link.

# Version 6.9.0

- **The UI is new.** The React app was replaced by a Svelte 5 one, served the same way from the packaged backend's `DfmStatics`. What it adds, in the webview as well as in the browser:

    - an **Overview** screen: status tiles, throughput over the range with a brush that sets the range everywhere, "needs attention" against your own thresholds, the busiest orchestrators with p50, p95 and failure rate, and - where the storage provider serves them - the queue backlog and the audit trail.
    - **Instances** as a table, a timeline or a histogram, sharing one filter that lives in the URL and can be kept as a saved view.
    - **bulk actions**: terminate, suspend, resume, rewind, raise event or purge up to 200 selected instances in one call, with a per-instance result.
    - an **instance workspace** with tabs - Timeline (a swimlane of activities, sub-orchestrations, timers and external events), History, Inputs, Sequence, Graph, Raw, Everything, plus any custom Liquid tab the hub publishes.
    - **Failures** grouped by orchestrator and by a normalised error signature, so instances that hit the same bug are one row that can be rewound or purged together.
    - **Storage** and **Activity** screens: the task hub's tables, queues and partitions, and every write anyone made through the monitor when `DFM_AUDIT_ENABLED` is on.
    - **five themes** in light and dark, a `Ctrl`/`Cmd` `K` command palette, full keyboard operation and an axe check on every build.
    - every JSON payload pretty-printed and fully expanded, everywhere.

- Screens and buttons are now driven by the capabilities the backend reports from `/about`, so a custom backend (MSSQL, Netherite) hides what its provider cannot do instead of failing the call.
- The full tour, the keyboard map, the capability matrix and every setting: [docs/ui.md](https://github.com/ViswanathBalusu/DurableFunctionsMonitor/blob/main/docs/ui.md).

# Before the fork: releases of microsoft/DurableFunctionsMonitor

# Version 6.8.1

- Improved handling of unauthorized requests to backend API ([#313](https://github.com/microsoft/DurableFunctionsMonitor/issues/313)). Thanks [@EvanSchallerer](https://github.com/EvanSchallerer) for this contribution!


# Version 6.7.3

- Bugfix - [#273](https://github.com/microsoft/DurableFunctionsMonitor/issues/273).

# Version 6.7.2

- Bugfix - [#283](https://github.com/microsoft/DurableFunctionsMonitor/issues/283).
- Support for `Restart` command in Isolated. 

# Version 6.7.1

- Bugfix - [#258](https://github.com/microsoft/DurableFunctionsMonitor/issues/258) and [#260](https://github.com/microsoft/DurableFunctionsMonitor/issues/260).

# Version 6.7.0

- host.json's `connectionName` setting is now supported ([#235](https://github.com/microsoft/DurableFunctionsMonitor/issues/235)).
- parentInstanceId resolution fixed ([#227](https://github.com/microsoft/DurableFunctionsMonitor/issues/227)).
- Added `Copy to Clipboard` button for payloads ([#233](https://github.com/microsoft/DurableFunctionsMonitor/issues/233)):

     <img width="350px" src="https://github.com/user-attachments/assets/abccf06b-3eff-498f-9860-9e673916e8b4"/>


# Version 6.6.0

- Added support for `durableTask/storageProvider/connectionStringName` setting ([#217](https://github.com/microsoft/DurableFunctionsMonitor/issues/217)).

- Fixed activity inputs not being shown ([#216](https://github.com/microsoft/DurableFunctionsMonitor/issues/216)).

# Version 6.5.1

- Decoupled from (soon deprecated) [Azure Account extension](https://marketplace.visualstudio.com/items?itemName=ms-vscode.azure-account). NOTE: you might need to re-authenticate to Azure.

# Version 6.5

- New feature - `Execute Batch Operations...` ([#169](https://github.com/microsoft/DurableFunctionsMonitor/issues/169)). Prepare a list of instances in the main screen, and then use this context menu to execute operations against all of them:

    <img width="600px" src="https://github.com/microsoft/DurableFunctionsMonitor/assets/5447190/513033e4-a209-4e50-942a-0820d0dc9cbf"/>

- Fixed [#174](https://github.com/microsoft/DurableFunctionsMonitor/issues/174) (`FailureDetails not shown, if the orchestration runs in a .NET Isolated project`). Thanks [@epDugas](https://github.com/epDugas) for this contribution!

- Moved to [az-func-as-a-graph](https://github.com/scale-tone/az-func-as-a-graph) v1.3.3.


## Version 6.4.1

- Fix for Task Hubs being partially shown ([#175](https://github.com/microsoft/DurableFunctionsMonitor/issues/175)).

## Version 6.4.0

- Pending/running suborchestrations are now also clickable ([#132](https://github.com/microsoft/DurableFunctionsMonitor/issues/132)).
  
- Large inputs/outputs/custom statuses will now first appear as links. Clicking on that link will initiate a file download, the downloaded file will contain the data ([#124](https://github.com/microsoft/DurableFunctionsMonitor/issues/124)).
  
- Activity inputs should now be visible in orchestration's execution history ([#127](https://github.com/microsoft/DurableFunctionsMonitor/issues/127)).
  
- Improved performance of the SQL query that fetches execution history from MSSQL storage ([#129](https://github.com/microsoft/DurableFunctionsMonitor/issues/129)). Thanks [@bhugot](https://github.com/bhugot) for contribution!
  
- Instance list settings (column visibility, sorting and client filtering) are now persisted ([#134](https://github.com/microsoft/DurableFunctionsMonitor/issues/134)).
  
- 'Send Signal' dialog for Entities now accepts strings and other data types (numbers etc.) as a signal input ([#139](https://github.com/microsoft/DurableFunctionsMonitor/issues/139)).
  
- Fixed an issue with Entity's DateTime properties being shown in an incorrect time zone ([#140](https://github.com/microsoft/DurableFunctionsMonitor/issues/140)).
  
- Fixed an issue with npm global package folder being incorrectly resolved under certain circumstances ([#145](https://github.com/microsoft/DurableFunctionsMonitor/issues/145)).
  
- Moved to [az-func-as-a-graph](https://github.com/scale-tone/az-func-as-a-graph) v1.3.2.


## Version 6.3.0

- Mostly technical release. Migrated to latest versions of [MUI](https://github.com/mui) and [Mermaid](https://github.com/mermaid-js/mermaid).



## Version 6.2.0

- Full support for [Netherite](https://microsoft.github.io/durabletask-netherite/#/). Netherite-based Task Hubs are automatically discovered and shown in the TreeView:

    <img width="300px" src="https://user-images.githubusercontent.com/5447190/232128847-724c6b97-053c-45a0-a807-6639125c2688.png"/>

    When connecting to an auto-discovered Netherite-based Task Hub you will be asked for an Event Hubs [authorization rule](https://learn.microsoft.com/en-us/azure/event-hubs/authorize-access-shared-access-signature) to use.
    
    You can also connect to a Netherite-based Task Hub by providing a Storage connection string (use `Attach to Task Hub...` command for that). If Task Hubs in that Storage are Netherite-based, you will also be asked for an Event Hubs connection string. Both connection strings will be stored in VsCode Secret Storage and appear under 'Stored Connection Strings' node:
    
    <img width="300px" src="https://user-images.githubusercontent.com/5447190/232131353-dcf729a3-ed96-49de-84de-00959f99e581.png"/>
    
    IMPORTANT: for DfMon to be able to show anything, your Netherite-based service *must be running* (otherwise all requests to DfMon's backend will take forever).

- Included recent version of [az-func-as-a-graph](https://github.com/scale-tone/az-func-as-a-graph/releases/tag/v1.2), which now supports [PowerShell](https://learn.microsoft.com/en-us/azure/azure-functions/functions-reference-powershell?tabs=portal) and [Python V2](https://techcommunity.microsoft.com/t5/azure-compute-blog/azure-functions-v2-python-programming-model/ba-p/3665168) Functions. E.g. here is how [sample PowerShell app](https://github.com/Azure/azure-functions-powershell-worker/tree/dev/examples/durable/DurableApp) looks like:

    <img width="700px" src="https://user-images.githubusercontent.com/5447190/232133455-b27cbbe9-1982-4e8b-8f07-cc3bf9fccd35.png"/>
    
    Btw. az-func-as-a-graph tool is now [also available standalone as a VsCode web extension](https://marketplace.visualstudio.com/items?itemName=DurableFunctionsMonitor.az-func-as-a-graph).

- Fixed incompatibility with Azure Account extension's MSAL-based authentication ([#81](https://github.com/microsoft/DurableFunctionsMonitor/issues/81)).
- Added support for VsCode workspaces. Now Task Hubs from all projects in a workspace will be auto-discovered and shown:

    <img width="300px" src="https://user-images.githubusercontent.com/5447190/232134564-18bbeb1e-3437-4d7d-87e0-49aa0ebd5a04.png"/>



## Version 6.1.1

- ([#89](https://github.com/microsoft/DurableFunctionsMonitor/issues/89)) Fixed a regression, whereas starting new Orchestration instances on a Task Hub named `TestTaskName` resulted in `401 Unauthorized`.
- Minor fix to Function Graph generation for Java projects.
- Made TreeView auto-refresh upon Azure Account-related events (sign in/sign out etc.) and changes to `host.json` file.

## Version 6.1

- Multiple Task Hubs and custom DB schemas are now supported for MSSQL Durability Provider:

    <img width="200px" src="https://user-images.githubusercontent.com/5447190/217019051-89752d66-076d-477e-8288-879b6a3cbe35.png"/>
    
    Thanks [@bhugot](https://github.com/bhugot) for this contribution.

- Added `Task Hubs Discovery Mode` setting:

    <img width="500px" src="https://user-images.githubusercontent.com/5447190/217019762-071d939c-237c-4879-b70b-007c48b3664f.png"/>

    When discovering Task Hubs in Storage accounts, by default, DfMon first tries to use Storage Keys (and executes `listKeys` operation against each Storage account) and falls back to Identity-based connections. To prevent DfMon from doing `listKeys` set this setting to `Do not use Storage Keys`. To let DfMon always use Storage Keys only set this setting to `Do not use Azure Account`.

- Committed latest version of [az-func-as-a-graph](https://github.com/scale-tone/az-func-as-a-graph), with support for .NET Isolated and Java projects.

- Fixed the issue whereas DfMon would fail to discover Task Hubs in Azure Subscriptions due to some Storage account-wide Deny assignments created by Azure Databricks.

## Version 6.0

- Default backend migrated to .NET 6 and Azure Functions 4.x. 

    NOTE: you can still manually switch to an older backend version with `Backend Version to Use` setting:
    <img width="500px" src="https://user-images.githubusercontent.com/5447190/203386985-80e3acfd-20bd-49d9-8c1e-99f791e4c9e0.png"/>



- Tree View entirely reimplemented. Now it separately shows Task Hubs from: 
    * Your Azure Subscriptions (when signed in to Azure)
    * Your currently opened local project (if it is a Functions project) 
    * Your local Azure Storage emulator (if running)
    * And from the list of custom persisted Connection Strings


        <img width="500px" src="https://user-images.githubusercontent.com/5447190/203390205-27598a8d-e338-45a3-a9ab-7b0abfb36e4b.png"/>

    To connect to an arbitrary Task Hub via a Connection String:
        
    * Use the same `Attach to Task Hub...` button:

        <img width="200px" src="https://user-images.githubusercontent.com/5447190/203391928-750cb48a-2412-406a-a520-4d61ed40c2fd.png"/>
        
    * Or use context menu on `Stored Connection Strings` tree node:

        <img width="200px" src="https://user-images.githubusercontent.com/5447190/203392219-d173fd7a-0375-47af-8413-39f5f8533c47.png"/>
        
    * Or use `Durable Functions Monitor` command.



    Entered Connection Strings are persisted using [VsCode SecretStorage API](https://code.visualstudio.com/api/references/vscode-api#SecretStorage). On Windows you should be able to see them in Windows Credential Manager:

    <img width="500px" src="https://user-images.githubusercontent.com/5447190/203393181-4c9ed3bc-bf64-4518-9d15-c7d581eb2431.png"/>


    To remove a persisted Connection String, use the `Forget this Connection String` context menu:

    <img width="300px" src="https://user-images.githubusercontent.com/5447190/203393587-25ec8933-b9c0-4888-92c1-5eb91c1fac7b.png"/>



- Now it is the [release version](https://www.nuget.org/packages/Microsoft.DurableTask.SqlServer.AzureFunctions/1.0.1) of [SQL Storage Provider](https://learn.microsoft.com/en-gb/azure/azure-functions/durable/durable-functions-storage-providers#mssql) that is supported. And it is now fully supported.
    
    You can now connect to multiple SQL databases by providing Connection Strings to them. Those connections will be persisted as described above.


 
- New `parentInstanceId` field for SubOrchestrations. The field is filterable and sortable:

    <img width="600px" src="https://user-images.githubusercontent.com/5447190/203397645-5a478ceb-3ef1-432a-8be1-f367d42b097d.png"/>

    And allows to quickly navigate from a SubOrchestration to its parent:

    <img width="600px" src="https://user-images.githubusercontent.com/5447190/203398113-c483d480-4586-429f-89e8-b4f532e494b0.png"/>





- `Suspend` and `Resume` buttons for orchestrations:

    <img width="600px" src="https://user-images.githubusercontent.com/5447190/203396413-e6bff09f-6e73-46ef-9f69-b3360cc41b3a.png"/>




- Function Graph improvements. *Binding* nodes: 

    <img width="400px" src="https://user-images.githubusercontent.com/5447190/203395847-b3e3d755-a70d-4932-8900-773e53e3069c.png"/>

    are now also clickable (not all of them) and try its best to open the relevant resource in Azure Portal or Storage Explorer.



## Version 5.5

- Support for identity-based connections (#40). When [storage keys are disabled](https://docs.microsoft.com/en-us/azure/storage/common/shared-key-authorization-prevent?tabs=portal#remediate-authorization-via-shared-key) for some Storage account, DfMon will try to connect to it on *your* behalf (using your VsCode Azure login). Accounts like that will be marked as `identity-based` in the tree:

    ![image](https://user-images.githubusercontent.com/5447190/172019768-4a04553b-5804-4c11-bd7c-182f34cb4bdb.png)
    
    NOTE: you will need to have all the required role assignments to that Storage account, [as described here](https://docs.microsoft.com/en-gb/azure/azure-functions/functions-reference?tabs=blob#connecting-to-host-storage-with-an-identity-preview).

- Bugfixes.

## Version 5.4.1

- Updated instance diagrams to make them work better for orchestrations with large amounts of activities. 

## Version 5.4.0

- Bugfixes.

## Version 5.3.0

- Client-side filter string is now highlighted:

    <img width="500px" src="https://user-images.githubusercontent.com/5447190/159587046-4ab257e6-5a75-45b2-8c04-61f7ef6131c2.png"/>

- Bugfixes.

## Version 5.2.0

- Mostly technical release (to finalize the move to this new repo), but one useful feature was added - client-side filtering:

    <img width="600px" src="https://user-images.githubusercontent.com/5447190/155412087-792bfdd1-42ac-4610-aff3-3e35a230961f.png"/>

    Use the 'Funnel' button on top of every column to start filtering, then type some text (case-insensitive) and press 'Enter' - only the instances containing that text in their corresponding fields will be shown.
    
    NOTE: this is a _client-side_ filter, so it works slower than the main, top-level query tools.

- Minor bugfixes.

## Version 5.1.0

- Instance execution history can now be filtered by time and other field values:
![image](https://user-images.githubusercontent.com/5447190/140803804-84ef440b-bce7-432d-aaf9-4b663f2ef5cd.png)

- 'In' and 'Not In' filter operators. Filter values should be comma-separated or in form of a JSON array.
- Backend migrated to .Net Core 3.1.
- Direct requests that DfMon makes against Azure Table Storage now contain custom **User-Agent** header: `DurableFunctionsMonitor-Standalone`, `DurableFunctionsMonitor-VsCodeExt` or `DurableFunctionsMonitor-Injected`. Note that the majority of calls is still done via DurableClient, and those cannot be instrumented like this yet.
- Minor bugfixes.

## Version 5.0.0

- UI improvements for instance filter and in some other places.
- Minor bugfixes.

## Version 4.8.2

- Minor hotfix (DfMon's View Container might become unresponsive after a debug session).

## Version 4.8.1

- Workaround for https://github.com/Azure/azure-functions-durable-extension/issues/1926 (being unable to execute .Reset() and .StartNew() against a Task Hub named 'TestHubName').

## Version 4.8

- 'Start New Orchestration Instance' feature:
<img width="200px" src="https://user-images.githubusercontent.com/5447190/130657962-c1c32575-c82c-4e29-ad88-3951eb821fe8.png"/>
<img width="400px" src="https://user-images.githubusercontent.com/5447190/130658737-e51e259d-e7ec-43a2-902b-79907936fb82.png"/>

- Should now work seamlessly in [GitHub Codespaces](https://github.com/features/codespaces).
- Full support for [Microsoft SQL storage provider](https://github.com/microsoft/durabletask-mssql).
- Latest [az-func-as-a-graph](https://github.com/scale-tone/az-func-as-a-graph) integrated.
- Minor bugfixes.

## Version 4.7.1

- Hotfix for incompatibility with Storage Emulator ([#112](https://github.com/scale-tone/DurableFunctionsMonitor/issues/112)).

## Version 4.7

- Latest [az-func-as-a-graph](https://github.com/scale-tone/az-func-as-a-graph) integrated, and it is now used as yet another visualization tab for both search results and instance details, with instance counts and statuses rendered on top of it. So it now acts as an *animated* code map of your project:
![image](https://user-images.githubusercontent.com/5447190/127571400-f83c7f96-55bc-4714-8323-04d26f3be74f.png)

- 'Open XXXInstances/XXXHistory in Storage Explorer' menu items for Task Hubs:
<img src="https://user-images.githubusercontent.com/5447190/127571803-4502d249-9963-4f70-9c4e-8aa1397bf06e.png" width="300">

- Long JSON (or just long error messages) can now be viewed in a popup window ([#109](https://github.com/scale-tone/DurableFunctionsMonitor/issues/109)).
- Minor bugfixes.

## Version 4.6

- Added a sortable **Duration** column to the list of results. Now you can quickly find quickest and longest instances.
- Gantt charts are now interactive (lines are clickable).
- Custom backends: you can now switch to a .Net Core 3.1 backend, or even to your own customized one:

    ![image](https://user-images.githubusercontent.com/5447190/123545702-c3aeb500-d759-11eb-9d6d-7c69db167ca2.png)

- (Limited) support for [Microsoft SQL storage provider](https://github.com/microsoft/durabletask-mssql). When you open a project that uses it, the relevant Task Hub should appear in the **DURABLE FUNCTIONS** view container:

    ![image](https://user-images.githubusercontent.com/5447190/123545989-281e4400-d75b-11eb-865e-b8aa3cee690a.png)

- Minor bugfixes.

## Version 4.5

- Time can now be shown in local time zone. **File->Preferences->Settings->Durable Functions Monitor->Show Time As**.
- F# support for Functions Graphs.
- Instance Details tab is now integrated with Functions Graph. If relevant Functions project is currently open, the Details tab will allow navigating to Functions Graph and to Orchestration/Entity/Activity source code.
- Minor bugfixes.

## Version 4.4

- Now you can get a quick overview of _any_ Azure Functions project in form of a graph. **Command Palette -> Visualize Functions as a Graph...**. For Durable Functions/Durable Entities the tool also tries to infer and show their relationships. Function nodes are clickable and lead to function's code.
- Minor bugfixes.

## Version 4.3

- Fixed time ranges ('Last Minute', 'Last Hour' etc.).
- Multiple choice for filtering by instance status ('Running', 'Completed' etc.).
- 'Not Equals', 'Not Starts With' and 'Not Contains' filter operators.
- Performance improvements.
- Minor bugfixes.

## Version 4.2

- Orchestrations/Entities are now also visualized as a time histogram and as a Gantt chart. Time histogram is interactive, you can zoom it in/out with your mouse.
<img src="https://raw.githubusercontent.com/microsoft/DurableFunctionsMonitor/main/readme/screenshots/time-histogram.png" width="400">

- 'Send Signal' button for Durable Entities.
- Minor bugfixes.

## Version 4.1

- Dark color mode.
- Minor bugfixes.

## Version 4.0

- It is now one backend per Storage Account, not per each Task Hub. Works faster and consumes less resources.
- Minor bugfixes.

## Version 3.9

- Gantt Charts for orchestrations (in addition to Sequence Diagrams).
- 'Go to instanceId...' feature to quickly navigate to an orchestration/entity instance by its id (with autocomplete supported). **Right-click on a Task Hub->Go to instanceId...**.
- DotLiquid replaced with [Fluid](https://github.com/sebastienros/fluid) for rendering custom status tabs. [Fluid](https://github.com/sebastienros/fluid) looks much more mature (most of [Liquid](https://shopify.github.io/liquid/) seems to be supported) and more alive library.
- 'Save as .SVG' button for diagrams.
- Status tabs now refresh much smoother.
- Minor bugfixes.

## Version 3.8

- WebViews are now persistent (do not reload every time you switch between them) and even persist their state (filters, sorting etc.) across restarts.
- 'Restart' button for orchestrations (triggers the new [.RestartAsync()](https://github.com/Azure/azure-functions-durable-extension/pull/1545) method).
- Sequence diagrams now show some timing (start times and durations).
- 'Detach from all Task Hubs...' button for quickly killing all backends.
- All logs (when enabled) now go to 'Durable Functions Monitor' output channel.
- Minor bugfixes.

## Version 3.7

- Now settings are stored in VsCode's settings.json. **File->Preferences->Settings->Durable Functions Monitor**: 
<img src="https://raw.githubusercontent.com/microsoft/DurableFunctionsMonitor/main/readme/screenshots/vscodeext-settings.png" width="400">

- Local Storage Emulator, Azure Government and other exotic Storage Account types are now supported. If your Local Storage Emulator is running and there're some TaskHubs in it - they will appear automatically on your Azure Functions View Container (if not, try to modify the 'Storage Emulator Connection String' parameter on the Settings page).

- Long-awaited 'Cancel' button on the Orchestrations page.

- Now you can hide the columns you're not interested in:
<img src="https://raw.githubusercontent.com/microsoft/DurableFunctionsMonitor/main/readme/screenshots/hide-columns.png" width="350">

- Minor other UI improvements.

## Version 3.6

- 'Clear Entity Storage...' menu item for doing garbage collection of deleted Durable Entities. Executes the recently added [IDurableEntityClient.CleanEntityStorageAsync()](https://docs.microsoft.com/en-us/dotnet/api/microsoft.azure.webjobs.extensions.durabletask.idurableentityclient.cleanentitystorageasync?view=azure-dotnet) method.

- Custom status visualisation for orchestrations/entities in form of [Liquid templates](https://shopify.github.io/liquid/). 
  1. Create a [DotLiquid](https://github.com/dotliquid/dotliquid) template file. 
  2. Name it like `[My Custom Tab Name].[orchestration-or-entity-name].liquid` or just `[My Custom Tab Name].liquid` (this one will be applied to any kind of entity).
  3. In the same Storage Account create a container called `durable-functions-monitor`.
  4. Put your template file into a `tab-templates` virtual folder in that container (the full path should look like `/durable-functions-monitor/tab-templates/[My Custom Tab Name].[orchestration-or-entity-name].liquid`).
  5. Restart Durable Functions Monitor.
  6. Observe the newly appeared `My Custom Tab Name` tab on the Orchestration/Entity Details page.

- Performance improvements for loading the list of Orchestrations/Entities.

## Version 3.5

- Now the **Orchestration Details** page features a nice [mermaid](https://www.npmjs.com/package/mermaid)-based sequence diagram:
<img src="https://raw.githubusercontent.com/microsoft/DurableFunctionsMonitor/main/readme/screenshots/vscodeext-orchestration-diagram-small.png">
- Also it's now possible to navigate to suborchestrations from the history list on the **Orchestration Details** page.

## Version 3.4

- Now integrated with [Azure Account](https://marketplace.visualstudio.com/items?itemName=ms-vscode.azure-account) extension, so once logged in to Azure, you can now see and connect to all your TaskHubs. It is also still possible to connect with connection strings, as before. NOTE1: only filtered Azure Subscriptions are shown, so make sure your filter is set correctly with [Azure: Select Subscriptions](https://docs.microsoft.com/en-us/azure/governance/policy/how-to/extension-for-vscode#select-subscriptions) command. NOTE2: many things can go wrong when fetching the list of TaskHubs, so to investigate those problems you can [enable logging](https://github.com/microsoft/DurableFunctionsMonitor/blob/main/durablefunctionsmonitor-vscodeext/CHANGELOG.md#version-21) and then check the 'Durable Functions Monitor' output channel.

## Version 3.3

- customStatus value of your orchestration instances can now be changed with 'Set Custom Status' button.
- Minor bugfixes.

## Version 3.2

- You can now delete unused Task Hubs with 'Delete Task Hub...' context menu item.
- Better (non-native) DateTime pickers.

## Version 3.1

- Minor security improvements.
- List of existing Task Hubs is now loaded from your Storage Account and shown to you, when connecting to a Task Hub.

## Version 3.0

- A 'DURABLE FUNCTIONS' TreeView added to Azure Functions View Container. It displays all currently attached Task Hubs, allows to connect to multiple Task Hubs and switch between them. You need to have [Azure Functions](https://marketplace.visualstudio.com/items?itemName=ms-azuretools.vscode-azurefunctions) extension installed to see it (which is typically the case if you work with Azure Functions in VSCode).

## Version 2.2

- Bulk purge for Durable Entities as well.
- Prettified JSON on instance details page.

## Version 2.1

- Instances list sort order is now persisted as well.
- Whenever backend initialization fails, its error message is now being shown immediately (instead of a generic 'timeout' message as before).
- A complete backend output can now be logged into a file for debugging purposes. Open the **settings.json** file in extension's folder and set the **logging** setting to **true**. That will produce a **backend/backend-37072.log** file with full console output from func.exe.

## Version 2.0

- More native support for Durable Entities.
- Backend migrated to Microsoft.Azure.WebJobs.Extensions.DurableTask 2.0.0. Please, ensure you have the latest Azure Functions Core Tools installed globally, otherwise the backend might fail to start.
- Now displaying connection info (storage account name/hub name) in the tab title.

## Version 1.3

- Implemented purging orchestration instance history. Type 'Purge Durable Functions History...' in your Command Palette.
- Added a context menu over a **host.json** file.
