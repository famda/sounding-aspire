namespace Sounding.Aspire.Hosting.Tests;

public class WithSoundingTests
{
    [Fact]
    public async Task WithSoundingWrapsTheImageAndConfiguresTheAgent()
    {
        var builder = DistributedApplication.CreateBuilder();
        var dashboard = Dashboard(builder);

        var cache = builder.AddRedis("cache").WithSounding(dashboard).Resource;

        Assert.Single(cache.Annotations.OfType<DockerfileBuildAnnotation>());
        var environment = await Environment.RawAsync(cache);
        AssertSendsTo(dashboard.Resource, environment);
        Assert.Equal("cache", environment["SOUNDING_DISPLAY_NAME"]);
        Assert.Contains(cache.Annotations.OfType<WaitAnnotation>(), wait => wait.Resource == dashboard.Resource);
    }

    [Fact]
    public async Task WithSoundingLeavesTheDisplayNameToTheAgentWhenPublishing()
    {
        var builder = DistributedApplication.CreateBuilder(["--operation", "publish"]);
        var dashboard = Dashboard(builder);

        var app = builder.AddDockerfile("app", ".").WithSounding(dashboard).Resource;

        var environment = await Environment.RawAsync(app);
        AssertSendsTo(dashboard.Resource, environment);
        Assert.False(environment.ContainsKey("SOUNDING_DISPLAY_NAME"));
    }

    [Fact]
    public async Task WithSoundingCanSendThroughACollectorWhileCapturesStayWithTheDashboard()
    {
        var builder = DistributedApplication.CreateBuilder();
        var dashboard = Dashboard(builder);
        var collector = builder.AddContainer("collector", "otel/opentelemetry-collector-contrib", "0.140.0")
            .WithHttpEndpoint(targetPort: 4318, name: "otlp");

        var app = builder.AddContainer("app", "busybox", "1.37")
            .WithSounding(collector.GetEndpoint("otlp"), dashboard).Resource;

        var environment = await Environment.RawAsync(app);
        Assert.Same(collector.Resource, Assert.IsType<EndpointReference>(environment["SOUNDING_OTLP_ENDPOINT"]).Resource);
        var captures = Assert.IsType<EndpointReference>(environment["SOUNDING_DASHBOARD_URL"]);
        Assert.Same(dashboard.Resource, captures.Resource);
        Assert.Equal("otlp", captures.EndpointName);
        Assert.Contains(app.Annotations.OfType<WaitAnnotation>(), wait => wait.Resource == collector.Resource);
        Assert.Contains(app.Annotations.OfType<WaitAnnotation>(), wait => wait.Resource == dashboard.Resource);
    }

    [Fact]
    public async Task WithSoundingCanSendToACollectorWithoutADashboard()
    {
        var builder = DistributedApplication.CreateBuilder();
        var collector = builder.AddContainer("collector", "otel/opentelemetry-collector-contrib", "0.140.0")
            .WithHttpEndpoint(targetPort: 4318, name: "otlp");

        var app = builder.AddContainer("app", "busybox", "1.37")
            .WithSounding(collector.GetEndpoint("otlp")).Resource;

        Assert.Single(app.Annotations.OfType<DockerfileBuildAnnotation>());
        Assert.Empty(builder.Resources.OfType<SoundingDashboardResource>());
        var environment = await Environment.RawAsync(app);
        var endpoint = Assert.IsType<EndpointReference>(environment["SOUNDING_OTLP_ENDPOINT"]);
        Assert.Same(collector.Resource, endpoint.Resource);
        Assert.Equal("otlp", endpoint.EndpointName);
        Assert.False(environment.ContainsKey("SOUNDING_DASHBOARD_URL"));
        Assert.Equal("app", environment["SOUNDING_DISPLAY_NAME"]);
        Assert.Contains(app.Annotations.OfType<WaitAnnotation>(), wait => wait.Resource == collector.Resource);
        Assert.Equal(["--mount=type=bind,source=/proc,target=/host/proc,readonly"], await RuntimeArgsAsync(app));
    }

    [Fact]
    public async Task WithSoundingCanSendToAnExternalEndpoint()
    {
        var builder = DistributedApplication.CreateBuilder();
        var url = builder.AddParameter("otlp-url", "https://otlp.example.com");

        var app = builder.AddDockerfile("app", ".")
            .WithSounding(ReferenceExpression.Create($"{url}"), processDetails: true).Resource;

        var environment = await Environment.RawAsync(app);
        Assert.IsType<ReferenceExpression>(environment["SOUNDING_OTLP_ENDPOINT"]);
        Assert.False(environment.ContainsKey("SOUNDING_DASHBOARD_URL"));
        Assert.DoesNotContain(app.Annotations.OfType<WaitAnnotation>(), wait => wait.Resource is not ParameterResource);
        Assert.Throws<InvalidOperationException>(() => builder.CreateResourceBuilder(app).WithSounding(ReferenceExpression.Create($"{url}")));
        Assert.Contains("--cap-add=SYS_PTRACE", await RuntimeArgsAsync(app));
    }

