// Copyright (c) Microsoft Corporation.
// Licensed under the MIT license.

using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Azure.Functions.Worker;
using Microsoft.Azure.Functions.Worker.Http;
using Microsoft.DurableTask.Client;
using Microsoft.Extensions.Logging;

namespace DurableFunctionsMonitor.DotNetIsolated.Mcp
{
    /// <summary>
    /// Runs the tools of one MCP request: lists the ones this caller gets, and calls one by invoking the DfMon
    /// API function behind it with the request DfMon's page would have sent.
    ///
    /// The middleware has already authenticated the caller for a Read operation. A tool that writes is
    /// authorized again, for its own OperationKind, exactly as the middleware would authorize its API route,
    /// and is written to the audit log as that route.
    /// </summary>
    internal sealed class McpToolRunner : IMcpToolHost
    {
        public McpToolRunner(
            FunctionContext context,
            HttpRequestData request,
            DurableTaskClient durableClient,
            string connName,
            string hubName,
            DfmSettings settings,
            DfmExtensionPoints extensionPoints,
            DfmMode mode,
            ILogger log)
        {
            this._context = context;
            this._request = request;
            this._durableClient = durableClient;
            this._connName = connName;
            this._hubName = hubName;
            this._settings = settings;
            this._extensionPoints = extensionPoints;
            this._log = log;

            this._tools = McpTools.For(settings, mode, Capabilities.Compute(settings, extensionPoints, mode));
        }

        /// <summary>
        /// Whether any listed tool changes something
        /// </summary>
        public bool HasWriteTools => this._tools.Any(t => t.Kind != OperationKind.Read);

        public IReadOnlyList<McpToolDescriptor> ListTools() => this._tools.Select(t => t.ToDescriptor()).ToList();

        public async Task<McpToolResult> CallToolAsync(string name, JsonObject arguments)
        {
            var tool = this._tools.FirstOrDefault(t => t.Name == name) ?? throw new McpUnknownToolException(name);

            McpApiCall call;
            try
            {
                call = tool.Build(new McpArgs(arguments));
            }
            catch (McpToolArgumentException ex)
            {
                return new McpToolResult(new JsonObject { ["error"] = ex.Message }, $"Invalid arguments: {ex.Message}", true);
            }

            var innerRequest = new McpInnerHttpRequest(this._context, call.Method, this.GetApiUrl(call), call.Body, this._request.Identities);

            if (tool.Kind != OperationKind.Read)
            {
                var refusal = await this.AuthorizeAsync(tool.Kind);
                if (refusal.HasValue)
                {
                    AuditWriter.RecordCall(this._context, innerRequest, call.Action, tool.Kind, this._settings, this._extensionPoints, refusal.Value.Status, refusal.Value.Message, this._log);
                    return Failure(refusal.Value.Status, refusal.Value.Message, false);
                }
            }

            // What an API function may tell the audit record about itself, from this call only
            this._context.Items.Remove(Globals.DfmAuditMessageContextValue);
            this._context.Items.Remove(Globals.DfmAuditOperationContextValue);

            HttpStatusCode status;
            string body;
            bool isJson;

            try
            {
                var response = await call.Invoke(new McpInvocation
                {
                    Request = innerRequest,
                    DurableClient = this._durableClient,
                    ConnName = this._connName,
                    HubName = this._hubName,
                    Context = this._context
                });

                status = response.StatusCode;
                body = response is McpInnerHttpResponse inner ? inner.ReadBody() : null;
                isJson = response is McpInnerHttpResponse innerResponse && innerResponse.IsJson;
            }
            catch (Exception ex)
            {
                // What the middleware answers an API call that throws with
                this._log.LogError(ex, "DFM MCP tool {ToolName} failed", name);

                status = HttpStatusCode.BadRequest;
                body = ex.Message;
                isJson = false;
            }

            if (tool.Kind != OperationKind.Read)
            {
                AuditWriter.RecordCall(this._context, innerRequest, call.Action, tool.Kind, this._settings, this._extensionPoints, status, body, this._log);
            }

            return ToResult(status, body, isJson);
        }

