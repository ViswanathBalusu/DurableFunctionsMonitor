// Copyright (c) Viswanath Balusu.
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
    /// Stateless Streamable HTTP, served by the official MCP C# SDK (see McpSdkServer), which speaks revision
    /// 2026-07-28 and the 2025 revisions before it.
    /// Every tool is a DfMon API call made in-process (see McpTools), authorized and audited as that call.
    /// </summary>
    public class McpEndpoint : DfmFunctionBase
    {
        /// <summary>Made by the Functions host</summary>
        public McpEndpoint(DfmSettings dfmSettings, DfmExtensionPoints extensionPoints, ILoggerFactory loggerFactory) : base(dfmSettings, extensionPoints)
        {
            this._loggerFactory = loggerFactory;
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

            if (!McpOrigin.IsAllowed(GetHeader(req, "Origin"), req.Url, GetHeader(req, "X-Forwarded-Host")))
            {
                return await req.ReturnStatus(HttpStatusCode.Forbidden, "Origin is not allowed");
            }

            // Stateless Streamable HTTP has no GET stream and no session to DELETE
            if (!string.Equals(req.Method, "POST", StringComparison.OrdinalIgnoreCase))
            {
                var notAllowed = req.CreateResponse(HttpStatusCode.MethodNotAllowed);
                notAllowed.Headers.Add("Allow", "POST");
                return notAllowed;
            }

            // The MCP SDK serves an ASP.NET Core HttpContext, which the worker has with ConfigureFunctionsWebApplication only
            var httpContext = context.GetHttpContext();
            if (httpContext == null)
            {
                return await req.ReturnStatus(HttpStatusCode.InternalServerError,
                    "The MCP endpoint needs the ASP.NET Core integration of the Functions worker: build the host with ConfigureFunctionsWebApplication() instead of ConfigureFunctionsWorkerDefaults()");
            }

            var mode = context.Items.TryGetValue(Globals.DfmModeContextValue, out var modeValue) && modeValue is DfmMode m ? m : this.Settings.Mode;

            var runner = new McpToolRunner(context, req, durableClient, connName, hubName, this.Settings, this.ExtensionPoints, mode, this._logger);

            var server = new McpServerInfo(
                "durable-functions-monitor",
                $"Durable Functions Monitor ({hubName})",
                Globals.GetVersion(),
                GetInstructions(hubName, runner.HasWriteTools));

            await McpSdkServer.HandlePostAsync(httpContext, runner, server, this._loggerFactory);

            // The SDK has written the response into the HttpContext. A response of the ASP.NET Core integration is that
            // HttpContext's response: returning one, untouched, tells the worker there is nothing more to write.
            return req.CreateResponse();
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

        private readonly ILoggerFactory _loggerFactory;
        private readonly ILogger _logger;
    }
}
