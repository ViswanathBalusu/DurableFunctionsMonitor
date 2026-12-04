// Copyright (c) Microsoft Corporation.
// Copyright (c) Viswanath Balusu.
// Licensed under the MIT license.

using Azure;
using Azure.Data.Tables;

namespace DurableFunctionsMonitor.DotNetIsolated
{
    // TableServiceClient wrapper interface. Seems to be the only way to unit-test.
    public interface ITableClient
    {
        // Gets the list of table names
        Task<IEnumerable<string>> ListTableNamesAsync();

        // Synchronously retrieves all entities matching an OData filter (null == no filter).
        // Intentionally lazy - the consuming code does not always iterate through all of it.
        IEnumerable<TableEntity> GetAll(string tableName, string filter);

        // Asynchronously retrieves all entities matching an OData filter (null == no filter)
        Task<IEnumerable<TableEntity>> GetAllAsync(string tableName, string filter);

        // Asynchronously retrieves all entities matching an OData filter (null == no filter)
        Task<IEnumerable<TableEntity>> GetAllAsync(string tableName, string filter, CancellationToken ct);

        // Asynchronously retrieves at most maxRows entities matching an OData filter (null == no filter),
        // returning only the listed properties plus PartitionKey and RowKey (null == all of them).
        // This is the bounded scan every aggregation endpoint is built on: it never reads more than
        // maxRows + 1 rows, and reports truncated == true when the table held more matching rows.
        Task<(IReadOnlyList<TableEntity> rows, bool truncated)> QueryAsync(string tableName, string filter, IEnumerable<string> select, int maxRows, CancellationToken ct);

        // Asynchronously retrieves one page of the entities matching an OData filter (null == no filter), with only
        // the listed properties plus PartitionKey and RowKey (null == all of them). One call is one request to the
        // Table service: at most maxPerPage rows (and never more than 1000) come back, together with the token the
        // next page is asked for with (null as a token == from the beginning).
        // A page may come back short, or even empty, and still not be the last one: the service answers after five
        // seconds of scanning, and at the boundaries of the ranges it keeps a table in. Only a page without a
        // continuation token is the last one.
        // This is what everything that must not read more than it needs is built on (the history of an instance a
        // page at a time, a whole-table scan cut into PartitionKey ranges).
        Task<TablePage> QueryPageAsync(string tableName, string filter, IEnumerable<string> select, int maxPerPage, string continuationToken, CancellationToken ct);

        // Retrieves a single entity, or null if it does not exist
        Task<TableEntity> GetEntityAsync(string tableName, string partitionKey, string rowKey);

        // Retrieves a single entity with only the listed properties (plus PartitionKey and RowKey), or null if it
        // does not exist. An XXXInstances row carries the instance's input, output and custom status, tens of
        // kilobytes each when they are large, and most of what reads that row is after its ExecutionId.
        Task<TableEntity> GetEntityAsync(string tableName, string partitionKey, string rowKey, IEnumerable<string> select);

        // Replaces an entity. Fails if the entity was modified after it was read.
        Task ReplaceEntityAsync(string tableName, TableEntity entity);

        // Inserts an entity, or replaces it regardless of when it was last modified
        Task UpsertEntityAsync(string tableName, TableEntity entity);

        // Deletes entities, all of which must share one partition key, in transaction batches
        Task DeleteEntitiesAsync(string tableName, IEnumerable<TableEntity> entities);
    }

    /// <summary>
    /// One page of a table query: what a single request to the Table service returned.
    /// </summary>
    public sealed class TablePage
    {
        public TablePage(IReadOnlyList<TableEntity> rows, string continuationToken)
        {
            this.Rows = rows ?? Array.Empty<TableEntity>();
            this.ContinuationToken = string.IsNullOrEmpty(continuationToken) ? null : continuationToken;
        }

        /// <summary>The rows of this page, in the order of their keys. May be empty even when more pages follow.</summary>
        public IReadOnlyList<TableEntity> Rows { get; }

        /// <summary>What to ask for the next page with. Null when this was the last page.</summary>
        public string ContinuationToken { get; }
    }

