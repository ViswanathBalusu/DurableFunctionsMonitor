// Copyright (c) Microsoft Corporation.
// Licensed under the MIT license.

import * as crypto from 'crypto';

import { McpRouteSuffix, NonceHeaderName } from '../constants';
import { ConnStringUtils } from '../connections/ConnStringUtils';
import { getHubNameWithoutSchema } from '../backend/backendEnvironment';

// The MCP servers VsCode gives its agents (GitHub Copilot's agent mode and the like): one per Task Hub this
// window has a backend running for. Each backend serves an MCP server per Task Hub, next to the API the
// monitor's own page uses, and lets in what has the backend's nonce - which is what these definitions carry.
// No 'vscode' in here: McpServerProvider.ts turns these into McpHttpServerDefinitions.

// A Task Hub this window has a view for, and what its backend says about itself
export type AttachedTaskHub = {

    // As the user typed or picked it: 'schema/hub' for MSSQL
    hubName: string;

    // The Storage or MSSQL connection string of the Task Hub
    connString: string;

    // Where the backend serves its API, or '' while it is not running
    backendUrl: string;

    // What the backend lets in
    nonce: string;
};

export type McpServerDescription = {
    label: string;
    url: string;
    headers: { [name: string]: string };

    // Changes whenever what is behind the URL may have changed (another backend, maybe with other settings),
    // so that VsCode asks for the tools again
    version: string;
};

// Where the MCP server of a Task Hub is, on a backend that serves its API at backendUrl
export function getMcpServerUrl(backendUrl: string, hubName: string): string {

    return `${backendUrl}/--${encodeURIComponent(getHubNameWithoutSchema(hubName))}${McpRouteSuffix}`;
}

// The MCP servers for these Task Hubs: none when the user has turned them off, and none for a Task Hub whose
// backend is not running (there is nothing to talk to)
export function describeMcpServers(hubs: AttachedTaskHub[], enabled: boolean): McpServerDescription[] {

    if (!enabled) {
        return [];
    }

    const running = hubs.filter(h => !!h.backendUrl);

    // The same Task Hub name in two places (the emulator and an Azure account, say) gets told apart by where it is
    const countByName = new Map<string, number>();
    for (const hub of running) {
        countByName.set(hub.hubName, (countByName.get(hub.hubName) ?? 0) + 1);
    }

    const servers = new Map<string, McpServerDescription>();

    for (const hub of running) {

        const url = getMcpServerUrl(hub.backendUrl, hub.hubName);
        if (servers.has(url)) {
            continue;
        }

        const where = (countByName.get(hub.hubName) ?? 0) > 1 ? ConnStringUtils.GetStorageName(hub.connString) : '';

        servers.set(url, {
            label: `Durable Functions Monitor: ${hub.hubName}${where ? ` (${where})` : ''}`,
            url,
            headers: { [NonceHeaderName]: hub.nonce },
            version: crypto.createHash('sha256').update(`${url}\n${hub.nonce}`).digest('hex').substring(0, 16)
        });
    }

    return [...servers.values()].sort((a, b) => a.label.localeCompare(b.label));
}
