// Copyright (c) Viswanath Balusu.
// Licensed under the MIT license.

using System;
using System.Linq;
using DurableFunctionsMonitor.DotNetIsolated;
using DurableFunctionsMonitor.DotNetIsolated.Dts;
using DurableTask.Core;
using DurableTask.Core.History;
using Microsoft.Azure.Functions.Worker;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Moq;
using ExtensionMethods = DurableFunctionsMonitor.DotNetIsolated.Dts.ExtensionMethods;
using HistoryEvent = DurableTask.Core.History.HistoryEvent;

namespace durablefunctionsmonitor.dotnetisolated.core.tests
{
    /// <summary>
    /// The Durable Task Scheduler provider: which setting holds the connection string, which task hub a
    /// connection goes to, and how the scheduler's own history becomes the records the UI shows.
    /// </summary>
    [TestClass]
    public class DtsProviderTests
    {
        private static readonly DateTime T0 = new DateTime(2026, 12, 6, 10, 0, 0, DateTimeKind.Utc);

        // ---- connection string name ----

        [TestMethod]
        public void ConnectionStringNameDefaultsToTheDocumentedSetting()
        {
            Assert.AreEqual("DURABLE_TASK_SCHEDULER_CONNECTION_STRING", ExtensionMethods.ResolveConnectionStringName(null, null));
            Assert.AreEqual("DURABLE_TASK_SCHEDULER_CONNECTION_STRING", ExtensionMethods.ResolveConnectionStringName("   ", ""));
            Assert.AreEqual("DURABLE_TASK_SCHEDULER_CONNECTION_STRING", ExtensionMethods.ResolveConnectionStringName("{ not json", null));
            Assert.AreEqual("DURABLE_TASK_SCHEDULER_CONNECTION_STRING", ExtensionMethods.ResolveConnectionStringName("{\"version\":\"2.0\"}", null));
        }

        [TestMethod]
        public void ConnectionStringNameIsReadFromHostJson()
        {
            string hostJson = @"{
              // comments and trailing commas are fine in host.json
              ""version"": ""2.0"",
              ""extensions"": { ""durableTask"": { ""storageProvider"": { ""type"": ""azureManaged"", ""connectionStringName"": ""MY_DTS"", } } }
            }";

            Assert.AreEqual("MY_DTS", ExtensionMethods.ResolveConnectionStringName(hostJson, null));
        }

        [TestMethod]
        public void ConnectionStringNameOverrideFromTheEnvironmentWins()
        {
            string hostJson = @"{ ""extensions"": { ""durableTask"": { ""storageProvider"": { ""connectionStringName"": ""MY_DTS"" } } } }";

            Assert.AreEqual("FROM_ENV", ExtensionMethods.ResolveConnectionStringName(hostJson, "FROM_ENV"));
        }

        // ---- task hub name ----

        [DataTestMethod]
        [DataRow("Endpoint=http://localhost:8080;TaskHub=emulatorhub;Authentication=None", null, "emulatorhub")]
        [DataRow("Endpoint=http://localhost:8080;taskhub=lower;Authentication=None", "ignored", "lower")]
        [DataRow("TaskHub = spaced ;Endpoint=https://x.westus.durabletask.io", null, "spaced")]
        [DataRow("Endpoint=https://x.westus.durabletask.io;Authentication=ManagedIdentity", "from-setting", "from-setting")]
        [DataRow("Endpoint=https://x.westus.durabletask.io;TaskHub=;Authentication=None", "from-setting", "from-setting")]
        [DataRow("Endpoint=https://x.westus.durabletask.io", null, "default")]
        [DataRow(null, null, "default")]
        [DataRow("", "  ", "default")]
        public void TaskHubNameComesFromTheConnectionStringThenTheSettingThenDefault(string connectionString, string setting, string expected)
        {
            Assert.AreEqual(expected, ExtensionMethods.ResolveTaskHubName(connectionString, setting));
        }

