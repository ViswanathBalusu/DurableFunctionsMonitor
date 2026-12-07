// Copyright (c) Viswanath Balusu.
// Licensed under the MIT license.

using System.Text.Json;
using Microsoft.Azure.Functions.Worker;
using Microsoft.DurableTask.Client;
using Microsoft.Extensions.Hosting;
using DurableTask.Core.History;

namespace DurableFunctionsMonitor.DotNetIsolated.Dts
{
    /// <summary>
    /// Extension methods for configuring DfMon against a Durable Task Scheduler
    /// </summary>
    public static class ExtensionMethods
    {
        /// <summary>
        /// The app setting the Durable Task Scheduler documentation puts its connection string in
        /// </summary>
        internal const string DefaultConnectionStringName = "DURABLE_TASK_SCHEDULER_CONNECTION_STRING";

        /// <summary>
        /// The app setting the documentation puts the name of the task hub in, when it is not in the connection string
        /// </summary>
        internal const string TaskHubNameSettingName = "TASKHUB_NAME";

        /// <summary>
        /// The task hub of a scheduler that was never told otherwise (the emulator's, too)
        /// </summary>
        internal const string DefaultTaskHubName = "default";

        /// <summary>
        /// Configures Durable Functions Monitor endpoint
        /// </summary>
        public static IFunctionsWorkerApplicationBuilder UseDurableFunctionsMonitorWithDurableTaskScheduler(
            this IFunctionsWorkerApplicationBuilder builder,
            Action<DfmSettings> optionsBuilder = null
        )
        {
            return builder.UseDurableFunctionsMonitor((settings, extPoints) =>
            {
                optionsBuilder?.Invoke(settings);

                extPoints.ProviderName = "DurableTaskScheduler";

                // The scheduler keeps its state in a managed service that only speaks gRPC: there are no
                // XXXInstances/XXXHistory tables to read, so the history comes through the DurableTaskClient.
                extPoints.GetInstanceHistoryRoutine = GetInstanceHistory;
                extPoints.GetParentInstanceIdRoutine = GetParentInstanceId;
                extPoints.GetTaskHubNamesRoutine = GetTaskHubNames;

                // The instances are listed through the DurableTaskClient, as they always were
                extPoints.ListInstancesRoutine = null;

                // The history cannot be edited from outside the service, so the update-input-and-rewind and
                // replay endpoints answer 400 for this provider. (Restart in place needs no edit: it purges the
                // instance and starts it again, and the history's sequence numbers are what lets it find the event.)
                extPoints.GetHistoryEventInputRoutine = null;
                extPoints.UpdateHistoryEventInputRoutine = null;
                extPoints.TruncateHistoryRoutine = null;

                // These come from the client too: bounded, filtered queries of instances, and the history of one
                extPoints.GetEpisodeMarkersRoutine = GetEpisodeMarkers;
                extPoints.GetStatsRoutine = GetStats;
                extPoints.GetChildrenRoutine = GetChildren;
                extPoints.GetFailuresRoutine = GetFailures;

                // The scheduler tells neither the size of a history nor the id of an execution, and the service
                // has no row to read them from: the corresponding fields of /spans stay null rather than
                // showing numbers this backend has no way to know.
                extPoints.GetInstanceRowInfoRoutine = null;

                // A scheduler has no storage account behind it: no queues, no leases, no tables.
                extPoints.GetStorageHealthRoutine = null;

                // The audit log lives in an Azure Table, which this provider has no storage account for.
                extPoints.WriteAuditRecordRoutine = null;
                extPoints.ReadAuditRecordsRoutine = null;
            });
        }

