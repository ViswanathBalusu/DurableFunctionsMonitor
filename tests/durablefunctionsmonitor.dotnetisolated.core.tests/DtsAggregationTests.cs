// Copyright (c) Viswanath Balusu.
// Licensed under the MIT license.

using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using DurableFunctionsMonitor.DotNetIsolated;
using DurableFunctionsMonitor.DotNetIsolated.Dts;
using DurableTask.Core.History;
using Microsoft.DurableTask;
using Microsoft.DurableTask.Client;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Moq;
using CoreHistoryEvent = DurableTask.Core.History.HistoryEvent;
using ExtensionMethods = DurableFunctionsMonitor.DotNetIsolated.Dts.ExtensionMethods;

namespace durablefunctionsmonitor.dotnetisolated.core.tests
{
    /// <summary>
    /// What the Durable Task Scheduler provider answers beyond listing and history - statistics, failures,
    /// sub-orchestrations and the orchestrator's episodes - and how the history's events get their numbers.
    /// </summary>
    [TestClass]
    public class DtsAggregationTests
    {
        private static readonly DateTime T0 = new DateTime(2026, 12, 6, 10, 0, 0, DateTimeKind.Utc);

        private static OrchestrationMetadata Instance(
            string id,
            string name,
            OrchestrationRuntimeStatus status,
            DateTime created,
            DateTime? updated = null,
            string output = null,
            TaskFailureDetails failure = null)
        {
            return new OrchestrationMetadata(name, id)
            {
                RuntimeStatus = status,
                CreatedAt = new DateTimeOffset(created),
                LastUpdatedAt = new DateTimeOffset(updated ?? created),
                SerializedOutput = output,
                FailureDetails = failure
            };
        }

        // A client whose query answers in pages of two, the way the service pages, and remembers what it was asked
        private static Mock<DurableTaskClient> ClientListing(IReadOnlyList<OrchestrationMetadata> instances, Action<OrchestrationQuery> onQuery = null)
        {
            var client = new Mock<DurableTaskClient>("test");

            client.Setup(c => c.GetAllInstancesAsync(It.IsAny<OrchestrationQuery>()))
                .Returns((OrchestrationQuery query) =>
                {
                    onQuery?.Invoke(query);

                    return Pageable.Create<OrchestrationMetadata>((continuation, pageSize, ct) =>
                    {
                        int skip = continuation == null ? 0 : int.Parse(continuation);
                        var page = instances.Skip(skip).Take(2).ToList();
                        string next = skip + 2 < instances.Count ? (skip + 2).ToString() : null;

                        return Task.FromResult(new Page<OrchestrationMetadata>(page, next));
                    });
                });

            return client;
        }

        // ---- sequence numbers and the events the history now shows ----

        [TestMethod]
        public void EventsAreNumberedByTheirPositionInTheHistory()
        {
            var events = new CoreHistoryEvent[]
            {
                new OrchestratorStartedEvent(-1) { Timestamp = T0 },
                new ExecutionStartedEvent(-1, "\"in\"") { Name = "Orch", Timestamp = T0 },
                new TaskScheduledEvent(0, "A", null, null) { Timestamp = T0 },
                new OrchestratorCompletedEvent(-1) { Timestamp = T0 },
                new TaskCompletedEvent(-1, 0, "\"r\"") { Timestamp = T0.AddSeconds(1) },
                new TimerCreatedEvent(1) { FireAt = T0.AddMinutes(1), Timestamp = T0.AddSeconds(2) }
            };

            var result = HistoryMapper.ToDfmHistory(events).ToList();

            CollectionAssert.AreEqual(
                new long?[] { 1, 2, 5 },
                result.Select(e => e.SequenceNumber).ToArray(),
                "a merged event keeps the position of the event that scheduled it; the bookkeeping events take positions too, so the numbers do not shift when one is added");
        }

