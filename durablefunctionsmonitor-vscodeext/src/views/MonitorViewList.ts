// Copyright (c) Microsoft Corporation.
// Copyright (c) Viswanath Balusu.
// Licensed under the MIT license.

import * as vscode from 'vscode';
import type { AzureSubscription } from '@microsoft/vscode-azext-azureauth';

import { MonitorView } from './MonitorView';
import { BackendProcess } from '../backend/BackendProcess';
import { DotnetRuntimeService } from '../backend/DotnetRuntimeService';
import { CoreToolsService } from '../coreTools/CoreToolsService';
import { ConnStringUtils } from '../connections/ConnStringUtils';
import { StorageConnectionSettings } from '../connections/StorageConnectionSettings';
import { ConnStringRepository } from '../connections/ConnStringRepository';
import { createLocalProject, getFirstWorkspaceProjectFolder } from '../connections/workspaceProjects';
import { TaskHubsCollector } from '../azure/TaskHubsCollector';
import type { FunctionGraphList } from '../functionGraph/FunctionGraphList';
import { Settings } from '../Settings';
import type { Log } from '../logging';
import type { AttachedTaskHub } from '../mcp/mcpServers';

// Represents all MonitorViews created so far
export class MonitorViewList {

    constructor(private _context: vscode.ExtensionContext,
        private _functionGraphList: FunctionGraphList,
        private _connStringRepo: ConnStringRepository,
        private _coreTools: CoreToolsService,
        private _dotnet: DotnetRuntimeService,
        private _getSubscriptionForConnectionString: (connString: string) => Promise<AzureSubscription | undefined>,
        private _onViewStatusChanged: () => void,
        // Told when a Task Hub gets a view, loses it, or its backend starts or stops
        private _onAttachedTaskHubsChanged: () => void,
        private _log: Log) {
    }

    isAnyMonitorViewVisible(): boolean {
        return Object.keys(this._monitorViews).some(k => !!this._monitorViews[k] && this._monitorViews[k].isVisible);
    }

    isMonitorViewVisible(connSettings: StorageConnectionSettings): boolean {
        const monitorView = this._monitorViews[connSettings.hashKey];
        return !!monitorView && monitorView.isVisible;
    }

    // Creates a new MonitorView with provided connection settings
    getOrCreateFromStorageConnectionSettings(connSettings: StorageConnectionSettings, projectPath?: string): MonitorView {

        let monitorView = this._monitorViews[connSettings.hashKey];
        if (monitorView) {
            return monitorView;
        }

        // Using the first Functions project in the workspace for generating Functions graph
        projectPath ??= getFirstWorkspaceProjectFolder();

        const backendProcess = this.getOrAddBackend(connSettings);

        monitorView = new MonitorView(this._context,
            backendProcess,
            connSettings.hubName,
            this._functionGraphList,
            this._getSubscriptionForConnectionString,
            this._onViewStatusChanged,
            this._log,
            projectPath
        );

        this._monitorViews[connSettings.hashKey] = monitorView;
        this._onAttachedTaskHubsChanged();

        return monitorView;
    }

    // Gets an existing (first in the list) MonitorView,
    // or initializes a new one by asking user for connection settings
    async getOrAdd(alwaysCreateNew: boolean): Promise<MonitorView | null> {

        const keys = Object.keys(this._monitorViews);
        if (!alwaysCreateNew && keys.length > 0) {
            return this._monitorViews[keys[0]];
        }

        const connSettings = await this.askForStorageConnectionSettings();

        if (!connSettings) {
            return null;
        }

        if (!connSettings.connStringHashKey) {
            throw new Error(`The provided Connection String seems to be invalid`);
        }

        // Persisting the provided connection string in ExtensionContext.secrets
        await this._connStringRepo.saveConnectionString(connSettings);

        return this.getOrCreateFromStorageConnectionSettings(connSettings);
    }

    firstOrDefault(): MonitorView | null {

        const keys = Object.keys(this._monitorViews);
        if (keys.length <= 0) {
            return null;
        }

        return this._monitorViews[keys[0]];
    }

    // Parses local project files and tries to infer connection settings from them
    getStorageConnectionSettingsFromCurrentProject(defaultTaskHubName?: string, projectPath?: string): StorageConnectionSettings | null {

        projectPath ??= getFirstWorkspaceProjectFolder();
        if (!projectPath) {
            return null;
        }

        return createLocalProject(projectPath, this._log).getStorageConnectionSettings(defaultTaskHubName);
    }

    // The Task Hubs that have a view, with what their backends say about themselves
    getAttachedTaskHubs(): AttachedTaskHub[] {

        return Object.values(this._monitorViews).map(view => {

            const connSettings = view.storageConnectionSettings;
            const backend = this.getBackend(connSettings);

            return {
                hubName: connSettings.hubName,
                connString: connSettings.storageConnString,
                backendUrl: backend?.backendUrl ?? '',
                nonce: backend?.backendCommunicationNonce ?? ''
            };
        });
    }

