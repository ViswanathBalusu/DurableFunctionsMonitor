![Durable Functions Monitor](readme/screenshots/dfm-instances.png)
# Durable Functions Monitor

A monitoring/debugging UI tool for Azure Durable Functions

> **Independent fork.** This project is a fork of [microsoft/DurableFunctionsMonitor](https://github.com/microsoft/DurableFunctionsMonitor), maintained independently. It is not affiliated with, endorsed by or supported by Microsoft. Report problems with it [here](https://github.com/ViswanathBalusu/DurableFunctionsMonitor/issues), not to Microsoft.

[Azure Durable Functions](https://docs.microsoft.com/en-us/azure/azure-functions/durable/durable-functions-overview) provide an easy and elegant way of building cloud-native Reliable Stateful Services in the Serverless world. The only thing that's missing so far is a UI for monitoring, managing and debugging your orchestration instances. This project tries to bridge the gap.

[![main-build](https://github.com/ViswanathBalusu/DurableFunctionsMonitor/actions/workflows/main-build.yml/badge.svg)](https://github.com/ViswanathBalusu/DurableFunctionsMonitor/actions/workflows/main-build.yml)
[![License](https://badgen.net/github/license/ViswanathBalusu/DurableFunctionsMonitor)](LICENSE)
[![.NET versions](https://badgen.net/badge/.NET/10%20%7C%2011/purple)](Directory.Build.props)
[![Last commit](https://badgen.net/github/last-commit/ViswanathBalusu/DurableFunctionsMonitor)](https://github.com/ViswanathBalusu/DurableFunctionsMonitor/commits/main)
[![GitHub stars](https://badgen.net/github/stars/ViswanathBalusu/DurableFunctionsMonitor?label=GitHub%20stars)](https://github.com/ViswanathBalusu/DurableFunctionsMonitor/stargazers)

[![NuGet package](https://badgen.net/nuget/v/CkvBalusu.DurableFunctionsMonitor.DotNetIsolated?label=NuGet)](https://www.nuget.org/packages/CkvBalusu.DurableFunctionsMonitor.DotNetIsolated)
[![NuGet MSSQL package](https://badgen.net/nuget/v/CkvBalusu.DurableFunctionsMonitor.DotNetIsolated.MsSql?label=NuGet%20MSSQL)](https://www.nuget.org/packages/CkvBalusu.DurableFunctionsMonitor.DotNetIsolated.MsSql)
[![NuGet Netherite package](https://badgen.net/nuget/v/CkvBalusu.DurableFunctionsMonitor.DotNetIsolated.Netherite?label=NuGet%20Netherite)](https://www.nuget.org/packages/CkvBalusu.DurableFunctionsMonitor.DotNetIsolated.Netherite)
[![NuGet Durable Task Scheduler package](https://badgen.net/nuget/v/CkvBalusu.DurableFunctionsMonitor.DotNetIsolated.Dts?label=NuGet%20DTS)](https://www.nuget.org/packages/CkvBalusu.DurableFunctionsMonitor.DotNetIsolated.Dts)
[![NuGet downloads](https://badgen.net/nuget/dt/CkvBalusu.DurableFunctionsMonitor.DotNetIsolated?label=NuGet%20downloads)](https://www.nuget.org/packages/CkvBalusu.DurableFunctionsMonitor.DotNetIsolated)

[![Visual Studio Marketplace version](https://badgen.net/vs-marketplace/v/ChandraBalusu.durablefunctionsmonitor-reimagined?label=VS%20Code%20extension)](https://marketplace.visualstudio.com/items?itemName=ChandraBalusu.durablefunctionsmonitor-reimagined)
[![Visual Studio Marketplace installs](https://badgen.net/vs-marketplace/i/ChandraBalusu.durablefunctionsmonitor-reimagined?label=VS%20Code%20installs)](https://marketplace.visualstudio.com/items?itemName=ChandraBalusu.durablefunctionsmonitor-reimagined)
[![Required VS Code version](https://badgen.net/badge/VS%20Code/%3E%3D1.101/blue)](https://marketplace.visualstudio.com/items?itemName=ChandraBalusu.durablefunctionsmonitor-reimagined)
[![Container images](https://badgen.net/badge/container%20images/ghcr.io/blue)](https://github.com/ViswanathBalusu?tab=packages&repo_name=DurableFunctionsMonitor)

## New in 8

* **The VS Code extension attaches to the Durable Task Scheduler** (8.1.0), by connection string or from a project that uses it. No Storage account is needed. See [Durable Task Scheduler](durablefunctionsmonitor-vscodeext/README.md#durable-task-scheduler).
* **A backend for the Durable Task Scheduler** (8.0.1). A new package, [`CkvBalusu.DurableFunctionsMonitor.DotNetIsolated.Dts`](durablefunctionsmonitor.dotnetisolated.dts), and a container image for it. What a scheduler cannot do, the UI hides or disables: see [Storage providers](#storage-providers).
* **The MCP server for agents runs on the official [MCP C# SDK](https://github.com/modelcontextprotocol/csharp-sdk)** (8.0.0). The tools are the same. This is a breaking change for injected apps: build the host with `ConfigureFunctionsWebApplication`.
* **The VS Code extension has a setting for every feature of its backend** (8.0.1), so an agent can be allowed to change a Task Hub, replay and restart in place included, without environment variables. A changed setting applies at once. See [Feature settings](durablefunctionsmonitor-vscodeext/README.md#feature-settings).

Every version is described in the [change log](durablefunctionsmonitor-vscodeext/CHANGELOG.md).

## What it does

One task hub in view at a time, switched from the top bar or the command palette. Every screen reads
the hub through the backend's REST API; the UI decides what to show from the capabilities `/about`
reports, never from which storage provider is behind it. Full tour, keyboard map and settings:
[docs/ui.md](docs/ui.md).

### The hub at a glance

![Overview](readme/screenshots/dfm-overview.png)

Six status tiles, each with the shape of the range behind it. Throughput as a stacked histogram whose
brush sets the time range every other screen then uses. "Needs attention" - failed in range, running
or pending longer than your thresholds, work items piling up, anything suspended - and the busiest
orchestrators with p50, p95 and failure rate. Where the provider serves them, the queue backlog and
the last writes anyone made are on the same page.

### The instances, three ways

![Instances](readme/screenshots/dfm-instances.png)

Filter by status, by orchestrator, by whether entities are included, and by any column with an
operator and a value - which becomes the OData the backend expects. The whole view lives in the URL,
so it can be linked, bookmarked or kept as a saved view; columns can be hidden and the density is
yours.

| | |
|---|---|
| ![Timeline view](readme/screenshots/dfm-instances-timeline.png) | ![Histogram view](readme/screenshots/dfm-instances-histogram.png) |

The same rows as one bar per instance, or as when they ran. Brushing the histogram narrows the time
filter for every view.

### Act on many at once

![Bulk actions](readme/screenshots/dfm-instances-bulk.png)

Select rows and terminate, suspend, resume, rewind, raise an event on, or purge them - 200 at a time
through `/orchestrations/batch`, however many you picked, with a per-instance result you can read
afterwards.

### One instance, all the way down

![Instance workspace](readme/screenshots/dfm-instance-graph.png)

The header carries the runtime status with a running clock, the instance's own numbers and its
actions - suspend, resume, raise event, set customStatus, restart, rewind, terminate, purge - and the
tabs carry the rest: where the time went, the history, the payloads, and the function map with the
path this instance actually took.

| | |
|---|---|
| ![Timeline tab](readme/screenshots/dfm-instance-timeline.png) | ![Sequence tab](readme/screenshots/dfm-instance-sequence.png) |

A swimlane of activities, sub-orchestrations, timers and external events; the call sequence as a
diagram; the raw history rows and the raw DTO; and any Liquid tab the hub publishes for itself.

### Re-run what went wrong

![Inputs tab](readme/screenshots/dfm-instance-inputs.png)

Beyond the usual rewind and restart: replace the input a failed instance was given and rewind it,
replay it from the last external event it received (with the payload as it was, or edited), or
restart it in place under the same instance id. The last two rewrite history, so they stay off until
an operator turns them on (`DFM_DANGEROUS_OPERATIONS_ENABLED`), and the backend says per event which
of the three applies, so the UI can disable a button with the reason on it instead of letting you
find out from a 403.

### Failures, grouped

![Failures](readme/screenshots/dfm-failures.png)

The failed instances of the range collected by orchestrator and by an error signature that normalises
numbers, GUIDs, quoted values and hashes - so twelve instances that hit the same bug are one row, and
one click rewinds or purges all of them.

### Entities, storage and the audit trail

| | |
|---|---|
| ![Entities](readme/screenshots/dfm-entities.png) | ![Storage](readme/screenshots/dfm-storage.png) |

The durable entities with their state parsed and searchable by name and key prefix; the task hub
itself - tables, the large-message container, the queues and which worker holds which control-queue
partition; and, with `DFM_AUDIT_ENABLED`, every write anyone made through the monitor: who, what,
which instance, how it went.

### Agents, too

Every task hub is also an MCP server (`.../a/p/i/--{hub}/mcp`), so GitHub Copilot, Claude or any other agent
can list instances, read histories and timelines and group failures through the same API the page uses -
reading by default, changing things only when an operator turns that on, and audited like a person (where the
storage provider has an audit trail). The tools offered are those the provider can serve.

| Agents may | Backend (app setting) | VS Code extension (`durableFunctionsMonitor.`) |
|---|---|---|
| read | on by default; `DFM_MCP_ENABLED=false` turns MCP off | `mcp.enabled` |
| start, terminate, rewind, purge, update input and rewind, ... | `DFM_MCP_WRITE_TOOLS_ENABLED=true` | `mcp.writeTools` |
| also replay and restart in place | plus `DFM_DANGEROUS_OPERATIONS_ENABLED=true` | plus `dangerousOperations` |

The VS Code extension hands its attached task hubs to Copilot by itself. See
[MCP server for agents](durablefunctionsmonitor.dotnetisolated.core/README.md#mcp-server-for-agents).

### Eleven themes, and one keyboard

![Command palette](readme/screenshots/dfm-command-palette.png)

The default look is Iris, one of four modern themes (Iris, Jade, Ember, Mono) that share calm
surfaces, hairline lines and one accent colour; the seven earlier themes are still in the menu.
`Ctrl`/`Cmd` `K` reaches every screen, every theme, the actions of the screen you are on, and any
instance id. Light, dark or whatever the system says. Every screen works without a mouse, CI runs axe
over the app in both modes, and every JSON value anywhere is pretty-printed and fully expanded.

| | |
|---|---|
| ![Iris theme, dark](readme/screenshots/dfm-theme-iris.png) | ![Iris theme, light](readme/screenshots/dfm-theme-iris-light.png) |
| ![Riso theme](readme/screenshots/dfm-theme-riso.png) | ![Blueprint theme, dark](readme/screenshots/dfm-theme-blueprint.png) |

And it folds down to a phone, where the navigation moves to the bottom:

<img src="readme/screenshots/dfm-mobile.png" width="320" alt="Instances on a phone">

More screens, the keyboard map, the capability matrix and every setting: [docs/ui.md](docs/ui.md).

## How to use

You can run this tool: 
* [as a VsCode extension](https://marketplace.visualstudio.com/items?itemName=ChandraBalusu.durablefunctionsmonitor-reimagined).
* [as a Standalone service](durablefunctionsmonitor.dotnetisolated), or from the [container images](https://github.com/ViswanathBalusu?tab=packages&repo_name=DurableFunctionsMonitor).
* ["Injected" into your .NET Isolated Function](durablefunctionsmonitor.dotnetisolated.core#durablefunctionsmonitordotnetisolatedcore).

"Injected" DfMon can only be injected into a .NET Isolated Function project. All other DfMon incarnations work with any platforms/programming languages supported by Durable Task Framework.

Every screen, setting and environment variable of this version is described in [docs/ui.md](docs/ui.md). The original project's [wiki](https://github.com/microsoft/DurableFunctionsMonitor/wiki) still explains some setups in more depth (authentication, function maps, custom tabs); it belongs to Microsoft's project and describes its versions, not this fork.

## Storage providers

| Provider | NuGet package (`CkvBalusu.`) | Container image (`ghcr.io/viswanathbalusu/`) | VS Code extension attaches |
|---|---|---|---|
| Azure Storage | [`DurableFunctionsMonitor.DotNetIsolated`](durablefunctionsmonitor.dotnetisolated.core) | `durablefunctionsmonitor` | yes |
| MSSQL | [`DurableFunctionsMonitor.DotNetIsolated.MsSql`](durablefunctionsmonitor.dotnetisolated.mssql) | `durablefunctionsmonitor.mssql` | yes |
| Netherite | [`DurableFunctionsMonitor.DotNetIsolated.Netherite`](durablefunctionsmonitor.dotnetisolated.netherite) | `durablefunctionsmonitor.netherite` | yes |
| Durable Task Scheduler | [`DurableFunctionsMonitor.DotNetIsolated.Dts`](durablefunctionsmonitor.dotnetisolated.dts) | `durablefunctionsmonitor.dts` | yes, from 8.1.0 |

Providers differ in what they can do. The [capability matrix](docs/ui.md#what-the-backend-decides) says which screens and operations each one has.

## Contents of this repo

* [durablefunctionsmonitor.dotnetisolated.core](durablefunctionsmonitor.dotnetisolated.core) - a .NET Isolated version of the backend. Implements a thin layer of RESTful APIs on top of [Durable Task Framework](https://github.com/microsoft/durabletask-dotnet), also serves [client UI statics](durablefunctionsmonitor.svelte). This is what you will "inject" into *your* .NET Isolated Function projects.
* [durablefunctionsmonitor.dotnetisolated](durablefunctionsmonitor.dotnetisolated) - a .NET Isolated Function project, that references [durablefunctionsmonitor.dotnetisolated.core](durablefunctionsmonitor.dotnetisolated.core) and can be deployed as a standalone Function App instance.
* [durablefunctionsmonitor.svelte](durablefunctionsmonitor.svelte) - client UI implementation. A Svelte 5 app written in TypeScript, built with Vite. Compiled HTML/JS/CSS statics from this project are then served by the backends. See [docs/ui.md](docs/ui.md).
* [durablefunctionsmonitor-vscodeext](durablefunctionsmonitor-vscodeext) - VsCode extension implementation, written in TypeScript.
* [custom-backends](custom-backends) - a set of backend implementations for non-default storage providers (e.g. for [MSSQL](custom-backends/dotnetIsolated-mssql), [Netherite](custom-backends/dotnetIsolated-netherite) and the [Durable Task Scheduler](custom-backends/dotnetIsolated-dts)).

## Contributing

Issues and pull requests are welcome [in this repository](https://github.com/ViswanathBalusu/DurableFunctionsMonitor). There is no contributor license
agreement: what you contribute is licensed under the [MIT license](LICENSE), like the rest of the project.
Everyone taking part follows the [Code of Conduct](CODE_OF_CONDUCT.md); security problems are reported
privately, as [SECURITY.md](SECURITY.md) describes.

## Where this comes from

This project started as a fork of [microsoft/DurableFunctionsMonitor](https://github.com/microsoft/DurableFunctionsMonitor) (MIT), and is
maintained independently of it and of Microsoft. The UI is a new Svelte application written for this
fork; the backend and the VS Code extension grew out of the original project's code and keep its
copyright notice in the files that come from it ([LICENSE](LICENSE)).

## Trademarks

Microsoft, Azure, Azure Functions, Durable Functions and Visual Studio Code are trademarks of the
Microsoft group of companies. They are named here only to say what this tool works with; their use
does not imply sponsorship or endorsement by Microsoft. Other trademarks belong to their owners.
