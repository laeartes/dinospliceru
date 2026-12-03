using DinoSplicer.Api.Services;

using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;

namespace DinoSplicer.Api.Tests;

// Same Postgres/config setup as VideoApiFactory, but without the real VideoProcessingWorker,
// so its startup recovery scan can't pick up videos that tests seed directly
public sealed class WorkerlessVideoApiFactory : VideoApiFactory
{
    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        base.ConfigureWebHost(builder);

        builder.ConfigureTestServices(services =>
        {
            ServiceDescriptor? worker = services.SingleOrDefault(d => d.ImplementationType == typeof(VideoProcessingWorker));
            if (worker is not null)
            {
                services.Remove(worker);
            }
        });
    }
}
