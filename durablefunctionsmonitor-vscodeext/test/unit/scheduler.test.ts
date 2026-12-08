// Copyright (c) Viswanath Balusu.
// Licensed under the MIT license.

import * as fs from 'fs';
import * as os from 'os';
import * as path from 'path';
import { afterEach, beforeEach, describe, expect, test } from 'vitest';

import { buildBackendEnvironment } from '../../src/backend/backendEnvironment';
import { ConnStringRepository, type ConnStringStorage } from '../../src/connections/ConnStringRepository';
import { ConnStringUtils } from '../../src/connections/ConnStringUtils';
import { LocalProject } from '../../src/connections/LocalProject';
import { StorageConnectionSettings } from '../../src/connections/StorageConnectionSettings';
import { describeMcpServers } from '../../src/mcp/mcpServers';

// The Durable Task Scheduler: what tells its connection strings apart, and what the extension does with them

const emulator = 'Endpoint=http://localhost:8080;Authentication=None';
const azure = 'Endpoint=https://my-scheduler.eastus.durabletask.io/;Authentication=DefaultAzure';

describe('A Durable Task Scheduler connection string', () => {

    test('is one with an http(s) Endpoint and an Authentication', () => {

        expect(ConnStringUtils.GetSchedulerEndpoint(emulator)).toBe('http://localhost:8080');
        expect(ConnStringUtils.GetSchedulerEndpoint(azure)).toBe('https://my-scheduler.eastus.durabletask.io');
        expect(ConnStringUtils.GetSchedulerEndpoint(' authentication = None ; endpoint = http://x:1 ')).toBe('http://x:1');
    });

    test.each([
        ['a Storage one', 'DefaultEndpointsProtocol=https;AccountName=a;AccountKey=k;EndpointSuffix=core.windows.net'],
        ['a Storage one with a TableEndpoint', 'AccountName=a;AccountKey=k;TableEndpoint=http://127.0.0.1:10002/a;'],
        ['the emulator shortcut', 'UseDevelopmentStorage=true'],
        ['an MSSQL one', 'Server=tcp:s.database.windows.net;Initial Catalog=db;Authentication=Active Directory Default'],
        ['an Event Hubs one', 'Endpoint=sb://hubs.servicebus.windows.net/;SharedAccessKeyName=n;SharedAccessKey=k'],
        ['an endpoint alone', 'Endpoint=http://localhost:8080']
    ])('is not %s', (_what, connString) => {

        expect(ConnStringUtils.GetSchedulerEndpoint(connString)).toBe('');
        expect(new StorageConnectionSettings(connString, 'hub').isScheduler).toBe(false);
    });

    test('names a Task Hub, or does not, and the name can be replaced', () => {

        expect(ConnStringUtils.GetSchedulerTaskHub(emulator)).toBe('');
        expect(ConnStringUtils.GetSchedulerTaskHub(`${emulator};TaskHub=orders;`)).toBe('orders');

        expect(ConnStringUtils.SetSchedulerTaskHub(`${emulator};TaskHub=orders;`, 'billing')).toBe(`${emulator};TaskHub=billing`);
        expect(ConnStringUtils.SetSchedulerTaskHub(`${emulator};taskhub=orders`, '')).toBe(emulator);
    });

    test('is called by the host of the scheduler', () => {

        expect(ConnStringUtils.GetStorageName(emulator)).toBe('localhost:8080');
        expect(ConnStringUtils.GetStorageName(azure)).toBe('my-scheduler.eastus.durabletask.io');
    });
});

