// Copyright (c) Viswanath Balusu.
// Licensed under the MIT license.

using System;
using System.IO;
using System.Text;
using System.Threading.Tasks;
using Azure;
using Azure.Storage.Blobs;
using Azure.Storage.Blobs.Specialized;
using DurableFunctionsMonitor.DotNetIsolated;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace durablefunctionsmonitor.dotnetisolated.core.integrationtests
{
    /// <summary>
    /// Loads liquid tab templates and Function Maps out of Storage the way DfMon does at runtime.
    ///
    /// NOTE: CustomTemplates memoises each of these in a static Task, so everything it can load has
    /// to be in place before the very first call. That is why this is one test rather than several,
    /// and why it uses the real container name - CustomTemplates has no seam to point it elsewhere.
    /// </summary>
    [TestClass]
    public class CustomTemplatesTests
    {
        [TestMethod]
        public async Task LoadsTabTemplatesAndFunctionMapsFromStorage()
        {
            // Arrange

            StorageEmulator.SkipIfUnavailable();

            Environment.SetEnvironmentVariable(EnvVariableNames.AzureWebJobsStorage, StorageEmulator.ConnectionString);

            var container = new BlobServiceClient(StorageEmulator.ConnectionString)
                .GetBlobContainerClient(Globals.TemplateContainerName);

            await container.CreateIfNotExistsAsync();

            // dotnet test runs this assembly once per target framework, side by side, against the same emulator,
            // and the container name is fixed: one run's clean slate would delete the other's blobs before
            // they were read. The lease on the container makes the runs take turns.
            var lease = await AcquireContainerLeaseAsync(container);

            LiquidTemplatesMap templates;
            FunctionMapsMap functionMaps;
            try
            {
                // Start from a clean slate - this is the one shared container name DfMon looks in
                await foreach (var stale in container.GetBlobsAsync())
                {
                    await container.GetBlobClient(stale.Name).DeleteIfExistsAsync();
                }

                // "[Tab Name].[EntityTypeName].liquid" and the entity-type-less "[Tab Name].liquid"
                await UploadAsync(container, $"{Globals.TabTemplateFolderName}/MyTab.MyEntity.liquid", "entity scoped");
                await UploadAsync(container, $"{Globals.TabTemplateFolderName}/Everything.liquid", "unscoped");
                // Not a liquid template - has to be ignored
                await UploadAsync(container, $"{Globals.TabTemplateFolderName}/notes.txt", "ignore me");

                // "dfm-func-map.[TaskHubName].json" and the hub-less "dfm-func-map.json"
                await UploadAsync(container, $"{Globals.FunctionMapFolderName}/{Globals.FunctionMapFilePrefix}.MyHub.json", "{\"hub\":1}");
                await UploadAsync(container, $"{Globals.FunctionMapFolderName}/{Globals.FunctionMapFilePrefix}.json", "{\"all\":1}");

                // Act

                var settings = new DfmSettings();
                templates = await CustomTemplates.GetTabTemplatesAsync(settings);
                functionMaps = await CustomTemplates.GetFunctionMapsAsync(settings);
            }
            finally
            {
                await lease.ReleaseAsync();
            }

            // Assert

            Assert.AreEqual("entity scoped", templates.GetTemplate("MyEntity", "MyTab"));
            Assert.AreEqual("unscoped", templates.GetTemplate(string.Empty, "Everything"));

            // An unscoped template is offered for every entity type, the scoped one only for its own
            CollectionAssert.AreEquivalent(new[] { "Everything", "MyTab" }, templates.GetTemplateNames("MyEntity"));
            CollectionAssert.AreEquivalent(new[] { "Everything" }, templates.GetTemplateNames("SomeOtherEntity"));

            Assert.AreEqual("{\"hub\":1}", functionMaps.GetFunctionMap("MyHub"));

            // No Function Map of its own, so it falls back to the one that covers all Task Hubs
            Assert.AreEqual("{\"all\":1}", functionMaps.GetFunctionMap("SomeOtherHub"));
        }

        // A container lease leaves its blobs writable: it is only a lock, and it holds for the runs that ask for it.
        // It expires by itself after a minute, should a run die holding it.
        private static async Task<BlobLeaseClient> AcquireContainerLeaseAsync(BlobContainerClient container)
        {
            var lease = container.GetBlobLeaseClient();
            var deadline = DateTime.UtcNow.AddMinutes(2);

            while (true)
            {
                try
                {
                    await lease.AcquireAsync(TimeSpan.FromSeconds(60));
                    return lease;
                }
                catch (RequestFailedException ex) when (ex.Status == 409 && DateTime.UtcNow < deadline)
                {
                    // The other run has it
                    await Task.Delay(TimeSpan.FromMilliseconds(500));
                }
            }
        }

        private static Task UploadAsync(BlobContainerClient container, string blobName, string content)
        {
            return container.GetBlobClient(blobName)
                .UploadAsync(new MemoryStream(Encoding.UTF8.GetBytes(content)), overwrite: true);
        }
    }
}
