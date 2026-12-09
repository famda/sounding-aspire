using System.Net;
using Aspire.Hosting.Testing;
using Microsoft.Extensions.DependencyInjection;

namespace Sounding.Aspire.Hosting.Tests;

// Starts real containers, so it needs Docker; filter it out with --filter "Category!=RequiresDocker".
[Trait("Category", "RequiresDocker")]
public class AppHostTests
{
    private const string CollectorConfig = """
        receivers:
          otlp:
            protocols:
              http: { endpoint: 0.0.0.0:4318 }
        exporters:
          otlphttp/sounding: { endpoint: "${env:SOUNDING_DASHBOARD}" }
        service:
          pipelines:
            logs: { receivers: [otlp], exporters: [otlphttp/sounding] }
            metrics: { receivers: [otlp], exporters: [otlphttp/sounding] }
        """;

    [Fact]
    public async Task DashboardStartsAndSeesTheWrappedContainer()
    {
        var builder = DistributedApplicationTestingBuilder.Create();
        var dashboard = AddDashboard(builder);
        builder.AddRedis("cache")
            .WithSounding(dashboard);

        await AssertTheDashboardSeesTheCacheAsync(builder);
    }

    [Fact]
    public async Task TheAgentCanSendThroughACollector()
    {
        var directory = Directory.CreateTempSubdirectory("sounding-collector-");
        try
        {
            var config = Path.Combine(directory.FullName, "config.yaml");
            await File.WriteAllTextAsync(config, CollectorConfig, TestContext.Current.CancellationToken);
            var builder = DistributedApplicationTestingBuilder.Create();
            var dashboard = AddDashboard(builder);
            var collector = builder.AddContainer("collector", "otel/opentelemetry-collector-contrib", "0.140.0")
                .WithBindMount(config, "/etc/otelcol-contrib/config.yaml", isReadOnly: true)
                .WithHttpEndpoint(targetPort: 4318, name: "otlp")
                .WithEnvironment("SOUNDING_DASHBOARD", dashboard.Resource.OtlpEndpoint);
            builder.AddRedis("cache")
                .WithSounding(collector.GetEndpoint("otlp"), dashboard);

            await AssertTheDashboardSeesTheCacheAsync(builder);
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task TheAgentCanSendToACollectorWithoutBeingGivenTheDashboard()
    {
        var directory = Directory.CreateTempSubdirectory("sounding-collector-");
        try
        {
            var config = Path.Combine(directory.FullName, "config.yaml");
            await File.WriteAllTextAsync(config, CollectorConfig, TestContext.Current.CancellationToken);
            var builder = DistributedApplicationTestingBuilder.Create();
            // The dashboard only stands in for the collector's backend here: the agent is never told about it.
            var dashboard = AddDashboard(builder);
            var collector = builder.AddContainer("collector", "otel/opentelemetry-collector-contrib", "0.140.0")
                .WithBindMount(config, "/etc/otelcol-contrib/config.yaml", isReadOnly: true)
                .WithHttpEndpoint(targetPort: 4318, name: "otlp")
                .WithEnvironment("SOUNDING_DASHBOARD", dashboard.Resource.OtlpEndpoint)
                .WaitFor(dashboard);
            builder.AddRedis("cache")
                .WithSounding(collector.GetEndpoint("otlp"));

            await AssertTheDashboardSeesTheCacheAsync(builder);
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    private static IResourceBuilder<SoundingDashboardResource> AddDashboard(IDistributedApplicationTestingBuilder builder)
    {
        var database = builder.AddPostgres("postgres")
            .WithImageTag("18-alpine")
            .AddDatabase("sounding-db");
        return builder.AddSoundingDashboard("sounding", database);
    }

    private static async Task AssertTheDashboardSeesTheCacheAsync(IDistributedApplicationTestingBuilder builder)
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        await using var app = await builder.BuildAsync(cancellationToken);
        await app.StartAsync(cancellationToken);

        var notifications = app.Services.GetRequiredService<ResourceNotificationService>();
        await Task.WhenAll(
                notifications.WaitForResourceHealthyAsync("sounding", cancellationToken),
                notifications.WaitForResourceHealthyAsync("cache", cancellationToken))
            .WaitAsync(TimeSpan.FromMinutes(5), cancellationToken);

        using var client = app.CreateHttpClient("sounding", "http");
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
