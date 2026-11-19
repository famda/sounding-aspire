using System.Net;
using Aspire.Hosting.Testing;
using Microsoft.Extensions.DependencyInjection;

namespace Sounding.Aspire.Hosting.Tests;

// Starts real containers, so it needs Docker; filter it out with --filter "Category!=RequiresDocker".
[Trait("Category", "RequiresDocker")]
public class AppHostTests
{
    [Fact]
    public async Task DashboardStartsAndSeesTheWrappedContainer()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        var builder = DistributedApplicationTestingBuilder.Create();
        var database = builder.AddPostgres("postgres")
            .WithImageTag("18-alpine")
            .AddDatabase("sounding-db");
        builder.AddSoundingDashboard("sounding", database);
        builder.AddRedis("cache")
            .WithSounding(database);

        await using var app = await builder.BuildAsync(cancellationToken);
        await app.StartAsync(cancellationToken);

        var notifications = app.Services.GetRequiredService<ResourceNotificationService>();
        await Task.WhenAll(
                notifications.WaitForResourceHealthyAsync("sounding", cancellationToken),
                notifications.WaitForResourceHealthyAsync("cache", cancellationToken))
            .WaitAsync(TimeSpan.FromMinutes(5), cancellationToken);

        using var client = app.CreateHttpClient("sounding");
        var deadline = DateTime.UtcNow.AddMinutes(1);
        string containers;
        do
        {
            containers = await client.GetStringAsync("/api/v1/containers", cancellationToken);
            if (containers.Contains("\"name\":\"cache\"", StringComparison.Ordinal))
            {
                break;
            }

            await Task.Delay(TimeSpan.FromSeconds(2), cancellationToken);
        }
        while (DateTime.UtcNow < deadline);

        Assert.Contains("\"name\":\"cache\"", containers);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/readyz", cancellationToken)).StatusCode);
    }
}
