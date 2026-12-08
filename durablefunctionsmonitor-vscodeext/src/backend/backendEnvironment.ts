// Copyright (c) Viswanath Balusu.
// Licensed under the MIT license.

import * as SharedConstants from '../constants';

import { ConnStringUtils } from '../connections/ConnStringUtils';
import { StorageConnectionSettings } from '../connections/StorageConnectionSettings';

// For a hub named 'schema/hub' returns 'schema', for a plain 'hub' returns the default schema of MSSQL provider
export function getSchemaName(hubName: string): string {

    const slashPos = hubName.lastIndexOf('/');
    return slashPos < 0 ? 'dt' : hubName.substring(0, slashPos);
}

// For a hub named 'schema/hub' returns 'hub'
export function getHubNameWithoutSchema(hubName: string): string {

    const slashPos = hubName.lastIndexOf('/');
    return slashPos < 0 ? hubName : hubName.substring(slashPos + 1);
}

// What the settings of this extension turn on and off in a backend. A backend reads these once, when it starts.
export type FeatureOptions = {
    readOnly: boolean;
    dangerousOperations: boolean;
    audit: boolean;
    mcpEnabled: boolean;
    mcpWriteTools: boolean;
    aggregationCacheSeconds: number;
    statsScanCap: number;
    tableScanParallelism: number;
    customTemplatesFolder: string;
};

// What a backend does, unless the settings say otherwise: the same as with nothing configured
export const DefaultFeatureOptions: FeatureOptions = {
    readOnly: false,
    dangerousOperations: false,
    audit: false,
    mcpEnabled: true,
    mcpWriteTools: false,
    aggregationCacheSeconds: 30,
    statsScanCap: 50000,
    tableScanParallelism: 4,
    customTemplatesFolder: ''
};

// The environment variables that say what the settings say. The on/off ones are always set, so that what the
// user's own shell has does not decide what a backend (and the agents) may do. The two without a value for 'off'
// are left out, and then what the environment of VsCode has stays: it can only add a restriction, or a folder.
export function getFeatureEnvironment(features: FeatureOptions): NodeJS.ProcessEnv {

    const env: NodeJS.ProcessEnv = {
        [SharedConstants.DangerousOperationsEnvironmentVariableName]: String(features.dangerousOperations),
        [SharedConstants.AuditEnvironmentVariableName]: String(features.audit),
        [SharedConstants.McpEnabledEnvironmentVariableName]: String(features.mcpEnabled),
        [SharedConstants.McpWriteToolsEnvironmentVariableName]: String(features.mcpEnabled && features.mcpWriteTools),
        [SharedConstants.AggregationCacheSecondsEnvironmentVariableName]: String(features.aggregationCacheSeconds),
        [SharedConstants.StatsScanCapEnvironmentVariableName]: String(features.statsScanCap),
        [SharedConstants.TableScanParallelismEnvironmentVariableName]: String(features.tableScanParallelism)
    };

    if (features.readOnly) {
        env[SharedConstants.ModeEnvironmentVariableName] = SharedConstants.ReadOnlyMode;
    }

    if (features.customTemplatesFolder.trim()) {
        env[SharedConstants.CustomTemplatesFolderEnvironmentVariableName] = features.customTemplatesFolder.trim();
    }

    return env;
}

// Prepares the set of environment variables a backend process is started with
export function buildBackendEnvironment(baseEnv: NodeJS.ProcessEnv, connSettings: StorageConnectionSettings, nonce: string, features: FeatureOptions = DefaultFeatureOptions): NodeJS.ProcessEnv {

    // Important to inherit the context from VsCode, so that globally installed tools can be found
    const env: NodeJS.ProcessEnv = { ...baseEnv, ...getFeatureEnvironment(features) };

    env[SharedConstants.NonceEnvironmentVariableName] = nonce;

    // Also setting AzureWebJobsSecretStorageType to 'files', so that the backend doesn't need Azure Storage
    env['AzureWebJobsSecretStorageType'] = 'files';

    // Need to explicitly set this, to make sure it is not overshadowed by some global setting
    env['FUNCTIONS_WORKER_RUNTIME'] = 'dotnet-isolated';

    // Azure Functions Core Tools reports usage by default. It is started here on behalf of the user, without
    // the user having typed 'func', so it is not left to report anything, unless the user has said otherwise.
    env['FUNCTIONS_CORE_TOOLS_TELEMETRY_OPTOUT'] ??= '1';

    // To make sure we do not interfere with user's dev setup
    delete env['AzureWebJobsStorage'];
    delete env['AzureWebJobsStorage__accountName'];
    delete env[SharedConstants.MsSqlConnStringEnvironmentVariableName];
    delete env[SharedConstants.HubNameEnvironmentVariableName];
    delete env[SharedConstants.MsSqlSchemaNameEnvironmentVariableName];
    delete env[SharedConstants.SchedulerConnStringNameEnvironmentVariableName];

    if (connSettings.isScheduler) {

        // A connection to a scheduler is a connection to one Task Hub, and it needs no Storage account
        env[SharedConstants.SchedulerConnStringEnvironmentVariableName] = ConnStringUtils.SetSchedulerTaskHub(connSettings.storageConnString, connSettings.hubName);
        env[SharedConstants.SchedulerTaskHubEnvironmentVariableName] = connSettings.hubName;
        env[SharedConstants.HubNameEnvironmentVariableName] = connSettings.hubName;

        return env;
    }

    if (connSettings.isMsSql) {

        env[SharedConstants.MsSqlConnStringEnvironmentVariableName] = connSettings.storageConnString;

        env[SharedConstants.HubNameEnvironmentVariableName] = getHubNameWithoutSchema(connSettings.hubName);

        // Also passing the custom DB schema name
        env[SharedConstants.MsSqlSchemaNameEnvironmentVariableName] = getSchemaName(connSettings.hubName);

        return env;
    }

    if (connSettings.isIdentityBasedConnection) {

        env['AzureWebJobsStorage__accountName'] = ConnStringUtils.GetAccountName(connSettings.storageConnString);

    } else {

        env['AzureWebJobsStorage'] = connSettings.storageConnString;
    }

    if (connSettings.isNetherite) {

        env[SharedConstants.EventHubsConnStringEnvironmentVariableName] = connSettings.eventHubsConnString;
    }

    return env;
}
