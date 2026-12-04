// Copyright (c) Viswanath Balusu.
// Licensed under the MIT license.

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using DurableFunctionsMonitor.DotNetIsolated.Mcp;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace durablefunctionsmonitor.dotnetisolated.core.tests
{
    /// <summary>
    /// The MCP endpoint as a client sees it, over HTTP, served by the MCP SDK with DfMon's tools: both kinds of
    /// client it serves, those of revision 2026-07-28 (stateless, per-request _meta, mirrored headers) and the
    /// older ones that still send initialize. The protocol is the SDK's; these tests are about what DfMon hands it
    /// (who the server is, the tools, their results and errors), and about the SDK's checks being in force.
    /// </summary>
    [TestClass]
    public class McpSdkServerTests
    {
        private static readonly McpServerInfo Server = new McpServerInfo("durable-functions-monitor", "Durable Functions Monitor (Hub)", "7.0.0", "Some instructions");

        private FakeToolHost _tools;

        [TestInitialize]
        public void TestInit()
        {
            this._tools = new FakeToolHost();
        }

        [TestMethod]
        [DataRow(null, null, true)]
        [DataRow("", null, true)]
        [DataRow("https://myapp.azurewebsites.net", null, true)]
        [DataRow("https://MYAPP.azurewebsites.net", null, true)]
        [DataRow("https://evil.example.com", null, false)]
        [DataRow("http://myapp.azurewebsites.net:8080", null, false)]
        [DataRow("https://dfmon.contoso.com", "dfmon.contoso.com", true)]
        [DataRow("https://evil.example.com", "dfmon.contoso.com", false)]
        [DataRow("not a url", null, false)]
        public void OnlyDfMonsOwnOriginMayCallFromABrowser(string origin, string forwardedHost, bool allowed)
        {
            Assert.AreEqual(allowed, McpOrigin.IsAllowed(origin, new Uri("https://myapp.azurewebsites.net/durable-functions-monitor/a/p/i/--Hub/mcp"), forwardedHost));
        }

        // ---- Transport ----

        [TestMethod]
        public async Task AClientThatDoesNotAcceptAnEventStreamIsRefused()
        {
            var response = await this.PostAsync("{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"tools/list\"}", accept: "application/json");

            Assert.AreEqual(406, response.Status);
        }

        [TestMethod]
        public async Task ANotificationIsAcceptedWithoutABody()
        {
            var response = await this.Legacy("{\"jsonrpc\":\"2.0\",\"method\":\"notifications/initialized\"}");

            Assert.AreEqual(202, response.Status);
            Assert.AreEqual(string.Empty, response.Body);
        }

        [TestMethod]
        public async Task MalformedJsonIsRefused()
        {
            var response = await this.Legacy("{ not json");

            Assert.AreEqual(400, response.Status);
            Assert.IsNotNull(response.Message["error"]);
        }

        // ---- Older clients (2025-03-26 .. 2025-11-25) ----

        [TestMethod]
        [DataRow("2025-06-18")]
        [DataRow("2025-11-25")]
        [DataRow("2025-03-26")]
        public async Task InitializeAgreesOnAnOlderRevision(string requested)
        {
            var response = await this.Legacy($"{{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"initialize\",\"params\":{{\"protocolVersion\":\"{requested}\",\"capabilities\":{{}},\"clientInfo\":{{\"name\":\"test\",\"version\":\"1\"}}}}}}");

            Assert.AreEqual(200, response.Status);

            var result = Result(response);
            Assert.AreEqual(requested, result["protocolVersion"].GetValue<string>());
            Assert.IsNotNull(result["capabilities"]["tools"]);
            Assert.AreEqual("durable-functions-monitor", result["serverInfo"]["name"].GetValue<string>());
            Assert.AreEqual("Durable Functions Monitor (Hub)", result["serverInfo"]["title"].GetValue<string>());
            Assert.AreEqual("7.0.0", result["serverInfo"]["version"].GetValue<string>());
            Assert.AreEqual("Some instructions", result["instructions"].GetValue<string>());
        }

        [TestMethod]
        public async Task NoSessionIsEverIssued()
        {
            var response = await this.Legacy("{\"jsonrpc\":\"2.0\",\"id\":\"a\",\"method\":\"initialize\",\"params\":{\"protocolVersion\":\"2025-06-18\",\"capabilities\":{},\"clientInfo\":{\"name\":\"test\",\"version\":\"1\"}}}");

            Assert.AreEqual(200, response.Status);
            Assert.IsFalse(response.Headers.ContainsKey("Mcp-Session-Id"), "A stateless server hands out no session");
            Assert.AreEqual("a", response.Message["id"].GetValue<string>());
        }

        [TestMethod]
        public async Task ToolsAreListedWithTheirSchemasAndHints()
        {
            var response = await this.Legacy("{\"jsonrpc\":\"2.0\",\"id\":2,\"method\":\"tools/list\"}", headerVersion: "2025-06-18");

            Assert.AreEqual(200, response.Status);

            var tools = Result(response)["tools"].AsArray();
            Assert.AreEqual(2, tools.Count);

            var read = tools[0];
            Assert.AreEqual("read_tool", read["name"].GetValue<string>());
            Assert.AreEqual("Read tool", read["title"].GetValue<string>());
            Assert.AreEqual("Reads", read["description"].GetValue<string>());
            Assert.AreEqual("object", read["inputSchema"]["type"].GetValue<string>());
            Assert.IsTrue(read["annotations"]["readOnlyHint"].GetValue<bool>());
            Assert.IsFalse(read["annotations"]["destructiveHint"].GetValue<bool>());
            Assert.IsTrue(read["annotations"]["idempotentHint"].GetValue<bool>());
            Assert.IsFalse(read["annotations"]["openWorldHint"].GetValue<bool>());

            var write = tools[1];
            Assert.IsFalse(write["annotations"]["readOnlyHint"].GetValue<bool>());
            Assert.IsTrue(write["annotations"]["destructiveHint"].GetValue<bool>());
            Assert.IsFalse(write["annotations"]["idempotentHint"].GetValue<bool>());
        }

        [TestMethod]
        public async Task AToolResultCarriesStructuredContentAndText()
        {
            var response = await this.Legacy("{\"jsonrpc\":\"2.0\",\"id\":3,\"method\":\"tools/call\",\"params\":{\"name\":\"read_tool\",\"arguments\":{\"x\":1,\"s\":\"text\",\"o\":{\"y\":[1,2]}}}}");

            Assert.AreEqual(200, response.Status);

            var result = Result(response);
            Assert.AreEqual("text", result["content"][0]["type"].GetValue<string>());
            Assert.AreEqual("{\"answer\":42}", result["content"][0]["text"].GetValue<string>());
            Assert.AreEqual(42, result["structuredContent"]["answer"].GetValue<int>());
            Assert.IsTrue(result["isError"] == null || !result["isError"].GetValue<bool>());

            // The arguments reach the tool as they were sent
            var call = this._tools.Calls.Single();
            Assert.AreEqual("read_tool", call.Name);
            Assert.AreEqual(1, call.Arguments["x"].GetValue<int>());
            Assert.AreEqual("text", call.Arguments["s"].GetValue<string>());
            Assert.AreEqual(2, call.Arguments["o"]["y"][1].GetValue<int>());
        }

        [TestMethod]
        public async Task AFailedToolIsAnErrorResultNotAnRpcError()
        {
            var response = await this.Legacy("{\"jsonrpc\":\"2.0\",\"id\":3,\"method\":\"tools/call\",\"params\":{\"name\":\"write_tool\"}}");

            Assert.AreEqual(200, response.Status);

            var result = Result(response);
            Assert.IsTrue(result["isError"].GetValue<bool>());
            Assert.AreEqual(403, result["structuredContent"]["status"].GetValue<int>());
            Assert.AreEqual(0, this._tools.Calls.Single().Arguments.Count, "Missing arguments are an empty object");
        }

        [TestMethod]
        public async Task AnUnknownToolIsInvalidParams()
        {
            var response = await this.Legacy("{\"jsonrpc\":\"2.0\",\"id\":4,\"method\":\"tools/call\",\"params\":{\"name\":\"no_such_tool\"}}");

            Assert.AreEqual(-32602, ErrorCode(response));
            Assert.AreEqual(0, this._tools.Calls.Count);
        }

        [TestMethod]
        public async Task AnUnknownMethodIsMethodNotFound()
        {
            var response = await this.Legacy("{\"jsonrpc\":\"2.0\",\"id\":5,\"method\":\"resources/list\"}");

            Assert.AreEqual(-32601, ErrorCode(response));
        }

        [TestMethod]
        public async Task AnUnknownProtocolVersionHeaderIsRefused()
        {
            var response = await this.Legacy("{\"jsonrpc\":\"2.0\",\"id\":5,\"method\":\"tools/list\"}", headerVersion: "2099-01-01");

            Assert.AreEqual(400, response.Status);
            Assert.IsNotNull(response.Message["error"]);
        }

        // ---- 2026-07-28 ----

        [TestMethod]
        public async Task ServerDiscoverSaysWhoTheServerIs()
        {
            var response = await this.Modern("server/discover", null);

            Assert.AreEqual(200, response.Status);

            var result = Result(response);
            CollectionAssert.Contains(result["supportedVersions"].AsArray().Select(v => v.GetValue<string>()).ToArray(), "2026-07-28");
            Assert.IsNotNull(result["capabilities"]["tools"]);
            Assert.AreEqual("Some instructions", result["instructions"].GetValue<string>());
            Assert.IsTrue(response.Body.Contains("durable-functions-monitor"), "The server's name is in the answer");
        }

        [TestMethod]
        public async Task ModernToolsListIsCacheablePerCaller()
        {
            var response = await this.Modern("tools/list", null);

            Assert.AreEqual(200, response.Status);

            var result = Result(response);
            Assert.AreEqual(2, result["tools"].AsArray().Count);
            Assert.AreEqual((int)McpSdkServer.ListToolsTimeToLive.TotalMilliseconds, result["ttlMs"].GetValue<int>());
            Assert.AreEqual("private", result["cacheScope"].GetValue<string>());
        }

        [TestMethod]
        public async Task ModernToolCallReturnsTheToolsResult()
        {
            var response = await this.Modern("tools/call", new JsonObject { ["name"] = "read_tool", ["arguments"] = new JsonObject { ["x"] = 7 } });

            Assert.AreEqual(200, response.Status);
            Assert.AreEqual(42, Result(response)["structuredContent"]["answer"].GetValue<int>());
            Assert.AreEqual(7, this._tools.Calls.Single().Arguments["x"].GetValue<int>());
        }

        [TestMethod]
        [DataRow(null)]
        [DataRow("tools/call")]
        public async Task AMethodHeaderThatDoesNotMatchTheBodyIsRefused(string methodHeader)
        {
            var response = await this.Modern("tools/list", null, methodHeader: methodHeader, overrideMethodHeader: true);

            Assert.AreEqual(400, response.Status);
            Assert.AreEqual(-32020, ErrorCode(response));
        }

        [TestMethod]
        [DataRow(null)]
        [DataRow("write_tool")]
        public async Task ANameHeaderThatDoesNotMatchTheToolIsRefused(string nameHeader)
        {
            var response = await this.Modern("tools/call", new JsonObject { ["name"] = "read_tool" }, nameHeader: nameHeader, overrideNameHeader: true);

            Assert.AreEqual(400, response.Status);
            Assert.AreEqual(-32020, ErrorCode(response));
            Assert.AreEqual(0, this._tools.Calls.Count, "Nothing runs when the headers lie");
        }

        [TestMethod]
        public async Task ClientCapabilitiesAreRequired()
        {
            var response = await this.Modern("tools/list", null, withCapabilities: false);

            Assert.AreEqual(400, response.Status);
            Assert.IsNotNull(response.Message["error"]);
        }

        [TestMethod]
        public async Task AnUnknownModernMethodIs404()
        {
            var response = await this.Modern("resources/list", null);

            Assert.AreEqual(404, response.Status);
            Assert.AreEqual(-32601, ErrorCode(response));
        }

        [TestMethod]
        public async Task AnUnknownModernToolIsInvalidParams()
        {
            var response = await this.Modern("tools/call", new JsonObject { ["name"] = "no_such_tool" });

            Assert.AreEqual(-32602, ErrorCode(response));
            Assert.AreEqual(0, this._tools.Calls.Count);
        }

        [TestMethod]
        public async Task TheIdIsEchoed()
        {
            var response = await this.Modern("tools/list", null, id: "req-17");

            Assert.AreEqual("req-17", response.Message["id"].GetValue<string>());
        }

        // ---- Helpers ----

        private sealed record McpResponse(int Status, IHeaderDictionary Headers, string Body, JsonObject Message);

        private Task<McpResponse> Legacy(string body, string headerVersion = null)
        {
            var headers = new Dictionary<string, string>();
            if (headerVersion != null)
            {
                headers["MCP-Protocol-Version"] = headerVersion;
            }

            return this.PostAsync(body, headers: headers);
        }

        private Task<McpResponse> Modern(
            string method,
            JsonObject parameters,
            string methodHeader = null,
            bool overrideMethodHeader = false,
            string nameHeader = null,
            bool overrideNameHeader = false,
            bool withCapabilities = true,
            string id = null)
        {
            parameters ??= new JsonObject();

            var meta = new JsonObject
            {
                ["io.modelcontextprotocol/protocolVersion"] = "2026-07-28",
                ["io.modelcontextprotocol/clientInfo"] = new JsonObject { ["name"] = "test", ["version"] = "1" }
            };
            if (withCapabilities)
            {
                meta["io.modelcontextprotocol/clientCapabilities"] = new JsonObject();
            }
            parameters["_meta"] = meta;

            var request = new JsonObject
            {
                ["jsonrpc"] = "2.0",
                ["id"] = id != null ? JsonValue.Create(id) : JsonValue.Create(1),
                ["method"] = method,
                ["params"] = parameters
            };

            var headers = new Dictionary<string, string> { ["MCP-Protocol-Version"] = "2026-07-28" };

            string mh = overrideMethodHeader ? methodHeader : method;
            if (mh != null)
            {
                headers["Mcp-Method"] = mh;
            }

            string toolName = parameters["name"]?.GetValue<string>();
            string nh = overrideNameHeader || nameHeader != null ? nameHeader : toolName;
            if (nh != null)
            {
                headers["Mcp-Name"] = nh;
            }

            return this.PostAsync(request.ToJsonString(), headers: headers);
        }

        // A POST as it reaches the endpoint, through the SDK, and the response it writes
        private async Task<McpResponse> PostAsync(string body, IDictionary<string, string> headers = null, string accept = "application/json, text/event-stream")
        {
            // A request's services are the host's, which always have logging (ASP.NET Core's results log)
            var context = new DefaultHttpContext
            {
                RequestServices = new ServiceCollection().AddLogging().BuildServiceProvider()
            };

            context.Request.Method = "POST";
            context.Request.Scheme = "https";
            context.Request.Host = new HostString("myapp.azurewebsites.net");
            context.Request.Path = "/durable-functions-monitor/a/p/i/--Hub/mcp";
            context.Request.ContentType = "application/json";
            context.Request.Headers.Accept = accept;
            context.Request.Body = new MemoryStream(Encoding.UTF8.GetBytes(body));

            foreach (var header in headers ?? new Dictionary<string, string>())
            {
                context.Request.Headers[header.Key] = header.Value;
            }

            var responseBody = new MemoryStream();
            context.Response.Body = responseBody;

            await McpSdkServer.HandlePostAsync(context, this._tools, Server, NullLoggerFactory.Instance);

            string text = Encoding.UTF8.GetString(responseBody.ToArray());

            return new McpResponse(context.Response.StatusCode, context.Response.Headers, text, ParseMessage(text, context.Response.ContentType));
        }

        // The JSON-RPC message of a response: the body itself, or the data of the event that carries it
        private static JsonObject ParseMessage(string text, string contentType)
        {
            if (string.IsNullOrWhiteSpace(text))
            {
                return null;
            }

            if (contentType != null && contentType.StartsWith("text/event-stream", StringComparison.OrdinalIgnoreCase))
            {
                var messages = text
                    .Split('\n')
                    .Where(line => line.StartsWith("data:", StringComparison.Ordinal))
                    .Select(line => JsonNode.Parse(line.Substring(5).Trim()) as JsonObject)
                    .Where(message => message?["id"] != null)
                    .ToList();

                return messages.LastOrDefault();
            }

            return JsonNode.Parse(text) as JsonObject;
        }

        private static JsonObject Result(McpResponse response)
        {
            Assert.IsNotNull(response.Message, $"No JSON-RPC message in: {response.Body}");
            Assert.IsNull(response.Message["error"], $"Unexpected error: {response.Body}");
            Assert.AreEqual("2.0", response.Message["jsonrpc"].GetValue<string>());
            return response.Message["result"].AsObject();
        }

        private static int ErrorCode(McpResponse response)
        {
            Assert.IsNotNull(response.Message?["error"], $"Expected a JSON-RPC error, got: {response.Body}");
            return response.Message["error"]["code"].GetValue<int>();
        }

        private sealed class FakeToolHost : IMcpToolHost
        {
            public List<(string Name, JsonObject Arguments)> Calls { get; } = new();

            public IReadOnlyList<McpToolDescriptor> ListTools() => new[]
            {
                new McpToolDescriptor("read_tool", "Read tool", "Reads", new JsonObject { ["type"] = "object" }, ReadOnly: true, Destructive: false, Idempotent: false),
                new McpToolDescriptor("write_tool", "Write tool", "Writes", new JsonObject { ["type"] = "object" }, ReadOnly: false, Destructive: true, Idempotent: false),
            };

            public Task<McpToolResult> CallToolAsync(string name, JsonObject arguments)
            {
                if (!this.ListTools().Any(t => t.Name == name))
                {
                    throw new McpUnknownToolException(name);
                }

                this.Calls.Add((name, arguments));

                return Task.FromResult(name == "read_tool"
                    ? new McpToolResult(new JsonObject { ["answer"] = 42 }, "{\"answer\":42}", false)
                    : new McpToolResult(new JsonObject { ["status"] = 403 }, "Failed", true));
            }
        }
    }
}
