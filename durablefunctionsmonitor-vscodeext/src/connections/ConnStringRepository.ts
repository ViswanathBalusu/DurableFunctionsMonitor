// Copyright (c) Microsoft Corporation.
// Copyright (c) Viswanath Balusu.
// Licensed under the MIT license.

import type { ExtensionContext } from 'vscode';

import { StorageConnectionSettings } from './StorageConnectionSettings';

type PersistedConnStringHashes = {
    [hash: string]: {
        taskHubs?: string[]
    }
};

// The keys are what earlier versions of the extension used. Changing them would make everything that was saved vanish.
const ConnectionStringHashesKey = 'ConnectionStringHashes';
const EventHubsConnStringHashSuffix = '|EventHubsConnectionString';

// All that the repository needs from VsCode
export type ConnStringStorage = Pick<ExtensionContext, 'secrets' | 'globalState'>;

// Loads/stores persisted connection strings in VsCode Secret Storage
export class ConnStringRepository {

    constructor(private _context: ConnStringStorage) { }

    async forgetConnectionString(storageConnString: string): Promise<void> {

        const connStringHashKey = StorageConnectionSettings.GetConnStringHashKey(storageConnString);

        await this._context.secrets.delete(connStringHashKey);
        await this._context.secrets.delete(connStringHashKey + EventHubsConnStringHashSuffix);

        const connStringHashes = this.getConnStringHashes();
        if (!connStringHashes) {
            return;
        }

        delete connStringHashes[connStringHashKey];

        await this.saveConnStringHashes(connStringHashes);
    }

    async getPersistedConnStrings(): Promise<string[]> {

        const connStringHashes = this.getConnStringHashes();
        if (!connStringHashes) {
            return [];
        }

        const result: string[] = [];

        for (const connStringHash in connStringHashes) {

            const connString = await this._context.secrets.get(connStringHash);

            if (connString) {

                result.push(connString);
            }
        }

        return result;
    }

    getPersistedConnStringData(connString: string): { taskHubs?: string[] } | undefined {

        const connStringMap = this.getConnStringHashes();
        if (!connStringMap) {
            return undefined;
        }

        return connStringMap[StorageConnectionSettings.GetConnStringHashKey(connString)];
    }

    async getEventHubsConnString(storageConnString: string): Promise<string | undefined> {

        const connStringHashKey = StorageConnectionSettings.GetConnStringHashKey(storageConnString);
        return await this._context.secrets.get(connStringHashKey + EventHubsConnStringHashSuffix);
    }

    async saveConnectionString(connSettings: StorageConnectionSettings): Promise<void> {

        let connStringMap = this.getConnStringHashes();
        if (!connStringMap) {
            connStringMap = {};
        }

        if (!connStringMap[connSettings.connStringHashKey]) {

            connStringMap[connSettings.connStringHashKey] = {};
        }

        // A scheduler cannot be asked for its Task Hubs, so the ones the user attaches to are remembered
        if (connSettings.isScheduler) {

            const entry = connStringMap[connSettings.connStringHashKey];
            const isKnown = entry.taskHubs?.some(h => h.toLowerCase() === connSettings.hubName.toLowerCase());

            if (!isKnown) {
                entry.taskHubs = [...(entry.taskHubs ?? []), connSettings.hubName];
            }
        }

        await this._context.secrets.store(connSettings.connStringHashKey, connSettings.storageConnString);

        if (connSettings.eventHubsConnString) {

            await this._context.secrets.store(connSettings.connStringHashKey + EventHubsConnStringHashSuffix, connSettings.eventHubsConnString);

        } else {

            await this._context.secrets.delete(connSettings.connStringHashKey + EventHubsConnStringHashSuffix);
        }

        await this.saveConnStringHashes(connStringMap);
    }

    async saveTaskHubs(storageConnString: string, schemaName: string | undefined, taskHubs: string[]): Promise<void> {

        const connStringMap = this.getConnStringHashes();
        if (!connStringMap) {
            return;
        }

        const connStringInfo = connStringMap[StorageConnectionSettings.GetConnStringHashKey(storageConnString)];
        if (!connStringInfo) {
            return;
        }

        if (!connStringInfo.taskHubs) {
            connStringInfo.taskHubs = [];
        }

        for (const hubName of taskHubs) {

            const schemaAndHubName = `${schemaName || 'dt'}/${hubName}`;

            if (!connStringInfo.taskHubs.includes(schemaAndHubName)) {

                connStringInfo.taskHubs.push(schemaAndHubName);
            }
        }

        await this.saveConnStringHashes(connStringMap);
    }

    private getConnStringHashes(): PersistedConnStringHashes | undefined {

        const connStringMap = this._context.globalState.get(ConnectionStringHashesKey);

        if (!connStringMap) {
            return undefined;
        }

        if (Array.isArray(connStringMap)) {
            // supporting legacy format
            return connStringMap.reduce((a, c) => { a[c] = {}; return a; }, {} as PersistedConnStringHashes);
        }

        return connStringMap as PersistedConnStringHashes;
    }

    private async saveConnStringHashes(hashes: PersistedConnStringHashes): Promise<void> {

        await this._context.globalState.update(ConnectionStringHashesKey, hashes);
    }
}