    [Fact]
    public void WithSoundingMovesTheEntrypointIntoTheLauncher()
    {
        var builder = DistributedApplication.CreateBuilder();

        var app = builder.AddContainer("app", "busybox", "1.37").WithEntrypoint("/bin/sh").WithSounding(Dashboard(builder));

        Assert.Null(app.Resource.Entrypoint);
    }

    [Fact]
    public void WithSoundingTwiceThrows()
    {
        var builder = DistributedApplication.CreateBuilder();
        var dashboard = Dashboard(builder);
        var app = builder.AddContainer("app", "busybox", "1.37").WithSounding(dashboard);

        var error = Assert.Throws<InvalidOperationException>(() => app.WithSounding(dashboard));
        Assert.Contains("already has Sounding enabled", error.Message);
    }

    [Fact]
    public async Task WithSoundingOnADockerfileResourceOnlyConnectsTheAgent()
    {
        var builder = DistributedApplication.CreateBuilder();
        var dashboard = Dashboard(builder);
        var app = builder.AddDockerfile("app", ".");
        var dockerfile = Assert.Single(app.Resource.Annotations.OfType<DockerfileBuildAnnotation>());

        app.WithSounding(dashboard);

        Assert.Same(dockerfile, Assert.Single(app.Resource.Annotations.OfType<DockerfileBuildAnnotation>()));
        var environment = await Environment.RawAsync(app.Resource);
        AssertSendsTo(dashboard.Resource, environment);
        Assert.Equal("app", environment["SOUNDING_DISPLAY_NAME"]);
        Assert.Contains(app.Resource.Annotations.OfType<WaitAnnotation>(), wait => wait.Resource == dashboard.Resource);
        Assert.Throws<InvalidOperationException>(() => app.WithSounding(dashboard));
    }

    [Fact]
    public void WithSoundingRejectsMissingArgumentsAndAnInvalidAgentImage()
    {
        var builder = DistributedApplication.CreateBuilder();
        var dashboard = Dashboard(builder);
        var app = builder.AddContainer("app", "busybox", "1.37");

        Assert.Throws<ArgumentNullException>(() => app.WithSounding((IResourceBuilder<SoundingDashboardResource>)null!));
        Assert.Throws<ArgumentNullException>(() => app.WithSounding((EndpointReference)null!));
        Assert.Throws<ArgumentNullException>(() => app.WithSounding((ReferenceExpression)null!));
        Assert.Throws<ArgumentException>(() => app.WithSounding(dashboard, "famda/sounding:agent 2.0.0"));
    }

    [Theory]
    [InlineData(true, false, new[] { "--mount=type=bind,source=/proc,target=/host/proc,readonly" })]
    [InlineData(true, true, new[] { "--mount=type=bind,source=/proc,target=/host/proc,readonly", "--cap-add=SYS_PTRACE" })]
    [InlineData(false, true, new[] { "--cap-add=SYS_PTRACE" })]
    [InlineData(false, false, new string[0])]
    public async Task WithSoundingSetsHostAccessForLocalRuns(bool hostAccess, bool processDetails, string[] expected)
    {
        var builder = DistributedApplication.CreateBuilder();
        var app = builder.AddContainer("app", "busybox", "1.37")
            .WithSounding(Dashboard(builder), hostAccess: hostAccess, processDetails: processDetails).Resource;

        Assert.Equal(expected, await RuntimeArgsAsync(app));
    }

    [Fact]
    public async Task WithSoundingMountsTheHostProcByDefault()
    {
        var builder = DistributedApplication.CreateBuilder();
        var app = builder.AddDockerfile("app", ".").WithSounding(Dashboard(builder)).Resource;

        Assert.Equal(["--mount=type=bind,source=/proc,target=/host/proc,readonly"], await RuntimeArgsAsync(app));
    }

    private static IResourceBuilder<SoundingDashboardResource> Dashboard(IDistributedApplicationBuilder builder) =>
        builder.AddSoundingDashboard("sounding", builder.AddPostgres("postgres").AddDatabase("sounding-db"));

    // The agent sends to the dashboard's OTLP endpoint and asks it for captures there; it never gets the database.
    private static void AssertSendsTo(SoundingDashboardResource dashboard, Dictionary<string, object> environment)
    {
        foreach (var variable in new[] { "SOUNDING_OTLP_ENDPOINT", "SOUNDING_DASHBOARD_URL" })
        {
            var endpoint = Assert.IsType<EndpointReference>(environment[variable]);
            Assert.Same(dashboard, endpoint.Resource);
            Assert.Equal("otlp", endpoint.EndpointName);
        }

        Assert.False(environment.ContainsKey("SOUNDING_CONNECTION_STRING"));
    }

    private static async Task<IEnumerable<string>> RuntimeArgsAsync(IResource resource)
    {
        var args = new List<object>();
        foreach (var annotation in resource.Annotations.OfType<ContainerRuntimeArgsCallbackAnnotation>())
        {
            await annotation.Callback(new ContainerRuntimeArgsCallbackContext(args, CancellationToken.None));
        }

        return args.Cast<string>();
    }
}
