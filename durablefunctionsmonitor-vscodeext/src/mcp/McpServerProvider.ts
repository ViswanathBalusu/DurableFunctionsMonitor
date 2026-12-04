// Copyright (c) Microsoft Corporation.
// Licensed under the MIT license.

import * as vscode from 'vscode';

import { McpServerDefinitionProviderId, SettingsSection } from '../constants';
import type { Log } from '../logging';
import { Settings } from '../Settings';
import { type AttachedTaskHub, describeMcpServers } from './mcpServers';

// What the provider follows: the Task Hubs of this window, and when their backends start or stop
export type AttachedTaskHubSource = {
    getAttachedTaskHubs(): AttachedTaskHub[];
    readonly onDidChangeAttachedTaskHubs: vscode.Event<void>;
};

// Gives VsCode an MCP server for every Task Hub this window is attached to, so that GitHub Copilot (and any
// other agent in VsCode) can use it with no configuration. Does nothing in an editor that has no such API.
export function registerMcpServerProvider(source: AttachedTaskHubSource, log: Log): vscode.Disposable {

    // VsCode has it since 1.101. Editors built from VsCode do not all have it, and the monitor works without it.
    if (typeof vscode.lm?.registerMcpServerDefinitionProvider !== 'function' || typeof vscode.McpHttpServerDefinition !== 'function') {

        log('This editor cannot be given MCP servers by an extension, so the MCP servers of the Task Hubs are not offered to its agents.');
        return new vscode.Disposable(() => { });
    }

    const changed = new vscode.EventEmitter<void>();

    const describe = () => describeMcpServers(source.getAttachedTaskHubs(), Settings().mcpEnabled);

    const provider: vscode.McpServerDefinitionProvider<vscode.McpHttpServerDefinition> = {

        onDidChangeMcpServerDefinitions: changed.event,

        provideMcpServerDefinitions: () => describe()
            .map(server => new vscode.McpHttpServerDefinition(server.label, vscode.Uri.parse(server.url), server.headers, server.version)),

        // A backend that was stopped since VsCode asked has nothing to start
        resolveMcpServerDefinition: server => {

            const url = server.uri.toString(true);
            if (describe().some(s => s.label === server.label && vscode.Uri.parse(s.url).toString(true) === url)) {
                return server;
            }

            log(`${server.label} is not there any more: its Task Hub was detached.`);
            return undefined;
        }
    };

    return vscode.Disposable.from(
        changed,
        source.onDidChangeAttachedTaskHubs(() => changed.fire()),
        vscode.workspace.onDidChangeConfiguration(e => {

            if (e.affectsConfiguration(`${SettingsSection}.mcp`)) {
                changed.fire();
            }
        }),
        vscode.lm.registerMcpServerDefinitionProvider(McpServerDefinitionProviderId, provider)
    );
}
