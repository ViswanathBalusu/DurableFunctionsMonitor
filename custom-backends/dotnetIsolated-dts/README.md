# Durable Functions Monitor .Net Isolated for the Durable Task Scheduler

> **Independent fork.** This project is a fork of [microsoft/DurableFunctionsMonitor](https://github.com/microsoft/DurableFunctionsMonitor), maintained independently. It is not affiliated with, endorsed by or supported by Microsoft. Report problems with it [here](https://github.com/ViswanathBalusu/DurableFunctionsMonitor/issues), not to Microsoft.

Custom Durable Functions Monitor .NET Isolated backend project to be used with the [Durable Task Scheduler](https://learn.microsoft.com/azure/azure-functions/durable/durable-task-scheduler/durable-task-scheduler), Azure's managed backend for Durable Functions.

## Container image

Every release publishes this project as `ghcr.io/viswanathbalusu/durablefunctionsmonitor.dts` (tags: the version, and `latest`). Give the container the settings below as environment variables. `DFM_NONCE` turns authentication off, so set it only for a local run or behind your own authentication.

## How to run locally

* Clone this repo.
* Start the [Durable Task Scheduler emulator](https://learn.microsoft.com/azure/azure-functions/durable/durable-task-scheduler/develop-with-durable-task-scheduler) (its dashboard is at http://localhost:8082):

```
docker run -d --name dtsemulator -p 8080:8080 -p 8082:8082 mcr.microsoft.com/dts/dts-emulator:latest
```

* In the project's folder create a `local.settings.json` file, which should look like this:

```
{
  "IsEncrypted": false,
  "Values": {
    "AzureWebJobsSecretStorageType": "files",
    "AzureWebJobsStorage": "UseDevelopmentStorage=true",
    "DURABLE_TASK_SCHEDULER_CONNECTION_STRING": "Endpoint=http://localhost:8080;TaskHub=default;Authentication=None",
    "TASKHUB_NAME": "default",
    "DFM_NONCE": "i_sure_know_what_i_am_doing",
    "FUNCTIONS_WORKER_RUNTIME": "dotnet-isolated"
  },
  "Host": {
    "LocalHttpPort": 7072
  }
}
```

* Go to the project's folder with your command prompt and type the following:

```
func start
```

* Navigate to http://localhost:7072/durable-functions-monitor

## Pointing it at a scheduler in Azure

Set `DURABLE_TASK_SCHEDULER_CONNECTION_STRING` to the scheduler's connection string, e.g. `Endpoint=https://<scheduler>.<region>.durabletask.io;Authentication=DefaultAzure` (or `Authentication=ManagedIdentity` in Azure), and `TASKHUB_NAME` to the task hub. The identity needs the `Durable Task Data Contributor` role (`Durable Task Data Reader` is enough for a read-only monitor, with `DFM_MODE=ReadOnly`). A connection goes to one task hub: to watch several, run one monitor per hub.