        [TestMethod]
        public async System.Threading.Tasks.Task TaskHubNamesRoutineLooksInTheSettingDfMonHandsOver()
        {
            const string setting = "DTS_TEST_CONN_FOR_TASKHUB_NAMES";
            Environment.SetEnvironmentVariable(setting, "Endpoint=http://localhost:8080;TaskHub=from-conn;Authentication=None");
            Environment.SetEnvironmentVariable(ExtensionMethods.TaskHubNameSettingName, "from-setting");
            try
            {
                var names = (await ExtensionMethods.GetTaskHubNames(setting)).ToList();

                CollectionAssert.AreEqual(new[] { "from-conn" }, names);
            }
            finally
            {
                Environment.SetEnvironmentVariable(setting, null);
                Environment.SetEnvironmentVariable(ExtensionMethods.TaskHubNameSettingName, null);
            }
        }

        [TestMethod]
        public async System.Threading.Tasks.Task TaskHubNamesRoutineFallsBackToTheTaskHubSetting()
        {
            Environment.SetEnvironmentVariable(ExtensionMethods.TaskHubNameSettingName, "from-setting");
            try
            {
                // Neither named setting exists, so there is no connection string to read a TaskHub from
                var names = (await ExtensionMethods.GetTaskHubNames("DTS_TEST_SETTING_THAT_DOES_NOT_EXIST")).ToList();

                CollectionAssert.AreEqual(new[] { "from-setting" }, names);
            }
            finally
            {
                Environment.SetEnvironmentVariable(ExtensionMethods.TaskHubNameSettingName, null);
            }
        }

        // ---- wiring ----

        [TestMethod]
        public void WiringReportsOnlyWhatTheSchedulerCanAnswer()
        {
            // Arrange: the real wiring, driven through a builder that only keeps what DfMon registers
            var services = new ServiceCollection();
            var builder = new Mock<IFunctionsWorkerApplicationBuilder>();
            builder.SetupGet(b => b.Services).Returns(services);

            // Act
            builder.Object.UseDurableFunctionsMonitorWithDurableTaskScheduler(settings => settings.Mode = DfmMode.ReadOnly);

            // Assert
            using var provider = services.BuildServiceProvider();
            var ext = provider.GetRequiredService<DfmExtensionPoints>();
            var settingsFromContainer = provider.GetRequiredService<DfmSettings>();

            Assert.AreEqual("DurableTaskScheduler", ext.ProviderName);
            Assert.AreEqual(DfmMode.ReadOnly, settingsFromContainer.Mode, "the caller's settings callback must run");

            Assert.IsNotNull(ext.GetInstanceHistoryRoutine);
            Assert.IsNotNull(ext.GetParentInstanceIdRoutine);
            Assert.IsNotNull(ext.GetTaskHubNamesRoutine);

            Assert.IsNull(ext.ListInstancesRoutine, "the Azure Storage Instances table does not exist here");
            Assert.IsNull(ext.GetHistoryEventInputRoutine);
            Assert.IsNull(ext.UpdateHistoryEventInputRoutine);
            Assert.IsNull(ext.TruncateHistoryRoutine);
            Assert.IsNotNull(ext.GetEpisodeMarkersRoutine);
            Assert.IsNotNull(ext.GetStatsRoutine);
            Assert.IsNotNull(ext.GetChildrenRoutine);
            Assert.IsNotNull(ext.GetFailuresRoutine);

            Assert.IsNull(ext.GetInstanceRowInfoRoutine, "the scheduler tells neither an execution id nor a history size");
            Assert.IsNull(ext.GetStorageHealthRoutine);
            Assert.IsNull(ext.WriteAuditRecordRoutine);
            Assert.IsNull(ext.ReadAuditRecordsRoutine);

            var capabilities = Capabilities.Compute(settingsFromContainer, ext, DfmMode.Normal);
            Assert.IsTrue(capabilities.Stats);
            Assert.IsTrue(capabilities.Failures);
            Assert.IsTrue(capabilities.Children);
            Assert.IsTrue(capabilities.EpisodeMarkers);
            Assert.IsFalse(capabilities.StorageHealth);
            Assert.IsFalse(capabilities.UpdateInput);
            Assert.IsFalse(capabilities.TruncateHistory);
            Assert.IsFalse(capabilities.Audit);
        }

