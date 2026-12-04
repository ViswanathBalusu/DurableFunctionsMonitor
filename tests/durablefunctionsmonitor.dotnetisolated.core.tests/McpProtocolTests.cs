// Copyright (c) Microsoft Corporation.
// Licensed under the MIT license.

using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using DurableFunctionsMonitor.DotNetIsolated.Mcp;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace durablefunctionsmonitor.dotnetisolated.core.tests
{
    /// <summary>
    /// The transport and JSON-RPC layer of the MCP endpoint, for both kinds of client it serves: those of
    /// revision 2026-07-28 (stateless, per-request _meta, mirrored headers) and the older ones that still
    /// send initialize.
    /// </summary>
    [TestClass]
    public class McpProtocolTests
    {
        private static readonly McpServerInfo Server = new McpServerInfo("durable-functions-monitor", "Durable Functions Monitor (Hub)", "7.0.0", "Some instructions");

        private FakeToolHost _tools;

        [TestInitialize]
        public void TestInit()
        {
            this._tools = new FakeToolHost();
        }

        // ---- Transport ----

        [TestMethod]
        [DataRow("GET")]
        [DataRow("DELETE")]
        public async Task OnlyPostIsServed(string method)
        {
            var result = await McpProtocol.HandleAsync(method, NoHeaders, null, Server, this._tools);

            Assert.AreEqual(405, result.Status);
            Assert.IsNull(result.Body);
        }

        [TestMethod]
        public async Task ANotificationIsAcceptedWithoutABody()
        {
            var result = await Legacy("{\"jsonrpc\":\"2.0\",\"method\":\"notifications/initialized\"}");

            Assert.AreEqual(202, result.Status);
            Assert.IsNull(result.Body);
        }

        [TestMethod]
        public async Task MalformedJsonIsAParseError()
        {
            var result = await Legacy("{ not json");

            Assert.AreEqual(400, result.Status);
            Assert.AreEqual(-32700, ErrorCode(result));
        }

        [TestMethod]
        public async Task BatchesAreRefused()
        {
            var result = await Legacy("[{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"ping\"}]");

            Assert.AreEqual(400, result.Status);
            Assert.AreEqual(-32600, ErrorCode(result));
        }

        [TestMethod]
        public async Task ARequestWithoutJsonRpc20IsInvalid()
        {
            var result = await Legacy("{\"id\":1,\"method\":\"ping\"}");

            Assert.AreEqual(400, result.Status);
            Assert.AreEqual(-32600, ErrorCode(result));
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
            Assert.AreEqual(allowed, McpProtocol.IsOriginAllowed(origin, new Uri("https://myapp.azurewebsites.net/durable-functions-monitor/a/p/i/--Hub/mcp"), forwardedHost));
        }

        // ---- Older clients (2025-03-26 .. 2025-11-25) ----

        [TestMethod]
        [DataRow("2025-06-18", "2025-06-18")]
        [DataRow("2025-11-25", "2025-11-25")]
        [DataRow("2025-03-26", "2025-03-26")]
        [DataRow("2024-11-05", "2025-11-25")]
        public async Task InitializeAgreesOnAnOlderRevision(string requested, string agreed)
        {
            var result = await Legacy($"{{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"initialize\",\"params\":{{\"protocolVersion\":\"{requested}\",\"capabilities\":{{}},\"clientInfo\":{{\"name\":\"test\",\"version\":\"1\"}}}}}}");

            Assert.AreEqual(200, result.Status);

            var body = Result(result);
            Assert.AreEqual(agreed, body["protocolVersion"].GetValue<string>());
            Assert.IsNotNull(body["capabilities"]["tools"]);
            Assert.AreEqual("durable-functions-monitor", body["serverInfo"]["name"].GetValue<string>());
            Assert.AreEqual("7.0.0", body["serverInfo"]["version"].GetValue<string>());
            Assert.AreEqual("Some instructions", body["instructions"].GetValue<string>());
            Assert.IsNull(body["resultType"], "Older clients get no 2026-07-28 fields");
        }

        [TestMethod]
        public async Task NoSessionIsEverIssued()
        {
            // The result carries no session id - there is no header to carry one in, and nothing in the body.
            var result = await Legacy("{\"jsonrpc\":\"2.0\",\"id\":\"a\",\"method\":\"initialize\",\"params\":{\"protocolVersion\":\"2025-06-18\"}}");

            Assert.IsFalse(result.Body.Contains("session", StringComparison.OrdinalIgnoreCase));
            Assert.AreEqual("a", JsonNode.Parse(result.Body)["id"].GetValue<string>());
        }

        [TestMethod]
        public async Task ToolsAreListedWithTheirSchemasAndHints()
        {
            var result = await Legacy("{\"jsonrpc\":\"2.0\",\"id\":2,\"method\":\"tools/list\"}", headerVersion: "2025-06-18");

            Assert.AreEqual(200, result.Status);

            var tools = Result(result)["tools"].AsArray();
            Assert.AreEqual(2, tools.Count);

            var read = tools[0];
            Assert.AreEqual("read_tool", read["name"].GetValue<string>());
            Assert.AreEqual("Read tool", read["title"].GetValue<string>());
            Assert.AreEqual("object", read["inputSchema"]["type"].GetValue<string>());
            Assert.IsTrue(read["annotations"]["readOnlyHint"].GetValue<bool>());
            Assert.IsFalse(read["annotations"]["destructiveHint"].GetValue<bool>());
            Assert.IsFalse(read["annotations"]["openWorldHint"].GetValue<bool>());

            var write = tools[1];
            Assert.IsFalse(write["annotations"]["readOnlyHint"].GetValue<bool>());
            Assert.IsTrue(write["annotations"]["destructiveHint"].GetValue<bool>());
            Assert.IsFalse(write["annotations"]["idempotentHint"].GetValue<bool>());

            Assert.IsNull(Result(result)["ttlMs"]);
        }

        [TestMethod]
        public async Task AToolResultCarriesStructuredContentAndText()
        {
            var result = await Legacy("{\"jsonrpc\":\"2.0\",\"id\":3,\"method\":\"tools/call\",\"params\":{\"name\":\"read_tool\",\"arguments\":{\"x\":1}}}");

            Assert.AreEqual(200, result.Status);

            var body = Result(result);
            Assert.AreEqual("text", body["content"][0]["type"].GetValue<string>());
            Assert.AreEqual("{\"answer\":42}", body["content"][0]["text"].GetValue<string>());
            Assert.AreEqual(42, body["structuredContent"]["answer"].GetValue<int>());
            Assert.IsNull(body["isError"]);

            Assert.AreEqual("read_tool", this._tools.Calls.Single().Name);
            Assert.AreEqual(1, this._tools.Calls.Single().Arguments["x"].GetValue<int>());
        }

        [TestMethod]
        public async Task AFailedToolIsAnErrorResultNotAnRpcError()
        {
            var result = await Legacy("{\"jsonrpc\":\"2.0\",\"id\":3,\"method\":\"tools/call\",\"params\":{\"name\":\"write_tool\"}}");

            Assert.AreEqual(200, result.Status);
            Assert.IsTrue(Result(result)["isError"].GetValue<bool>());
            Assert.AreEqual(0, this._tools.Calls.Single().Arguments.Count, "Missing arguments are an empty object");
        }

        [TestMethod]
        public async Task AnUnknownToolIsInvalidParams()
        {
            var result = await Legacy("{\"jsonrpc\":\"2.0\",\"id\":4,\"method\":\"tools/call\",\"params\":{\"name\":\"no_such_tool\"}}");

            Assert.AreEqual(200, result.Status, "Older clients get JSON-RPC errors in HTTP 200");
            Assert.AreEqual(-32602, ErrorCode(result));
        }

        [TestMethod]
        public async Task AToolThatThrowsIsAnInternalError()
        {
            var result = await Legacy("{\"jsonrpc\":\"2.0\",\"id\":4,\"method\":\"tools/call\",\"params\":{\"name\":\"throwing_tool\"}}");

            Assert.AreEqual(-32603, ErrorCode(result));
        }

        [TestMethod]
        public async Task AnUnknownMethodIsMethodNotFoundInHttp200()
        {
            // An older client takes a 404 for an expired session and starts over
            var result = await Legacy("{\"jsonrpc\":\"2.0\",\"id\":5,\"method\":\"resources/list\"}");

            Assert.AreEqual(200, result.Status);
            Assert.AreEqual(-32601, ErrorCode(result));
        }

        [TestMethod]
        public async Task AnUnknownProtocolVersionHeaderIsRefused()
        {
            var result = await Legacy("{\"jsonrpc\":\"2.0\",\"id\":5,\"method\":\"tools/list\"}", headerVersion: "2099-01-01");

            Assert.AreEqual(400, result.Status);
            Assert.AreEqual(-32022, ErrorCode(result));
        }

        [TestMethod]
        public async Task PingAnswersEmpty()
        {
            var result = await Legacy("{\"jsonrpc\":\"2.0\",\"id\":6,\"method\":\"ping\"}");

            Assert.AreEqual(200, result.Status);
            Assert.AreEqual(0, Result(result).Count);
        }

        // ---- 2026-07-28 ----

        [TestMethod]
        public async Task ModernToolsListIsCacheablePerCaller()
        {
            var result = await Modern("tools/list", null);

            Assert.AreEqual(200, result.Status);

            var body = Result(result);
            Assert.AreEqual("complete", body["resultType"].GetValue<string>());
            Assert.AreEqual(McpProtocol.ListTtlMs, body["ttlMs"].GetValue<int>());
            Assert.AreEqual("private", body["cacheScope"].GetValue<string>());
            Assert.AreEqual(2, body["tools"].AsArray().Count);
        }

        [TestMethod]
        public async Task ServerDiscoverSaysWhoTheServerIs()
        {
            var result = await Modern("server/discover", null);

            Assert.AreEqual(200, result.Status);

            var body = Result(result);
            Assert.AreEqual("complete", body["resultType"].GetValue<string>());
            CollectionAssert.AreEqual(new[] { "2026-07-28" }, body["supportedVersions"].AsArray().Select(v => v.GetValue<string>()).ToArray());
            Assert.IsNotNull(body["capabilities"]["tools"]);
            Assert.AreEqual("durable-functions-monitor", body["_meta"]["io.modelcontextprotocol/serverInfo"]["name"].GetValue<string>());
            Assert.AreEqual("Some instructions", body["instructions"].GetValue<string>());
            Assert.IsNotNull(body["ttlMs"]);
        }

        [TestMethod]
        public async Task ModernToolCallResultIsComplete()
        {
            var result = await Modern("tools/call", new JsonObject { ["name"] = "read_tool", ["arguments"] = new JsonObject() });

            Assert.AreEqual(200, result.Status);
            Assert.AreEqual("complete", Result(result)["resultType"].GetValue<string>());
            Assert.AreEqual(42, Result(result)["structuredContent"]["answer"].GetValue<int>());
        }

        [TestMethod]
        public async Task ANonAsciiToolNameMayArriveBase64Encoded()
        {
            string encoded = "=?base64?" + Convert.ToBase64String(Encoding.UTF8.GetBytes("read_tool")) + "?=";

            var result = await Modern("tools/call", new JsonObject { ["name"] = "read_tool" }, nameHeader: encoded);

            Assert.AreEqual(200, result.Status);
        }

        [TestMethod]
        public async Task AMissingProtocolVersionHeaderIsAHeaderMismatch()
        {
            var result = await Modern("tools/list", null, headerVersion: null);

            Assert.AreEqual(400, result.Status);
            Assert.AreEqual(-32020, ErrorCode(result));
        }

        [TestMethod]
        [DataRow(null)]
        [DataRow("tools/call")]
        public async Task AMethodHeaderThatDoesNotMatchTheBodyIsRefused(string methodHeader)
        {
            var result = await Modern("tools/list", null, methodHeader: methodHeader, overrideMethodHeader: true);

            Assert.AreEqual(400, result.Status);
            Assert.AreEqual(-32020, ErrorCode(result));
        }

        [TestMethod]
        [DataRow(null)]
        [DataRow("write_tool")]
        public async Task ANameHeaderThatDoesNotMatchTheToolIsRefused(string nameHeader)
        {
            var result = await Modern("tools/call", new JsonObject { ["name"] = "read_tool" }, nameHeader: nameHeader, overrideNameHeader: true);

            Assert.AreEqual(400, result.Status);
            Assert.AreEqual(-32020, ErrorCode(result));
            Assert.AreEqual(0, this._tools.Calls.Count, "Nothing runs when the headers lie");
        }

        [TestMethod]
        public async Task AnUnsupportedModernVersionNamesTheSupportedOnes()
        {
            var result = await Modern("tools/list", null, metaVersion: "2099-01-01", headerVersion: "2099-01-01");

            Assert.AreEqual(400, result.Status);
            Assert.AreEqual(-32022, ErrorCode(result));

            var data = JsonNode.Parse(result.Body)["error"]["data"];
            Assert.AreEqual("2099-01-01", data["requested"].GetValue<string>());
            CollectionAssert.Contains(data["supported"].AsArray().Select(v => v.GetValue<string>()).ToArray(), "2026-07-28");
        }

        [TestMethod]
        public async Task ClientCapabilitiesAreRequired()
        {
            var result = await Modern("tools/list", null, withCapabilities: false);

            Assert.AreEqual(400, result.Status);
            Assert.AreEqual(-32602, ErrorCode(result));
        }

        [TestMethod]
        public async Task AModernHeaderWithoutMetaIsInvalidParams()
        {
            var headers = new Dictionary<string, string> { ["MCP-Protocol-Version"] = "2026-07-28", ["Mcp-Method"] = "tools/list" };

            var result = await McpProtocol.HandleAsync("POST", h => Header(headers, h), "{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"tools/list\"}", Server, this._tools);

            Assert.AreEqual(400, result.Status);
            Assert.AreEqual(-32602, ErrorCode(result));
        }

        [TestMethod]
        public async Task AnUnknownModernMethodIs404()
        {
            var result = await Modern("resources/list", null);

            Assert.AreEqual(404, result.Status);
            Assert.AreEqual(-32601, ErrorCode(result));
        }

        [TestMethod]
        public async Task AnUnknownModernToolIs400()
        {
            var result = await Modern("tools/call", new JsonObject { ["name"] = "no_such_tool" });

            Assert.AreEqual(400, result.Status);
            Assert.AreEqual(-32602, ErrorCode(result));
        }

        [TestMethod]
        public async Task TheIdIsEchoed()
        {
            var result = await Modern("ping", null, id: "req-17");

            Assert.AreEqual("req-17", JsonNode.Parse(result.Body)["id"].GetValue<string>());
            Assert.AreEqual("complete", Result(result)["resultType"].GetValue<string>());
        }

        // ---- Helpers ----

        private static string NoHeaders(string name) => null;

        private static string Header(IReadOnlyDictionary<string, string> headers, string name)
        {
            return headers.FirstOrDefault(kv => string.Equals(kv.Key, name, StringComparison.OrdinalIgnoreCase)).Value;
        }

        private Task<McpHttpResult> Legacy(string body, string headerVersion = null)
        {
            var headers = new Dictionary<string, string>();
            if (headerVersion != null)
            {
                headers["MCP-Protocol-Version"] = headerVersion;
            }

            return McpProtocol.HandleAsync("POST", h => Header(headers, h), body, Server, this._tools);
        }

        private Task<McpHttpResult> Modern(
            string method,
            JsonObject parameters,
            string metaVersion = "2026-07-28",
            string headerVersion = "2026-07-28",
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
                ["io.modelcontextprotocol/protocolVersion"] = metaVersion,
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

            var headers = new Dictionary<string, string>();
            if (headerVersion != null)
            {
                headers["MCP-Protocol-Version"] = headerVersion;
            }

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

            return McpProtocol.HandleAsync("POST", h => Header(headers, h), request.ToJsonString(), Server, this._tools);
        }

        private static JsonObject Result(McpHttpResult result)
        {
            var body = JsonNode.Parse(result.Body);
            Assert.IsNull(body["error"], $"Unexpected error: {result.Body}");
            Assert.AreEqual("2.0", body["jsonrpc"].GetValue<string>());
            return body["result"].AsObject();
        }

        private static int ErrorCode(McpHttpResult result)
        {
            return JsonNode.Parse(result.Body)["error"]["code"].GetValue<int>();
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
                if (name == "throwing_tool")
                {
                    throw new InvalidOperationException("boom");
                }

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
