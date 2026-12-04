// Copyright (c) Viswanath Balusu.
// Licensed under the MIT license.

using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using ModelContextProtocol;
using ModelContextProtocol.AspNetCore;
using ModelContextProtocol.Protocol;

namespace DurableFunctionsMonitor.DotNetIsolated.Mcp
{
    /// <summary>
    /// The MCP server of DfMon's MCP endpoint: the official MCP C# SDK (ModelContextProtocol.AspNetCore), stateless
    /// Streamable HTTP. The SDK owns the protocol - its revisions, headers, JSON-RPC messages, errors and HTTP statuses;
    /// DfMon gives it who the server is and the tools of this caller (<see cref="IMcpToolHost"/>).
    ///
    /// The SDK maps its endpoint into an ASP.NET Core app (MapMcp), and DfMon's routes are Functions, not an app's
    /// endpoints. So the endpoint is mapped once into a route builder of DfMon's own, with the SDK's services in a
    /// container of DfMon's own - nothing is added to the Function App's container, and an app that runs an MCP server
    /// of its own keeps its own - and the request delegate of the endpoint's POST is run with the HttpContext of the
    /// Functions invocation (the ASP.NET Core integration of the isolated worker).
    /// </summary>
    internal static class McpSdkServer
    {
        /// <summary>
        /// How long a client may keep a tools/list (it changes only with the host's settings)
        /// </summary>
        internal static readonly TimeSpan ListToolsTimeToLive = TimeSpan.FromMinutes(5);

        /// <summary>
        /// Serves one POST to the MCP endpoint, writing the response into <paramref name="httpContext"/>
        /// </summary>
        public static Task HandlePostAsync(HttpContext httpContext, IMcpToolHost tools, McpServerInfo server, ILoggerFactory loggerFactory)
        {
            httpContext.Items[StateItemKey] = new McpRequestState(tools, server);

            return GetPostHandler(loggerFactory)(httpContext);
        }

        /// <summary>
        /// The tools as tools/list shows them
        /// </summary>
        internal static ListToolsResult ListTools(IMcpToolHost tools)
        {
            return new ListToolsResult
            {
                Tools = tools.ListTools().Select(tool => new Tool
                {
                    Name = tool.Name,
                    Title = tool.Title,
                    Description = tool.Description,
                    InputSchema = JsonSerializer.SerializeToElement(tool.InputSchema),
                    Annotations = new ToolAnnotations
                    {
                        Title = tool.Title,
                        ReadOnlyHint = tool.ReadOnly,
                        DestructiveHint = !tool.ReadOnly && tool.Destructive,
                        IdempotentHint = tool.ReadOnly || tool.Idempotent,
                        // A Task Hub is a closed world: no tool reaches beyond it
                        OpenWorldHint = false
                    }
                }).ToList(),
                TimeToLive = ListToolsTimeToLive,
                CacheScope = CacheScope.Private
            };
        }

        /// <summary>
        /// Calls a tool. A failure of the tool is a result with isError; a tool that was not listed is a protocol error.
        /// </summary>
        internal static async Task<CallToolResult> CallToolAsync(IMcpToolHost tools, CallToolRequestParams parameters)
        {
            var arguments = new JsonObject();

            foreach (var argument in parameters.Arguments ?? new Dictionary<string, JsonElement>())
            {
                arguments[argument.Key] = JsonSerializer.SerializeToNode(argument.Value);
            }

            McpToolResult result;
            try
            {
                result = await tools.CallToolAsync(parameters.Name, arguments);
            }
            catch (McpUnknownToolException ex)
            {
                throw new McpProtocolException(ex.Message, McpErrorCode.InvalidParams);
            }

            return new CallToolResult
            {
                // The text is what a client that does not read structured content shows
                Content = [new TextContentBlock { Text = result.Text ?? string.Empty }],
                StructuredContent = result.Structured == null ? null : JsonSerializer.SerializeToElement(result.Structured),
                IsError = result.IsError ? true : null
            };
        }

        private const string StateItemKey = "DfmMcpRequestState";

        private sealed record McpRequestState(IMcpToolHost Tools, McpServerInfo Server);

        private static readonly object HandlerLock = new object();
        private static RequestDelegate PostHandler;

        private static RequestDelegate GetPostHandler(ILoggerFactory loggerFactory)
        {
            lock (HandlerLock)
            {
                return PostHandler ??= BuildPostHandler(loggerFactory);
            }
        }

        private static RequestDelegate BuildPostHandler(ILoggerFactory loggerFactory)
        {
            var services = new ServiceCollection();

            services.AddSingleton(loggerFactory);
            services.AddSingleton(typeof(ILogger<>), typeof(Logger<>));
            // The SDK only waits on it for stateful sessions, which this server never has
            services.AddSingleton<IHostApplicationLifetime, NoApplicationLifetime>();
            services.AddRouting();

            services
                .AddMcpServer()
                .WithHttpTransport(options =>
                {
                    options.SessionMode = HttpServerSessionMode.Stateless;

                    // In stateless mode the SDK makes a server for every request, and asks here what it is
                    options.ConfigureSessionOptions = (httpContext, serverOptions, cancellationToken) =>
                    {
                        var state = httpContext.Items.TryGetValue(StateItemKey, out var value) && value is McpRequestState s
                            ? s
                            : throw new InvalidOperationException("The MCP request did not come through DfMon's MCP endpoint");

                        serverOptions.ServerInfo = new Implementation
                        {
                            Name = state.Server.Name,
                            Title = state.Server.Title,
                            Version = state.Server.Version
                        };
                        serverOptions.ServerInstructions = state.Server.Instructions;
                        serverOptions.Capabilities = new ServerCapabilities { Tools = new ToolsCapability { ListChanged = false } };

                        serverOptions.Handlers.ListToolsHandler = (request, ct) => ValueTask.FromResult(ListTools(state.Tools));
                        serverOptions.Handlers.CallToolHandler = async (request, ct) => await CallToolAsync(state.Tools, request.Params);

                        return Task.CompletedTask;
                    };
                });

            var routes = new McpRoutes(services.BuildServiceProvider());
            routes.MapMcp();

            // Stateless: the SDK maps POST only (no GET stream, no DELETE of a session)
            var post = routes.DataSources
                .SelectMany(source => source.Endpoints)
                .OfType<RouteEndpoint>()
                .Single(endpoint => endpoint.Metadata.GetMetadata<Microsoft.AspNetCore.Routing.HttpMethodMetadata>()?.HttpMethods.Contains(HttpMethods.Post) == true);

            return post.RequestDelegate ?? throw new InvalidOperationException("The MCP SDK mapped a POST endpoint without a request delegate");
        }

        /// <summary>
        /// The route builder MapMcp maps into: nothing but the endpoints it makes
        /// </summary>
        private sealed class McpRoutes : IEndpointRouteBuilder
        {
            public McpRoutes(IServiceProvider serviceProvider)
            {
                this.ServiceProvider = serviceProvider;
            }

            public IServiceProvider ServiceProvider { get; }

            public ICollection<EndpointDataSource> DataSources { get; } = new List<EndpointDataSource>();

            public IApplicationBuilder CreateApplicationBuilder() => new ApplicationBuilder(this.ServiceProvider);
        }

        private sealed class NoApplicationLifetime : IHostApplicationLifetime
        {
            public CancellationToken ApplicationStarted => CancellationToken.None;
            public CancellationToken ApplicationStopping => CancellationToken.None;
            public CancellationToken ApplicationStopped => CancellationToken.None;
            public void StopApplication() { }
        }
    }
}