        // ---- history ----

        [TestMethod]
        public void ScheduledTaskIsMergedWithItsCompletion()
        {
            var scheduled = new TaskScheduledEvent(5, "Hello", null, "\"Tokyo\"") { Timestamp = T0 };
            var completed = new TaskCompletedEvent(-1, 5, "\"Hello Tokyo\"") { Timestamp = T0.AddSeconds(2) };

            var result = HistoryMapper.ToDfmHistory(new HistoryEvent[] { scheduled, completed }).ToList();

            Assert.AreEqual(1, result.Count, "the completion must not be shown on its own");
            var evt = result[0];
            Assert.AreEqual("TaskCompleted", evt.EventType);
            Assert.AreEqual(5, evt.EventId);
            Assert.AreEqual("Hello", evt.Name);
            Assert.AreEqual("\"Tokyo\"", evt.Input);
            Assert.AreEqual("\"Hello Tokyo\"", evt.Result);
            Assert.AreEqual(T0, evt.ScheduledTime?.UtcDateTime);
            Assert.AreEqual(T0.AddSeconds(2), evt.Timestamp.UtcDateTime);
            Assert.AreEqual(2000d, evt.DurationInMs);
            Assert.AreEqual(0, evt.SequenceNumber, "the scheduler does not number its history rows: the position of the event that scheduled the task is its number");
        }

        [TestMethod]
        public void ScheduledTaskWithoutCompletionStaysAsScheduled()
        {
            var scheduled = new TaskScheduledEvent(3, "Slow", null, null) { Timestamp = T0 };

            var evt = HistoryMapper.ToDfmHistory(new HistoryEvent[] { scheduled }).Single();

            Assert.AreEqual("TaskScheduled", evt.EventType);
            Assert.IsNull(evt.ScheduledTime);
            Assert.IsNull(evt.Result);
        }

        [TestMethod]
        public void FailedTaskCarriesTheExceptionInDetails()
        {
            var scheduled = new TaskScheduledEvent(1, "Boom", null, null) { Timestamp = T0 };
            var failed = new TaskFailedEvent(-1, 1, "reason", "details", new FailureDetails("System.InvalidOperationException", "it broke", "at Foo()", null, true)) { Timestamp = T0.AddSeconds(1) };

            var evt = HistoryMapper.ToDfmHistory(new HistoryEvent[] { scheduled, failed }).Single();

            Assert.AreEqual("TaskFailed", evt.EventType);
            StringAssert.StartsWith(evt.Details, "System.InvalidOperationException: it broke");
            StringAssert.Contains(evt.Details, "at Foo()");
        }

        [TestMethod]
        public void FailureWithoutDetailsFallsBackToDetailsThenReason()
        {
            Assert.AreEqual("the details", HistoryMapper.FormatFailure(null, "the reason", "the details"));
            Assert.AreEqual("the reason", HistoryMapper.FormatFailure(null, "the reason", null));
            Assert.IsNull(HistoryMapper.FormatFailure(null, null, null));
        }

        [TestMethod]
        public void SubOrchestrationIsMergedAndKeepsItsInstanceId()
        {
            var created = new SubOrchestrationInstanceCreatedEvent(7) { Name = "Child", InstanceId = "child-1", Input = "1", Timestamp = T0 };
            var completed = new SubOrchestrationInstanceCompletedEvent(-1, 7, "2") { Timestamp = T0.AddSeconds(5) };

            var evt = HistoryMapper.ToDfmHistory(new HistoryEvent[] { created, completed }).Single();

            Assert.AreEqual("SubOrchestrationInstanceCompleted", evt.EventType);
            Assert.AreEqual("Child", evt.Name);
            Assert.AreEqual("child-1", evt.SubOrchestrationId);
            Assert.AreEqual("2", evt.Result);
            Assert.AreEqual(5000d, evt.DurationInMs);
        }