    // Restarts the running backends that were started with other feature settings, and reloads their views
    async restartBackendsIfFeaturesChanged(): Promise<void> {

        await Promise.all(Object.values(this._backends).map(async backend => {

            try {

                if (!await backend.restartIfFeaturesChanged()) {
                    return;
                }

                for (const view of Object.values(this._monitorViews).filter(v => v.isServedBy(backend))) {
                    view.reload();
                }

            } catch (err: any) {

                this._log(`Failed to restart the backend. ${err.stack ?? err}`);
                vscode.window.showErrorMessage(`Failed to restart the backend. ${err.message ?? err}`);
            }
        }));
    }

    // Stops all backend processes and closes all views
    cleanup(): Promise<any> {

        Object.keys(this._monitorViews).map(k => this._monitorViews[k].cleanup());
        this._monitorViews = {};
        this._onAttachedTaskHubsChanged();

        const backends = this._backends;
        this._backends = {};
        return Promise.all(Object.keys(backends).map(k => backends[k].cleanup()));
    }

    async detachBackends(storageConnString: string): Promise<any> {

        const connStringHashKey = StorageConnectionSettings.GetConnStringHashKey(storageConnString);

        // Closing all views related to this connection
        for (const key of Object.keys(this._monitorViews)) {
            const monitorView = this._monitorViews[key];

            if (monitorView.storageConnectionSettings.connStringHashKey === connStringHashKey) {

                monitorView.cleanup();
                delete this._monitorViews[key];
            }
        }
        this._onAttachedTaskHubsChanged();

        // Stopping background process(es) with this conn string

        const backendHashKeys = Object.keys(this._backends);
        for (const backendHashKey of backendHashKeys) {

            const backendProcess = this._backends[backendHashKey];

            if (StorageConnectionSettings.GetConnStringHashKey(backendProcess.storageConnectionString) === connStringHashKey) {

                await backendProcess.cleanup();

                delete this._backends[backendHashKey];
            }
        }
    }

    async detachBackend(connSettings: StorageConnectionSettings): Promise<any> {

        // Closing all views related to this connection
        for (const key of Object.keys(this._monitorViews)) {
            const monitorView = this._monitorViews[key];

            if (monitorView.storageConnectionSettings.connStringHashKey === connSettings.connStringHashKey) {

                monitorView.cleanup();
                delete this._monitorViews[key];
            }
        }
        this._onAttachedTaskHubsChanged();

        // Stopping background process
        const backendProcess = this._backends[connSettings.hashKeyForBackend];
        if (!backendProcess) {
            return;
        }

        await backendProcess.cleanup();

        delete this._backends[connSettings.hashKeyForBackend];
    }

    isBackendAttached(storageConnString: string): boolean {

        for (const backendHashKey in this._backends) {

            const backend = this._backends[backendHashKey];

            if (StorageConnectionSettings.GetConnStringHashKey(backend.storageConnectionString) === StorageConnectionSettings.GetConnStringHashKey(storageConnString)
                && !!backend.backendUrl) {
                return true;
            }
        }
        return false;
    }

    showUponDebugSession(connSettingsFromCurrentProject?: StorageConnectionSettings): Promise<MonitorView | null> {

        if (!connSettingsFromCurrentProject) {
            return this.getOrAdd(true);
        }

        return Promise.resolve(this.getOrCreateFromStorageConnectionSettings(connSettingsFromCurrentProject));
    }

    getBackend(connSettings: StorageConnectionSettings): BackendProcess | undefined {

        return this._backends[connSettings.hashKeyForBackend];
    }

    private _monitorViews: { [key: string]: MonitorView } = {};
    private _backends: { [key: string]: BackendProcess } = {};

    private getOrAddBackend(connSettings: StorageConnectionSettings): BackendProcess {

        // If a backend for this connection already exists, then just returning the existing one.
        let backendProcess = this._backends[connSettings.hashKeyForBackend];

        if (!backendProcess) {

            backendProcess = new BackendProcess(
                this._context.extensionPath,
                connSettings,
                () => this.detachBackend(connSettings),
                (storageConnString, schemaName, taskHubs) => this._connStringRepo.saveTaskHubs(storageConnString, schemaName, taskHubs),
                this._coreTools,
                this._dotnet,
                this._log,
                this._onAttachedTaskHubsChanged
            );

            this._backends[connSettings.hashKeyForBackend] = backendProcess;
        }

        return backendProcess;
    }