        [TestMethod]
        public void SuspendResumeAndRewindAreShownWithTheirReason()
        {
            var events = new CoreHistoryEvent[]
            {
                new ExecutionSuspendedEvent(-1, "pause") { Timestamp = T0 },
                new ExecutionResumedEvent(-1, "go") { Timestamp = T0.AddSeconds(1) },
                new ExecutionRewoundEvent(-1, "try again") { Timestamp = T0.AddSeconds(2) }
            };

            var result = HistoryMapper.ToDfmHistory(events).ToList();

            CollectionAssert.AreEqual(new[] { "ExecutionSuspended", "ExecutionResumed", "ExecutionRewound" }, result.Select(e => e.EventType).ToArray());
            CollectionAssert.AreEqual(new[] { "pause", "go", "try again" }, result.Select(e => e.Input).ToArray());
        }

        // ---- episodes ----

        [TestMethod]
        public void EpisodesArePairsOfStartAndCompletion()
        {
            var events = new CoreHistoryEvent[]
            {
                new OrchestratorStartedEvent(-1) { Timestamp = T0 },
                new ExecutionStartedEvent(-1, null) { Name = "Orch", Timestamp = T0 },
                new OrchestratorCompletedEvent(-1) { Timestamp = T0.AddSeconds(1) },
                new OrchestratorStartedEvent(-1) { Timestamp = T0.AddSeconds(5) },
                new OrchestratorCompletedEvent(-1) { Timestamp = T0.AddSeconds(6) }
            };

            var markers = Aggregations.ToEpisodeMarkers(events);

            Assert.AreEqual(2, markers.Count);
            Assert.AreEqual(T0, markers[0].Start.UtcDateTime);
            Assert.AreEqual(T0.AddSeconds(1), markers[0].End?.UtcDateTime);
            Assert.AreEqual(T0.AddSeconds(5), markers[1].Start.UtcDateTime);
            Assert.AreEqual(T0.AddSeconds(6), markers[1].End?.UtcDateTime);
        }

        [TestMethod]
        public void TheEpisodeRunningRightNowIsLeftOpen()
        {
            var events = new CoreHistoryEvent[]
            {
                new OrchestratorStartedEvent(-1) { Timestamp = T0 },
                new OrchestratorCompletedEvent(-1) { Timestamp = T0.AddSeconds(1) },
                new OrchestratorStartedEvent(-1) { Timestamp = T0.AddSeconds(5) }
            };

            var markers = Aggregations.ToEpisodeMarkers(events);

            Assert.AreEqual(2, markers.Count);
            Assert.IsNull(markers[1].End);
        }

        [TestMethod]
        public void AnEpisodeThatNeverCompletedStaysOpenAndTheNextOneStartsFresh()
        {
            var events = new CoreHistoryEvent[]
            {
                new OrchestratorStartedEvent(-1) { Timestamp = T0 },
                new OrchestratorStartedEvent(-1) { Timestamp = T0.AddSeconds(5) },
                new OrchestratorCompletedEvent(-1) { Timestamp = T0.AddSeconds(6) }
            };

            var markers = Aggregations.ToEpisodeMarkers(events);

            Assert.AreEqual(2, markers.Count);
            Assert.IsNull(markers[0].End);
            Assert.AreEqual(T0.AddSeconds(5), markers[1].Start.UtcDateTime);
            Assert.AreEqual(T0.AddSeconds(6), markers[1].End?.UtcDateTime);
        }

        [TestMethod]
        public void ACompletionWithoutAStartIsIgnoredAndAHistoryWithoutEpisodesHasNone()
        {
            Assert.AreEqual(0, Aggregations.ToEpisodeMarkers(new CoreHistoryEvent[] { new OrchestratorCompletedEvent(-1) { Timestamp = T0 } }).Count);
            Assert.AreEqual(0, Aggregations.ToEpisodeMarkers(Array.Empty<CoreHistoryEvent>()).Count);
        }

        // ---- children ----