        [TestMethod]
        public void ExecutionEndedReportsHowLongItTookAndItsStatusName()
        {
            var started = new ExecutionStartedEvent(-1, "\"in\"") { Name = "Orch", Timestamp = T0 };
            var completed = new ExecutionCompletedEvent(9, "\"out\"", OrchestrationStatus.Completed) { Timestamp = T0.AddSeconds(10) };
            var failed = new ExecutionCompletedEvent(10, null, OrchestrationStatus.Failed) { Timestamp = T0.AddSeconds(11) };
            var continued = new ExecutionCompletedEvent(11, "\"next\"", OrchestrationStatus.ContinuedAsNew) { Timestamp = T0.AddSeconds(12) };

            var result = HistoryMapper.ToDfmHistory(new HistoryEvent[] { started, completed, failed, continued }).ToList();

            Assert.AreEqual("ExecutionStarted", result[0].EventType);
            Assert.AreEqual("Orch", result[0].Name);
            Assert.AreEqual("\"in\"", result[0].Input);

            Assert.AreEqual("ExecutionCompleted", result[1].EventType);
            Assert.AreEqual("\"out\"", result[1].Result);
            Assert.AreEqual(10000d, result[1].DurationInMs);

            Assert.AreEqual("ExecutionFailed", result[2].EventType);
            Assert.AreEqual("ContinueAsNew", result[3].EventType);
        }

        [TestMethod]
        public void TimersAndExternalEventsAreShownWithTheirOwnFields()
        {
            var fireAt = T0.AddMinutes(1);
            var timerCreated = new TimerCreatedEvent(2) { FireAt = fireAt, Timestamp = T0 };
            var timerFired = new TimerFiredEvent(-1) { TimerId = 2, FireAt = fireAt, Timestamp = fireAt };
            var raised = new EventRaisedEvent(-1, "\"payload\"") { Name = "Approval", Timestamp = T0.AddSeconds(30) };
            var sent = new EventSentEvent(4) { InstanceId = "other", Name = "Ping", Input = "\"x\"", Timestamp = T0.AddSeconds(31) };

            var result = HistoryMapper.ToDfmHistory(new HistoryEvent[] { timerCreated, timerFired, raised, sent }).ToList();

            Assert.AreEqual(4, result.Count);
            Assert.AreEqual(fireAt, result[0].FireAt?.UtcDateTime);
            Assert.AreEqual(2, result[1].TimerId);
            Assert.AreEqual("Approval", result[2].Name);
            Assert.AreEqual("\"payload\"", result[2].Input);
            Assert.AreEqual("other", result[3].SubOrchestrationId);
        }

        [TestMethod]
        public void EpisodeMarkersAreNotShownAsEvents()
        {
            var events = new HistoryEvent[]
            {
                new OrchestratorStartedEvent(-1) { Timestamp = T0 },
                new ExecutionStartedEvent(-1, null) { Name = "Orch", Timestamp = T0 },
                new OrchestratorCompletedEvent(-1) { Timestamp = T0.AddSeconds(1) }
            };

            var result = HistoryMapper.ToDfmHistory(events).ToList();

            Assert.AreEqual(1, result.Count);
            Assert.AreEqual("ExecutionStarted", result[0].EventType);
        }

        [TestMethod]
        public void UnspecifiedTimestampsAreTreatedAsUtc()
        {
            var scheduled = new TaskScheduledEvent(1, "A", null, null) { Timestamp = DateTime.SpecifyKind(T0, DateTimeKind.Unspecified) };

            var evt = HistoryMapper.ToDfmHistory(new HistoryEvent[] { scheduled }).Single();

            Assert.AreEqual(TimeSpan.Zero, evt.Timestamp.Offset);
            Assert.AreEqual(T0, evt.Timestamp.UtcDateTime);
        }
    }
}
