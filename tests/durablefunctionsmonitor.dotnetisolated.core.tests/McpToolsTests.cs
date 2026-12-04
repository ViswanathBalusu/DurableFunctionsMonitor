// Copyright (c) Microsoft Corporation.
// Licensed under the MIT license.

using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Web;
using DurableFunctionsMonitor.DotNetIsolated;
using DurableFunctionsMonitor.DotNetIsolated.Mcp;
using Microsoft.Azure.Functions.Worker;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace durablefunctionsmonitor.dotnetisolated.core.tests
{
    /// <summary>
    /// The tool catalog of the MCP endpoint: who gets which tools, that every tool is the API call it claims
    /// to be (and so is authorized and audited as that call), and how arguments become that call.
    /// </summary>
    [TestClass]
    public class McpToolsTests
    {
        private static readonly string[] ReadTools =
        {
            "get_task_hub_info", "list_task_hubs", "list_orchestrations", "get_orchestration", "get_orchestration_history",
            "get_orchestration_children", "get_orchestration_timeline", "get_orchestration_input_events", "suggest_instance_ids",
            "list_entities", "get_stats", "get_failures", "get_storage_health", "get_audit_log"
        };

        private static readonly string[] WriteTools =
        {
            "start_orchestration", "terminate_orchestration", "suspend_orchestration", "resume_orchestration", "rewind_orchestration",
            "purge_orchestration", "restart_orchestration", "raise_event", "set_custom_status", "batch_operation", "purge_history",
            "clean_entity_storage", "update_input_and_rewind"
        };

        private static readonly string[] DangerousTools = { "restart_in_place", "replay_from_event" };

        // Every capability on, so that only the settings and the mode decide
        private static readonly CapabilitySet AllCapabilities = new CapabilitySet
        {
            Stats = true, Failures = true, Spans = true, Children = true, Batch = true, StorageHealth = true, Audit = true, Entities = true,
            UpdateInput = true, TruncateHistory = true, PurgeHistory = true, PurgeEntities = true, CleanEntityStorage = true, DeleteTaskHub = true,
            ConditionalGet = true, EpisodeMarkers = true
        };

        // Arguments that make every tool build its call
        private static readonly Dictionary<string, string> SampleArguments = new()
        {
            ["get_task_hub_info"] = "{}",
            ["list_task_hubs"] = "{}",
            ["list_orchestrations"] = "{}",
            ["get_orchestration"] = "{\"instanceId\":\"inst-1\"}",
            ["get_orchestration_history"] = "{\"instanceId\":\"inst-1\"}",
            ["get_orchestration_children"] = "{\"instanceId\":\"inst-1\"}",
            ["get_orchestration_timeline"] = "{\"instanceId\":\"inst-1\"}",
            ["get_orchestration_input_events"] = "{\"instanceId\":\"inst-1\"}",
            ["suggest_instance_ids"] = "{\"prefix\":\"inst\"}",
            ["list_entities"] = "{}",
            ["get_stats"] = "{}",
            ["get_failures"] = "{}",
            ["get_storage_health"] = "{}",
            ["get_audit_log"] = "{}",
            ["start_orchestration"] = "{\"name\":\"MyOrchestrator\"}",
            ["terminate_orchestration"] = "{\"instanceId\":\"inst-1\"}",
            ["suspend_orchestration"] = "{\"instanceId\":\"inst-1\"}",
            ["resume_orchestration"] = "{\"instanceId\":\"inst-1\"}",
            ["rewind_orchestration"] = "{\"instanceId\":\"inst-1\"}",
            ["purge_orchestration"] = "{\"instanceId\":\"inst-1\"}",
            ["restart_orchestration"] = "{\"instanceId\":\"inst-1\"}",
            ["raise_event"] = "{\"instanceId\":\"inst-1\",\"eventName\":\"Approved\"}",
            ["set_custom_status"] = "{\"instanceId\":\"inst-1\"}",
            ["batch_operation"] = "{\"action\":\"terminate\",\"instanceIds\":[\"inst-1\"]}",
            ["purge_history"] = "{\"timeFrom\":\"2026-01-01T00:00:00Z\",\"timeTill\":\"2026-02-01T00:00:00Z\",\"statuses\":[\"Completed\"]}",
            ["clean_entity_storage"] = "{}",
            ["update_input_and_rewind"] = "{\"instanceId\":\"inst-1\",\"sequenceNumber\":0,\"input\":{}}",
            ["restart_in_place"] = "{\"instanceId\":\"inst-1\"}",
            ["replay_from_event"] = "{\"instanceId\":\"inst-1\",\"sequenceNumber\":3}",
        };

        // ---- Who gets which tools ----

        [TestMethod]
        public void ByDefaultAgentsOnlyRead()
        {
            var tools = Names(McpTools.For(new DfmSettings(), DfmMode.Normal, AllCapabilities));

            CollectionAssert.AreEqual(ReadTools, tools);
        }

        [TestMethod]
        public void WriteToolsNeedTheOperatorsConsent()
        {
            var settings = new DfmSettings { McpWriteToolsEnabled = true };

            var tools = Names(McpTools.For(settings, DfmMode.Normal, AllCapabilities));

            CollectionAssert.AreEqual(ReadTools.Concat(WriteTools).ToArray(), tools);
        }

        [TestMethod]
        public void DangerousToolsAlsoNeedDangerousOperations()
        {
            var settings = new DfmSettings { McpWriteToolsEnabled = true, DangerousOperationsEnabled = true };

            var tools = Names(McpTools.For(settings, DfmMode.Normal, AllCapabilities));

            CollectionAssert.AreEqual(ReadTools.Concat(WriteTools).Concat(DangerousTools).ToArray(), tools);
        }

        [TestMethod]
        public void DangerousOperationsAloneListNothingThatWrites()
        {
            var settings = new DfmSettings { DangerousOperationsEnabled = true };

            CollectionAssert.AreEqual(ReadTools, Names(McpTools.For(settings, DfmMode.Normal, AllCapabilities)));
        }

        [TestMethod]
        public void AReadOnlyCallerOnlyReads()
        {
            // A ReadOnly deployment, or a user in a read-only app role (the middleware reports both as ReadOnly)
            var settings = new DfmSettings { McpWriteToolsEnabled = true, DangerousOperationsEnabled = true };

            CollectionAssert.AreEqual(ReadTools, Names(McpTools.For(settings, DfmMode.ReadOnly, AllCapabilities)));
        }

        [TestMethod]
        public void AToolIsOnlyListedWhenTheStorageProviderHasItsApi()
        {
            var settings = new DfmSettings { McpWriteToolsEnabled = true, DangerousOperationsEnabled = true };
            var capabilities = AllCapabilities with { Stats = false, Failures = false, Audit = false, TruncateHistory = false, CleanEntityStorage = false, UpdateInput = false };

            var tools = Names(McpTools.For(settings, DfmMode.Normal, capabilities));

            foreach (var hidden in new[] { "get_stats", "get_failures", "get_audit_log", "replay_from_event", "clean_entity_storage", "update_input_and_rewind" })
            {
                CollectionAssert.DoesNotContain(tools, hidden);
            }

            CollectionAssert.Contains(tools, "restart_in_place");
            CollectionAssert.Contains(tools, "get_orchestration");
        }

        [TestMethod]
        public void DeletingTheTaskHubIsNeverATool()
        {
            var settings = new DfmSettings { McpWriteToolsEnabled = true, DangerousOperationsEnabled = true };

            var tools = McpTools.For(settings, DfmMode.Normal, AllCapabilities);

            Assert.IsFalse(tools.Any(t => t.Name.Contains("delete", StringComparison.OrdinalIgnoreCase)));
            Assert.IsFalse(tools.Any(t => t.Build(Args(SampleArguments[t.Name])).Path.Contains("delete-task-hub")));
        }

        // ---- What every tool is ----

        [TestMethod]
        public void ToolNamesAndSchemasAreWellFormed()
        {
            var names = new HashSet<string>();

            foreach (var tool in McpTools.All)
            {
                Assert.IsTrue(names.Add(tool.Name), $"{tool.Name} is there twice");
                Assert.IsTrue(Regex.IsMatch(tool.Name, "^[a-z_]{1,64}$"), $"{tool.Name} is not a good tool name");
                Assert.IsFalse(string.IsNullOrWhiteSpace(tool.Title), tool.Name);
                Assert.IsFalse(string.IsNullOrWhiteSpace(tool.Description), tool.Name);

                var schema = tool.InputSchema;
                Assert.AreEqual("object", schema["type"].GetValue<string>(), tool.Name);
                Assert.IsFalse(schema["additionalProperties"].GetValue<bool>(), tool.Name);

                var properties = schema["properties"].AsObject();
                foreach (var required in schema["required"]?.AsArray() ?? new JsonArray())
                {
                    Assert.IsTrue(properties.ContainsKey(required.GetValue<string>()), $"{tool.Name} requires '{required}', which it does not describe");
                }
            }
        }

        [TestMethod]
        public void EveryToolStandsForAnApiRouteOfItsOwnKind()
        {
            // Arrange

            var functions = typeof(DfmSettings).Assembly.DefinedTypes
                .SelectMany(t => t.GetMethods())
                .Where(m => m.GetCustomAttribute<FunctionAttribute>() != null && m.GetCustomAttribute<OperationKindAttribute>() != null)
                .Select(m => (
                    m.Name,
                    Kind: m.GetCustomAttribute<OperationKindAttribute>().Kind,
                    Trigger: m.GetParameters().Select(p => p.GetCustomAttribute<HttpTriggerAttribute>()).First(a => a != null)))
                .ToList();

            CollectionAssert.AreEquivalent(McpTools.All.Select(t => t.Name).ToArray(), SampleArguments.Keys.ToArray(), "Every tool needs sample arguments here");

            foreach (var tool in McpTools.All)
            {
                // Act

                var call = tool.Build(Args(SampleArguments[tool.Name]));

                string path = "durable-functions-monitor/a/p/i" + (call.HubLess ? string.Empty : "/--Hub") + call.Path;

                var matches = functions
                    .Where(f => f.Trigger.Methods.Contains(call.Method, StringComparer.OrdinalIgnoreCase))
                    .Where(f => RouteRegex(f.Trigger.Route).IsMatch(path))
                    .ToList();

                // Assert

                Assert.AreEqual(1, matches.Count, $"{tool.Name}: {call.Method} {path} should be served by exactly one function, but is by {matches.Count}: {string.Join(", ", matches.Select(m => m.Name))}");
                Assert.AreEqual(matches[0].Kind, tool.Kind, $"{tool.Name} is {tool.Kind}, but {matches[0].Name} behind it is {matches[0].Kind}");
                Assert.IsFalse(matches[0].Name == nameof(DeleteTaskHub.DfmDeleteTaskHubFunction), tool.Name);
            }
        }

        // ---- Arguments ----

        [TestMethod]
        public void ListOrchestrationsAsksForWhatTheInstancesScreenWould()
        {
            var call = Build("list_orchestrations", "{\"createdFrom\":\"2026-11-01T10:00:00+02:00\",\"createdTo\":\"2026-11-02\",\"statuses\":[\"Failed\",\"Running\"],\"includeEntities\":true,\"filterField\":\"name\",\"filterOperator\":\"startsWith\",\"filterValue\":\"Order\",\"orderBy\":\"lastUpdatedTime\",\"orderDirection\":\"asc\",\"top\":10,\"skip\":20}");

            var query = HttpUtility.ParseQueryString(call.Query);

            Assert.AreEqual("GET", call.Method);
            Assert.AreEqual("/orchestrations", call.Path);
            Assert.AreEqual("createdTime ge '2026-11-01T08:00:00.000Z' and createdTime le '2026-11-02T00:00:00.000Z' and runtimeStatus in ('Failed','Running','DurableEntities') and startswith(name, 'Order')", query["$filter"]);
            Assert.AreEqual("lastUpdatedTime asc", query["$orderby"]);
            Assert.AreEqual("10", query["$top"]);
            Assert.AreEqual("20", query["$skip"]);
            Assert.AreEqual("input|output", query["hidden-columns"]);

            // And the API understands it the same way
            var filter = new FilterClause(query["$filter"]);
            Assert.AreEqual(new DateTime(2026, 11, 1, 8, 0, 0, DateTimeKind.Utc), filter.TimeFrom.Value.ToUniversalTime());
            CollectionAssert.AreEqual(new[] { "Failed", "Running", "DurableEntities" }, filter.RuntimeStatuses);
            Assert.AreEqual("name", filter.FieldName);
            Assert.IsTrue(filter.Predicate("OrderProcessor"));
            Assert.IsFalse(filter.Predicate("Shipping"));
        }

        [TestMethod]
        public void ListOrchestrationsDefaultsToTheNewestFiftyOrchestrations()
        {
            var query = HttpUtility.ParseQueryString(Build("list_orchestrations", "{}").Query);

            Assert.AreEqual("runtimeStatus in ('Running','Pending','Completed','Failed','Terminated','Canceled','ContinuedAsNew','Suspended')", query["$filter"]);
            Assert.AreEqual("createdTime desc", query["$orderby"]);
            Assert.AreEqual("50", query["$top"]);
            Assert.AreEqual("0", query["$skip"]);
        }

        [TestMethod]
        [DataRow("in", "a, b ,c", "instanceId in ('a','b','c')")]
        [DataRow("notIn", "a,b", "instanceId in ('a','b') eq false")]
        [DataRow("eq", "a", "instanceId eq 'a'")]
        [DataRow("ne", "a", "instanceId ne 'a'")]
        [DataRow("contains", "a", "contains(instanceId, 'a')")]
        [DataRow("notContains", "a", "contains(instanceId, 'a') eq false")]
        [DataRow("notStartsWith", "a", "startswith(instanceId, 'a') eq false")]
        public void FilterOperatorsAreSpelledTheWayTheApiParsesThem(string op, string value, string expected)
        {
            var query = HttpUtility.ParseQueryString(Build("list_orchestrations", $"{{\"filterField\":\"instanceId\",\"filterOperator\":\"{op}\",\"filterValue\":\"{value}\"}}").Query);

            Assert.IsTrue(query["$filter"].EndsWith(" and " + expected), query["$filter"]);
            Assert.IsNotNull(new FilterClause(query["$filter"]).Predicate);
        }

        [TestMethod]
        [DataRow("get_orchestration", "{}", "'instanceId' is required")]
        [DataRow("get_orchestration", "{\"instanceId\":42}", "'instanceId' must be a string")]
        [DataRow("list_orchestrations", "{\"top\":5000}", "'top' must be between 1 and 500")]
        [DataRow("list_orchestrations", "{\"createdFrom\":\"yesterday\"}", "'createdFrom' must be an ISO 8601")]
        [DataRow("list_orchestrations", "{\"statuses\":[\"Sleeping\"]}", "'statuses' may only contain")]
        [DataRow("list_orchestrations", "{\"filterField\":\"name\",\"filterValue\":\"it's\"}", "single quote")]
        [DataRow("list_orchestrations", "{\"filterValue\":\"x\"}", "'filterField' is required")]
        [DataRow("set_custom_status", "{\"instanceId\":\"i\",\"customStatus\":[1]}", "'customStatus' must be a JSON object")]
        [DataRow("update_input_and_rewind", "{\"instanceId\":\"i\",\"sequenceNumber\":1}", "'input' is required")]
        [DataRow("replay_from_event", "{\"instanceId\":\"i\"}", "'sequenceNumber' is required")]
        public void BadArgumentsSayWhatIsWrong(string tool, string arguments, string expected)
        {
            var ex = Assert.ThrowsExactly<McpToolArgumentException>(() => Build(tool, arguments));

            StringAssert.Contains(ex.Message, expected);
        }

        [TestMethod]
        public void InstanceActionsSendTheReasonAsTheBody()
        {
            var call = Build("terminate_orchestration", "{\"instanceId\":\"order 1/2\",\"reason\":\"stuck\"}");

            Assert.AreEqual("POST", call.Method);
            Assert.AreEqual("/orchestrations('order%201%2F2')/terminate", call.Path);
            Assert.AreEqual("stuck", call.Body);
            Assert.AreEqual("terminate", call.Action);
        }

        [TestMethod]
        public void RaiseEventSendsNameAndData()
        {
            var call = Build("raise_event", "{\"instanceId\":\"i\",\"eventName\":\"Approved\",\"data\":{\"by\":\"bob\"}}");

            var body = JsonNode.Parse(call.Body);
            Assert.AreEqual("/orchestrations('i')/raise-event", call.Path);
            Assert.AreEqual("Approved", body["name"].GetValue<string>());
            Assert.AreEqual("bob", body["data"]["by"].GetValue<string>());
        }

        [TestMethod]
        public void StatsAndFailuresDefaultToTheLastDay()
        {
            var query = HttpUtility.ParseQueryString(Build("get_failures", "{\"to\":\"2026-12-01T12:00:00Z\"}").Query);

            Assert.AreEqual("2026-11-30T12:00:00.000Z", query["from"]);
            Assert.AreEqual("2026-12-01T12:00:00.000Z", query["to"]);
        }

        [TestMethod]
        public void BatchSendsThePayloadTheBatchEndpointReads()
        {
            var call = Build("batch_operation", "{\"action\":\"raise-event\",\"instanceIds\":[\"a\",\"b\"],\"eventName\":\"Go\",\"data\":1}");

            var body = JsonNode.Parse(call.Body);
            Assert.AreEqual("/orchestrations/batch", call.Path);
            Assert.AreEqual("raise-event", body["action"].GetValue<string>());
            Assert.AreEqual(2, body["instanceIds"].AsArray().Count);
            Assert.AreEqual("Go", body["payload"]["name"].GetValue<string>());
            Assert.AreEqual(1, body["payload"]["data"].GetValue<int>());
        }

        // ---- Settings ----

        [TestMethod]
        [DataRow(null, null, true, false)]
        [DataRow("false", null, false, false)]
        [DataRow("FALSE", "true", false, true)]
        [DataRow("true", "TRUE", true, true)]
        [DataRow("", "yes", true, false)]
        public void McpSettingsComeFromTheEnvironment(string enabled, string writeTools, bool expectedEnabled, bool expectedWriteTools)
        {
            Environment.SetEnvironmentVariable(EnvVariableNames.DFM_MCP_ENABLED, enabled);
            Environment.SetEnvironmentVariable(EnvVariableNames.DFM_MCP_WRITE_TOOLS_ENABLED, writeTools);

            try
            {
                var settings = new DfmSettings();

                Assert.AreEqual(expectedEnabled, settings.McpEnabled);
                Assert.AreEqual(expectedWriteTools, settings.McpWriteToolsEnabled);
            }
            finally
            {
                Environment.SetEnvironmentVariable(EnvVariableNames.DFM_MCP_ENABLED, null);
                Environment.SetEnvironmentVariable(EnvVariableNames.DFM_MCP_WRITE_TOOLS_ENABLED, null);
            }
        }

        [TestMethod]
        public void InstructionsSayWhetherTheServerWrites()
        {
            StringAssert.Contains(McpEndpoint.GetInstructions("Hub", false), "only reads");
            StringAssert.Contains(McpEndpoint.GetInstructions("Hub", true), "Ask the user before");
            StringAssert.Contains(McpEndpoint.GetInstructions("MyHub", true), "'MyHub'");
        }

        // ---- Helpers ----

        private static string[] Names(IEnumerable<McpTool> tools) => tools.Select(t => t.Name).ToArray();

        private static McpArgs Args(string json) => new McpArgs(JsonNode.Parse(json).AsObject());

        private static McpApiCall Build(string tool, string arguments) => McpTools.All.Single(t => t.Name == tool).Build(Args(arguments));

        // A Functions route template as a regex over a path (no query): {x} is one segment, /{x?} an optional one
        private static Regex RouteRegex(string template)
        {
            var result = new StringBuilder("^");

            foreach (Match token in Regex.Matches(template, @"\{[^}]+\}|[^{]+"))
            {
                string text = token.Value;

                if (!text.StartsWith("{"))
                {
                    result.Append(Regex.Escape(text));
                }
                else if (text.EndsWith("?}") && result.ToString().EndsWith("/"))
                {
                    result.Length -= 1;
                    result.Append("(?:/[^/]+)?");
                }
                else
                {
                    result.Append("[^/]+?");
                }
            }

            return new Regex(result.Append('$').ToString());
        }
    }
}