        [TestMethod]
        public void ChildIdsAreTheSubOrchestrationsInTheOrderTheyWereStartedWithoutRepeats()
        {
            var events = new CoreHistoryEvent[]
            {
                new SubOrchestrationInstanceCreatedEvent(1) { Name = "C", InstanceId = "child-b" },
                new TaskScheduledEvent(2, "Act", null, null),
                new SubOrchestrationInstanceCreatedEvent(3) { Name = "C", InstanceId = "child-a" },
                new SubOrchestrationInstanceCreatedEvent(4) { Name = "C", InstanceId = "child-b" },
                new SubOrchestrationInstanceCreatedEvent(5) { Name = "C", InstanceId = "" }
            };

            CollectionAssert.AreEqual(new[] { "child-b", "child-a" }, Aggregations.ChildIdsOf(events));
        }

        [TestMethod]
        public async Task ChildrenAreLookedUpByTheirIdsAndTheListIsComplete()
        {
            var history = new CoreHistoryEvent[]
            {
                new SubOrchestrationInstanceCreatedEvent(1) { Name = "Child", InstanceId = "late" },
                new SubOrchestrationInstanceCreatedEvent(2) { Name = "Child", InstanceId = "early" },
                new SubOrchestrationInstanceCreatedEvent(3) { Name = "Child", InstanceId = "purged" }
            };

            var client = new Mock<DurableTaskClient>("test");
            client.Setup(c => c.GetOrchestrationHistoryAsync("parent", It.IsAny<CancellationToken>())).ReturnsAsync(history);
            client.Setup(c => c.GetInstanceAsync("late", false, It.IsAny<CancellationToken>()))
                .ReturnsAsync(Instance("late", "Child", OrchestrationRuntimeStatus.Running, T0.AddSeconds(5)));
            client.Setup(c => c.GetInstanceAsync("early", false, It.IsAny<CancellationToken>()))
                .ReturnsAsync(Instance("early", "Child", OrchestrationRuntimeStatus.Completed, T0, T0.AddSeconds(2)));
            client.Setup(c => c.GetInstanceAsync("purged", false, It.IsAny<CancellationToken>())).ReturnsAsync((OrchestrationMetadata)null);

            var result = await ExtensionMethods.GetChildren(client.Object, "conn", "hub", "parent");

            CollectionAssert.AreEqual(new[] { "early", "late" }, result.Children.Select(c => c.InstanceId).ToArray(), "oldest first, and a purged child is not listed");
            Assert.AreEqual("Completed", result.Children[0].RuntimeStatus);
            Assert.AreEqual(T0.AddSeconds(2), result.Children[0].LastUpdatedTime.UtcDateTime);
            Assert.IsTrue(result.Complete, "the history names every sub-orchestration, whatever it was called");
        }

        [TestMethod]
        public async Task ANonexistentInstanceHasNoChildren()
        {
            var client = new Mock<DurableTaskClient>("test");
            client.Setup(c => c.GetOrchestrationHistoryAsync("nope", It.IsAny<CancellationToken>())).ThrowsAsync(new ArgumentException("no such instance"));

            var result = await ExtensionMethods.GetChildren(client.Object, "conn", "hub", "nope");

            Assert.AreEqual(0, result.Children.Count);
        }

        [TestMethod]
        public async Task ANonexistentInstanceHasNoEpisodes()
        {
            var client = new Mock<DurableTaskClient>("test");
            client.Setup(c => c.GetOrchestrationHistoryAsync("nope", It.IsAny<CancellationToken>())).ThrowsAsync(new ArgumentException("no such instance"));

            Assert.AreEqual(0, (await ExtensionMethods.GetEpisodeMarkers(client.Object, "conn", "hub", "nope")).Count);
        }

        // ---- the bounded scan ----

        private static async IAsyncEnumerable<OrchestrationMetadata> Many(int count)
        {
            for (int i = 0; i < count; i++)
            {
                await Task.Yield();
                yield return Instance("i" + i, "Orch", OrchestrationRuntimeStatus.Completed, T0);
            }
        }

        [TestMethod]
        public async Task AScanThatEndsExactlyAtTheCapIsNotReportedAsCutShort()
        {
            var (instances, truncated) = await Aggregations.ScanAsync(Many(3), 3, CancellationToken.None);

            Assert.AreEqual(3, instances.Count);
            Assert.IsFalse(truncated);
        }

