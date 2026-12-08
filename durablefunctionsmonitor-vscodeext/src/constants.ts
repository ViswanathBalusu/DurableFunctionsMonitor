// Copyright (c) Viswanath Balusu.
// Licensed under the MIT license.

// Everything the extension and the backend have to agree on. test/unit/backendContract.test.ts reads the
// backend's own source files and fails when any of these drifts away from them. That is what was missing
// when the backend moved all its routes under /durable-functions-monitor/ and the extension kept waiting
// for /a/p/i/... to answer: the backend was up, and the extension timed out.

// Environment variables the backend is started with
export const NonceEnvironmentVariableName = 'DFM_NONCE';
export const MsSqlConnStringEnvironmentVariableName = 'DFM_SQL_CONNECTION_STRING';
export const MsSqlSchemaNameEnvironmentVariableName = 'AzureFunctionsJobHost__extensions__durableTask__storageProvider__schemaName';
export const HubNameEnvironmentVariableName = 'DFM_HUB_NAME';
export const EventHubsConnStringEnvironmentVariableName = 'EventHubsConnection';
// What the host.json of the Durable Task Scheduler backend takes its connection and its Task Hub from
export const SchedulerConnStringEnvironmentVariableName = 'DURABLE_TASK_SCHEDULER_CONNECTION_STRING';
export const SchedulerTaskHubEnvironmentVariableName = 'TASKHUB_NAME';
export const SchedulerConnStringNameEnvironmentVariableName = 'AzureFunctionsJobHost__extensions__durableTask__storageProvider__connectionStringName';
export const McpEnabledEnvironmentVariableName = 'DFM_MCP_ENABLED';
export const McpWriteToolsEnvironmentVariableName = 'DFM_MCP_WRITE_TOOLS_ENABLED';
export const ModeEnvironmentVariableName = 'DFM_MODE';
export const DangerousOperationsEnvironmentVariableName = 'DFM_DANGEROUS_OPERATIONS_ENABLED';
export const AuditEnvironmentVariableName = 'DFM_AUDIT_ENABLED';
export const AggregationCacheSecondsEnvironmentVariableName = 'DFM_AGGREGATION_CACHE_SECONDS';
export const StatsScanCapEnvironmentVariableName = 'DFM_STATS_CAP';
export const TableScanParallelismEnvironmentVariableName = 'DFM_TABLE_SCAN_PARALLELISM';
export const CustomTemplatesFolderEnvironmentVariableName = 'DFM_CUSTOM_TEMPLATES_FOLDER';

// The value of DFM_MODE that turns every write off (DfmMode.ReadOnly)
export const ReadOnlyMode = 'ReadOnly';

// Header that carries the nonce on every request to the backend
export const NonceHeaderName = 'x-dfm-nonce';

// The first segment of every route the backend serves (Globals.DfMonRoutePrefix)
export const BackendRoutePrefix = 'durable-functions-monitor';

// Where the API lives, below the host and the port. The Task Hub segment, '--{hubName}' for a connection
// that is not named, comes right after it (Globals.ApiRoutePrefix)
export const BackendApiPath = `/${BackendRoutePrefix}/a/p/i`;

// Where a Task Hub's MCP server is, after the Task Hub segment (Functions/McpEndpoint.cs)
export const McpRouteSuffix = '/mcp';

// The id of the MCP server definition provider, as package.json contributes it
export const McpServerDefinitionProviderId = 'durableFunctionsMonitor.mcp';

// Section of VsCode settings that holds all the settings of this extension
export const SettingsSection = 'durableFunctionsMonitor';

// Port range the backends are started in, unless the backendBaseUrl setting says otherwise
export const DefaultPortRange = { from: 37072, to: 38000 };