    // TableServiceClient wrapper. Seems to be the only way to unit-test.
    class TableClient : ITableClient
    {
        // Cannot use DI functionality (our startup method will not be called when installed as a NuGet package),
        // so just leaving this as an internal static variable.
        internal static ITableClient MockedTableClient = null;

        /// <summary>
        /// Custom value for 'User-Agent' header for requests to Azure Storage.
        /// Will only be applied to DfMon's 'native' requests (e.g. retrieving instance history or getting parentInstanceId),
        /// not to all requests DfMon makes. Still might be useful to track activity via Storage logs.
        /// </summary>
        public static string CustomUserAgent { get; set; }

        public static ITableClient GetTableClient(string connStringName)
        {
            if (MockedTableClient != null)
            {
                return MockedTableClient;
            }

            var options = new TableClientOptions();
            Globals.ApplyCustomUserAgent(options);

            string connectionString = Environment.GetEnvironmentVariable(connStringName);
            if (string.IsNullOrEmpty(connectionString))
            {
                // Trying with Managed Identity/local Azure login

                string tableServiceUri = Environment.GetEnvironmentVariable(connStringName + Globals.IdentityBasedConnectionSettingTableServiceUriSuffix);
                if (string.IsNullOrEmpty(tableServiceUri))
                {
                    string accountName = Environment.GetEnvironmentVariable(connStringName + Globals.IdentityBasedConnectionSettingAccountNameSuffix);
                    tableServiceUri = $"https://{accountName}.table.core.windows.net";
                }

                return new TableClient(new TableServiceClient(new Uri(tableServiceUri), IdentityBasedTokenSource.GetCredential(), options));
            }
            else
            {
                // Using classic connection string
                return new TableClient(new TableServiceClient(connectionString, options));
            }
        }

        private TableClient(TableServiceClient client)
        {
            this._client = client;
        }

        /// <inheritdoc/>
        public async Task<IEnumerable<string>> ListTableNamesAsync()
        {
            var result = new List<string>();

            // AsyncPageable transparently follows continuation tokens
            await foreach (var table in this._client.QueryAsync())
            {
                result.Add(table.Name);
            }

            return result;
        }

        /// <inheritdoc/>
        public IEnumerable<TableEntity> GetAll(string tableName, string filter)
        {
            // Pageable only fetches the next page once the current one is exhausted,
            // so abandoning this enumeration early also stops querying.
            return this._client.GetTableClient(tableName).Query<TableEntity>(filter);
        }

        /// <inheritdoc/>
        public Task<IEnumerable<TableEntity>> GetAllAsync(string tableName, string filter)
            => this.GetAllAsync(tableName, filter, CancellationToken.None);

        /// <inheritdoc/>
        public async Task<IEnumerable<TableEntity>> GetAllAsync(string tableName, string filter, CancellationToken ct)
        {
            var result = new List<TableEntity>();

            await foreach (var entity in this._client.GetTableClient(tableName).QueryAsync<TableEntity>(filter, cancellationToken: ct))
            {
                result.Add(entity);
            }

            return result;
        }

        /// <inheritdoc/>
        public async Task<(IReadOnlyList<TableEntity> rows, bool truncated)> QueryAsync(string tableName, string filter, IEnumerable<string> select, int maxRows, CancellationToken ct)
        {
            if (maxRows < 1)
            {
                throw new ArgumentOutOfRangeException(nameof(maxRows), maxRows, "maxRows should be a positive number");
            }

            // Reading one row more than asked for is what tells 'exactly maxRows rows matched' from
            // 'the scan was cut short'. Nothing beyond that extra row is ever fetched.
            int limit = maxRows + 1;

            // Table Storage caps a page at 1000 entities anyway; asking for less than that when the
            // cap is small keeps a tiny query from dragging a full page over the wire.
            int maxPerPage = Math.Min(MaxPageSize, limit);

            var selectedProperties = WithKeyProperties(select);

            var result = new List<TableEntity>(Math.Min(limit, MaxPageSize));
            bool truncated = false;

            // Pageable only fetches the next page once the current one is exhausted, so breaking out
            // early also stops querying.
            await foreach (var entity in this._client.GetTableClient(tableName)
                .QueryAsync<TableEntity>(filter, maxPerPage, selectedProperties, ct))
            {
                if (result.Count == maxRows)
                {
                    truncated = true;
                    break;
                }

                result.Add(entity);
            }

            return (result, truncated);
        }

