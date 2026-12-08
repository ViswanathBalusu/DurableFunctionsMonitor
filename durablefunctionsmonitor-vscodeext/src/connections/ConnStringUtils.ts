// Copyright (c) Microsoft Corporation.
// Copyright (c) Viswanath Balusu.
// Licensed under the MIT license.

import type { StorageAccount } from '@azure/arm-storage';

// Helpers for Storage, MSSQL and Durable Task Scheduler connection strings. Has no dependency on VsCode.
export class ConnStringUtils {

    // Extracts AccountName from Storage Connection String
    static GetAccountName(connString: string): string {
        const match = /AccountName=([^;]+)/i.exec(connString);
        return (!!match && match.length > 0) ? match[1] : '';
    }

    // Extracts AccountKey from Storage Connection String
    static GetAccountKey(connString: string): string {
        const match = /AccountKey=([^;]+)/i.exec(connString);
        return (!!match && match.length > 0) ? match[1] : '';
    }

    // Extracts DefaultEndpointsProtocol from Storage Connection String
    static GetDefaultEndpointsProtocol(connString: string): string {
        const match = /DefaultEndpointsProtocol=([^;]+)/i.exec(connString);
        return (!!match && match.length > 0) ? match[1] : 'https';
    }

    // Extracts TableEndpoint from Storage Connection String
    static GetTableEndpoint(connString: string): string {

        const accountName = ConnStringUtils.GetAccountName(connString);
        if (!accountName) {
            return '';
        }

        const endpointsProtocol = ConnStringUtils.GetDefaultEndpointsProtocol(connString);

        const suffixMatch = /EndpointSuffix=([^;]+)/i.exec(connString);
        if (!!suffixMatch && suffixMatch.length > 0) {

            return `${endpointsProtocol}://${accountName}.table.${suffixMatch[1]}/`;
        }

        const endpointMatch = /TableEndpoint=([^;]+)/i.exec(connString);
        return (!!endpointMatch && endpointMatch.length > 0) ? endpointMatch[1] : `${endpointsProtocol}://${accountName}.table.core.windows.net/`;
    }

    // Replaces 'UseDevelopmentStorage=true' with the full Storage Emulator connection string
    static ExpandEmulatorShortcutIfNeeded(connString: string, emulatorConnString: string): string {

        if (connString.includes('UseDevelopmentStorage=true')) {
            return emulatorConnString;
        }

        return connString;
    }

    // Extracts server name from MSSQL Connection String
    static GetSqlServerName(connString: string): string {
        const match = /(Data Source|Server)=([^;]+)/i.exec(connString);
        return (!!match && match.length > 1) ? match[2] : '';
    }

    // Extracts database name from MSSQL Connection String
    static GetSqlDatabaseName(connString: string): string {
        const match = /Initial Catalog=([^;]+)/i.exec(connString);
        return (!!match && match.length > 0) ? match[1] : '';
    }

    // The endpoint of a Durable Task Scheduler connection string ('Endpoint=https://...;Authentication=...'),
    // or an empty string for any other one. An Event Hubs endpoint is 'sb://', and a Storage one has another name.
    static GetSchedulerEndpoint(connString: string): string {

        const endpoint = /(?:^|;)\s*Endpoint\s*=\s*(https?:\/\/[^;]+)/i.exec(connString)?.[1];
        if (!endpoint || !/(?:^|;)\s*Authentication\s*=/i.test(connString)) {
            return '';
        }

        return endpoint.trim().replace(/\/+$/, '');
    }

    // Extracts the Task Hub from a Durable Task Scheduler Connection String, which does not have to name one
    static GetSchedulerTaskHub(connString: string): string {
        return /(?:^|;)\s*TaskHub\s*=\s*([^;]+)/i.exec(connString)?.[1].trim() ?? '';
    }

    // The same Durable Task Scheduler Connection String with another Task Hub, or with none
    static SetSchedulerTaskHub(connString: string, hubName: string): string {

        const parts = connString.split(';').filter(part => !!part.trim() && !/^\s*TaskHub\s*=/i.test(part));
        if (hubName) {
            parts.push(`TaskHub=${hubName}`);
        }

        return parts.join(';');
    }

    // Extracts human-readable storage name from a bunch of connection strings
    static GetStorageName(connString: string): string {

        const schedulerEndpoint = this.GetSchedulerEndpoint(connString);
        if (schedulerEndpoint) {
            return schedulerEndpoint.replace(/^https?:\/\//i, '');
        }

        const serverName = this.GetSqlServerName(connString);

        if (!serverName) {
            return this.GetAccountName(connString);
        }

        const dbName = this.GetSqlDatabaseName(connString);

        return serverName + (!dbName ? '' : '/' + dbName);
    }

    // Replaces AccountKey with stars
    static MaskStorageConnString(connString: string): string {
        return connString.replace(/AccountKey=[^;]+/gi, 'AccountKey=*****');
    }

    // Formats Storage Connection String for a given StorageAccount
    static getConnectionStringForStorageAccount(account: StorageAccount, storageKey?: string): string {

        const endpoints = account.primaryEndpoints ?
            `BlobEndpoint=${account.primaryEndpoints.blob};QueueEndpoint=${account.primaryEndpoints.queue};TableEndpoint=${account.primaryEndpoints.table};FileEndpoint=${account.primaryEndpoints.file};`
            :
            `BlobEndpoint=https://${account.name}.blob.core.windows.net/;QueueEndpoint=https://${account.name}.queue.core.windows.net/;TableEndpoint=https://${account.name}.table.core.windows.net/;FileEndpoint=https://${account.name}.file.core.windows.net/;`;

        if (!storageKey) {
            return `DefaultEndpointsProtocol=https;AccountName=${account.name};${endpoints}`;
        }

        return `DefaultEndpointsProtocol=https;AccountName=${account.name};AccountKey=${storageKey};${endpoints}`;
    }
}
