// Copyright (c) Viswanath Balusu.
// Licensed under the MIT license.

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
    /// The tools of one caller, and the way to call them. The MCP server (<see cref="McpSdkServer"/>) knows
    /// nothing else about DfMon.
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
    /// Which browser pages may call the MCP endpoint
    /// </summary>
    internal static class McpOrigin
    {
        /// <summary>
        /// Whether a request with this Origin header may be served. No Origin (agents, CLIs, VS Code's MCP
        /// client) is fine; a browser page may only call from DfMon's own origin.
        /// </summary>
        /// <param name="origin">The Origin header, or null</param>
        /// <param name="requestUrl">The URL the request arrived at</param>
        /// <param name="forwardedHost">The X-Forwarded-Host header (a reverse proxy in front of the host), or null</param>
        public static bool IsAllowed(string origin, Uri requestUrl, string forwardedHost)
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
    }
}
