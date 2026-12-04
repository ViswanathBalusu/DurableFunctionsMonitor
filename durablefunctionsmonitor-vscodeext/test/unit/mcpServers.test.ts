// Copyright (c) Microsoft Corporation.
// Licensed under the MIT license.

import { describe, expect, test } from 'vitest';

import { type AttachedTaskHub, describeMcpServers, getMcpServerUrl } from '../../src/mcp/mcpServers';

const emulator = 'AccountName=devstoreaccount1;AccountKey=key;DefaultEndpointsProtocol=http;TableEndpoint=http://127.0.0.1:10002/devstoreaccount1;';
const azure = 'DefaultEndpointsProtocol=https;AccountName=myaccount;AccountKey=key;EndpointSuffix=core.windows.net';
const sql = 'Server=tcp:my-server.database.windows.net;Initial Catalog=my-db;Authentication=Active Directory Default';

const backend = 'http://localhost:37072/durable-functions-monitor/a/p/i';

function hub(hubName: string, connString = emulator, backendUrl = backend, nonce = 'the-nonce'): AttachedTaskHub {
    return { hubName, connString, backendUrl, nonce };
}

describe('the MCP servers VsCode is given', () => {

    test('one per attached Task Hub, at the hub\'s MCP route, carrying the backend\'s nonce', () => {

        const servers = describeMcpServers([hub('OrdersHub')], true);

        expect(servers).toHaveLength(1);
        expect(servers[0]).toMatchObject({
            label: 'Durable Functions Monitor: OrdersHub',
            url: 'http://localhost:37072/durable-functions-monitor/a/p/i/--OrdersHub/mcp',
            headers: { 'x-dfm-nonce': 'the-nonce' }
        });
    });

    test('none when the user turned them off', () => {

        expect(describeMcpServers([hub('OrdersHub')], false)).toEqual([]);
    });

    test('none for a Task Hub whose backend is not running yet, or any more', () => {

        expect(describeMcpServers([hub('OrdersHub', emulator, '')], true)).toEqual([]);
    });

    test('several Task Hubs on one backend are several servers, in the order of their names', () => {

        const labels = describeMcpServers([hub('Zeta'), hub('Alpha')], true).map(s => s.label);

        expect(labels).toEqual(['Durable Functions Monitor: Alpha', 'Durable Functions Monitor: Zeta']);
    });

    test('the same Task Hub name in two places is told apart by where it is', () => {

        const servers = describeMcpServers([
            hub('TestHubName', emulator, backend, 'one'),
            hub('TestHubName', azure, 'http://localhost:37073/durable-functions-monitor/a/p/i', 'two')
        ], true);

        expect(servers.map(s => s.label)).toEqual([
            'Durable Functions Monitor: TestHubName (devstoreaccount1)',
            'Durable Functions Monitor: TestHubName (myaccount)'
        ]);
        expect(servers.map(s => s.headers['x-dfm-nonce'])).toEqual(['one', 'two']);
    });

    test('a Task Hub listed twice is one server', () => {

        expect(describeMcpServers([hub('OrdersHub'), hub('OrdersHub')], true)).toHaveLength(1);
    });

    test('an MSSQL Task Hub is labelled with its schema, and served at the hub name the backend knows', () => {

        const [server] = describeMcpServers([hub('dt/OrdersHub', sql)], true);

        expect(server.label).toBe('Durable Functions Monitor: dt/OrdersHub');
        expect(server.url).toBe(`${backend}/--OrdersHub/mcp`);
    });

    test('the version changes with the backend behind the server, so that VsCode asks for the tools again', () => {

        const [first] = describeMcpServers([hub('OrdersHub', emulator, backend, 'nonce-of-the-first-backend')], true);
        const [same] = describeMcpServers([hub('OrdersHub', emulator, backend, 'nonce-of-the-first-backend')], true);
        const [restarted] = describeMcpServers([hub('OrdersHub', emulator, backend, 'nonce-of-the-next-backend')], true);

        expect(same.version).toBe(first.version);
        expect(restarted.version).not.toBe(first.version);

        // And it gives nothing of the nonce away
        expect(first.version).not.toContain('nonce');
    });
});

describe('getMcpServerUrl', () => {

    test('escapes what a Task Hub name may have that a URL path may not', () => {

        expect(getMcpServerUrl(backend, 'my hub')).toBe(`${backend}/--my%20hub/mcp`);
    });
});
