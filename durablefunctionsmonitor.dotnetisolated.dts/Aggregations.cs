// Copyright (c) Viswanath Balusu.
// Licensed under the MIT license.

using DurableTask.Core.History;
using CoreHistoryEvent = DurableTask.Core.History.HistoryEvent;
using Microsoft.DurableTask.Client;

namespace DurableFunctionsMonitor.DotNetIsolated.Dts
{
    /// <summary>
    /// The questions DfMon asks beyond listing and history (statistics, failures, sub-orchestrations, the episodes of
    /// the orchestrator), answered from what the Durable Task Scheduler's client returns: a filtered, paged query of
    /// instances and the history of one instance. Every scan is bounded, and hitting its bound is reported, never hidden.
    /// The counting and the grouping themselves are core's pure StatsAggregator and FailuresAggregator, so every
    /// provider reaches the same numbers from the same rows.
    /// </summary>
    internal static class Aggregations
    {
        /// <summary>The bound of an instances scan when the caller sets none (the same as the other providers')</summary>
        internal const int DefaultScanCap = 50000;

        /// <summary>An orchestration with more direct sub-orchestrations than this is not a tree anyone can read</summary>
        internal const int MaxChildren = 500;

        /// <summary>How many children's statuses are asked for at the same time</summary>
        private const int ChildLookupParallelism = 8;

        // ---- statistics ----

        public static async Task<StatsResult> GetStatsAsync(DurableTaskClient durableClient, StatsQuery query, CancellationToken ct)
        {
            ArgumentNullException.ThrowIfNull(query);

            int cap = query.Cap > 0 ? query.Cap : DefaultScanCap;

            // The inputs and outputs are the big part of an instance and statistics never look at them
            var source = durableClient.GetAllInstancesAsync(new OrchestrationQuery
            {
                CreatedFrom = query.From,
                CreatedTo = query.To,
                FetchInputsAndOutputs = false
            });

            var (instances, truncated) = await ScanAsync(source, cap, ct);

            return StatsAggregator.Aggregate(instances.Select(ToInstanceRow), query, DateTimeOffset.UtcNow, truncated, cap);
        }

        internal static InstanceRowLite ToInstanceRow(OrchestrationMetadata metadata)
        {
            var updated = metadata.LastUpdatedAt;

            return new InstanceRowLite
            {
                InstanceId = metadata.InstanceId,
                Name = metadata.Name,
                RuntimeStatus = metadata.RuntimeStatus.ToString(),
                CreatedTime = metadata.CreatedAt,
                LastUpdatedTime = updated,

                // The scheduler does not tell when an instance ended: the last write to a finished one is that
                CompletedTime = metadata.IsCompleted ? updated : null
            };
        }

        // ---- failures ----

        public static async Task<FailuresResult> GetFailuresAsync(DurableTaskClient durableClient, FailuresQuery query, CancellationToken ct)
        {
            ArgumentNullException.ThrowIfNull(query);

            int cap = query.Cap > 0 ? query.Cap : DefaultScanCap;

            // The reason of a failure is part of what the scheduler returns with an instance's inputs and outputs
            var source = durableClient.GetAllInstancesAsync(new OrchestrationQuery
            {
                CreatedFrom = query.From,
                CreatedTo = query.To,
                Statuses = new[] { OrchestrationRuntimeStatus.Failed },
                FetchInputsAndOutputs = true
            });

            var (instances, truncated) = await ScanAsync(source, cap, ct);

            var result = FailuresAggregator.Group(instances.Select(ToFailedRow), truncated, cap);

            // A statement about the scan, not about the groups
            result.Scanned = instances.Count;

            return result;
        }

        internal static FailedInstanceRow ToFailedRow(OrchestrationMetadata metadata)
        {
            return new FailedInstanceRow
            {
                InstanceId = metadata.InstanceId,
                Name = metadata.Name,
                CreatedTime = metadata.CreatedAt,
                LastUpdatedTime = metadata.LastUpdatedAt,
                CompletedTime = metadata.IsCompleted ? metadata.LastUpdatedAt : null,
                Output = FailureText(metadata)
            };
        }

        /// <summary>
        /// The text the failure is grouped by: the exception's message (the type is a property of the class, not of
        /// the reason, and two classes with one message are one problem). An instance that carries no details keeps
        /// whatever output it has.
        /// </summary>
        internal static string FailureText(OrchestrationMetadata metadata)
        {
            var failure = metadata.FailureDetails;

            if (failure != null)
            {
                if (!string.IsNullOrWhiteSpace(failure.ErrorMessage))
                {
                    return failure.ErrorMessage;
                }

                if (!string.IsNullOrWhiteSpace(failure.ErrorType))
                {
                    return failure.ErrorType;
                }
            }

            return metadata.SerializedOutput;
        }