        [TestMethod]
        public async Task AScanPastTheCapStopsAtItAndSaysSo()
        {
            var (instances, truncated) = await Aggregations.ScanAsync(Many(4), 3, CancellationToken.None);

            Assert.AreEqual(3, instances.Count);
            Assert.IsTrue(truncated);
        }

        [TestMethod]
        public async Task AnEmptyScanIsEmpty()
        {
            var (instances, truncated) = await Aggregations.ScanAsync(Many(0), 3, CancellationToken.None);

            Assert.AreEqual(0, instances.Count);
            Assert.IsFalse(truncated);
        }

        // ---- statistics ----

        [TestMethod]
        public void AFinishedInstanceEndedWhenItWasLastWritten()
        {
            var done = Aggregations.ToInstanceRow(Instance("a", "Orch", OrchestrationRuntimeStatus.Completed, T0, T0.AddSeconds(3)));
            var going = Aggregations.ToInstanceRow(Instance("b", "Orch", OrchestrationRuntimeStatus.Running, T0, T0.AddSeconds(3)));

            Assert.AreEqual("Completed", done.RuntimeStatus);
            Assert.AreEqual(T0.AddSeconds(3), done.CompletedTime?.UtcDateTime);
            Assert.AreEqual(T0, done.CreatedTime.UtcDateTime);
            Assert.IsNull(going.CompletedTime);
            Assert.AreEqual("Running", going.RuntimeStatus);
        }

        [TestMethod]
        public async Task StatsCountTheInstancesOfTheRangeThroughTheClientsPages()
        {
            var instances = new[]
            {
                Instance("a", "Orch", OrchestrationRuntimeStatus.Completed, T0.AddMinutes(1), T0.AddMinutes(2)),
                Instance("b", "Orch", OrchestrationRuntimeStatus.Failed, T0.AddMinutes(3), T0.AddMinutes(4)),
                Instance("c", "Other", OrchestrationRuntimeStatus.Completed, T0.AddMinutes(5), T0.AddMinutes(6)),
                Instance("d", "Orch", OrchestrationRuntimeStatus.Running, T0.AddMinutes(7))
            };
            OrchestrationQuery asked = null;
            var client = ClientListing(instances, q => asked = q);
            var query = new StatsQuery { From = new DateTimeOffset(T0), To = new DateTimeOffset(T0.AddMinutes(10)), Bins = 2, Cap = 100 };

            var result = await ExtensionMethods.GetStats(client.Object, "conn", "hub", query, CancellationToken.None);

            Assert.AreEqual(query.From, asked.CreatedFrom, "the range is the service's to filter");
            Assert.AreEqual(query.To, asked.CreatedTo);
            Assert.IsFalse(asked.FetchInputsAndOutputs, "statistics never look at inputs and outputs");
            Assert.AreEqual(4, result.Totals[StatsAggregator.AllKey]);
            Assert.IsFalse(result.Partial);
            Assert.AreEqual(100, result.Cap);
        }

        [TestMethod]
        public async Task StatsReportHonestlyThatTheCapWasHit()
        {
            var instances = Enumerable.Range(0, 5).Select(i => Instance("i" + i, "Orch", OrchestrationRuntimeStatus.Completed, T0.AddMinutes(i))).ToList();
            var client = ClientListing(instances);
            var query = new StatsQuery { From = new DateTimeOffset(T0), To = new DateTimeOffset(T0.AddHours(1)), Cap = 3 };

            var result = await ExtensionMethods.GetStats(client.Object, "conn", "hub", query, CancellationToken.None);

            Assert.IsTrue(result.Partial);
            Assert.AreEqual(3, result.Totals[StatsAggregator.AllKey]);
            Assert.AreEqual(3, result.Cap);
        }

        [TestMethod]
        public async Task StatsWithoutACapScanTheDefaultNumberOfInstances()
        {
            var client = ClientListing(Array.Empty<OrchestrationMetadata>());
            var query = new StatsQuery { From = new DateTimeOffset(T0), To = new DateTimeOffset(T0.AddHours(1)), Cap = 0 };

            var result = await ExtensionMethods.GetStats(client.Object, "conn", "hub", query, CancellationToken.None);

            Assert.AreEqual(Aggregations.DefaultScanCap, result.Cap);
        }