        /// <inheritdoc/>
        public async Task<TablePage> QueryPageAsync(string tableName, string filter, IEnumerable<string> select, int maxPerPage, string continuationToken, CancellationToken ct)
        {
            if (maxPerPage < 1)
            {
                throw new ArgumentOutOfRangeException(nameof(maxPerPage), maxPerPage, "maxPerPage should be a positive number");
            }

            int pageSize = Math.Min(MaxPageSize, maxPerPage);

            var pages = this._client.GetTableClient(tableName)
                .QueryAsync<TableEntity>(filter, pageSize, WithKeyProperties(select), ct)
                .AsPages(string.IsNullOrEmpty(continuationToken) ? null : continuationToken, pageSize);

            // The first page of the enumeration is one request. Leaving the loop there is what keeps
            // the pageable from asking for the next one.
            await foreach (var page in pages)
            {
                return new TablePage(page.Values, page.ContinuationToken);
            }

            return new TablePage(Array.Empty<TableEntity>(), null);
        }

        /// <inheritdoc/>
        public Task<TableEntity> GetEntityAsync(string tableName, string partitionKey, string rowKey)
            => this.GetEntityAsync(tableName, partitionKey, rowKey, null);

        /// <inheritdoc/>
        public async Task<TableEntity> GetEntityAsync(string tableName, string partitionKey, string rowKey, IEnumerable<string> select)
        {
            // GetEntityIfExistsAsync (rather than GetEntityAsync) so that a missing entity comes
            // back as null instead of throwing, which is what the legacy TableOperation.Retrieve did.
            var response = await this._client.GetTableClient(tableName).GetEntityIfExistsAsync<TableEntity>(partitionKey, rowKey, WithKeyProperties(select));

            return response.HasValue ? response.Value : null;
        }

        /// <inheritdoc/>
        public Task ReplaceEntityAsync(string tableName, TableEntity entity)
        {
            // Passing the entity's own ETag keeps the optimistic concurrency check that
            // the legacy TableOperation.Replace performed.
            return this._client.GetTableClient(tableName).UpdateEntityAsync(entity, entity.ETag, TableUpdateMode.Replace);
        }

        /// <inheritdoc/>
        public Task UpsertEntityAsync(string tableName, TableEntity entity)
        {
            return this._client.GetTableClient(tableName).UpsertEntityAsync(entity, TableUpdateMode.Replace);
        }

        /// <inheritdoc/>
        public async Task DeleteEntitiesAsync(string tableName, IEnumerable<TableEntity> entities)
        {
            var table = this._client.GetTableClient(tableName);

            foreach (var batch in SplitIntoBatches(entities.ToList(), MaxTransactionSize))
            {
                var actions = batch
                    .Select(e => new TableTransactionAction(TableTransactionActionType.Delete, e, ETag.All))
                    .ToList();

                await table.SubmitTransactionAsync(actions);
            }
        }

        // A table transaction takes at most 100 operations, all within one partition. The remainder goes first, so that
        // the last batch is always a full one: a caller that orders the entities so the ones that matter most come last
        // gets those deleted together, in a single all-or-nothing transaction.
        internal static IEnumerable<List<TableEntity>> SplitIntoBatches(List<TableEntity> entities, int batchSize)
        {
            int position = 0;

            int remainder = entities.Count % batchSize;
            if (remainder > 0)
            {
                yield return entities.GetRange(0, remainder);
                position = remainder;
            }

            while (position < entities.Count)
            {
                yield return entities.GetRange(position, batchSize);
                position += batchSize;
            }
        }

        // A projected query returns nothing but the listed properties - the keys included. Everything
        // here identifies its rows by their keys (the PartitionKey is the instance id), so add them.
        private static List<string> WithKeyProperties(IEnumerable<string> select)
        {
            return select == null ? null : new List<string>(select).Union(KeyProperties).ToList();
        }

        private const int MaxTransactionSize = 100;

        // Table Storage never returns more than this many entities in one page
        internal const int MaxPageSize = 1000;

        private static readonly string[] KeyProperties = new[] { "PartitionKey", "RowKey" };

        private readonly TableServiceClient _client;
    }
}