describe('The connection settings of a scheduler', () => {

    const orders = new StorageConnectionSettings(`${emulator};TaskHub=orders`, 'orders');
    const billing = new StorageConnectionSettings(emulator, 'billing');

    test('are the scheduler once, and a backend for each Task Hub', () => {

        expect(orders.isScheduler).toBe(true);
        expect(orders.isIdentityBasedConnection).toBe(false);
        expect(orders.storageConnString).toBe(emulator);
        expect(orders.connStringHashKey).toBe(billing.connStringHashKey);
        expect(orders.hashKeyForBackend).not.toBe(billing.hashKeyForBackend);
    });

    test('tell two schedulers apart', () => {

        expect(new StorageConnectionSettings(azure, 'orders').connStringHashKey).not.toBe(orders.connStringHashKey);
    });

    test('become the variables the backend reads, with no Storage account', () => {

        const env = buildBackendEnvironment({
            AzureWebJobsStorage: 'of the shell',
            TASKHUB_NAME: 'of the shell',
            AzureFunctionsJobHost__extensions__durableTask__storageProvider__connectionStringName: 'OF_THE_SHELL'
        }, orders, 'the-nonce');

        expect(env['DURABLE_TASK_SCHEDULER_CONNECTION_STRING']).toBe(`${emulator};TaskHub=orders`);
        expect(env['TASKHUB_NAME']).toBe('orders');
        expect(env['DFM_HUB_NAME']).toBe('orders');
        expect(env['DFM_NONCE']).toBe('the-nonce');
        expect(env['AzureWebJobsSecretStorageType']).toBe('files');
        expect(env['AzureWebJobsStorage']).toBeUndefined();
        expect(env['AzureWebJobsStorage__accountName']).toBeUndefined();
        expect(env['AzureFunctionsJobHost__extensions__durableTask__storageProvider__connectionStringName']).toBeUndefined();
    });

    test('make an MCP server per Task Hub, told apart by the scheduler when the names are the same', () => {

        const servers = describeMcpServers([
            { hubName: 'orders', connString: emulator, backendUrl: 'http://localhost:1/api', nonce: 'a' },
            { hubName: 'orders', connString: azure, backendUrl: 'http://localhost:2/api', nonce: 'b' }
        ], true);

        expect(servers.map(s => s.label)).toEqual([
            'Durable Functions Monitor: orders (localhost:8080)',
            'Durable Functions Monitor: orders (my-scheduler.eastus.durabletask.io)'
        ]);
    });
});

describe('A stored scheduler', () => {

    const secrets = new Map<string, string>();
    const state: { [key: string]: unknown } = {};

    const storage: ConnStringStorage = {
        secrets: {
            get: async (key: string) => secrets.get(key),
            store: async (key: string, value: string) => { secrets.set(key, value); },
            delete: async (key: string) => { secrets.delete(key); }
        } as any,
        globalState: {
            get: (key: string) => state[key],
            update: async (key: string, value: unknown) => { state[key] = value; }
        } as any
    };

    test('remembers the Task Hubs that were attached to, once each, and is forgotten whole', async () => {

        const repo = new ConnStringRepository(storage);

        await repo.saveConnectionString(new StorageConnectionSettings(`${emulator};TaskHub=orders`, 'orders'));
        await repo.saveConnectionString(new StorageConnectionSettings(emulator, 'billing'));
        await repo.saveConnectionString(new StorageConnectionSettings(emulator, 'Orders'));

        expect(await repo.getPersistedConnStrings()).toEqual([emulator]);
        expect(repo.getPersistedConnStringData(emulator)?.taskHubs).toEqual(['orders', 'billing']);

        await repo.forgetConnectionString(emulator);

        expect(await repo.getPersistedConnStrings()).toEqual([]);
        expect(secrets.size).toBe(0);
    });
});

describe('A Functions project on a scheduler', () => {

    let folder: string;

    beforeEach(() => { folder = fs.mkdtempSync(path.join(os.tmpdir(), 'dfm-scheduler-')); });
    afterEach(() => { fs.rmSync(folder, { recursive: true, force: true }); });

    const write = (storageProvider: object, hubName: string | undefined, values: object) => {
        fs.writeFileSync(path.join(folder, 'host.json'), JSON.stringify({ version: '2.0', extensions: { durableTask: { hubName, storageProvider } } }));
        fs.writeFileSync(path.join(folder, 'local.settings.json'), JSON.stringify({ Values: values }));
    };

    const settings = () => new LocalProject(folder, () => 'emulator').getStorageConnectionSettings('TestHubName');

    test('connects with what host.json names, to the Task Hub of host.json', () => {

        write({ type: 'azureManaged', connectionStringName: 'MY_SCHEDULER' }, '%TASKHUB_NAME%',
            { MY_SCHEDULER: `${emulator};TaskHub=from-the-string`, TASKHUB_NAME: 'orders', AzureWebJobsStorage: 'UseDevelopmentStorage=true' });

        expect(settings()?.isScheduler).toBe(true);
        expect(settings()?.hubName).toBe('orders');
        expect(settings()?.storageConnString).toBe(emulator);
    });

    test('takes the documented setting, and the Task Hub of the connection string, else "default"', () => {

        write({ type: 'azureManaged' }, undefined, { DURABLE_TASK_SCHEDULER_CONNECTION_STRING: `${emulator};TaskHub=billing` });
        expect(settings()?.hubName).toBe('billing');

        write({ type: 'azureManaged' }, undefined, { DURABLE_TASK_SCHEDULER_CONNECTION_STRING: emulator });
        expect(settings()?.hubName).toBe('default');
    });

    test('is not taken for a Storage one when its connection string is not there', () => {

        write({ type: 'azureManaged' }, 'orders', { AzureWebJobsStorage: 'UseDevelopmentStorage=true' });

        expect(settings()).toBeNull();
    });
});
