// Copyright (c) Microsoft Corporation.
// Licensed under the MIT license.

using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;
using Microsoft.Azure.Functions.Worker;
using Microsoft.Azure.Functions.Worker.Http;
using Microsoft.DurableTask.Client;
using Microsoft.Extensions.DependencyInjection;

namespace DurableFunctionsMonitor.DotNetIsolated.Mcp
{
    /// <summary>
    /// A tool's arguments did not make sense. Reported to the agent as a failed tool call.
    /// </summary>
    internal sealed class McpToolArgumentException : Exception
    {
        public McpToolArgumentException(string message) : base(message) { }
    }

    /// <summary>
    /// What a tool needs to invoke a DfMon API function in-process
    /// </summary>
    internal sealed class McpInvocation
    {
        public HttpRequestData Request { get; init; }
        public DurableTaskClient DurableClient { get; init; }
        public string ConnName { get; init; }
        public string HubName { get; init; }
        public FunctionContext Context { get; init; }

        /// <summary>
        /// An instance of the DfMon function class, made the way the Functions host makes it
        /// </summary>
        public T Create<T>() => ActivatorUtilities.CreateInstance<T>(this.Context.InstanceServices);
    }

    /// <summary>
    /// The API call a tool stands for: the route DfMon's page would call, and the function that serves it.
    /// </summary>
    /// <param name="Method">HTTP method of the API route</param>
    /// <param name="Path">Path below the Task Hub segment ('/orchestrations(...)'), or below /a/p/i when <paramref name="HubLess"/></param>
    /// <param name="Query">Query string, with its '?', or empty</param>
    /// <param name="Body">Request body, or null</param>
    /// <param name="Action">The {action} route value of the route, if it has one (for the audit record)</param>
    /// <param name="Invoke">Invokes the function that serves the route</param>
    /// <param name="HubLess">The route is not below a Task Hub (task-hub-names)</param>
    internal sealed record McpApiCall(
        string Method,
        string Path,
        string Query,
        string Body,
        string Action,
        Func<McpInvocation, Task<HttpResponseData>> Invoke,
        bool HubLess = false);

    /// <summary>
    /// One tool of the MCP endpoint
    /// </summary>
    internal sealed class McpTool
    {
        public string Name { get; init; }
        public string Title { get; init; }
        public string Description { get; init; }
        public JsonObject InputSchema { get; init; }

        /// <summary>OperationKind of the API function behind the tool: decides who may list and call it</summary>
        public OperationKind Kind { get; init; }

        public bool Destructive { get; init; }
        public bool Idempotent { get; init; }

        /// <summary>Whether the /about capabilities say the API behind the tool is there</summary>
        public Func<CapabilitySet, bool> IsAvailable { get; init; } = _ => true;

        /// <summary>Turns the arguments into the API call. Throws <see cref="McpToolArgumentException"/>.</summary>
        public Func<McpArgs, McpApiCall> Build { get; init; }

        public McpToolDescriptor ToDescriptor() => new McpToolDescriptor(
            this.Name, this.Title, this.Description, this.InputSchema, this.Kind == OperationKind.Read, this.Destructive, this.Idempotent);
    }

    /// <summary>
    /// Typed access to a tool's arguments
    /// </summary>
    internal sealed class McpArgs
    {
        public McpArgs(JsonObject arguments)
        {
            this._args = arguments ?? new JsonObject();
        }

        public string String(string name, bool required = false)
        {
            var node = this._args[name];

            if (node == null)
            {
                return required ? throw new McpToolArgumentException($"'{name}' is required") : null;
            }

            if (node is JsonValue value && value.TryGetValue<string>(out var result))
            {
                if (required && string.IsNullOrEmpty(result))
                {
                    throw new McpToolArgumentException($"'{name}' must not be empty");
                }

                return result;
            }

            throw new McpToolArgumentException($"'{name}' must be a string");
        }

        public int? OptionalInt(string name, int min, int max)
        {
            var node = this._args[name];
            if (node == null)
            {
                return null;
            }

            int result;
            if (node is JsonValue value && (value.TryGetValue<int>(out result) || (value.TryGetValue<double>(out var d) && d == Math.Floor(d) && d >= int.MinValue && d <= int.MaxValue && (result = (int)d) == d) ||
                (value.TryGetValue<string>(out var s) && int.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out result))))
            {
                if (result < min || result > max)
                {
                    throw new McpToolArgumentException($"'{name}' must be between {min} and {max}");
                }

                return result;
            }

            throw new McpToolArgumentException($"'{name}' must be an integer");
        }

        public int Int(string name, int defaultValue, int min, int max) => this.OptionalInt(name, min, max) ?? defaultValue;

        public int RequiredInt(string name, int min, int max) => this.OptionalInt(name, min, max) ?? throw new McpToolArgumentException($"'{name}' is required");

        public bool? OptionalBool(string name)
        {
            var node = this._args[name];
            if (node == null)
            {
                return null;
            }

            if (node is JsonValue value)
            {
                if (value.TryGetValue<bool>(out var b))
                {
                    return b;
                }

                if (value.TryGetValue<string>(out var s) && bool.TryParse(s, out b))
                {
                    return b;
                }
            }

            throw new McpToolArgumentException($"'{name}' must be true or false");
        }

        public bool Bool(string name, bool defaultValue) => this.OptionalBool(name) ?? defaultValue;

        /// <summary>
        /// A point in time, as the API expects it: ISO 8601, UTC, with milliseconds and a 'Z'. A value without
        /// an offset is taken as UTC.
        /// </summary>
        public string Date(string name, bool required = false)
        {
            string text = this.String(name, required);
            if (string.IsNullOrEmpty(text))
            {
                return null;
            }

            if (!DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var result))
            {
                throw new McpToolArgumentException($"'{name}' must be an ISO 8601 date and time, e.g. 2026-01-31T12:00:00Z");
            }

