// Copyright (c) Microsoft Corporation.
// Copyright (c) Viswanath Balusu.
// Licensed under the MIT license.

using Microsoft.Extensions.Hosting;

namespace DurableFunctionsMonitor.DotNetIsolated
{
    internal class Program
    {
        private static void Main(string[] args)
        {
            var host = new HostBuilder()
                .ConfigureFunctionsWebApplication((hostBuilderContext, workerAppBuilder) => {

                    workerAppBuilder.UseDurableFunctionsMonitor((settings, extensionPoints) => 
                    {
                        // Need to initialize CustomUserAgent
                        settings.CustomUserAgentPrefix = "DurableFunctionsMonitorIsolated-Standalone";
                    });

                })
                .Build();

            host.Run();
        }
    }
}