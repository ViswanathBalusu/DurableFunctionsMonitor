// Copyright (c) Viswanath Balusu.
// Licensed under the MIT license.

import * as fs from 'fs';
import * as path from 'path';
import { describe, expect, test } from 'vitest';

import * as SharedConstants from '../../src/constants';
import { getBackendUrl, parseBackendBaseUrl } from '../../src/backend/backendUrl';
import { buildBackendEnvironment, DefaultFeatureOptions } from '../../src/backend/backendEnvironment';
import { StorageConnectionSettings } from '../../src/connections/StorageConnectionSettings';

// The extension and the backend are built in this repository, and have to agree on a few things nothing
// else would check: the routes, the header and the environment variables. These tests read the backend's own
// source, and fail when the extension is left behind. That is exactly what once kept the extension waiting
// for a backend that was running, for good.

const coreFolder = path.resolve(__dirname, '../../../durablefunctionsmonitor.dotnetisolated.core');
const mssqlFolder = path.resolve(__dirname, '../../../durablefunctionsmonitor.dotnetisolated.mssql');

function readBackendSource(relativePath: string): string {
    return fs.readFileSync(path.join(coreFolder, relativePath), 'utf8');
}

describe('The contract with the backend', () => {

    test('the route prefix is the one the backend serves its functions under', () => {

        const globals = readBackendSource('Common/Globals.cs');

        const prefix = /DfMonRoutePrefix\s*=\s*"([^"]+)"/.exec(globals)?.[1];
        expect(prefix).toBe(SharedConstants.BackendRoutePrefix);

        // Globals.ApiRoutePrefix = DfMonRoutePrefix + "/a/p/i/{connName}-{hubName}"
        const apiPath = /ApiRoutePrefix\s*=\s*DfMonRoutePrefix\s*\+\s*"([^"{]+)\/\{connName\}-\{hubName\}"/.exec(globals)?.[1];
        expect(`/${prefix}${apiPath}`).toBe(SharedConstants.BackendApiPath);
    });

    test('the Task Hub segment is {connName}-{hubName}, so a connection without a name is --{hubName}', () => {

        expect(readBackendSource('Common/Globals.cs')).toMatch(/ConnAndTaskHubNameSeparator\s*=\s*"-"/);
    });

    test('the nonce header and the environment variables are the ones the backend reads', () => {

        expect(readBackendSource('Common/Auth.cs')).toContain(`"${SharedConstants.NonceHeaderName}"`);

        const globals = readBackendSource('Common/Globals.cs');
        for (const variable of [SharedConstants.NonceEnvironmentVariableName, SharedConstants.HubNameEnvironmentVariableName]) {
            expect(globals, `Globals.cs does not know ${variable}`).toContain(`"${variable}"`);
        }
    });

    test('the MCP server is where the backend serves it, and the MCP variables are the ones the backend reads', () => {

        // Route = Globals.ApiRoutePrefix + McpToolRunner.McpRouteSuffix, which is "/mcp"
        const endpoint = readBackendSource('Functions/McpEndpoint.cs');
        expect(endpoint).toMatch(/Route\s*=\s*Globals\.ApiRoutePrefix\s*\+\s*McpToolRunner\.McpRouteSuffix\b/);

        const runner = readBackendSource('Common/Mcp/McpToolRunner.cs');
        const suffix = /McpRouteSuffix\s*=\s*"([^"]+)"/.exec(runner)?.[1];
        expect(suffix).toBe(SharedConstants.McpRouteSuffix);

        const globals = readBackendSource('Common/Globals.cs');
        for (const variable of [SharedConstants.McpEnabledEnvironmentVariableName, SharedConstants.McpWriteToolsEnvironmentVariableName]) {
            expect(globals, `Globals.cs does not know ${variable}`).toContain(`"${variable}"`);
        }

        // DfmSettings reads them as the extension writes them: 'true' and 'false'
        const settings = readBackendSource('Common/DfmSettings.cs');
        expect(settings).toMatch(/McpEnabled\s*=\s*!string\.Equals\(\w+\?\.Trim\(\),\s*"false"/);
        expect(settings).toMatch(/McpWriteToolsEnabled\s*=\s*string\.Equals\(\w+\?\.Trim\(\),\s*"true"/);
    });

    test('every variable DfmSettings reads is one the extension sets, or one that has no meaning in it', () => {

        const settings = readBackendSource('Common/DfmSettings.cs');
        const read = [...settings.matchAll(/GetEnvironmentVariable\(EnvVariableNames\.(DFM_\w+)\)/g)].map(m => m[1]);
        expect(read.length).toBeGreaterThan(0);

        // The extension lets itself in with the nonce, so there is no signed-in user whose name or roles could be checked
        const notApplicable = ['DFM_ALLOWED_USER_NAMES', 'DFM_ALLOWED_APP_ROLES', 'DFM_ALLOWED_FULL_ACCESS_APP_ROLES', 'DFM_ALLOWED_READ_ONLY_APP_ROLES',
            'DFM_USERNAME_CLAIM_NAME', 'DFM_ROLES_CLAIM_NAME'];

        const passed = buildBackendEnvironment({}, new StorageConnectionSettings('AccountName=a;AccountKey=k', 'hub'), 'nonce',
            { ...DefaultFeatureOptions, readOnly: true, customTemplatesFolder: 'folder' });

        // A new flag of the backend fails here until it gets a setting
        expect(read.filter(name => !(name in passed) && !notApplicable.includes(name))).toEqual([]);

        // And DfmSettings reads them as the extension writes them
        expect(settings).toMatch(/DangerousOperationsEnabled\s*=\s*string\.Equals\(\w+\?\.Trim\(\),\s*"true"/);
        expect(settings).toMatch(/AuditEnabled\s*=\s*string\.Equals\(\w+\?\.Trim\(\),\s*"true"/);
        expect(settings).toContain('dfmMode == DfmMode.ReadOnly.ToString()');
        expect(readBackendSource('Common/DfmSettings.cs')).toMatch(new RegExp(`\\b${SharedConstants.ReadOnlyMode}\\b`));
    });

    test('the defaults of the feature settings are the defaults of the backend', () => {

        const settings = readBackendSource('Common/DfmSettings.cs');
        const backendDefault = (name: string, source = settings) => Number(new RegExp(`const int ${name}\\s*=\\s*(\\d+)`).exec(source)?.[1]);

        expect(DefaultFeatureOptions.aggregationCacheSeconds).toBe(backendDefault('DefaultAggregationCacheSeconds'));
        expect(DefaultFeatureOptions.statsScanCap).toBe(backendDefault('DefaultStatsScanCap'));
        expect(DefaultFeatureOptions.tableScanParallelism).toBe(backendDefault('DefaultParallelism', readBackendSource('Common/TableScan.cs')));
    });

    test('the MSSQL variables are the ones the MSSQL package reads', () => {

        const mssql = fs.readFileSync(path.join(mssqlFolder, 'ExtensionMethods.cs'), 'utf8');

        for (const variable of [SharedConstants.MsSqlConnStringEnvironmentVariableName, SharedConstants.MsSqlSchemaNameEnvironmentVariableName]) {
            expect(mssql, `ExtensionMethods.cs of the MSSQL package does not know ${variable}`).toContain(`"${variable}"`);
        }
    });

    test('the Durable Task Scheduler variables are the ones its package and its backend read', () => {

        const repo = path.resolve(__dirname, '../../..');
        const read = (file: string) => fs.readFileSync(path.join(repo, file), 'utf8');

        const dts = read('durablefunctionsmonitor.dotnetisolated.dts/ExtensionMethods.cs');
        for (const variable of [SharedConstants.SchedulerConnStringEnvironmentVariableName, SharedConstants.SchedulerTaskHubEnvironmentVariableName,
            SharedConstants.SchedulerConnStringNameEnvironmentVariableName]) {
            expect(dts, `ExtensionMethods.cs of the scheduler package does not know ${variable}`).toContain(`"${variable}"`);
        }

        // The backend the extension ships takes the connection and the Task Hub from those
        const durableTask = JSON.parse(read('custom-backends/dotnetIsolated-dts/host.json')).extensions.durableTask;
        expect(durableTask.hubName).toBe(`%${SharedConstants.SchedulerTaskHubEnvironmentVariableName}%`);
        expect(durableTask.storageProvider.connectionStringName).toBe(SharedConstants.SchedulerConnStringEnvironmentVariableName);
    });

    test('the VSIX is built with every custom backend the extension starts', () => {

        const repo = path.resolve(__dirname, '../../..');
        const starts = fs.readFileSync(path.join(repo, 'durablefunctionsmonitor-vscodeext/src/backend/BackendProcess.ts'), 'utf8');
        const build = fs.readFileSync(path.join(repo, '.github/workflows/build.yml'), 'utf8');

        const names = [...starts.matchAll(/'custom-backends', '([\w-]+)'/g)].map(m => m[1]);
        expect(names).toContain('dotnetIsolated-dts');

        for (const name of names) {
            expect(build, `build.yml does not copy ${name} into the extension`).toContain(`durablefunctionsmonitor-vscodeext/custom-backends/${name}`);
        }
    });

    test('the default backendBaseUrl of the manifest leads to the API path of the backend', () => {

        const manifest = JSON.parse(fs.readFileSync(path.resolve(__dirname, '../../package.json'), 'utf8'));
        const defaultUrl: string = manifest.contributes.configuration.properties['durableFunctionsMonitor.backendBaseUrl'].default;

        const endpoint = parseBackendBaseUrl(defaultUrl);
        expect(endpoint).toBeDefined();

        // The setting keeps the path for the readers of settings.json: it has to be the same one the code uses
        expect(getBackendUrl(endpoint!, 1234)).toBe(defaultUrl.replace('{portNr}', '1234'));
    });
});