        // ---- children ----

        public static async Task<ChildrenResult> GetChildrenAsync(DurableTaskClient durableClient, string instanceId, CancellationToken ct = default)
        {
            var history = await ExtensionMethods.GetRawHistory(durableClient, instanceId);

            var childIds = ChildIdsOf(history);

            bool complete = childIds.Count <= MaxChildren;
            if (!complete)
            {
                childIds = childIds.Take(MaxChildren).ToList();
            }

            var children = new List<ChildInstance>();

            // A child the scheduler no longer knows (purged) is not listed
            foreach (var batch in childIds.Chunk(ChildLookupParallelism))
            {
                var found = await Task.WhenAll(batch.Select(id => durableClient.GetInstanceAsync(id, false, ct)));

                children.AddRange(found.Where(metadata => metadata != null).Select(ToChild));
            }

            return new ChildrenResult
            {
                // Oldest first, so the tree reads in the order the orchestrator started them; the id breaks ties
                Children = children.OrderBy(child => child.CreatedTime).ThenBy(child => child.InstanceId, StringComparer.Ordinal).ToList(),

                // The history names every sub-orchestration the orchestrator ever started, whatever it called them
                Complete = complete
            };
        }

        /// <summary>
        /// The instance ids of the sub-orchestrations a history started, in the order it started them
        /// </summary>
        internal static List<string> ChildIdsOf(IEnumerable<CoreHistoryEvent> history)
        {
            return history
                .OfType<SubOrchestrationInstanceCreatedEvent>()
                .Select(created => created.InstanceId)
                .Where(id => !string.IsNullOrEmpty(id))
                .Distinct(StringComparer.Ordinal)
                .ToList();
        }

        internal static ChildInstance ToChild(OrchestrationMetadata metadata)
        {
            return new ChildInstance
            {
                InstanceId = metadata.InstanceId,
                Name = metadata.Name,
                RuntimeStatus = metadata.RuntimeStatus.ToString(),
                CreatedTime = metadata.CreatedAt,
                LastUpdatedTime = metadata.LastUpdatedAt
            };
        }

        // ---- episodes ----

        public static async Task<IReadOnlyList<EpisodeMarker>> GetEpisodeMarkersAsync(DurableTaskClient durableClient, string instanceId)
        {
            return ToEpisodeMarkers(await ExtensionMethods.GetRawHistory(durableClient, instanceId));
        }

        /// <summary>
        /// The orchestrator episodes (one replay of the orchestrator function each) of a history, in chronological order.
        /// The last one is left open (End == null) when the orchestrator is running right now.
        /// </summary>
        internal static IReadOnlyList<EpisodeMarker> ToEpisodeMarkers(IEnumerable<CoreHistoryEvent> history)
        {
            var result = new List<EpisodeMarker>();
            DateTimeOffset? episodeStart = null;

            foreach (var evt in history)
            {
                if (evt is OrchestratorStartedEvent)
                {
                    if (episodeStart != null)
                    {
                        // An episode that never completed (the worker crashed mid-replay, say). It stays open,
                        // and the event that follows it opens the next one.
                        result.Add(new EpisodeMarker { Start = episodeStart.Value, End = null });
                    }

                    episodeStart = HistoryMapper.Utc(evt.Timestamp);
                }
                else if (evt is OrchestratorCompletedEvent && episodeStart != null)
                {
                    result.Add(new EpisodeMarker { Start = episodeStart.Value, End = HistoryMapper.Utc(evt.Timestamp) });

                    episodeStart = null;
                }
            }

            if (episodeStart != null)
            {
                result.Add(new EpisodeMarker { Start = episodeStart.Value, End = null });
            }

            return result;
        }

        // ---- the bounded scan ----

        /// <summary>
        /// Reads at most <paramref name="cap"/> instances. One more is read to tell whether there were more than that,
        /// which is what 'truncated' says - so a scan that ends exactly at the cap is not reported as cut short.
        /// </summary>
        internal static async Task<(List<OrchestrationMetadata> Instances, bool Truncated)> ScanAsync(IAsyncEnumerable<OrchestrationMetadata> source, int cap, CancellationToken ct)
        {
            var instances = new List<OrchestrationMetadata>();

            await foreach (var metadata in source.WithCancellation(ct))
            {
                if (instances.Count == cap)
                {
                    return (instances, true);
                }

                instances.Add(metadata);
            }

            return (instances, false);
        }
    }
}