        /// <summary>
        /// Configures the Functions worker with its ASP.NET Core integration (which DfMon's MCP endpoint needs),
        /// and Durable Functions Monitor in it
        /// </summary>
        public static IHostBuilder UseDurableFunctionsMonitorWithDurableTaskScheduler(this IHostBuilder hostBuilder, Action<DfmSettings> optionsBuilder = null)
        {
            return hostBuilder.ConfigureFunctionsWebApplication((HostBuilderContext builderContext, IFunctionsWorkerApplicationBuilder builder) =>
            {
                builder.UseDurableFunctionsMonitorWithDurableTaskScheduler(optionsBuilder);
            });
        }

        /// <summary>
        /// Custom routine for fetching Task Hub names. A connection to a scheduler is a connection to one
        /// task hub, so there is one name to report: the one the connection string carries, or else the one the
        /// app was told in TASKHUB_NAME. (DFM_HUB_NAME and host.json's hubName take precedence over this routine.)
        /// </summary>
        public static Task<IEnumerable<string>> GetTaskHubNames(string connName)
        {
            // DfMon hands over the name of the setting host.json's connectionStringName points at, which is the
            // one to look in first; the name this package resolves itself covers a host.json that says nothing
            string connectionString = null;
            foreach (var settingName in new[] { connName, GetConnectionStringName() })
            {
                string candidate = string.IsNullOrEmpty(settingName) ? null : Environment.GetEnvironmentVariable(settingName);
                if (TryGetTaskHubFromConnectionString(candidate) != null)
                {
                    connectionString = candidate;
                    break;
                }
            }

            return Task.FromResult<IEnumerable<string>>(new[] { ResolveTaskHubName(connectionString, Environment.GetEnvironmentVariable(TaskHubNameSettingName)) });
        }

        /// <summary>
        /// Custom routine for fetching the history of an orchestration, in the shape the other providers return it
        /// </summary>
        public static async Task<IEnumerable<HistoryEvent>> GetInstanceHistory(DurableTaskClient durableClient, string connName, string hubName, string instanceId)
        {
            return HistoryMapper.ToDfmHistory(await GetRawHistory(durableClient, instanceId)).ToList();
        }

        /// <summary>
        /// Custom routine for fetching the parent orchestration's id. The instance's own ExecutionStarted event
        /// names the instance that started it.
        /// </summary>
        public static async Task<string> GetParentInstanceId(DurableTaskClient durableClient, string connName, string hubName, string instanceId)
        {
            var started = (await GetRawHistory(durableClient, instanceId)).OfType<ExecutionStartedEvent>().FirstOrDefault();

            string parentInstanceId = started?.ParentInstance?.OrchestrationInstance?.InstanceId;

            return string.IsNullOrWhiteSpace(parentInstanceId) ? null : parentInstanceId;
        }

        /// <summary>
        /// Custom routine for the orchestrator episodes of an instance (the orchestrator lane of the Timeline)
        /// </summary>
        public static Task<IReadOnlyList<EpisodeMarker>> GetEpisodeMarkers(DurableTaskClient durableClient, string connName, string hubName, string instanceId)
        {
            return Aggregations.GetEpisodeMarkersAsync(durableClient, instanceId);
        }

        /// <summary>
        /// Custom routine for the sub-orchestrations of an instance. The history names all of them, so the list is complete.
        /// </summary>
        public static Task<ChildrenResult> GetChildren(DurableTaskClient durableClient, string connName, string hubName, string instanceId)
        {
            return Aggregations.GetChildrenAsync(durableClient, instanceId);
        }

        /// <summary>
        /// Custom routine for the task hub statistics: one bounded, filtered query of instances
        /// </summary>
        public static Task<StatsResult> GetStats(DurableTaskClient durableClient, string connName, string hubName, StatsQuery query, CancellationToken ct)
        {
            return Aggregations.GetStatsAsync(durableClient, query, ct);
        }

        /// <summary>
        /// Custom routine for the failures, grouped by orchestrator and error: one bounded, filtered query of failed instances
        /// </summary>
        public static Task<FailuresResult> GetFailures(DurableTaskClient durableClient, string connName, string hubName, FailuresQuery query, CancellationToken ct)
        {
            return Aggregations.GetFailuresAsync(durableClient, query, ct);
        }

