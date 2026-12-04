// Copyright (c) Microsoft Corporation.
// Licensed under the MIT license.

using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using DurableFunctionsMonitor.DotNetIsolated;
using DurableFunctionsMonitor.DotNetIsolated.Mcp;
using Microsoft.Azure.Functions.Worker;
using Microsoft.DurableTask.Client;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace durablefunctionsmonitor.dotnetisolated.core.tests
{
    /// <summary>
    /// Tool calls end to end, short of the worker host: the tool builds the API request, the API function runs
    /// in-process, its answer becomes the tool result - and a tool that writes is authorized and audited as
    /// the API route it stands for.
    /// </summary>
    [TestClass]
    public class McpToolRunnerTests
    {
        private const string HubName = "Hub";

        private DfmSettings _settings;
        private DfmExtensionPoints _extensionPoints;
        private RecordingClient _client;
        private McpTestFunctionContext _context;
        private readonly List<AuditRecord> _audit = new();

        [TestInitialize]
        public void TestInit()
        {
            // DisableAuthentication stands for 'the caller is who the middleware said': the nonce path of Auth
            this._settings = new DfmSettings { DisableAuthentication = true, AuditEnabled = true, Mode = DfmMode.Normal };

            this._audit.Clear();

            this._extensionPoints = new DfmExtensionPoints
            {
                WriteAuditRecordRoutine = (connEnvVariableName, hubName, record) =>
                {
                    lock (this._audit)
                    {
                        this._audit.Add(record);
                    }

                    return Task.CompletedTask;
                },

                ListInstancesRoutine = (client, connEnvVariableName, hubName, query, readToEnd) => Listing(
                    new OrchestrationMetadata("Orchestrator", "order-1") { CreatedAt = DateTimeOffset.UtcNow.AddMinutes(-2), LastUpdatedAt = DateTimeOffset.UtcNow, RuntimeStatus = OrchestrationRuntimeStatus.Failed },
                    new OrchestrationMetadata("Orchestrator", "order-2") { CreatedAt = DateTimeOffset.UtcNow.AddMinutes(-1), LastUpdatedAt = DateTimeOffset.UtcNow, RuntimeStatus = OrchestrationRuntimeStatus.Completed })
            };

            this._client = new RecordingClient();
            this._context = new McpTestFunctionContext(this._settings, this._extensionPoints);
        }

        private McpToolRunner Runner(DfmMode mode = DfmMode.Normal)
        {
            var request = new FakeHttpRequestData(new Uri($"https://myapp.azurewebsites.net/durable-functions-monitor/a/p/i/--{HubName}/mcp"), "POST");

            return new McpToolRunner(this._context, request, this._client, "-", HubName, this._settings, this._extensionPoints, mode, NullLogger.Instance);
        }

        [TestMethod]
        public async Task AReadToolReturnsWhatTheApiReturns()
        {
            var result = await this.Runner().CallToolAsync("list_orchestrations", new JsonObject { ["statuses"] = new JsonArray("Failed") });

            Assert.IsFalse(result.IsError, result.Text);

            var items = result.Structured["items"].AsArray();
            Assert.AreEqual(1, items.Count);
            Assert.AreEqual("order-1", items[0]["instanceId"].GetValue<string>());
            Assert.AreEqual("Failed", items[0]["runtimeStatus"].GetValue<string>());

            // The text is the same JSON, for clients that only show text
            Assert.AreEqual("order-1", JsonNode.Parse(result.Text).AsArray()[0]["instanceId"].GetValue<string>());

            Assert.AreEqual(0, this._audit.Count, "Reads are not audited");
        }

        [TestMethod]
        public async Task AnApiFailureIsAnErrorResultWithTheApisMessage()
        {
            // The client throws, as storage would; the middleware answers 400 with the message, and so does the tool
            var result = await this.Runner().CallToolAsync("get_orchestration", new JsonObject { ["instanceId"] = "order-1" });

            Assert.IsTrue(result.IsError);
            Assert.AreEqual(400, result.Structured["status"].GetValue<int>());
            StringAssert.Contains(result.Text, "Failed with HTTP 400");
        }

        [TestMethod]
        public async Task BadArgumentsAreAnErrorResult()
        {
            var result = await this.Runner().CallToolAsync("get_orchestration", new JsonObject());

            Assert.IsTrue(result.IsError);
            StringAssert.Contains(result.Text, "Invalid arguments: 'instanceId' is required");
        }

        [TestMethod]
        public async Task ToolsThatAreNotListedCannotBeCalled()
        {
            // Write tools are off by default
            await Assert.ThrowsExactlyAsync<McpUnknownToolException>(() => this.Runner().CallToolAsync("terminate_orchestration", new JsonObject { ["instanceId"] = "order-1" }));

            Assert.AreEqual(0, this._client.Terminated.Count);
            Assert.IsFalse(this.Runner().HasWriteTools);
        }

        [TestMethod]
        public async Task AWriteToolRunsAndIsAuditedAsItsApiRoute()
        {
            this._settings.McpWriteToolsEnabled = true;

            var result = await this.Runner().CallToolAsync("terminate_orchestration", new JsonObject { ["instanceId"] = "order-1", ["reason"] = "stuck" });

            Assert.IsFalse(result.IsError, result.Text);
            Assert.AreEqual("Done.", result.Text);
            Assert.AreEqual(("order-1", "stuck"), this._client.Terminated.Single());

            var record = await this.WaitForOneAuditRecordAsync();
            Assert.AreEqual("Terminate", record.Operation);
            Assert.AreEqual("Write", record.Kind);
            Assert.AreEqual("order-1", record.InstanceId);
            Assert.AreEqual("ok", record.Outcome);
            Assert.AreEqual(200, record.Status);
            Assert.AreEqual($"/durable-functions-monitor/a/p/i/--{HubName}/orchestrations('order-1')/terminate", record.Route);
            Assert.IsFalse(string.IsNullOrEmpty(record.User));
        }

        [TestMethod]
        public async Task AWriteToolIsAuthorizedForItsOwnKindWhenCalled()
        {
            // The list was made for a writer, but the deployment refuses writes: the call is refused all the same,
            // and the refusal is audited
            this._settings.McpWriteToolsEnabled = true;
            this._settings.Mode = DfmMode.ReadOnly;

            var result = await this.Runner(DfmMode.Normal).CallToolAsync("terminate_orchestration", new JsonObject { ["instanceId"] = "order-1" });

            Assert.IsTrue(result.IsError);
            Assert.AreEqual(403, result.Structured["status"].GetValue<int>());
            StringAssert.Contains(result.Text, "ReadOnly mode");
            Assert.AreEqual(0, this._client.Terminated.Count);

            var record = await this.WaitForOneAuditRecordAsync();
            Assert.AreEqual("failed", record.Outcome);
            Assert.AreEqual(403, record.Status);
            Assert.AreEqual("order-1", record.InstanceId);
        }

        [TestMethod]
        public async Task ADangerousToolNeedsDangerousOperationsWhenCalled()
        {
            this._settings.McpWriteToolsEnabled = true;

            // Listed (as if the settings changed between listing and calling), refused by Auth
            var runner = this.Runner();
            this._settings.DangerousOperationsEnabled = false;

            await Assert.ThrowsExactlyAsync<McpUnknownToolException>(() => runner.CallToolAsync("restart_in_place", new JsonObject { ["instanceId"] = "order-1" }));

            this._settings.DangerousOperationsEnabled = true;
            runner = this.Runner();
            this._settings.DangerousOperationsEnabled = false;

            var result = await runner.CallToolAsync("restart_in_place", new JsonObject { ["instanceId"] = "order-1" });

            Assert.IsTrue(result.IsError);
            Assert.AreEqual(403, result.Structured["status"].GetValue<int>());
            StringAssert.Contains(result.Text, "Dangerous operations are disabled");
        }

        [TestMethod]
        public void ResultsMapTheApiAnswer()
        {
            var obj = McpToolRunner.ToResult(HttpStatusCode.OK, "{\"a\":1}", true);
            Assert.IsFalse(obj.IsError);
            Assert.AreEqual(1, obj.Structured["a"].GetValue<int>());
            Assert.AreEqual("{\"a\":1}", obj.Text);

            var array = McpToolRunner.ToResult(HttpStatusCode.OK, "[1,2]", true);
            Assert.AreEqual(2, array.Structured["items"].AsArray().Count);

            var empty = McpToolRunner.ToResult(HttpStatusCode.OK, null, false);
            Assert.IsTrue(empty.Structured["ok"].GetValue<bool>());

            var notFound = McpToolRunner.ToResult(HttpStatusCode.NotFound, "Instance x doesn't exist", false);
            Assert.IsTrue(notFound.IsError);
            Assert.AreEqual(404, notFound.Structured["status"].GetValue<int>());
            Assert.AreEqual("Instance x doesn't exist", notFound.Structured["error"].GetValue<string>());
            Assert.AreEqual("Failed with HTTP 404 (NotFound): Instance x doesn't exist", notFound.Text);

            // The recovery payloads of the input-event operations arrive as JSON with a 500
            var recovery = McpToolRunner.ToResult(HttpStatusCode.InternalServerError, "{\"error\":\"x\",\"input\":{}}", true);
            Assert.IsTrue(recovery.IsError);
            Assert.AreEqual("x", recovery.Structured["error"]["error"].GetValue<string>());
        }

        [TestMethod]
        public void TheListSaysWhatEachToolDoes()
        {
            this._settings.McpWriteToolsEnabled = true;

            var tools = this.Runner().ListTools();

            Assert.IsTrue(tools.Single(t => t.Name == "get_orchestration").ReadOnly);
            Assert.IsFalse(tools.Single(t => t.Name == "purge_orchestration").ReadOnly);
            Assert.IsTrue(tools.Single(t => t.Name == "purge_orchestration").Destructive);
            Assert.IsFalse(tools.Single(t => t.Name == "resume_orchestration").Destructive);
        }

        private async Task<AuditRecord> WaitForOneAuditRecordAsync()
        {
            // The audit write is fire-and-forget
            for (int i = 0; i < 100; i++)
            {
                lock (this._audit)
                {
                    if (this._audit.Count > 0)
                    {
                        return this._audit.Single();
                    }
                }

                await Task.Delay(20);
            }

            Assert.Fail("No audit record was written");
            return null;
        }

        private static async IAsyncEnumerable<OrchestrationMetadata> Listing(params OrchestrationMetadata[] instances)
        {
            foreach (var instance in instances)
            {
                await Task.Yield();
                yield return instance;
            }
        }

        private sealed class RecordingClient : FakeDurableTaskClient
        {
            public List<(string InstanceId, string Reason)> Terminated { get; } = new();

            public override Task TerminateInstanceAsync(string instanceId, object output = null, CancellationToken cancellation = default)
            {
                this.Terminated.Add((instanceId, output as string));
                return Task.CompletedTask;
            }
        }
    }

    /// <summary>
    /// A FunctionContext whose services make DfMon's function classes, the way the host's do
    /// </summary>
    class McpTestFunctionContext : FunctionContext
    {
        public McpTestFunctionContext(DfmSettings settings, DfmExtensionPoints extensionPoints)
        {
            this.InstanceServices = new ServiceCollection()
                .AddSingleton(settings)
                .AddSingleton(extensionPoints)
                .AddSingleton<ILoggerFactory>(NullLoggerFactory.Instance)
                .BuildServiceProvider();
        }

        public override IServiceProvider InstanceServices { get; set; }

        public override IDictionary<object, object> Items { get; set; } = new Dictionary<object, object>();

        public override FunctionDefinition FunctionDefinition => throw new NotImplementedException();
        public override string InvocationId => "invocation";
        public override string FunctionId => "function";
        public override TraceContext TraceContext => throw new NotImplementedException();
        public override BindingContext BindingContext => throw new NotImplementedException();
        public override Microsoft.Azure.Functions.Worker.RetryContext RetryContext => throw new NotImplementedException();
        public override IInvocationFeatures Features => throw new NotImplementedException();
    }
}
