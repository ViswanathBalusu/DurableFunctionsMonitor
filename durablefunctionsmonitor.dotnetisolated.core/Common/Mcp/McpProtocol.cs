// Copyright (c) Microsoft Corporation.
// Licensed under the MIT license.

using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace DurableFunctionsMonitor.DotNetIsolated.Mcp
{
    /// <summary>
    /// A tool as tools/list describes it
    /// </summary>
    internal sealed record McpToolDescriptor(
        string Name,
        string Title,
        string Description,
        JsonObject InputSchema,
        bool ReadOnly,
        bool Destructive,
        bool Idempotent);

    /// <summary>
    /// What a tool call produced. <see cref="Structured"/> is an object (or null), <see cref="Text"/> what an
    /// older client shows instead.
    /// </summary>
    internal sealed record McpToolResult(JsonObject Structured, string Text, bool IsError);

    /// <summary>
    /// The tools of one caller, and the way to call them. McpProtocol knows nothing else about DfMon.
    /// </summary>
    internal interface IMcpToolHost
    {
        IReadOnlyList<McpToolDescriptor> ListTools();

        /// <summary>
        /// Runs a tool that <see cref="ListTools"/> listed. Failures of the tool are results with
        /// IsError set; only a name that was not listed throws (<see cref="McpUnknownToolException"/>).
        /// </summary>
        Task<McpToolResult> CallToolAsync(string name, JsonObject arguments);
    }

    internal sealed class McpUnknownToolException : Exception
    {
        public McpUnknownToolException(string name) : base($"Unknown tool: {name}") { }
    }

    /// <summary>
    /// Who the server is, for server/discover and initialize
    /// </summary>
    internal sealed record McpServerInfo(string Name, string Title, string Version, string Instructions);

    /// <summary>
    /// What to answer one HTTP request with. A null <see cref="Body"/> means no body at all.
    /// </summary>
    internal sealed record McpHttpResult(int Status, string Body);

    /// <summary>
    /// The MCP Streamable HTTP transport and JSON-RPC layer of DfMon's MCP endpoint: stateless, POST only.
    ///
    /// A request that carries the per-request metadata of revision 2026-07-28 (or says it is one in its
    /// MCP-Protocol-Version header) is served by that revision's rules: versions, capabilities and the
    /// mirrored Mcp-Method / Mcp-Name headers are checked, results carry resultType, errors carry HTTP statuses.
    /// Anything else is an older client (2025-03-26 .. 2025-11-25): initialize is answered, no session is
    /// ever issued, and errors travel in HTTP 200 as those revisions expect - an older client takes a 404 for an
    /// expired session and would start over.
    /// </summary>
    internal static class McpProtocol
    {
        public const string ModernVersion = "2026-07-28";

        // Newest first: initialize falls back to the first one
        public static readonly string[] LegacyVersions = { "2025-11-25", "2025-06-18", "2025-03-26" };

        public const string ProtocolVersionHeader = "MCP-Protocol-Version";
        public const string MethodHeader = "Mcp-Method";
        public const string NameHeader = "Mcp-Name";

        public const string ProtocolVersionMetaKey = "io.modelcontextprotocol/protocolVersion";
        public const string ClientCapabilitiesMetaKey = "io.modelcontextprotocol/clientCapabilities";
        public const string ServerInfoMetaKey = "io.modelcontextprotocol/serverInfo";

        public const int ParseError = -32700;
        public const int InvalidRequest = -32600;
        public const int MethodNotFound = -32601;
        public const int InvalidParams = -32602;
        public const int InternalError = -32603;
        public const int HeaderMismatch = -32020;
        public const int UnsupportedProtocolVersion = -32022;

        // How long a client may keep tools/list and server/discover. The list depends on settings that only
        // change with a restart, and on who calls (hence 'private').
        public const int ListTtlMs = 300_000;

        /// <summary>
        /// Handles one HTTP request to the MCP endpoint.
        /// </summary>
        /// <param name="httpMethod">GET, POST, ...</param>
        /// <param name="getHeader">Reads a request header (case-insensitively); null when absent</param>
        /// <param name="body">The request body</param>
        /// <param name="server">Who the server is</param>
        /// <param name="tools">The caller's tools</param>
        public static async Task<McpHttpResult> HandleAsync(string httpMethod, Func<string, string> getHeader, string body, McpServerInfo server, IMcpToolHost tools)
        {
            if (!string.Equals(httpMethod, "POST", StringComparison.OrdinalIgnoreCase))
            {
                // No GET stream (removed in 2026-07-28, optional before) and no sessions to DELETE
                return new McpHttpResult(405, null);
            }

            JsonNode message;
            try
            {
                message = string.IsNullOrWhiteSpace(body) ? null : JsonNode.Parse(body);
            }
            catch (JsonException)
            {
                return Error(400, null, ParseError, "Parse error");
            }

            if (message is JsonArray)
            {
                return Error(400, null, InvalidRequest, "JSON-RPC batches are not supported");
            }

            if (message is not JsonObject request)
            {
                return Error(400, null, InvalidRequest, "Invalid request");
            }

            string method = GetString(request, "method");
            bool hasId = request.TryGetPropertyValue("id", out var idNode);
            var id = idNode?.DeepClone();

            if (method == null)
            {
                // A client's response (to nothing: this server never asks the client anything)
                if (request.ContainsKey("result") || request.ContainsKey("error"))
                {
                    return new McpHttpResult(202, null);
                }

                return Error(400, id, InvalidRequest, "Invalid request: 'method' is missing");
            }

            if (GetString(request, "jsonrpc") != "2.0")
            {
                return Error(400, id, InvalidRequest, "Invalid request: 'jsonrpc' must be '2.0'");
            }

            if (!hasId)
            {
                // notifications/initialized, notifications/cancelled, ... - accepted, nothing to answer
                return new McpHttpResult(202, null);
            }

            if (!(id is JsonValue idValue && (idValue.TryGetValue<string>(out _) || idValue.TryGetValue<long>(out _) || idValue.TryGetValue<double>(out _))))
            {
                return Error(400, null, InvalidRequest, "Invalid request: 'id' must be a string or a number");
            }

            var parameters = request["params"] as JsonObject;

            if (method == "initialize")
            {
                // Selects the older revisions' semantics, whatever else the request says
                return Result(id, Initialize(parameters, server));
            }

            string headerVersion = getHeader(ProtocolVersionHeader)?.Trim();
            var meta = parameters?["_meta"] as JsonObject;
            bool hasMetaVersion = meta != null && meta.ContainsKey(ProtocolVersionMetaKey);

            if (hasMetaVersion || headerVersion == ModernVersion)
            {
                return await HandleModernAsync(id, method, parameters, meta, headerVersion, getHeader, server, tools);
            }

            if (headerVersion != null && !LegacyVersions.Contains(headerVersion))
            {
                return Error(400, id, UnsupportedProtocolVersion, "Unsupported protocol version", new JsonObject
                {
                    ["supported"] = ToJsonArray(new[] { ModernVersion }.Concat(LegacyVersions)),
                    ["requested"] = headerVersion
                });
            }

            return await HandleLegacyAsync(id, method, parameters, server, tools);
        }

        /// <summary>
        /// Whether a request with this Origin header may be served. No Origin (agents, CLIs, VS Code's MCP
        /// client) is fine; a browser page may only call from DfMon's own origin.
        /// </summary>
        /// <param name="origin">The Origin header, or null</param>
        /// <param name="requestUrl">The URL the request arrived at</param>
        /// <param name="forwardedHost">The X-Forwarded-Host header (a reverse proxy in front of the host), or null</param>
        public static bool IsOriginAllowed(string origin, Uri requestUrl, string forwardedHost)
        {
            if (string.IsNullOrWhiteSpace(origin))
            {
                return true;
            }

            if (!Uri.TryCreate(origin.Trim(), UriKind.Absolute, out var originUri))
            {
                return false;
            }

            if (string.Equals(originUri.Authority, requestUrl.Authority, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }

            return !string.IsNullOrWhiteSpace(forwardedHost) &&
                forwardedHost.Split(',').Any(h => string.Equals(originUri.Authority, h.Trim(), StringComparison.OrdinalIgnoreCase));
        }

        /// <summary>
        /// Decodes a header value that may use the '=?base64?...?=' form of 2026-07-28 (for non-ASCII names)
        /// </summary>
        public static string DecodeHeaderValue(string value)
        {
            if (value != null && value.StartsWith("=?base64?", StringComparison.OrdinalIgnoreCase) && value.EndsWith("?="))
            {
                try
                {
                    return Encoding.UTF8.GetString(Convert.FromBase64String(value.Substring(9, value.Length - 11)));
                }
                catch (FormatException)
                {
                    return value;
                }
            }

            return value;
        }

        private static async Task<McpHttpResult> HandleModernAsync(JsonNode id, string method, JsonObject parameters, JsonObject meta, string headerVersion, Func<string, string> getHeader, McpServerInfo server, IMcpToolHost tools)
        {
            if (meta == null || !(meta[ProtocolVersionMetaKey] is JsonValue versionValue) || !versionValue.TryGetValue<string>(out var metaVersion))
            {
                return Error(400, id, InvalidParams, $"Invalid params: '_meta.{ProtocolVersionMetaKey}' is required");
            }

            if (metaVersion != ModernVersion)
            {
                return Error(400, id, UnsupportedProtocolVersion, "Unsupported protocol version", new JsonObject
                {
                    ["supported"] = ToJsonArray(new[] { ModernVersion }),
                    ["requested"] = metaVersion
                });
            }

            if (headerVersion != metaVersion)
            {
                return Error(400, id, HeaderMismatch, $"Header mismatch: {ProtocolVersionHeader} header value '{headerVersion}' does not match body value '{metaVersion}'");
            }

            string methodHeader = DecodeHeaderValue(getHeader(MethodHeader)?.Trim());
            if (methodHeader != method)
            {
                return Error(400, id, HeaderMismatch, $"Header mismatch: {MethodHeader} header value '{methodHeader}' does not match body value '{method}'");
            }

            if (method == "tools/call")
            {
                string nameHeader = DecodeHeaderValue(getHeader(NameHeader)?.Trim());
                string name = GetString(parameters, "name");

                if (nameHeader != name)
                {
                    return Error(400, id, HeaderMismatch, $"Header mismatch: {NameHeader} header value '{nameHeader}' does not match body value '{name}'");
                }
            }

            if (meta[ClientCapabilitiesMetaKey] is not JsonObject)
            {
                return Error(400, id, InvalidParams, $"Invalid params: '_meta.{ClientCapabilitiesMetaKey}' is required");
            }

            switch (method)
            {
                case "server/discover":
                    return Result(id, Complete(Discover(server), cacheable: true));

                case "ping":
                    return Result(id, Complete(new JsonObject()));

                case "tools/list":
                    if (parameters?["cursor"] != null)
                    {
                        return Error(400, id, InvalidParams, "Invalid params: unknown cursor");
                    }
                    return Result(id, Complete(ListTools(tools), cacheable: true));

                case "tools/call":
                    return await CallToolAsync(id, parameters, tools, modern: true);

                default:
                    return Error(404, id, MethodNotFound, $"Method not found: {method}");
            }
        }

        private static async Task<McpHttpResult> HandleLegacyAsync(JsonNode id, string method, JsonObject parameters, McpServerInfo server, IMcpToolHost tools)
        {
            switch (method)
            {
                case "server/discover":
                    return Result(id, Complete(Discover(server), cacheable: true));

                case "ping":
                    return Result(id, new JsonObject());

                case "tools/list":
                    if (parameters?["cursor"] != null)
                    {
                        return Error(200, id, InvalidParams, "Invalid params: unknown cursor");
                    }
                    return Result(id, ListTools(tools));

                case "tools/call":
                    return await CallToolAsync(id, parameters, tools, modern: false);

                default:
                    return Error(200, id, MethodNotFound, $"Method not found: {method}");
            }
        }

        private static async Task<McpHttpResult> CallToolAsync(JsonNode id, JsonObject parameters, IMcpToolHost tools, bool modern)
        {
            int errorStatus = modern ? 400 : 200;

            string name = GetString(parameters, "name");
            if (string.IsNullOrEmpty(name))
            {
                return Error(errorStatus, id, InvalidParams, "Invalid params: 'name' is required");
            }

            var argumentsNode = parameters["arguments"];
            if (argumentsNode != null && argumentsNode is not JsonObject)
            {
                return Error(errorStatus, id, InvalidParams, "Invalid params: 'arguments' must be an object");
            }

            var arguments = (argumentsNode as JsonObject)?.DeepClone() as JsonObject ?? new JsonObject();

            McpToolResult toolResult;
            try
            {
                toolResult = await tools.CallToolAsync(name, arguments);
            }
            catch (McpUnknownToolException ex)
            {
                return Error(errorStatus, id, InvalidParams, ex.Message);
            }
            catch (Exception ex)
            {
                return Error(modern ? 500 : 200, id, InternalError, $"Internal error: {ex.Message}");
            }

            var result = new JsonObject
            {
                ["content"] = new JsonArray(new JsonObject { ["type"] = "text", ["text"] = toolResult.Text ?? string.Empty })
            };

            if (toolResult.Structured != null)
            {
                result["structuredContent"] = toolResult.Structured.DeepClone();
            }

            if (toolResult.IsError)
            {
                result["isError"] = true;
            }

            return Result(id, modern ? Complete(result) : result);
        }

        private static JsonObject Initialize(JsonObject parameters, McpServerInfo server)
        {
            string requested = GetString(parameters, "protocolVersion");

            return new JsonObject
            {
                ["protocolVersion"] = LegacyVersions.Contains(requested) ? requested : LegacyVersions[0],
                ["capabilities"] = Capabilities(),
                ["serverInfo"] = ServerInfo(server),
                ["instructions"] = server.Instructions
            };
        }

        private static JsonObject Discover(McpServerInfo server)
        {
            return new JsonObject
            {
                ["supportedVersions"] = ToJsonArray(new[] { ModernVersion }),
                ["capabilities"] = Capabilities(),
                ["instructions"] = server.Instructions,
                ["_meta"] = new JsonObject { [ServerInfoMetaKey] = ServerInfo(server) }
            };
        }

        private static JsonObject ListTools(IMcpToolHost tools)
        {
            var list = new JsonArray();

            foreach (var tool in tools.ListTools())
            {
                list.Add(new JsonObject
                {
                    ["name"] = tool.Name,
                    ["title"] = tool.Title,
                    ["description"] = tool.Description,
                    ["inputSchema"] = tool.InputSchema.DeepClone(),
                    ["annotations"] = new JsonObject
                    {
                        ["title"] = tool.Title,
                        ["readOnlyHint"] = tool.ReadOnly,
                        ["destructiveHint"] = !tool.ReadOnly && tool.Destructive,
                        ["idempotentHint"] = tool.ReadOnly || tool.Idempotent,
                        // A Task Hub is a closed world: no tool reaches beyond it
                        ["openWorldHint"] = false
                    }
                });
            }

            return new JsonObject { ["tools"] = list };
        }

        private static JsonObject Capabilities()
        {
            return new JsonObject { ["tools"] = new JsonObject { ["listChanged"] = false } };
        }

        private static JsonObject ServerInfo(McpServerInfo server)
        {
            return new JsonObject
            {
                ["name"] = server.Name,
                ["title"] = server.Title,
                ["version"] = server.Version
            };
        }

        // The fields every 2026-07-28 result carries
        private static JsonObject Complete(JsonObject result, bool cacheable = false)
        {
            result["resultType"] = "complete";

            if (cacheable)
            {
                result["ttlMs"] = ListTtlMs;
                result["cacheScope"] = "private";
            }

            return result;
        }

        private static McpHttpResult Result(JsonNode id, JsonObject result)
        {
            var response = new JsonObject
            {
                ["jsonrpc"] = "2.0",
                ["id"] = id?.DeepClone(),
                ["result"] = result
            };

            return new McpHttpResult(200, response.ToJsonString());
        }

        private static McpHttpResult Error(int status, JsonNode id, int code, string message, JsonNode data = null)
        {
            var error = new JsonObject
            {
                ["code"] = code,
                ["message"] = message
            };

            if (data != null)
            {
                error["data"] = data;
            }

            var response = new JsonObject
            {
                ["jsonrpc"] = "2.0",
                ["id"] = id?.DeepClone(),
                ["error"] = error
            };

            return new McpHttpResult(status, response.ToJsonString());
        }

        private static string GetString(JsonObject obj, string name)
        {
            return obj?[name] is JsonValue value && value.TryGetValue<string>(out var result) ? result : null;
        }

        private static JsonArray ToJsonArray(IEnumerable<string> values)
        {
            return new JsonArray(values.Select(v => (JsonNode)JsonValue.Create(v)).ToArray());
        }
    }
}
