// Copyright (c) Viswanath Balusu.
// Licensed under the MIT license.

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Security.Claims;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Azure.Data.Tables;
using DurableFunctionsMonitor.DotNetIsolated;
using DurableFunctionsMonitor.DotNetIsolated.Mcp;
using Microsoft.AspNetCore.Http;
using Microsoft.Azure.Functions.Worker;
using Microsoft.Azure.Functions.Worker.Http;
using Microsoft.DurableTask.Client;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace durablefunctionsmonitor.dotnetisolated.core.integrationtests
{
    /// <summary>
    /// The MCP endpoint over the tables of a real Function App (<see cref="RealTaskHub"/>) in a real Table
    /// endpoint: a 2026-07-28 client lists the tools, then lists instances, reads a history, the children and the
    /// timeline of one, and the failures of the hub - each answered by the API function behind the tool, with the
    /// storage provider's own routines, exactly as DfMon's page would be.
    /// </summary>
    [TestClass]
    public class McpTests
    {
        [TestInitialize]
        public async Task TestInit()
        {
            StorageEmulator.SkipIfUnavailable();

            this._hubName = "DfmMcp" + Guid.NewGuid().ToString("N").Substring(0, 12);

            this._previousConnString = Environment.GetEnvironmentVariable(Globals.StorageConnStringEnvVarName);
            Environment.SetEnvironmentVariable(Globals.StorageConnStringEnvVarName, StorageEmulator.ConnectionString);

            this._service = new TableServiceClient(StorageEmulator.ConnectionString);
            await this._service.CreateTableIfNotExistsAsync(this.InstancesTable);
            await this._service.CreateTableIfNotExistsAsync(this.HistoryTable);

            DurableFunctionsMonitor.DotNetIsolated.TableClient.MockedTableClient = null;

            this._hub = RealTaskHub.Load();
            await this._hub.WriteToAsync(this._service, this.InstancesTable, this.HistoryTable);
        }

        [TestCleanup]
        public async Task TestCleanup()
        {
            Environment.SetEnvironmentVariable(Globals.StorageConnStringEnvVarName, this._previousConnString);

            if (this._service != null)
            {
                await this._service.DeleteTableAsync(this.InstancesTable);
                await this._service.DeleteTableAsync(this.HistoryTable);
            }
        }

        [TestMethod]
        public async Task AnAgentReadsTheTaskHubThroughTheTools()
        {
            // The tools of a reader, whatever the provider can do
            var tools = (await this.CallAsync("tools/list", new JsonObject()))["tools"].AsArray().Select(t => t["name"].GetValue<string>()).ToList();
            CollectionAssert.IsSubsetOf(new[] { "list_orchestrations", "get_orchestration_history", "get_orchestration_children", "get_orchestration_timeline", "get_failures", "get_stats" }, tools);
            CollectionAssert.DoesNotContain(tools, "terminate_orchestration");

            // Every orchestration of the hub
            var list = await this.CallToolAsync("list_orchestrations", new JsonObject { ["top"] = 500 });
            var ids = list["items"].AsArray().Select(i => i["instanceId"].GetValue<string>()).ToList();
            CollectionAssert.AreEquivalent(this._hub.Instances.Select(row => row.PartitionKey).ToList(), ids);

            // What the finished run did
            var history = await this.CallToolAsync("get_orchestration_history", new JsonObject { ["instanceId"] = RealTaskHub.CompletedParentId });
            var eventTypes = history["history"].AsArray().Select(e => e["EventType"].GetValue<string>()).ToList();
            Assert.AreEqual("ExecutionStarted", eventTypes.First());
            CollectionAssert.Contains(eventTypes, "ExecutionCompleted");

            // The API's answer about its children, as the API gives it. (The Azure Storage routine finds children by
            // the '{executionId}:' prefix of a generated id, which this engine no longer uses, so it says the list is
            // not complete - ChildrenTests and RealTaskHubTests are about that; here it only has to come through.)
            var children = await this.CallToolAsync("get_orchestration_children", new JsonObject { ["instanceId"] = RealTaskHub.CompletedParentId });
            Assert.IsNotNull(children["children"]?.AsArray(), children.ToJsonString());
            Assert.IsFalse(children["complete"].GetValue<bool>(), children.ToJsonString());

            // Its timeline has the two sub-orchestrations it started as spans
            var timeline = await this.CallToolAsync("get_orchestration_timeline", new JsonObject { ["instanceId"] = RealTaskHub.CompletedParentId });
            var subOrchestrations = timeline["spans"].AsArray().Where(s => s["kind"].GetValue<string>() == "subOrchestration").Select(s => s["subOrchestrationId"].GetValue<string>()).ToList();
            CollectionAssert.AreEquivalent(new[] { RealTaskHub.GeneratedChildId, RealTaskHub.NamedChildId }, subOrchestrations, timeline.ToJsonString());

            // And the failures of the hub, over all of its life (the hub was captured within a day)
            var created = this._hub.Instances.Select(row => row.GetDateTimeOffset("CreatedTime").Value).ToList();
            var failures = await this.CallToolAsync("get_failures", new JsonObject
            {
                ["from"] = created.Min().AddDays(-1).ToString("o"),
                ["to"] = created.Max().AddDays(1).ToString("o")
            });
            int failedRows = this._hub.Instances.Count(row => row.GetString("RuntimeStatus") == "Failed");
            Assert.IsTrue(failedRows > 0, "The captured hub has failed instances");
            Assert.AreEqual(failedRows, failures["totalFailed"].GetValue<int>());
        }

        [TestMethod]
        public async Task AnUnknownInstanceIsAToolErrorNotAProtocolError()
        {
            var result = await this.CallAsync("tools/call", new JsonObject { ["name"] = "get_orchestration_input_events", ["arguments"] = new JsonObject { ["instanceId"] = "no-such-instance" } });

            Assert.IsTrue(result["isError"].GetValue<bool>());
            Assert.AreEqual("complete", result["resultType"].GetValue<string>());
        }

        // ---- A 2026-07-28 client ----

        private async Task<JsonObject> CallToolAsync(string name, JsonObject arguments)
        {
            var result = await this.CallAsync("tools/call", new JsonObject { ["name"] = name, ["arguments"] = arguments });

            Assert.IsNull(result["isError"], $"{name} failed: {result["content"]?[0]?["text"]}");

            return result["structuredContent"].AsObject();
        }

        private async Task<JsonObject> CallAsync(string method, JsonObject parameters)
        {
            parameters["_meta"] = new JsonObject
            {
                ["io.modelcontextprotocol/protocolVersion"] = ModernVersion,
                ["io.modelcontextprotocol/clientCapabilities"] = new JsonObject()
            };

            var body = new JsonObject { ["jsonrpc"] = "2.0", ["id"] = ++this._id, ["method"] = method, ["params"] = parameters };

            var settings = new DfmSettings { DisableAuthentication = true };
            var extensionPoints = new DfmExtensionPoints();
            var context = new ServicesFunctionContext(settings, extensionPoints);
            var request = new PlainRequest(context, new Uri($"http://localhost/durable-functions-monitor/a/p/i/--{this._hubName}/mcp"));

            var runner = new McpToolRunner(context, request, new RowsDurableTaskClient(this._hubName, this._hub), "-", this._hubName, settings, extensionPoints, DfmMode.Normal, NullLogger.Instance);

            // The POST as the worker's ASP.NET Core integration hands it to the endpoint, served by the MCP SDK
            var httpContext = new DefaultHttpContext { RequestServices = context.InstanceServices };
            httpContext.Request.Method = "POST";
            httpContext.Request.ContentType = "application/json";
            httpContext.Request.Headers.Accept = "application/json, text/event-stream";
            httpContext.Request.Headers["MCP-Protocol-Version"] = ModernVersion;
            httpContext.Request.Headers["Mcp-Method"] = method;
            if (method == "tools/call")
            {
                httpContext.Request.Headers["Mcp-Name"] = parameters["name"].GetValue<string>();
            }
            httpContext.Request.Body = new MemoryStream(Encoding.UTF8.GetBytes(body.ToJsonString()));

            var responseBody = new MemoryStream();
            httpContext.Response.Body = responseBody;

            await McpSdkServer.HandlePostAsync(httpContext, runner, new McpServerInfo("dfm", "DfMon", "1.0.0", "-"), NullLoggerFactory.Instance);

            string text = Encoding.UTF8.GetString(responseBody.ToArray());
            Assert.AreEqual(200, httpContext.Response.StatusCode, text);

            // A Streamable HTTP response: the answer is the data of the event that carries this request's id
            var answer = text
                .Split('\n')
                .Where(line => line.StartsWith("data:", StringComparison.Ordinal))
                .Select(line => JsonNode.Parse(line.Substring(5).Trim()))
                .Single(message => message?["id"]?.GetValue<int>() == this._id);

            Assert.IsNull(answer["error"], text);

            return answer["result"].AsObject();
        }

        private const string ModernVersion = "2026-07-28";

        private string InstancesTable => this._hubName + "Instances";
        private string HistoryTable => this._hubName + "History";

        private string _hubName;
        private string _previousConnString;
        private TableServiceClient _service;
        private RealTaskHub _hub;
        private int _id;

        // A FunctionContext whose services make DfMon's function classes
        private sealed class ServicesFunctionContext : FunctionContext
        {
            public ServicesFunctionContext(DfmSettings settings, DfmExtensionPoints extensionPoints)
            {
                this.InstanceServices = new ServiceCollection()
                    .AddSingleton(settings)
                    .AddSingleton(extensionPoints)
                    .AddSingleton<ILoggerFactory>(NullLoggerFactory.Instance)
                    .BuildServiceProvider();
            }

            public override IServiceProvider InstanceServices { get; set; }
            public override IDictionary<object, object> Items { get; set; } = new Dictionary<object, object>();
            public override FunctionDefinition FunctionDefinition => throw new NotSupportedException();
            public override string InvocationId => "invocation";
            public override string FunctionId => "function";
            public override TraceContext TraceContext => throw new NotSupportedException();
            public override BindingContext BindingContext => throw new NotSupportedException();
            public override Microsoft.Azure.Functions.Worker.RetryContext RetryContext => throw new NotSupportedException();
            public override IInvocationFeatures Features => throw new NotSupportedException();
        }

        // Answers what the history endpoint asks the client for (an instance, for its ETag) from the instance rows
        private sealed class RowsDurableTaskClient : NamedDurableTaskClient
        {
            public RowsDurableTaskClient(string hubName, RealTaskHub hub) : base(hubName)
            {
                this._hub = hub;
            }

            public override Task<OrchestrationMetadata> GetInstancesAsync(string instanceId, bool getInputsAndOutputs = false, System.Threading.CancellationToken cancellation = default)
            {
                var row = this._hub.Instances.SingleOrDefault(r => r.PartitionKey == instanceId);

                return Task.FromResult(row == null ? null : new OrchestrationMetadata(row.GetString("Name"), instanceId)
                {
                    RuntimeStatus = Enum.Parse<OrchestrationRuntimeStatus>(row.GetString("RuntimeStatus")),
                    CreatedAt = row.GetDateTimeOffset("CreatedTime").Value,
                    LastUpdatedAt = row.GetDateTimeOffset("LastUpdatedTime").Value
                });
            }

            private readonly RealTaskHub _hub;
        }

        // The MCP request as the tool runner sees it, minus the body (the SDK reads that from the HttpContext)
        private sealed class PlainRequest : HttpRequestData
        {
            public PlainRequest(FunctionContext context, Uri url) : base(context)
            {
                this.Url = url;
            }

            public override System.IO.Stream Body => System.IO.Stream.Null;
            public override HttpHeadersCollection Headers { get; } = new HttpHeadersCollection();
            public override IReadOnlyCollection<IHttpCookie> Cookies => Array.Empty<IHttpCookie>();
            public override Uri Url { get; }
            public override IEnumerable<ClaimsIdentity> Identities => Array.Empty<ClaimsIdentity>();
            public override string Method => "POST";
            public override HttpResponseData CreateResponse() => throw new NotSupportedException();
        }
    }
}