        /// <summary>
        /// Turns an API response into a tool result: the JSON as structured content (an array wrapped as
        /// { items }), the same JSON as text; a failure as an error result with the API's status and message.
        /// </summary>
        internal static McpToolResult ToResult(HttpStatusCode status, string body, bool isJson)
        {
            int code = (int)status;
            var json = isJson ? TryParse(body) : null;

            if (code < 200 || code >= 300)
            {
                return Failure(status, body, isJson);
            }

            if (json is JsonObject obj)
            {
                return new McpToolResult(obj, body, false);
            }

            if (json is JsonArray array)
            {
                return new McpToolResult(new JsonObject { ["items"] = array }, body, false);
            }

            if (string.IsNullOrEmpty(body))
            {
                return new McpToolResult(new JsonObject { ["ok"] = true }, "Done.", false);
            }

            return new McpToolResult(json == null ? null : new JsonObject { ["value"] = json }, body, false);
        }

        private static McpToolResult Failure(HttpStatusCode status, string body, bool isJson)
        {
            int code = (int)status;
            var json = isJson ? TryParse(body) : null;

            var structured = new JsonObject
            {
                ["status"] = code,
                ["error"] = json ?? (JsonNode)JsonValue.Create(body ?? string.Empty)
            };

            string text = string.IsNullOrEmpty(body)
                ? $"Failed with HTTP {code} ({status})."
                : $"Failed with HTTP {code} ({status}): {body}";

            return new McpToolResult(structured, text, true);
        }

        private static JsonNode TryParse(string body)
        {
            if (string.IsNullOrWhiteSpace(body))
            {
                return null;
            }

            try
            {
                return JsonNode.Parse(body);
            }
            catch (JsonException)
            {
                return null;
            }
        }

        // Authorizes the caller for a Write or Dangerous tool, the way the middleware authorizes the API route.
        // Null when allowed, the status and message of the refusal otherwise.
        private async Task<(HttpStatusCode Status, string Message)?> AuthorizeAsync(OperationKind kind)
        {
            try
            {
                var (mode, userName, identity) = await Auth.ValidateIdentityAndGetUserAsync(
                    this._request,
                    kind,
                    this._settings,
                    known =>
                    {
                        this._context.Items[Globals.DfmUserNameContextValue] = known.UserName;
                        this._context.Items[Globals.DfmIdentityContextValue] = known;
                    },
                    bearerSkipsXsrf: true);

                this._context.Items[Globals.DfmModeContextValue] = mode;
                this._context.Items[Globals.DfmUserNameContextValue] = userName;
                this._context.Items[Globals.DfmIdentityContextValue] = identity;

                return null;
            }
            catch (DfmUnauthorizedException ex)
            {
                this._log.LogError(ex, "DFM failed to authenticate MCP tool call");
                return (HttpStatusCode.Unauthorized, ex.Message);
            }
            catch (DfmAccessViolationException ex)
            {
                this._log.LogError(ex, "DFM failed to authorize MCP tool call");
                return (HttpStatusCode.Forbidden, ex.Message);
            }
        }

        // The URL of the API route the call stands for, next to the MCP endpoint itself:
        // .../a/p/i/{connName}-{hubName}/mcp -> .../a/p/i/{connName}-{hubName}{path}
        private Uri GetApiUrl(McpApiCall call)
        {
            var url = this._request.Url;
            string path = url.AbsolutePath;

            string hubBase = path.EndsWith(McpRouteSuffix, StringComparison.OrdinalIgnoreCase)
                ? path.Substring(0, path.Length - McpRouteSuffix.Length)
                : path.TrimEnd('/');

            string basePath = hubBase;
            if (call.HubLess)
            {
                int apiIndex = hubBase.LastIndexOf(ApiSegment, StringComparison.OrdinalIgnoreCase);
                basePath = apiIndex >= 0 ? hubBase.Substring(0, apiIndex + ApiSegment.Length - 1) : hubBase;
            }

            return new Uri($"{url.Scheme}://{url.Authority}{basePath}{call.Path}{call.Query}");
        }

        internal const string McpRouteSuffix = "/mcp";
        private const string ApiSegment = "/a/p/i/";

        private readonly FunctionContext _context;
        private readonly HttpRequestData _request;
        private readonly DurableTaskClient _durableClient;
        private readonly string _connName;
        private readonly string _hubName;
        private readonly DfmSettings _settings;
        private readonly DfmExtensionPoints _extensionPoints;
        private readonly ILogger _log;
        private readonly IReadOnlyList<McpTool> _tools;
    }
}
