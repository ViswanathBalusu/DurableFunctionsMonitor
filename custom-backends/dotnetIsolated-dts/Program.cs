// Copyright (c) Viswanath Balusu.
// Licensed under the MIT license.

using Microsoft.Extensions.Hosting;
using DurableFunctionsMonitor.DotNetIsolated.Dts;

namespace Dfm.DotNetIsolatedDts
{
    internal class Program
    {
        private static void Main(string[] args)
        {
            var host = new HostBuilder()
                .ConfigureFunctionsWebApplication((hostBuilderContext, workerAppBuilder) =>
                {
                    workerAppBuilder.UseDurableFunctionsMonitorWithDurableTaskScheduler();
                })
                .Build();

            host.Run();
        }
    }
}
