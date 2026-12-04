// Copyright (c) Microsoft Corporation.
// Licensed under the MIT license.

using System.Net;
using Microsoft.Azure.Functions.Worker;
using Microsoft.Azure.Functions.Worker.Http;
using Microsoft.DurableTask.Client;
using Microsoft.Extensions.Logging;
using DurableFunctionsMonitor.DotNetIsolated.Mcp;

namespace DurableFunctionsMonitor.DotNetIsolated
{
    /// <summary>
    /// The MCP endpoint of a Task Hub: the monitor's screens and buttons as tools, for agents.
    /// Stateless Streamable HTTP, MCP revision 2026-07-28 and the 2025 revisions before it (see McpProtocol).
    /// Every tool is a DfMon API call made in-process (see McpTools), authorized and audited as that call.
    /// </summary>
    public class McpEndpoint : DfmFunctionBase
    {
        /// <summary>Made by the Functions host</summary>
        public McpEndpoint(DfmSettings dfmSettings, DfmExtensionPoints extensionPoints, ILoggerFactory loggerFactory) : base(dfmSettings, extensionPoints)
        {
            this._logger = loggerFactory.CreateLogger<McpEndpoint>();
        }

        /// <summary>
        /// POST /a/p/i/{connName}-{hubName}/mcp.
        /// The endpoint itself only reads (tools/list, server/discover); a tool that writes is authorized for
        /// its own kind when it is called. Agents send a bearer token, not DfMon's XSRF cookie.
        /// </summary>
        [Function(nameof(DfmMcpFunction))]
        [OperationKind(Kind = OperationKind.Read, BearerSkipsXsrf = true)]
        public async Task<HttpResponseData> DfmMcpFunction(
            [HttpTrigger(AuthorizationLevel.Anonymous, "get", "post", "delete", Route = Globals.ApiRoutePrefix + McpToolRunner.McpRouteSuffix)] HttpRequestData req,
            [DurableClient(TaskHub = Globals.HubNameRouteParamName)] DurableTaskClient durableClient,
            string connName,
            string hubName,
            FunctionContext context)
        {
            if (!this.Settings.McpEnabled)
            {
                return await req.ReturnStatus(HttpStatusCode.NotFound, $"The MCP endpoint is turned off ({EnvVariableNames.DFM_MCP_ENABLED})");
            }

            if (!McpProtocol.IsOriginAllowed(GetHeader(req, "Origin"), req.Url, GetHeader(req, "X-Forwarded-Host")))
            {
                return await req.ReturnStatus(HttpStatusCode.Forbidden, "Origin is not allowed");
            }

            var mode = context.Items.TryGetValue(Globals.DfmModeContextValue, out var modeValue) && modeValue is DfmMode m ? m : this.Settings.Mode;

            var runner = new McpToolRunner(context, req, durableClient, connName, hubName, this.Settings, this.ExtensionPoints, mode, this._logger);

            var server = new McpServerInfo(
                "durable-functions-monitor",
                $"Durable Functions Monitor ({hubName})",
                Globals.GetVersion(),
                GetInstructions(hubName, runner.HasWriteTools));

            string body = string.Equals(req.Method, "POST", StringComparison.OrdinalIgnoreCase) ? await req.ReadAsStringAsync() : null;

            var result = await McpProtocol.HandleAsync(req.Method, name => GetHeader(req, name), body, server, runner);

            var response = req.CreateResponse((HttpStatusCode)result.Status);

            if (result.Status == (int)HttpStatusCode.MethodNotAllowed)
            {
                response.Headers.Add("Allow", "POST");
            }

            if (result.Body != null)
            {
                response.Headers.Add("Content-Type", "application/json");
                await response.WriteStringAsync(result.Body);
            }

            return response;
        }

        internal static string GetInstructions(string hubName, bool hasWriteTools)
        {
            string writes = hasWriteTools
                ? "Tools that change instances are enabled. Every such call is checked against the caller's permissions and recorded in the audit log (when auditing is on). Ask the user before terminating, purging, restarting or replaying anything."
                : "This server only reads: the tools that change instances are not enabled (the host's DFM_MCP_WRITE_TOOLS_ENABLED setting, or the caller is read-only).";

            return $"Durable Functions Monitor for the Task Hub '{hubName}'. " +
                "Start with get_failures or get_stats to see what went wrong over a time window, find instances with list_orchestrations, " +
                "and understand one with get_orchestration, get_orchestration_timeline and get_orchestration_history. " +
                "Times are ISO 8601, UTC. " + writes;
        }

        private static string GetHeader(HttpRequestData req, string name)
        {
            return req.Headers.TryGetValues(name, out var values) ? values.FirstOrDefault() : null;
        }

        private readonly ILogger _logger;
    }
}