    // Obtains Storage Connection String and Hub Name from user
    private askForStorageConnectionSettings(): Promise<StorageConnectionSettings | null> {

        let isMsSql = false;
        let isNetherite = false;

        // What the current project says, to be suggested
        const projectPath = getFirstWorkspaceProjectFolder();
        const project = projectPath ? createLocalProject(projectPath, this._log) : undefined;
        const hostJson = project?.readHostJson();

        return new Promise<StorageConnectionSettings | null>((resolve, reject) => {

            // Asking the user for Connection String
            let connStringToShow = '';
            const connStringSettingName = hostJson?.storageProviderType === 'scheduler' ? hostJson.connectionStringName : 'AzureWebJobsStorage';
            const connStringFromLocalSettings = project?.getValueFromLocalSettings(connStringSettingName) ?? '';

            if (connStringFromLocalSettings) {
                connStringToShow = ConnStringUtils.MaskStorageConnString(connStringFromLocalSettings);
            }

            vscode.window.showInputBox({ value: connStringToShow, prompt: 'Storage, MSSQL or Durable Task Scheduler Connection String', ignoreFocusOut: true })
                .then(connStringInput => {

                    if (!connStringInput) {
                        resolve(null);
                        return;
                    }

                    let connString: string = connStringInput;

                    // If the user didn't change it
                    if (connString === connStringToShow) {
                        // Then setting it back to non-masked one
                        connString = connStringFromLocalSettings;
                    }

                    // Dealing with 'UseDevelopmentStorage=true' early
                    connString = ConnStringUtils.ExpandEmulatorShortcutIfNeeded(connString, Settings().storageEmulatorConnectionString);

                    isMsSql = !!ConnStringUtils.GetSqlServerName(connString);

                    const isScheduler = !!ConnStringUtils.GetSchedulerEndpoint(connString);

                    // A scheduler's connection string may name the Task Hub, and then there is nothing to ask
                    const schedulerTaskHub = isScheduler ? ConnStringUtils.GetSchedulerTaskHub(connString) : '';
                    if (schedulerTaskHub) {
                        resolve(new StorageConnectionSettings(connString, schedulerTaskHub));
                        return;
                    }

                    // Asking the user for Hub Name
                    let hubName = '';
                    const hubPick = vscode.window.createQuickPick();

                    hubPick.ignoreFocusOut = true;

                    hubPick.onDidHide(() => {
                        hubPick.dispose();
                        resolve(null);
                    });

                    hubPick.onDidChangeSelection(items => {
                        if (!!items && !!items.length) {
                            hubName = items[0].label;
                        }
                    });

                    // Still allowing to type free text
                    hubPick.onDidChangeValue(value => {
                        hubName = value;
                    });

                    hubPick.onDidAccept(() => {

                        hubPick.hide();

                        resolve(hubName ? new StorageConnectionSettings(connString, hubName) : null);
                    });

                    hubPick.title = 'Hub Name';

                    if (hostJson?.hubName) {

                        hubPick.placeholder = hostJson.hubName;

                    } else {

                        hubPick.placeholder = isMsSql ? 'dbo' : isScheduler ? 'default' : 'DurableFunctionsHub';
                    }

                    hubPick.items = [{
                        label: hubPick.placeholder
                    }];

                    if (!isMsSql && !isScheduler) {

                        // Loading other hub names directly from Table Storage

                        const taskHubsCollector = new TaskHubsCollector(ConnStringUtils.GetTableEndpoint(connString), ConnStringUtils.GetAccountName(connString));

                        taskHubsCollector.getTaskHubNamesWithKey(ConnStringUtils.GetAccountKey(connString))
                            .then(result => {

                                isNetherite = result.storageType === 'netherite';

                                if (result.hubNames?.length) {

                                    // Adding loaded names to the list
                                    hubPick.items = result.hubNames.map(label => {
                                        return { label: label };
                                    });

                                    hubPick.placeholder = result.hubNames[0];
                                }
                            })
                            .catch(err => {

                                this._log(`Failed to list Task Hubs for Storage account. ${err.message ?? err}`);
                            });
                    }

                    hubPick.show();

                }, reject);

        }).then(connSettings => {

            if (!connSettings) {
                return connSettings;
            }

            if (isMsSql) {

                return this.askForDbSchemaName(connSettings);
            }

            if (isNetherite) {

                return this.askForEventHubsConnString(connSettings);
            }

            return connSettings;
        });
    }

    private async askForDbSchemaName(connSettings: StorageConnectionSettings): Promise<StorageConnectionSettings | null> {

        const schemaName = await vscode.window.showInputBox({ title: 'Database Schema Name', value: 'dt', ignoreFocusOut: true });

        if (!schemaName) {

            return null;
        }

        return new StorageConnectionSettings(connSettings.storageConnString, `${schemaName}/${connSettings.hubName}`);
    }

    private async askForEventHubsConnString(connSettings: StorageConnectionSettings): Promise<StorageConnectionSettings | null> {

        const eventHubsConnString = await vscode.window.showInputBox({ prompt: 'Event Hubs Connection String', ignoreFocusOut: true });

        if (!eventHubsConnString) {

            return null;
        }

        return new StorageConnectionSettings(connSettings.storageConnString, connSettings.hubName, eventHubsConnString);
    }
}