        // ---- failures ----

        [TestMethod]
        public void AFailureIsGroupedByItsMessageNotByItsExceptionType()
        {
            var failure = new TaskFailureDetails("System.InvalidOperationException", "it broke", "at Foo()", null, null);

            Assert.AreEqual("it broke", Aggregations.FailureText(Instance("a", "Orch", OrchestrationRuntimeStatus.Failed, T0, failure: failure)));
        }

        [TestMethod]
        public void AFailureWithoutAMessageIsGroupedByItsTypeAndOneWithoutDetailsByItsOutput()
        {
            var typeOnly = new TaskFailureDetails("System.TimeoutException", "", null, null, null);

            Assert.AreEqual("System.TimeoutException", Aggregations.FailureText(Instance("a", "Orch", OrchestrationRuntimeStatus.Failed, T0, failure: typeOnly)));
            Assert.AreEqual("\"out\"", Aggregations.FailureText(Instance("b", "Orch", OrchestrationRuntimeStatus.Failed, T0, output: "\"out\"")));
        }

        [TestMethod]
        public async Task FailuresAreGroupedByOrchestratorAndErrorAcrossTheClientsPages()
        {
            TaskFailureDetails Boom(string id) => new TaskFailureDetails("System.Exception", $"order {id} was rejected", null, null, null);

            var instances = new[]
            {
                Instance("o1", "Checkout", OrchestrationRuntimeStatus.Failed, T0.AddMinutes(1), failure: Boom("1001")),
                Instance("o2", "Checkout", OrchestrationRuntimeStatus.Failed, T0.AddMinutes(2), failure: Boom("2002")),
                Instance("o3", "Checkout", OrchestrationRuntimeStatus.Failed, T0.AddMinutes(3), failure: new TaskFailureDetails("System.Exception", "card declined", null, null, null)),
                Instance("o4", "Refund", OrchestrationRuntimeStatus.Failed, T0.AddMinutes(4), failure: Boom("3003"))
            };
            OrchestrationQuery asked = null;
            var client = ClientListing(instances, q => asked = q);
            var query = new FailuresQuery { From = new DateTimeOffset(T0), To = new DateTimeOffset(T0.AddHours(1)), Cap = 100 };

            var result = await ExtensionMethods.GetFailures(client.Object, "conn", "hub", query, CancellationToken.None);

            CollectionAssert.AreEqual(new[] { OrchestrationRuntimeStatus.Failed }, asked.Statuses?.ToArray(), "only failed instances are asked for");
            Assert.IsTrue(asked.FetchInputsAndOutputs, "the reason comes with the instance's details");
            Assert.AreEqual(4, result.Scanned);
            Assert.IsFalse(result.Partial);

            // The same message with another number is the same problem; the same message under another orchestrator is not
            var checkoutRejected = result.Groups.Single(g => g.Name == "Checkout" && g.Count == 2);
            Assert.AreEqual("o2", checkoutRejected.Instances[0].InstanceId, "newest first");
            Assert.AreEqual(3, result.Groups.Count);
        }

        [TestMethod]
        public async Task FailuresReportHonestlyThatTheCapWasHit()
        {
            var instances = Enumerable.Range(0, 5)
                .Select(i => Instance("f" + i, "Orch", OrchestrationRuntimeStatus.Failed, T0.AddMinutes(i), failure: new TaskFailureDetails("E", "bad", null, null, null)))
                .ToList();
            var client = ClientListing(instances);
            var query = new FailuresQuery { From = new DateTimeOffset(T0), To = new DateTimeOffset(T0.AddHours(1)), Cap = 3 };

            var result = await ExtensionMethods.GetFailures(client.Object, "conn", "hub", query, CancellationToken.None);

            Assert.IsTrue(result.Partial);
            Assert.AreEqual(3, result.Scanned);
        }
    }
}
