using Sounding.Aspire.Hosting;

namespace Sounding.Aspire.Hosting.Tests;

public class AddSoundingDashboardTests
{
    [Fact]
    public void AddSoundingDashboardUsesPinnedImage()
    {
        var builder = DistributedApplication.CreateBuilder();
        var database = builder.AddPostgres("postgres").AddDatabase("sounding-db");

        var dashboard = builder.AddSoundingDashboard("sounding", database).Resource;

        var image = Assert.Single(dashboard.Annotations.OfType<ContainerImageAnnotation>());
        Assert.Equal(SoundingContainerImageTags.Registry, image.Registry);
        Assert.Equal(SoundingContainerImageTags.Image, image.Image);
        Assert.Equal(SoundingContainerImageTags.DashboardTag, image.Tag);
        Assert.DoesNotContain("latest", image.Tag);
    }

    [Fact]
    public void AddSoundingDashboardExposesHttpEndpointWithHealthCheck()
    {
        var builder = DistributedApplication.CreateBuilder();
        var database = builder.AddPostgres("postgres").AddDatabase("sounding-db");

        var dashboard = builder.AddSoundingDashboard("sounding", database, port: 18080).Resource;

        var endpoint = Assert.Single(dashboard.Annotations.OfType<EndpointAnnotation>());
        Assert.Equal("http", endpoint.Name);
        Assert.Equal(8080, endpoint.TargetPort);
        Assert.Equal(18080, endpoint.Port);
        Assert.Single(dashboard.Annotations.OfType<HealthCheckAnnotation>());
        Assert.Equal("http", dashboard.PrimaryEndpoint.EndpointName);
    }

    [Fact]
    public async Task AddSoundingDashboardPassesDatabaseAndWaitsForIt()
    {
        var builder = DistributedApplication.CreateBuilder();
        var database = builder.AddPostgres("postgres").AddDatabase("sounding-db");

        var dashboard = builder.AddSoundingDashboard("sounding", database).Resource;

        var environment = await Environment.RawAsync(dashboard);
        var connection = Assert.IsType<ConnectionStringReference>(environment["SOUNDING_CONNECTION_STRING"]);
        Assert.Same(database.Resource, connection.Resource);
        Assert.Contains(dashboard.Annotations.OfType<WaitAnnotation>(), wait => wait.Resource == database.Resource);
    }

    [Fact]
    public void ConnectionStringIsTheDashboardEndpoint()
    {
        var builder = DistributedApplication.CreateBuilder();
        var database = builder.AddPostgres("postgres").AddDatabase("sounding-db");

        var dashboard = builder.AddSoundingDashboard("sounding", database).Resource;

        Assert.Equal("Endpoint={sounding.bindings.http.url}", dashboard.ConnectionStringExpression.ValueExpression);
    }

    [Fact]
    public void McpUrlIsTheDashboardEndpointWithMcpPath()
    {
        var builder = DistributedApplication.CreateBuilder();
        var database = builder.AddPostgres("postgres").AddDatabase("sounding-db");

        var dashboard = builder.AddSoundingDashboard("sounding", database).Resource;

        Assert.Equal("{sounding.bindings.http.url}/mcp", dashboard.McpUrlExpression.ValueExpression);
    }

    [Fact]
    public void AddSoundingDashboardAcceptsAnyConnectionStringResource()
    {
        var builder = DistributedApplication.CreateBuilder();
        var external = builder.AddConnectionString("external-postgres");

        var dashboard = builder.AddSoundingDashboard("sounding", external);

        Assert.NotNull(dashboard.Resource);
    }

    [Fact]
    public void AddSoundingDashboardRejectsMissingArguments()
    {
        var builder = DistributedApplication.CreateBuilder();
        var database = builder.AddPostgres("postgres").AddDatabase("sounding-db");

        Assert.Throws<ArgumentNullException>(() => ((IDistributedApplicationBuilder)null!).AddSoundingDashboard("sounding", database));
        var blank = " ";
        Assert.Throws<ArgumentException>(() => builder.AddSoundingDashboard(blank, database));
        Assert.Throws<ArgumentNullException>(() => builder.AddSoundingDashboard("sounding", null!));
    }
}
