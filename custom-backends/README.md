# Custom backends for Durable Functions Monitor

> **Independent fork.** This project is a fork of [microsoft/DurableFunctionsMonitor](https://github.com/microsoft/DurableFunctionsMonitor), maintained independently. It is not affiliated with, endorsed by or supported by Microsoft. Report problems with it [here](https://github.com/ViswanathBalusu/DurableFunctionsMonitor/issues), not to Microsoft.

These are Azure Function projects with Durable Functions Monitor 'injected' as a [NuGet package](https://www.nuget.org/packages?q=CkvBalusu.DurableFunctionsMonitor). To be used for e.g. monitoring [custom storage providers](https://docs.microsoft.com/en-us/azure/azure-functions/durable/durable-functions-storage-providers).

* [dotnetIsolated](dotnetIsolated) - Durable Functions Monitor .NET 10 Isolated backend.
* [dotnetIsolated-mssql](dotnetIsolated-mssql) - Durable Functions Monitor .NET 10 Isolated backend to be used with [Durable Task SQL Provider](https://microsoft.github.io/durabletask-mssql/#/).
* [dotnetIsolated-netherite](dotnetIsolated-netherite) - Durable Functions Monitor .NET 10 Isolated backend to be used with [Netherite Provider](https://microsoft.github.io/durabletask-netherite/#/).
* [dotnetIsolated-dts](dotnetIsolated-dts) - Durable Functions Monitor .NET 10 Isolated backend to be used with [Durable Task Scheduler](https://learn.microsoft.com/azure/azure-functions/durable/durable-task-scheduler/durable-task-scheduler).