        internal static async Task<IList<DurableTask.Core.History.HistoryEvent>> GetRawHistory(DurableTaskClient durableClient, string instanceId)
        {
            try
            {
                return await durableClient.GetOrchestrationHistoryAsync(instanceId);
            }
            catch (ArgumentException)
            {
                // The client's way of saying there is no such orchestration (or that it is an entity)
                return new List<DurableTask.Core.History.HistoryEvent>();
            }
        }

        /// <summary>
        /// The name of the app setting that holds the connection string: the one host.json names, unless the
        /// environment (the VS Code extension passes settings that way) overrides it.
        /// </summary>
        internal static string GetConnectionStringName()
        {
            string hostJson = null;
            try
            {
                string path = GetHostJsonPath();
                hostJson = File.Exists(path) ? File.ReadAllText(path) : null;
            }
            catch (Exception)
            {
                // No readable host.json is no reason to fail: the documented name is the default
            }

            return ResolveConnectionStringName(
                hostJson,
                Environment.GetEnvironmentVariable("AzureFunctionsJobHost__extensions__durableTask__storageProvider__connectionStringName")
            );
        }

        private static string GetHostJsonPath()
        {
            string assemblyLocation = System.Reflection.Assembly.GetExecutingAssembly().Location;

            // First the current folder, then its parent (a published app keeps its assemblies next to host.json,
            // a debug build one folder below)
            string result = Path.Combine(Path.GetDirectoryName(assemblyLocation), "host.json");

            return File.Exists(result) ? result : Path.Combine(Path.GetDirectoryName(Path.GetDirectoryName(assemblyLocation)), "host.json");
        }

        internal static string ResolveConnectionStringName(string hostJson, string environmentOverride)
        {
            if (!string.IsNullOrEmpty(environmentOverride))
            {
                return environmentOverride;
            }

            if (!string.IsNullOrWhiteSpace(hostJson))
            {
                try
                {
                    using var doc = JsonDocument.Parse(hostJson, new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });

                    if (doc.RootElement.TryGetProperty("extensions", out var extensions) &&
                        extensions.TryGetProperty("durableTask", out var durableTask) &&
                        durableTask.TryGetProperty("storageProvider", out var storageProvider) &&
                        storageProvider.TryGetProperty("connectionStringName", out var name) &&
                        name.ValueKind == JsonValueKind.String &&
                        !string.IsNullOrEmpty(name.GetString()))
                    {
                        return name.GetString();
                    }
                }
                catch (JsonException)
                {
                    // Not valid JSON: same as having no host.json
                }
            }

            return DefaultConnectionStringName;
        }

        /// <summary>
        /// The task hub a connection goes to: the connection string's TaskHub, else the setting, else 'default'
        /// </summary>
        internal static string ResolveTaskHubName(string connectionString, string taskHubSetting)
        {
            return TryGetTaskHubFromConnectionString(connectionString)
                ?? (string.IsNullOrWhiteSpace(taskHubSetting) ? DefaultTaskHubName : taskHubSetting.Trim());
        }

        /// <summary>
        /// The value of the TaskHub key of a connection string, or null when there is none
        /// </summary>
        internal static string TryGetTaskHubFromConnectionString(string connectionString)
        {
            if (string.IsNullOrEmpty(connectionString))
            {
                return null;
            }

            foreach (var part in connectionString.Split(';', StringSplitOptions.RemoveEmptyEntries))
            {
                int pos = part.IndexOf('=');
                if (pos > 0 && part.Substring(0, pos).Trim().Equals("TaskHub", StringComparison.OrdinalIgnoreCase))
                {
                    string value = part.Substring(pos + 1).Trim();
                    if (value.Length > 0)
                    {
                        return value;
                    }
                }
            }

            return null;
        }
    }
}