            return FormatDate(result);
        }

        public string[] Strings(string name, IReadOnlyCollection<string> allowed = null)
        {
            var node = this._args[name];
            if (node == null)
            {
                return null;
            }

            if (node is not JsonArray array)
            {
                throw new McpToolArgumentException($"'{name}' must be an array of strings");
            }

            var result = new List<string>();
            foreach (var item in array)
            {
                if (!(item is JsonValue value && value.TryGetValue<string>(out var s)) || string.IsNullOrEmpty(s))
                {
                    throw new McpToolArgumentException($"'{name}' must be an array of non-empty strings");
                }

                if (allowed != null && !allowed.Contains(s))
                {
                    throw new McpToolArgumentException($"'{name}' may only contain {string.Join(", ", allowed)}; '{s}' is not one of them");
                }

                result.Add(s);
            }

            return result.ToArray();
        }

        public string Enum(string name, IReadOnlyCollection<string> allowed, string defaultValue = null)
        {
            string value = this.String(name);
            if (string.IsNullOrEmpty(value))
            {
                return defaultValue;
            }

            return allowed.Contains(value) ? value : throw new McpToolArgumentException($"'{name}' must be one of {string.Join(", ", allowed)}");
        }

        /// <summary>Any JSON value, as given. Null when the argument is absent.</summary>
        public JsonNode Json(string name) => this._args[name]?.DeepClone();

        public bool Has(string name) => this._args.ContainsKey(name) && this._args[name] != null;

        public static string FormatDate(DateTimeOffset value) => value.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'", CultureInfo.InvariantCulture);

        private readonly JsonObject _args;
    }

    /// <summary>
    /// The tools of DfMon's MCP endpoint. Every one of them is a DfMon API call, made in-process, so filtering,
    /// paging, the storage provider's own routines and every error message are the API's own.
    /// </summary>
    internal static class McpTools
    {
        public static readonly string[] RuntimeStatuses = { "Running", "Pending", "Completed", "Failed", "Terminated", "Canceled", "ContinuedAsNew", "Suspended" };

        /// <summary>
        /// The tools a caller gets: read tools whose API is there, write tools when the operator turned them on
        /// and the caller may write, dangerous tools only when dangerous operations are on as well.
        /// </summary>
        public static IReadOnlyList<McpTool> For(DfmSettings settings, DfmMode mode, CapabilitySet capabilities)
        {
            return All
                .Where(t => t.IsAvailable(capabilities))
                .Where(t => t.Kind == OperationKind.Read ||
                    (settings.McpWriteToolsEnabled && mode == DfmMode.Normal && (t.Kind == OperationKind.Write || settings.DangerousOperationsEnabled)))
                .ToList();
        }

        /// <summary>
        /// Every tool there is, in the order tools/list gives them
        /// </summary>
        public static IReadOnlyList<McpTool> All => AllTools.Value;

        // Lazy, because the tools use the static arrays below, which a plain static field here would run before
        private static readonly Lazy<IReadOnlyList<McpTool>> AllTools = new(BuildAll);

        private static IReadOnlyList<McpTool> BuildAll()
        {
            const string InstanceIdDescription = "Instance id of the orchestration (for a Durable Entity: '@{entityName}@{entityKey}').";

            var instanceIdOnly = Schema.Object(("instanceId", Schema.String(InstanceIdDescription), true));

            var reasonSchema = Schema.Object(
                ("instanceId", Schema.String(InstanceIdDescription), true),
                ("reason", Schema.String("Why. Kept in the instance's history."), false));

            return new List<McpTool>
            {
                // ---- Read ----

                new McpTool
                {
                    Name = "get_task_hub_info",
                    Title = "Task Hub info",
                    Description = "What this Task Hub and its monitor are: storage account, hub name, DfMon version, storage provider, whether it is read-only, whether dangerous operations are enabled, and which features (stats, failures, entities, audit, ...) the storage provider supports.",
                    Kind = OperationKind.Read,
                    InputSchema = Schema.Object(),
                    Build = a => new McpApiCall("GET", "/about", string.Empty, null, null,
                        i => i.Create<About>().DfmAboutFunction(i.Request, i.ConnName, i.HubName, i.Context))
                },

                new McpTool
                {
                    Name = "list_task_hubs",
                    Title = "List Task Hubs",
                    Description = "Names of the Task Hubs this monitor can show. This MCP server works with one of them (see get_task_hub_info); each Task Hub has an MCP endpoint of its own.",
                    Kind = OperationKind.Read,
                    InputSchema = Schema.Object(),
                    Build = a => new McpApiCall("GET", "/task-hub-names", string.Empty, null, null,
                        i => i.Create<TaskHubNames>().DfmGetTaskHubNamesFunction(i.Request), HubLess: true)
                },

                new McpTool
                {
                    Name = "list_orchestrations",
                    Title = "List orchestrations",
                    Description = "Lists orchestration instances (and, on request, Durable Entities), newest first unless told otherwise. Narrow it down by creation time, runtime status and one column predicate; page through it with top/skip. Inputs and outputs are left out unless includeInputOutput is true.",
                    Kind = OperationKind.Read,
                    InputSchema = Schema.Object(
                        ("createdFrom", Schema.DateTime("Only instances created at or after this time (ISO 8601)."), false),
                        ("createdTo", Schema.DateTime("Only instances created at or before this time (ISO 8601)."), false),
                        ("statuses", Schema.Array("Only instances in these runtime statuses. All of them when omitted.", Schema.Enum(null, RuntimeStatuses)), false),
                        ("includeEntities", Schema.Boolean("Also list Durable Entities. Default false."), false),
                        ("filterField", Schema.Enum("Column for the predicate.", FilterFields), false),
                        ("filterOperator", Schema.Enum("Predicate on filterField. Default 'contains'. For 'in' and 'notIn', filterValue is a comma-separated list.", FilterOperators.Keys.ToArray()), false),
                        ("filterValue", Schema.String("Value for the predicate. Must not contain a single quote."), false),
                        ("orderBy", Schema.Enum("Column to sort by. Default createdTime.", OrderByFields), false),
                        ("orderDirection", Schema.Enum("Default desc.", new[] { "asc", "desc" }), false),
                        ("top", Schema.Integer("How many to return. Default 50, at most 500.", 1, 500), false),
                        ("skip", Schema.Integer("How many to skip, for paging. Default 0.", 0, int.MaxValue), false),
                        ("includeInputOutput", Schema.Boolean("Return each instance's input and output too. Default false (they can be large)."), false)),
                    Build = BuildListOrchestrations
                },

                new McpTool
                {
                    Name = "get_orchestration",
                    Title = "Get orchestration",
                    Description = "Everything about one instance: name, runtime status, times, input, output, custom status, parent instance, tags. Works for Durable Entities too (their state).",
                    Kind = OperationKind.Read,
                    InputSchema = instanceIdOnly,
                    Build = a =>
                    {
                        string id = a.String("instanceId", true);
                        return new McpApiCall("GET", InstancePath(id), string.Empty, null, null,
                            i => i.Create<Orchestration>().DfmGetOrchestrationFunction(i.Request, i.DurableClient, i.ConnName, i.HubName, id));
                    }
                },

                new McpTool
                {
                    Name = "get_orchestration_history",
                    Title = "Get orchestration history",
                    Description = "The history events of one instance, oldest first: activities scheduled, completed and failed (with inputs, results and failure details), timers, sub-orchestrations, external events. Page through long histories with top/skip.",
                    Kind = OperationKind.Read,
                    InputSchema = Schema.Object(
                        ("instanceId", Schema.String(InstanceIdDescription), true),
                        ("top", Schema.Integer("How many events to return. Default 100, at most 1000.", 1, 1000), false),
                        ("skip", Schema.Integer("How many events to skip. Default 0.", 0, int.MaxValue), false)),
                    Build = a =>
                    {
                        string id = a.String("instanceId", true);
                        var query = new Query().Add("$top", a.Int("top", 100, 1, 1000)).Add("$skip", a.Int("skip", 0, 0, int.MaxValue));
                        return new McpApiCall("GET", InstancePath(id) + "/history", query.ToString(), null, null,
                            i => i.Create<Orchestration>().DfmGetOrchestrationHistoryFunction(i.Request, i.DurableClient, i.ConnName, i.HubName, id));
                    }
                },

                new McpTool
                {
                    Name = "get_orchestration_children",
                    Title = "Get sub-orchestrations",
                    Description = "The sub-orchestrations an instance started, with their statuses.",
                    Kind = OperationKind.Read,
                    IsAvailable = c => c.Children,
                    InputSchema = instanceIdOnly,
                    Build = a =>
                    {
                        string id = a.String("instanceId", true);
                        return new McpApiCall("GET", InstancePath(id) + "/children", string.Empty, null, null,
                            i => i.Create<Children>().DfmGetOrchestrationChildrenFunction(i.Request, i.DurableClient, i.ConnName, i.HubName, id));
                    }
                },

                new McpTool
                {
                    Name = "get_orchestration_timeline",
                    Title = "Get orchestration timeline",
                    Description = "The instance's history as spans: each activity, sub-orchestration, timer and external event wait with its start, end, duration, attempt and outcome, plus totals. The quickest way to see where the time went or which step failed.",
                    Kind = OperationKind.Read,
                    IsAvailable = c => c.Spans,
                    InputSchema = instanceIdOnly,
                    Build = a =>
                    {
                        string id = a.String("instanceId", true);
                        return new McpApiCall("GET", InstancePath(id) + "/spans", string.Empty, null, null,
                            i => i.Create<Spans>().DfmGetOrchestrationSpansFunction(i.Request, i.DurableClient, i.ConnName, i.HubName, id));
                    }
                },

                new McpTool
                {
                    Name = "get_orchestration_input_events",
                    Title = "Get input events",
                    Description = "The events that fed an orchestration (its start and every external event raised to it), each with its sequence number, input, and whether restart-in-place, update-input-and-rewind and replay are possible from there and why not. Read this before update_input_and_rewind or replay_from_event.",
                    Kind = OperationKind.Read,
                    InputSchema = instanceIdOnly,
                    Build = a =>
                    {
                        string id = a.String("instanceId", true);
                        return new McpApiCall("GET", InstancePath(id) + "/input-events", string.Empty, null, null,
                            i => i.Create<InputEvents>().DfmGetInputEventsFunction(i.Request, i.DurableClient, i.ConnName, i.HubName, id));
                    }
                },

                new McpTool
                {
                    Name = "suggest_instance_ids",
                    Title = "Suggest instance ids",
                    Description = "Up to 50 instance ids that start with the given prefix, in id order.",
                    Kind = OperationKind.Read,
                    InputSchema = Schema.Object(("prefix", Schema.String("The beginning of the instance id."), true)),
                    Build = a =>
                    {
                        string prefix = a.String("prefix", true);
                        return new McpApiCall("GET", $"/id-suggestions(prefix='{Uri.EscapeDataString(prefix)}')", string.Empty, null, null,
                            i => i.Create<IdSuggestions>().DfmGetIdSuggestionsFunction(i.Request, i.DurableClient, i.ConnName, i.HubName, prefix));
                    }
                },

                new McpTool
                {
                    Name = "list_entities",
                    Title = "List Durable Entities",
                    Description = "Lists Durable Entities with their state, filtered by entity name, key prefix and last update time.",
                    Kind = OperationKind.Read,
                    IsAvailable = c => c.Entities,
                    InputSchema = Schema.Object(
                        ("name", Schema.String("Entity name."), false),
                        ("keyPrefix", Schema.String("Only entities whose key starts with this."), false),
                        ("updatedFrom", Schema.DateTime("Only entities updated at or after this time."), false),
                        ("updatedTo", Schema.DateTime("Only entities updated at or before this time."), false),
                        ("top", Schema.Integer("How many to return. Default 50, at most 500.", 1, 500), false),
                        ("skip", Schema.Integer("How many to skip. Default 0.", 0, int.MaxValue), false)),
                    Build = a =>
                    {
                        var query = new Query()
                            .Add("name", a.String("name"))
                            .Add("keyPrefix", a.String("keyPrefix"))
                            .Add("updatedFrom", a.Date("updatedFrom"))
                            .Add("updatedTo", a.Date("updatedTo"))
                            .Add("$top", a.Int("top", 50, 1, 500))
                            .Add("$skip", a.Int("skip", 0, 0, int.MaxValue));
                        return new McpApiCall("GET", "/entities", query.ToString(), null, null,
                            i => i.Create<Entities>().DfmGetEntitiesFunction(i.Request, i.DurableClient, i.ConnName, i.HubName));
                    }
                },

                new McpTool
                {
                    Name = "get_stats",
                    Title = "Get Task Hub statistics",
                    Description = "Counts by runtime status over a time window (with a histogram), per orchestration name (started, completed, failed, failure rate, p50/p95 duration), and the instances that look stuck, have been pending too long or are suspended. The window defaults to the last 24 hours and may be at most 92 days long.",
                    Kind = OperationKind.Read,
                    IsAvailable = c => c.Stats,
                    InputSchema = Schema.Object(
                        ("from", Schema.DateTime("Start of the window. Default: 24 hours before 'to'."), false),
                        ("to", Schema.DateTime("End of the window. Default: now."), false),
                        ("bins", Schema.Integer("Number of histogram bins.", 1, 1000), false),
                        ("stuckAfterMinutes", Schema.Integer("A running instance not updated for this long counts as stuck.", 1, 525600), false),
                        ("pendingAfterMinutes", Schema.Integer("A pending instance this old counts as pending too long.", 1, 525600), false)),
                    Build = a =>
                    {
                        var (from, to) = Window(a);
                        var query = new Query()
                            .Add("from", from).Add("to", to)
                            .Add("bins", a.OptionalInt("bins", 1, 1000))
                            .Add("stuckAfterMinutes", a.OptionalInt("stuckAfterMinutes", 1, 525600))
                            .Add("pendingAfterMinutes", a.OptionalInt("pendingAfterMinutes", 1, 525600));
                        return new McpApiCall("GET", "/stats", query.ToString(), null, null,
                            i => i.Create<Stats>().DfmGetStatsFunction(i.Request, i.DurableClient, i.ConnName, i.HubName));
                    }
                },

                new McpTool
                {
                    Name = "get_failures",
                    Title = "Get failures",
                    Description = "Failed instances in a time window, grouped by orchestration name and failure signature (the same error), with counts, the last occurrence and sample instance ids. The window defaults to the last 24 hours and may be at most 92 days long. Start here to investigate errors.",
                    Kind = OperationKind.Read,
                    IsAvailable = c => c.Failures,
                    InputSchema = Schema.Object(
                        ("from", Schema.DateTime("Start of the window. Default: 24 hours before 'to'."), false),
                        ("to", Schema.DateTime("End of the window. Default: now."), false)),
                    Build = a =>
                    {
                        var (from, to) = Window(a);
                        return new McpApiCall("GET", "/failures", new Query().Add("from", from).Add("to", to).ToString(), null, null,
                            i => i.Create<Failures>().DfmGetFailuresFunction(i.Request, i.DurableClient, i.ConnName, i.HubName));
                    }
                },

                new McpTool
                {
                    Name = "get_storage_health",
                    Title = "Get storage health",
                    Description = "The Task Hub's storage: queues and their backlog, partitions and their owners, tables, large-message blobs, and optionally row counts.",
                    Kind = OperationKind.Read,
                    IsAvailable = c => c.StorageHealth,
                    InputSchema = Schema.Object(
                        ("counts", Schema.Boolean("Also count the rows of the Instances and History tables (slow on a big Task Hub). Default false."), false),
                        ("instanceId", Schema.String("Also say which partition and control queue this instance belongs to."), false)),
                    Build = a =>
                    {
                        var query = new Query().Add("counts", a.Bool("counts", false) ? "true" : null).Add("instanceId", a.String("instanceId"));
                        return new McpApiCall("GET", "/storage", query.ToString(), null, null,
                            i => i.Create<Storage>().DfmGetStorageFunction(i.Request, i.ConnName, i.HubName));
                    }
                },

                new McpTool
                {
                    Name = "get_audit_log",
                    Title = "Get audit log",
                    Description = "Who changed what in this Task Hub through the monitor (people and agents alike): every write and dangerous operation with its user, instance, outcome and time, newest first.",
                    Kind = OperationKind.Read,
                    IsAvailable = c => c.Audit,
                    InputSchema = Schema.Object(
                        ("from", Schema.DateTime("Only records at or after this time."), false),
                        ("to", Schema.DateTime("Only records at or before this time."), false),
                        ("operation", Schema.String("Only this operation (e.g. 'terminate', 'purge', 'batch:terminate')."), false),
                        ("top", Schema.Integer("How many to return. Default 50, at most 500.", 1, 500), false),
                        ("skip", Schema.Integer("How many to skip. Default 0.", 0, int.MaxValue), false)),
                    Build = a =>
                    {
                        var query = new Query()
                            .Add("from", a.Date("from")).Add("to", a.Date("to"))
                            .Add("operation", a.String("operation"))
                            .Add("$top", a.Int("top", 50, 1, 500))
                            .Add("$skip", a.Int("skip", 0, 0, int.MaxValue));
                        return new McpApiCall("GET", "/audit", query.ToString(), null, null,
                            i => i.Create<Audit>().DfmGetAuditFunction(i.Request, i.ConnName, i.HubName));
                    }
                },

                // ---- Write ----

                new McpTool
                {
                    Name = "start_orchestration",
                    Title = "Start orchestration",
                    Description = "Starts a new instance of an orchestrator function. Returns its instance id.",
                    Kind = OperationKind.Write,
                    InputSchema = Schema.Object(
                        ("name", Schema.String("Orchestrator function name."), true),
                        ("instanceId", Schema.String("Instance id to use. A new one is generated when omitted."), false),
                        ("input", Schema.Any("Input of the orchestration (any JSON)."), false)),
                    Build = a =>
                    {
                        var body = new JsonObject { ["name"] = a.String("name", true), ["id"] = a.String("instanceId"), ["data"] = a.Json("input") };
                        return new McpApiCall("POST", "/orchestrations", string.Empty, body.ToJsonString(), null,
                            i => i.Create<Orchestration>().DfmStartNewOrchestrationFunction(i.Request, i.DurableClient, i.ConnName, i.HubName));
                    }
                },

                InstanceAction("terminate_orchestration", "Terminate orchestration", "Terminates a running, pending or suspended instance. It cannot be resumed afterwards (restart or rewind it instead).", OrchestrationActionNames.Terminate, reasonSchema, destructive: true, idempotent: true),
                InstanceAction("suspend_orchestration", "Suspend orchestration", "Suspends a running instance: it stops processing until resumed.", OrchestrationActionNames.Suspend, reasonSchema, destructive: false, idempotent: true),
                InstanceAction("resume_orchestration", "Resume orchestration", "Resumes a suspended instance.", OrchestrationActionNames.Resume, reasonSchema, destructive: false, idempotent: true),
                InstanceAction("rewind_orchestration", "Rewind orchestration", "Rewinds a failed instance: the failed activities and sub-orchestrations run again, everything that succeeded is kept.", OrchestrationActionNames.Rewind, reasonSchema, destructive: false, idempotent: false),
                InstanceAction("purge_orchestration", "Purge orchestration", "Deletes an instance and its whole history from the Task Hub. Cannot be undone.", OrchestrationActionNames.Purge, instanceIdOnly, destructive: true, idempotent: true),

                new McpTool
                {
                    Name = "restart_orchestration",
                    Title = "Restart orchestration",
                    Description = "Starts the instance over with its original input, under the same instance id or a new one.",
                    Kind = OperationKind.Write,
                    InputSchema = Schema.Object(
                        ("instanceId", Schema.String(InstanceIdDescription), true),
                        ("restartWithNewInstanceId", Schema.Boolean("Start it under a new instance id instead of the same one. Default false."), false)),
                    Build = a =>
                    {
                        string id = a.String("instanceId", true);
                        var body = new JsonObject { ["restartWithNewInstanceId"] = a.Bool("restartWithNewInstanceId", false) };
                        return PostAction(id, OrchestrationActionNames.Restart, body.ToJsonString());
                    }
                },

                new McpTool
                {
                    Name = "raise_event",
                    Title = "Raise event",
                    Description = "Raises an external event to an orchestration instance, or signals an operation to a Durable Entity (eventName is then the operation name).",
                    Kind = OperationKind.Write,
                    InputSchema = Schema.Object(
                        ("instanceId", Schema.String(InstanceIdDescription), true),
                        ("eventName", Schema.String("Event name (operation name for an entity)."), true),
                        ("data", Schema.Any("Event payload (any JSON)."), false)),
                    Build = a =>
                    {
                        string id = a.String("instanceId", true);
                        var body = new JsonObject { ["name"] = a.String("eventName", true), ["data"] = a.Json("data") };
                        return PostAction(id, OrchestrationActionNames.RaiseEvent, body.ToJsonString());
                    }
                },

                new McpTool
                {
                    Name = "set_custom_status",
                    Title = "Set custom status",
                    Description = "Replaces the custom status of an instance with the given JSON object, or clears it when customStatus is omitted.",
                    Kind = OperationKind.Write,
                    Idempotent = true,
                    InputSchema = Schema.Object(
                        ("instanceId", Schema.String(InstanceIdDescription), true),
                        ("customStatus", Schema.Of("object", "The new custom status. Omit to clear it."), false)),
                    Build = a =>
                    {
                        string id = a.String("instanceId", true);
                        var status = a.Json("customStatus");
                        if (status != null && status is not JsonObject)
                        {
                            throw new McpToolArgumentException("'customStatus' must be a JSON object");
                        }
                        return PostAction(id, OrchestrationActionNames.SetCustomStatus, status?.ToJsonString() ?? string.Empty);
                    }
                },

                new McpTool
                {
                    Name = "batch_operation",
                    Title = "Batch operation",
                    Description = "Applies one operation to many instances at once and reports the outcome per instance.",
                    Kind = OperationKind.Write,
                    Destructive = true,
                    IsAvailable = c => c.Batch,
                    InputSchema = Schema.Object(
                        ("action", Schema.Enum("The operation.", BatchActions), true),
                        ("instanceIds", Schema.Array("The instances.", Schema.String(null), minItems: 1), true),
                        ("reason", Schema.String("For suspend, resume, rewind, terminate."), false),
                        ("eventName", Schema.String("For raise-event."), false),
                        ("data", Schema.Any("For raise-event: the payload."), false),
                        ("customStatus", Schema.Of("object", "For set-custom-status."), false),
                        ("restartWithNewInstanceId", Schema.Boolean("For restart."), false)),
                    Build = a =>
                    {
                        var payload = new JsonObject();
                        if (a.Has("reason")) payload["reason"] = a.String("reason");
                        if (a.Has("eventName")) payload["name"] = a.String("eventName");
                        if (a.Has("data")) payload["data"] = a.Json("data");
                        if (a.Has("customStatus")) payload["customStatus"] = a.Json("customStatus");
                        if (a.Has("restartWithNewInstanceId")) payload["restartWithNewInstanceId"] = a.Bool("restartWithNewInstanceId", false);

                        var ids = a.Strings("instanceIds") ?? throw new McpToolArgumentException("'instanceIds' is required");
                        var body = new JsonObject
                        {
                            ["action"] = a.Enum("action", BatchActions) ?? throw new McpToolArgumentException("'action' is required"),
                            ["instanceIds"] = new JsonArray(ids.Select(id => (JsonNode)JsonValue.Create(id)).ToArray()),
                            ["payload"] = payload
                        };
                        return new McpApiCall("POST", "/orchestrations/batch", string.Empty, body.ToJsonString(), null,
                            i => i.Create<Batch>().DfmBatchFunction(i.Request, i.DurableClient, i.ConnName, i.HubName, i.Context));
                    }
                },

                new McpTool
                {
                    Name = "purge_history",
                    Title = "Purge history",
                    Description = "Deletes every instance (and its history) created in a time window and in the given statuses. Cannot be undone.",
                    Kind = OperationKind.Write,
                    Destructive = true,
                    Idempotent = true,
                    IsAvailable = c => c.PurgeHistory,
                    InputSchema = Schema.Object(
                        ("timeFrom", Schema.DateTime("Start of the creation time window."), true),
                        ("timeTill", Schema.DateTime("End of the creation time window."), true),
                        ("statuses", Schema.Array("Runtime statuses to purge, e.g. Completed, Failed, Terminated.", Schema.Enum(null, RuntimeStatuses), minItems: 1), true),
                        ("entityType", Schema.Enum("Default Orchestration.", new[] { "Orchestration", "DurableEntity" }), false)),
                    Build = a =>
                    {
                        var statuses = a.Strings("statuses", RuntimeStatuses) ?? throw new McpToolArgumentException("'statuses' is required");
                        var body = new JsonObject
                        {
                            ["timeFrom"] = a.Date("timeFrom", true),
                            ["timeTill"] = a.Date("timeTill", true),
                            ["statuses"] = new JsonArray(statuses.Select(s => (JsonNode)JsonValue.Create(s)).ToArray()),
                            ["entityType"] = a.Enum("entityType", new[] { "Orchestration", "DurableEntity" }, "Orchestration")
                        };
                        return new McpApiCall("POST", "/purge-history", string.Empty, body.ToJsonString(), null,
                            i => i.Create<PurgeHistory>().DfmPurgeHistoryFunction(i.Request, i.DurableClient, i.ConnName, i.HubName));
                    }
                },

                new McpTool
                {
                    Name = "clean_entity_storage",
                    Title = "Clean entity storage",
                    Description = "Removes empty Durable Entities and releases locks held by orchestrations that no longer exist.",
                    Kind = OperationKind.Write,
                    Destructive = true,
                    Idempotent = true,
                    IsAvailable = c => c.CleanEntityStorage,
                    InputSchema = Schema.Object(
                        ("removeEmptyEntities", Schema.Boolean("Default true."), false),
                        ("releaseOrphanedLocks", Schema.Boolean("Default true."), false)),
                    Build = a =>
                    {
                        var body = new JsonObject { ["removeEmptyEntities"] = a.Bool("removeEmptyEntities", true), ["releaseOrphanedLocks"] = a.Bool("releaseOrphanedLocks", true) };
                        return new McpApiCall("POST", "/clean-entity-storage", string.Empty, body.ToJsonString(), null,
                            i => i.Create<CleanEntityStorage>().DfmCleanEntityStorageFunction(i.Request, i.DurableClient, i.ConnName, i.HubName));
                    }
                },

                new McpTool
                {
                    Name = "update_input_and_rewind",
                    Title = "Update input and rewind",
                    Description = "Replaces the input of one input event (the start or an external event, by its sequence number from get_orchestration_input_events) and rewinds the failed instance, so it runs on with the corrected data.",
                    Kind = OperationKind.Write,
                    IsAvailable = c => c.UpdateInput,
                    InputSchema = Schema.Object(
                        ("instanceId", Schema.String(InstanceIdDescription), true),
                        ("sequenceNumber", Schema.Integer("Sequence number of the input event.", 0, int.MaxValue), true),
                        ("input", Schema.Any("The new input (any JSON)."), true),
                        ("reason", Schema.String("Why. Kept with the rewind."), false)),
                    Build = a =>
                    {
                        string id = a.String("instanceId", true);
                        if (!a.Has("input"))
                        {
                            throw new McpToolArgumentException("'input' is required");
                        }
                        var body = new JsonObject { ["sequenceNumber"] = a.RequiredInt("sequenceNumber", 0, int.MaxValue), ["input"] = a.Json("input"), ["reason"] = a.String("reason") };
                        return new McpApiCall("POST", InstancePath(id) + "/input-events/" + InputEventOperations.UpdateInputAndRewind, string.Empty, body.ToJsonString(), null,
                            i => i.Create<InputEvents>().DfmUpdateInputAndRewindFunction(i.Request, i.DurableClient, i.ConnName, i.HubName, id));
                    }
                },

                // ---- Dangerous ----

                new McpTool
                {
                    Name = "restart_in_place",
                    Title = "Restart in place",
                    Description = "Purges the instance and starts it again under the same instance id, with its original input or the given one. Activities that already ran will run again.",
                    Kind = OperationKind.Dangerous,
                    Destructive = true,
                    InputSchema = Schema.Object(
                        ("instanceId", Schema.String(InstanceIdDescription), true),
                        ("input", Schema.Any("A new input (any JSON). The original input when omitted."), false)),
                    Build = a =>
                    {
                        string id = a.String("instanceId", true);
                        var body = new JsonObject();
                        if (a.Has("input"))
                        {
                            body["input"] = a.Json("input");
                        }
                        return new McpApiCall("POST", InstancePath(id) + "/input-events/" + InputEventOperations.RestartInPlace, string.Empty, body.ToJsonString(), null,
                            i => i.Create<InputEvents>().DfmRestartInPlaceFunction(i.Request, i.DurableClient, i.ConnName, i.HubName, id));
                    }
                },

                new McpTool
                {
                    Name = "replay_from_event",
                    Title = "Replay from event",
                    Description = "Deletes the instance's history from the given external event on (by its sequence number from get_orchestration_input_events) and raises that event again, optionally with a new payload, so the orchestration continues from there. Activities after that point will run again.",
                    Kind = OperationKind.Dangerous,
                    Destructive = true,
                    IsAvailable = c => c.TruncateHistory,
                    InputSchema = Schema.Object(
                        ("instanceId", Schema.String(InstanceIdDescription), true),
                        ("sequenceNumber", Schema.Integer("Sequence number of the external event.", 0, int.MaxValue), true),
                        ("input", Schema.Any("A new payload for the event (any JSON). The original one when omitted."), false),
                        ("terminateIfRunning", Schema.Boolean("Terminate the instance first if it is still running. Default false."), false)),
                    Build = a =>
                    {
                        string id = a.String("instanceId", true);
                        var body = new JsonObject { ["sequenceNumber"] = a.RequiredInt("sequenceNumber", 0, int.MaxValue) };
                        if (a.Has("input"))
                        {
                            body["input"] = a.Json("input");
                        }
                        if (a.Has("terminateIfRunning"))
                        {
                            body["terminateIfRunning"] = a.Bool("terminateIfRunning", false);
                        }
                        return new McpApiCall("POST", InstancePath(id) + "/input-events/" + InputEventOperations.Replay, string.Empty, body.ToJsonString(), null,
                            i => i.Create<InputEvents>().DfmReplayFunction(i.Request, i.DurableClient, i.ConnName, i.HubName, id));
                    }
                },
            };
        }

        // Columns list_orchestrations may filter on (the ones the Instances screen offers)
        internal static readonly string[] FilterFields = { "instanceId", "name", "lastEvent", "customStatus", "input", "output", "parentInstanceId" };

        internal static readonly string[] OrderByFields = { "createdTime", "lastUpdatedTime", "name", "runtimeStatus", "instanceId", "duration" };

        internal static readonly string[] BatchActions = { "suspend", "resume", "rewind", "terminate", "raise-event", "set-custom-status", "restart", "purge" };

        // filterOperator -> how it is spelled in $filter ({0} = column, {1} = value)
        internal static readonly IReadOnlyDictionary<string, string> FilterOperators = new Dictionary<string, string>
        {
            ["eq"] = "{0} eq '{1}'",
            ["ne"] = "{0} ne '{1}'",
            ["startsWith"] = "startswith({0}, '{1}')",
            ["notStartsWith"] = "startswith({0}, '{1}') eq false",
            ["contains"] = "contains({0}, '{1}')",
            ["notContains"] = "contains({0}, '{1}') eq false",
            ["in"] = "{0} in ({1})",
            ["notIn"] = "{0} in ({1}) eq false",
        };

        private static McpApiCall BuildListOrchestrations(McpArgs a)
        {
            var clauses = new List<string>();

            string createdFrom = a.Date("createdFrom");
            if (createdFrom != null)
            {
                clauses.Add($"createdTime ge '{createdFrom}'");
            }

            string createdTo = a.Date("createdTo");
            if (createdTo != null)
            {
                clauses.Add($"createdTime le '{createdTo}'");
            }

            // Always sending a status list: without one the API mixes entities in
            var statuses = (a.Strings("statuses", RuntimeStatuses) ?? RuntimeStatuses).ToList();
            if (statuses.Count == 0)
            {
                throw new McpToolArgumentException("'statuses' must not be empty");
            }
            if (a.Bool("includeEntities", false))
            {
                statuses.Add("DurableEntities");
            }
            clauses.Add($"runtimeStatus in ({string.Join(",", statuses.Select(s => $"'{s}'"))})");

            string filterField = a.Enum("filterField", FilterFields);
            if (filterField != null)
            {
                string op = a.Enum("filterOperator", FilterOperators.Keys.ToArray(), "contains");
                string value = a.String("filterValue", true);

                if (value.Contains('\''))
                {
                    throw new McpToolArgumentException("'filterValue' must not contain a single quote");
                }

                if (op == "in" || op == "notIn")
                {
                    value = string.Join(",", value.Split(',').Select(v => v.Trim()).Where(v => v.Length > 0).Select(v => $"'{v}'"));
                }

                clauses.Add(string.Format(CultureInfo.InvariantCulture, FilterOperators[op], filterField, value));
            }
            else if (a.Has("filterValue") || a.Has("filterOperator"))
            {
                throw new McpToolArgumentException("'filterField' is required with 'filterValue' and 'filterOperator'");
            }

            string orderBy = a.Enum("orderBy", OrderByFields, "createdTime");
            string direction = a.Enum("orderDirection", new[] { "asc", "desc" }, "desc");

            var query = new Query()
                .Add("$filter", string.Join(" and ", clauses))
                .Add("$orderby", $"{orderBy} {direction}")
                .Add("$top", a.Int("top", 50, 1, 500))
                .Add("$skip", a.Int("skip", 0, 0, int.MaxValue))
                .Add("hidden-columns", a.Bool("includeInputOutput", false) ? null : "input|output");

            return new McpApiCall("GET", "/orchestrations", query.ToString(), null, null,
                i => i.Create<Orchestrations>().DfmGetOrchestrationsFunction(i.Request, i.DurableClient, i.ConnName, i.HubName));
        }

        private static McpTool InstanceAction(string name, string title, string description, string action, JsonObject schema, bool destructive, bool idempotent)
        {
            return new McpTool
            {
                Name = name,
                Title = title,
                Description = description,
                Kind = OperationKind.Write,
                Destructive = destructive,
                Idempotent = idempotent,
                InputSchema = schema,
                Build = a =>
                {
                    string id = a.String("instanceId", true);

                    // These five take the reason as the raw body
                    return PostAction(id, action, action == OrchestrationActionNames.Purge ? string.Empty : (a.String("reason") ?? string.Empty));
                }
            };
        }

        private static McpApiCall PostAction(string instanceId, string action, string body)
        {
            return new McpApiCall("POST", InstancePath(instanceId) + "/" + action, string.Empty, body, action,
                i => i.Create<Orchestration>().DfmPostOrchestrationFunction(i.Request, i.DurableClient, i.ConnName, i.HubName, instanceId, action));
        }

        private static string InstancePath(string instanceId) => $"/orchestrations('{Uri.EscapeDataString(instanceId)}')";

        // The time window of /stats and /failures, which both need one: the last 24 hours unless said otherwise
        private static (string From, string To) Window(McpArgs a)
        {
            string to = a.Date("to") ?? McpArgs.FormatDate(DateTimeOffset.UtcNow);
            string from = a.Date("from") ?? McpArgs.FormatDate(DateTimeOffset.Parse(to, CultureInfo.InvariantCulture).AddHours(-24));

            return (from, to);
        }

        // Builds a query string, leaving out what has no value
        private sealed class Query
        {
            public Query Add(string name, object value)
            {
                if (value != null)
                {
                    string text = Convert.ToString(value, CultureInfo.InvariantCulture);
                    if (!string.IsNullOrEmpty(text))
                    {
                        this._parts.Add($"{Uri.EscapeDataString(name)}={Uri.EscapeDataString(text)}");
                    }
                }

                return this;
            }

            public override string ToString() => this._parts.Count == 0 ? string.Empty : "?" + string.Join("&", this._parts);

            private readonly List<string> _parts = new();
        }
    }

    /// <summary>
    /// JSON Schema (2020-12) fragments for tool inputs
    /// </summary>
    internal static class Schema
    {
        public static JsonObject Object(params (string Name, JsonObject Schema, bool Required)[] properties)
        {
            var props = new JsonObject();
            foreach (var (name, schema, _) in properties)
            {
                props[name] = schema;
            }

            var result = new JsonObject
            {
                ["type"] = "object",
                ["properties"] = props,
                ["additionalProperties"] = false
            };

            var required = properties.Where(p => p.Required).Select(p => (JsonNode)JsonValue.Create(p.Name)).ToArray();
            if (required.Length > 0)
            {
                result["required"] = new JsonArray(required);
            }

            return result;
        }

        public static JsonObject String(string description) => Of("string", description);

        public static JsonObject Boolean(string description) => Of("boolean", description);

        public static JsonObject DateTime(string description)
        {
            var result = Of("string", description);
            result["format"] = "date-time";
            return result;
        }

        public static JsonObject Integer(string description, int minimum, int maximum)
        {
            var result = Of("integer", description);
            result["minimum"] = minimum;
            result["maximum"] = maximum;
            return result;
        }

        public static JsonObject Enum(string description, IEnumerable<string> values)
        {
            var result = Of("string", description);
            result["enum"] = new JsonArray(values.Select(v => (JsonNode)JsonValue.Create(v)).ToArray());
            return result;
        }

        public static JsonObject Array(string description, JsonObject items, int? minItems = null)
        {
            var result = Of("array", description);
            result["items"] = items;
            if (minItems.HasValue)
            {
                result["minItems"] = minItems.Value;
            }
            return result;
        }

        // Any JSON value
        public static JsonObject Any(string description) => new JsonObject { ["description"] = description };

        public static JsonObject Of(string type, string description)
        {
            var result = new JsonObject { ["type"] = type };
            if (description != null)
            {
                result["description"] = description;
            }
            return result;
        }
    }
}
