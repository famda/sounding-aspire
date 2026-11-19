namespace Sounding.Aspire.Hosting.Tests;

public class WithSoundingTests
{
    [Fact]
    public async Task WithSoundingWrapsTheImageAndConfiguresTheAgent()
    {
        var builder = DistributedApplication.CreateBuilder();
        var database = builder.AddPostgres("postgres").AddDatabase("sounding-db");

        var cache = builder.AddRedis("cache").WithSounding(database).Resource;

        Assert.Single(cache.Annotations.OfType<DockerfileBuildAnnotation>());
        var environment = await Environment.RawAsync(cache);
        var connection = Assert.IsType<ConnectionStringReference>(environment["SOUNDING_CONNECTION_STRING"]);
        Assert.Same(database.Resource, connection.Resource);
        Assert.Equal("cache", environment["SOUNDING_DISPLAY_NAME"]);
        Assert.Contains(cache.Annotations.OfType<WaitAnnotation>(), wait => wait.Resource == database.Resource);
    }

    [Fact]
    public async Task WithSoundingLeavesTheDisplayNameToTheAgentWhenPublishing()
    {
        var builder = DistributedApplication.CreateBuilder(["--operation", "publish"]);
        var database = builder.AddPostgres("postgres").AddDatabase("sounding-db");

        var app = builder.AddDockerfile("app", ".").WithSounding(database).Resource;

        var environment = await Environment.RawAsync(app);
        Assert.True(environment.ContainsKey("SOUNDING_CONNECTION_STRING"));
        Assert.False(environment.ContainsKey("SOUNDING_DISPLAY_NAME"));
    }

    [Fact]
    public void WithSoundingMovesTheEntrypointIntoTheLauncher()
    {
        var builder = DistributedApplication.CreateBuilder();
        var database = builder.AddPostgres("postgres").AddDatabase("sounding-db");

        var app = builder.AddContainer("app", "busybox", "1.37").WithEntrypoint("/bin/sh").WithSounding(database);

        Assert.Null(app.Resource.Entrypoint);
    }

    [Fact]
    public void WithSoundingTwiceThrows()
    {
        var builder = DistributedApplication.CreateBuilder();
        var database = builder.AddPostgres("postgres").AddDatabase("sounding-db");
        var app = builder.AddContainer("app", "busybox", "1.37").WithSounding(database);

        var error = Assert.Throws<InvalidOperationException>(() => app.WithSounding(database));
        Assert.Contains("already has Sounding enabled", error.Message);
    }

    [Fact]
    public async Task WithSoundingOnADockerfileResourceOnlyConnectsTheAgent()
    {
        var builder = DistributedApplication.CreateBuilder();
        var database = builder.AddPostgres("postgres").AddDatabase("sounding-db");
        var app = builder.AddDockerfile("app", ".");
        var dockerfile = Assert.Single(app.Resource.Annotations.OfType<DockerfileBuildAnnotation>());

        app.WithSounding(database);

        Assert.Same(dockerfile, Assert.Single(app.Resource.Annotations.OfType<DockerfileBuildAnnotation>()));
        var environment = await Environment.RawAsync(app.Resource);
        var connection = Assert.IsType<ConnectionStringReference>(environment["SOUNDING_CONNECTION_STRING"]);
        Assert.Same(database.Resource, connection.Resource);
        Assert.Equal("app", environment["SOUNDING_DISPLAY_NAME"]);
        Assert.Contains(app.Resource.Annotations.OfType<WaitAnnotation>(), wait => wait.Resource == database.Resource);
        Assert.Throws<InvalidOperationException>(() => app.WithSounding(database));
    }

    [Fact]
    public void WithSoundingRejectsAnInvalidAgentImage()
    {
        var builder = DistributedApplication.CreateBuilder();
        var database = builder.AddPostgres("postgres").AddDatabase("sounding-db");
        var app = builder.AddContainer("app", "busybox", "1.37");

        Assert.Throws<ArgumentException>(() => app.WithSounding(database, "famda/sounding:agent 1.0.0"));
    }

    [Theory]
    [InlineData(true, false, new[] { "--mount=type=bind,source=/proc,target=/host/proc,readonly" })]
    [InlineData(true, true, new[] { "--mount=type=bind,source=/proc,target=/host/proc,readonly", "--cap-add=SYS_PTRACE" })]
    [InlineData(false, true, new[] { "--cap-add=SYS_PTRACE" })]
    [InlineData(false, false, new string[0])]
    public async Task WithSoundingSetsHostAccessForLocalRuns(bool hostAccess, bool processDetails, string[] expected)
    {
        var builder = DistributedApplication.CreateBuilder();
        var database = builder.AddPostgres("postgres").AddDatabase("sounding-db");
        var app = builder.AddContainer("app", "busybox", "1.37")
            .WithSounding(database, hostAccess: hostAccess, processDetails: processDetails).Resource;

        var args = new List<object>();
        foreach (var annotation in app.Annotations.OfType<ContainerRuntimeArgsCallbackAnnotation>())
        {
            await annotation.Callback(new ContainerRuntimeArgsCallbackContext(args, CancellationToken.None));
        }

        Assert.Equal(expected, args.Cast<string>());
    }

    [Fact]
    public async Task WithSoundingMountsTheHostProcByDefault()
    {
        var builder = DistributedApplication.CreateBuilder();
        var database = builder.AddPostgres("postgres").AddDatabase("sounding-db");
        var app = builder.AddDockerfile("app", ".").WithSounding(database).Resource;

        var args = new List<object>();
        foreach (var annotation in app.Annotations.OfType<ContainerRuntimeArgsCallbackAnnotation>())
        {
            await annotation.Callback(new ContainerRuntimeArgsCallbackContext(args, CancellationToken.None));
        }

        Assert.Equal(["--mount=type=bind,source=/proc,target=/host/proc,readonly"], args.Cast<string>());
    }
}
