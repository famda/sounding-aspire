using System.Diagnostics;
using System.Text.Json;
using Aspire.Hosting.Publishing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Sounding.Aspire.Hosting;

internal static class SoundingImage
{
    internal static void ValidateImageReference(string image)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(image);
        if (image.Any(static c => char.IsWhiteSpace(c) || char.IsControl(c)))
        {
            throw new ArgumentException("Container image references must not contain whitespace or control characters.", nameof(image));
        }
    }

    internal static string CreateDockerfile(
        string image,
        string agentImage,
        ContainerImageConfig config,
        string? entrypointOverride = null)
    {
        ValidateImageReference(image);
        ValidateImageReference(agentImage);
        if (config.Entrypoint.Contains(SoundingDefaults.LauncherPath))
        {
            throw new InvalidOperationException($"'{image}' already starts through the Sounding launcher.");
        }

        string[] entrypoint = entrypointOverride is null
            ? [SoundingDefaults.LauncherPath, .. config.Entrypoint]
            : [SoundingDefaults.LauncherPath, entrypointOverride];

        // Docker clears inherited CMD when ENTRYPOINT is changed; restore it unless --entrypoint replaced it.
        var command = entrypointOverride is null ? config.Command : [];
        return $"""
            FROM {image}
            COPY --from={agentImage} {SoundingDefaults.BundlePath} {SoundingDefaults.BundlePath}
            ENTRYPOINT {JsonSerializer.Serialize(entrypoint)}
            CMD {JsonSerializer.Serialize(command)}

            """;
    }

    internal static async Task<ContainerImageConfig> InspectAsync(
        IContainerRuntime runtime,
        string image,
        IServiceProvider services,
        CancellationToken cancellationToken)
    {
        if (!await runtime.CheckIfRunningAsync(cancellationToken))
        {
            throw new InvalidOperationException($"Container runtime '{runtime.Name}' is not running.");
        }

        var inspection = await runtime.InspectImageConfigAsync(image, cancellationToken);
        if (inspection.Status == ContainerImageInspectionStatus.Failed)
        {
            services.GetRequiredService<ILoggerFactory>().CreateLogger(typeof(SoundingImage).FullName!)
                .LogInformation("Image {Image} is not available for inspection; pulling it before wrapping.", image);
            await PullAsync(runtime.Name, image, cancellationToken);
            inspection = await runtime.InspectImageConfigAsync(image, cancellationToken);
        }

        if (!inspection.TryGetConfig(out var config))
        {
            throw new InvalidOperationException(
                $"Cannot inspect image '{image}' with '{runtime.Name}': {inspection.ErrorMessage ?? inspection.Status.ToString()}");
        }

        return config;
    }

    // IContainerRuntime has no pull operation, and a build's FROM doesn't leave the base image in the image store,
    // so the image's entrypoint can only be read after an explicit pull through the runtime's CLI.
    private static async Task PullAsync(string runtime, string image, CancellationToken cancellationToken)
    {
        if (!string.Equals(runtime, "docker", StringComparison.OrdinalIgnoreCase) &&
            !string.Equals(runtime, "podman", StringComparison.OrdinalIgnoreCase))
        {
            throw new NotSupportedException(
                $"'{image}' isn't available locally, and pulling it with runtime '{runtime}' isn't supported. Pull it first.");
        }

        using var process = new Process
        {
            StartInfo = new ProcessStartInfo(runtime.ToLowerInvariant())
            {
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                ArgumentList = { "pull", image }
            }
        };
        process.Start();
        var output = process.StandardOutput.ReadToEndAsync(cancellationToken);
        var error = process.StandardError.ReadToEndAsync(cancellationToken);
        try
        {
            await process.WaitForExitAsync(cancellationToken);
            await output;
            var errorText = await error;
            if (process.ExitCode != 0)
            {
                throw new InvalidOperationException($"Pulling image '{image}' failed with exit code {process.ExitCode}: {errorText}");
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
            }

            throw;
        }
    }
}
