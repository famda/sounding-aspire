using Aspire.Hosting.Publishing;

namespace Sounding.Aspire.Hosting.Tests;

public class SoundingImageTests
{
    private const string Agent = "docker.io/famda/sounding:agent-2.0.0";

    [Fact]
    public void CreateDockerfileKeepsTheEntrypointAndCommand()
    {
        var config = new ContainerImageConfig(["docker-entrypoint.sh"], ["redis-server"], "/data");

        var dockerfile = SoundingImage.CreateDockerfile("redis:8.10.3", Agent, config);

        Assert.Equal(
            """
            FROM redis:8.10.3
            COPY --from=docker.io/famda/sounding:agent-2.0.0 /opt/sounding /opt/sounding
            ENTRYPOINT ["/opt/sounding/run","docker-entrypoint.sh"]
            CMD ["redis-server"]

            """.ReplaceLineEndings("\n"),
            dockerfile.ReplaceLineEndings("\n"));
    }

    [Fact]
    public void CreateDockerfileWithAnEntrypointOverrideDropsTheCommand()
    {
        var config = new ContainerImageConfig(["docker-entrypoint.sh"], ["redis-server"], "/data");

        var dockerfile = SoundingImage.CreateDockerfile("redis:8.10.3", Agent, config, "/bin/sh");

        Assert.Contains("""ENTRYPOINT ["/opt/sounding/run","/bin/sh"]""", dockerfile);
        Assert.Contains("CMD []", dockerfile);
    }

    [Fact]
    public void CreateDockerfileRejectsAnImageAlreadyWrapped()
    {
        var config = new ContainerImageConfig(["/opt/sounding/run", "app"], [], "/");

        Assert.Throws<InvalidOperationException>(() => SoundingImage.CreateDockerfile("app:1", Agent, config));
    }

    [Theory]
    [InlineData("")]
    [InlineData("redis 8")]
    [InlineData("redis:8\nRUN rm -rf /")]
    public void CreateDockerfileRejectsUnsafeImageReferences(string image)
    {
        var config = new ContainerImageConfig([], [], "/");

        Assert.ThrowsAny<ArgumentException>(() => SoundingImage.CreateDockerfile(image, Agent, config));
    }
}
