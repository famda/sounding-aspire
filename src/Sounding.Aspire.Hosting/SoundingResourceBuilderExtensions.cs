using Aspire.Hosting.ApplicationModel;
using Aspire.Hosting.Docker;
using ComposeService = Aspire.Hosting.Docker.Resources.ComposeNodes.Service;
using Aspire.Hosting.Docker.Resources.ServiceNodes;
using Aspire.Hosting.Kubernetes;
using Aspire.Hosting.Kubernetes.Resources;
using Aspire.Hosting.Publishing;
using Sounding.Aspire.Hosting;
using Microsoft.Extensions.DependencyInjection;

namespace Aspire.Hosting;

/// <summary>
/// Extension methods for adding Sounding to an <see cref="IDistributedApplicationBuilder"/>.
/// </summary>
public static class SoundingResourceBuilderExtensions
{
    /// <summary>
    /// Adds the Sounding dashboard, which shows what every container with the Sounding agent reports.
    /// </summary>
    /// <param name="builder">The <see cref="IDistributedApplicationBuilder"/>.</param>
    /// <param name="name">The name of the resource.</param>
    /// <param name="database">The PostgreSQL database (14 or later) the agents and the dashboard share.</param>
    /// <param name="port">The host port for the dashboard. A random port is used when omitted.</param>
    /// <returns>A reference to the <see cref="IResourceBuilder{T}"/>.</returns>
    /// <example>
    /// <code lang="csharp">
    /// var database = builder.AddPostgres("postgres").AddDatabase("sounding-db");
    /// var sounding = builder.AddSoundingDashboard("sounding", database);
    /// </code>
    /// </example>
    public static IResourceBuilder<SoundingDashboardResource> AddSoundingDashboard(
        this IDistributedApplicationBuilder builder,
        [ResourceName] string name,
        IResourceBuilder<IResourceWithConnectionString> database,
        int? port = null)
    {
        ArgumentNullException.ThrowIfNull(builder);
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentNullException.ThrowIfNull(database);

        return builder.AddResource(new SoundingDashboardResource(name))
            .WithImage(SoundingContainerImageTags.Image, SoundingContainerImageTags.DashboardTag)
            .WithImageRegistry(SoundingContainerImageTags.Registry)
            .WithHttpEndpoint(
                port: port,
                targetPort: SoundingDefaults.DashboardPort,
                name: SoundingDashboardResource.PrimaryEndpointName)
            .WithHttpHealthCheck(SoundingDefaults.DashboardReadinessPath)
            .WithEnvironment(SoundingDefaults.ConnectionStringVariable, database)
            .WaitFor(database);
    }

    /// <summary>
    /// Runs the Sounding agent inside a container resource, so the dashboard shows its CPU, memory, disk, network
    /// and GPU use. An image is rebuilt from the original with the agent bundle added and the Sounding launcher
    /// in front of its entrypoint; the original command, entrypoint override and arguments are kept. A resource
    /// built from a Dockerfile is only connected to the database: its Dockerfile adds the agent.
    /// </summary>
    /// <typeparam name="T">The container resource type.</typeparam>
    /// <param name="builder">The container resource builder.</param>
    /// <param name="database">The PostgreSQL database the dashboard reads; the agent writes to it.</param>
    /// <param name="agentImage">The image to copy the agent bundle from. Defaults to the agent image matching this integration.</param>
    /// <param name="hostAccess">Mounts the host's <c>/proc</c> read-only at <c>/host/proc</c>, so the agent can report the
    /// host's network. On by default; pass <see langword="false"/> to keep the container from reading the host.</param>
    /// <param name="processDetails">Grants <c>SYS_PTRACE</c>, which lets the agent read processes another user runs in the
    /// container. Grant it only where needed.</param>
    /// <returns>A reference to the <see cref="IResourceBuilder{T}"/>.</returns>
    /// <remarks>
    /// Apply it after <c>WithEntrypoint</c>. For a resource built from a Dockerfile, add
    /// <c>COPY --from=famda/sounding:agent-&lt;version&gt; /opt/sounding /opt/sounding</c> to the Dockerfile and
    /// start it through <c>/opt/sounding/run</c>; <paramref name="agentImage"/> isn't used. An image that isn't
    /// available locally is pulled with the Docker or Podman CLI before it's inspected.
    /// <para>
    /// Host access and process details apply when the AppHost runs, and in what the Docker Compose and Kubernetes
    /// publishers generate. On Kubernetes, the agent also gets the node and pod identity from the Downward API; the
    /// <c>/proc</c> host path needs a namespace whose Pod Security Standard allows host paths (privileged). Azure
    /// Container Apps gives containers no access to their host, so neither setting applies there.
    /// </para>
    /// </remarks>
    public static IResourceBuilder<T> WithSounding<T>(
        this IResourceBuilder<T> builder,
        IResourceBuilder<IResourceWithConnectionString> database,
        string? agentImage = null,
        bool hostAccess = true,
        bool processDetails = false)
        where T : ContainerResource
    {
        ArgumentNullException.ThrowIfNull(builder);
        ArgumentNullException.ThrowIfNull(database);
        agentImage ??= SoundingContainerImageTags.AgentImage;
        SoundingImage.ValidateImageReference(agentImage);

        if (builder.Resource.Annotations.OfType<SoundingAnnotation>().Any())
        {
            throw new InvalidOperationException($"'{builder.Resource.Name}' already has Sounding enabled.");
        }

        if (builder.Resource.Annotations.OfType<DockerfileBuildAnnotation>().Any())
        {
            return ConnectAgent(builder, database, hostAccess, processDetails);
        }

        var entrypointOverride = builder.Resource.Entrypoint;
        builder.Resource.Entrypoint = null;

        Func<DockerfileFactoryContext, Task<string>> factory = async context =>
        {
            if (builder.Resource.Entrypoint is not null)
            {
                throw new InvalidOperationException("Apply WithSounding after WithEntrypoint.");
            }

            if (!context.Resource.TryGetContainerImageName(useBuiltImage: false, out var image))
            {
                throw new InvalidOperationException($"'{context.Resource.Name}' has no source container image.");
            }

            var runtime = await context.Services.GetRequiredService<IContainerRuntimeResolver>()
                .ResolveAsync(context.CancellationToken);
            var config = await SoundingImage.InspectAsync(runtime, image, context.Services, context.CancellationToken);
            return SoundingImage.CreateDockerfile(image, agentImage, config, entrypointOverride);
        };

        ConnectAgent(builder.WithDockerfileFactory(".", factory), database, hostAccess, processDetails);

        builder.ApplicationBuilder.Eventing.Subscribe<BeforeStartEvent>((_, _) =>
        {
            var annotation = builder.Resource.Annotations.OfType<DockerfileBuildAnnotation>().LastOrDefault();
            if (annotation?.DockerfileFactory != factory)
            {
                throw new InvalidOperationException($"Don't replace the Dockerfile configuration of '{builder.Resource.Name}' after WithSounding.");
            }

            return Task.CompletedTask;
        });

        return builder;
    }

    private static IResourceBuilder<T> ConnectAgent<T>(
        IResourceBuilder<T> builder,
        IResourceBuilder<IResourceWithConnectionString> database,
        bool hostAccess,
        bool processDetails)
        where T : ContainerResource
    {
        builder.WithAnnotation(new SoundingAnnotation())
            .WithEnvironment(SoundingDefaults.ConnectionStringVariable, database)
            .WaitFor(database);

        // Locally, Aspire adds a random suffix to container names. Deployed, the agent's own default applies: the
        // Compose container name, or namespace/workload on Kubernetes.
        if (builder.ApplicationBuilder.ExecutionContext.IsRunMode)
        {
            builder.WithEnvironment(SoundingDefaults.DisplayNameVariable, builder.Resource.Name);
        }

        // Publishing fails when a resource customizes a publisher whose environment isn't in the model, and the
        // environment may be added after WithSounding.
        builder.ApplicationBuilder.Eventing.Subscribe<BeforeStartEvent>((@event, _) =>
        {
            AddPublisherCustomizations(builder, @event.Model, hostAccess, processDetails);
            return Task.CompletedTask;
        });

        // A bind mount would resolve "/proc" against the AppHost's file system on Windows; the runtime argument
        // always refers to the container host's /proc.
        if (hostAccess)
        {
            builder.WithContainerRuntimeArgs(SoundingDefaults.HostProcMount);
        }

        if (processDetails)
        {
            builder.WithContainerRuntimeArgs(SoundingDefaults.ProcessDetailsCapability);
        }

        return builder;
    }

    internal static void AddPublisherCustomizations<T>(
        IResourceBuilder<T> builder,
        DistributedApplicationModel model,
        bool hostAccess,
        bool processDetails)
        where T : ContainerResource
    {
        if (model.Resources.OfType<DockerComposeEnvironmentResource>().Any())
        {
            builder.PublishAsDockerComposeService((_, service) => ConfigureComposeService(service, hostAccess, processDetails));
        }

        if (model.Resources.OfType<KubernetesEnvironmentResource>().Any())
        {
            builder.PublishAsKubernetesService(resource => ConfigureKubernetesWorkload(resource, hostAccess, processDetails));
        }
    }

    internal static void ConfigureComposeService(ComposeService service, bool hostAccess, bool processDetails)
    {
        if (hostAccess)
        {
            service.Volumes.Add(new Volume
            {
                Name = SoundingDefaults.HostProcVolumeName,
                Type = "bind",
                Source = "/proc",
                Target = SoundingDefaults.HostProcPath,
                ReadOnly = true
            });
        }

        if (processDetails)
        {
            service.CapAdd.Add(SoundingDefaults.ProcessDetailsCapabilityName);
        }
    }

    internal static void ConfigureKubernetesWorkload(KubernetesResource resource, bool hostAccess, bool processDetails)
    {
        var pod = resource.Workload?.PodTemplate.Spec;
        if (pod is null)
        {
            return;
        }

        ContainerV1? container = null;
        foreach (var candidate in pod.Containers)
        {
            if (candidate.Name == resource.Name)
            {
                container = candidate;
                break;
            }
        }

        container ??= pod.Containers.Count == 1 ? pod.Containers[0] : null;
        if (container is null)
        {
            return;
        }

        // Without these, the agent guesses its identity from the pod's files and records an identity warning.
        container.Env.Add(FieldReference(SoundingDefaults.HostIdVariable, "spec.nodeName"));
        container.Env.Add(FieldReference(SoundingDefaults.PodNamespaceVariable, "metadata.namespace"));
        container.Env.Add(FieldReference(SoundingDefaults.PodNameVariable, "metadata.name"));
        container.Env.Add(FieldReference(SoundingDefaults.PodUidVariable, "metadata.uid"));
        container.Env.Add(new EnvVarV1 { Name = SoundingDefaults.PodContainerVariable, Value = container.Name });

        if (hostAccess)
        {
            pod.Volumes.Add(new VolumeV1
            {
                Name = SoundingDefaults.HostProcVolumeName,
                HostPath = new HostPathVolumeSourceV1 { Path = "/proc", Type = "Directory" }
            });
            container.VolumeMounts.Add(new VolumeMountV1
            {
                Name = SoundingDefaults.HostProcVolumeName,
                MountPath = SoundingDefaults.HostProcPath,
                ReadOnly = true
            });
        }

        if (processDetails)
        {
            container.SecurityContext ??= new SecurityContextV1();
            container.SecurityContext.Capabilities ??= new CapabilitiesV1();
            container.SecurityContext.Capabilities.Add.Add(SoundingDefaults.ProcessDetailsCapabilityName);
        }
    }

    private static EnvVarV1 FieldReference(string name, string fieldPath) =>
        new() { Name = name, ValueFrom = new EnvVarSourceV1 { FieldRef = new ObjectFieldSelectorV1 { FieldPath = fieldPath } } };

    private sealed class SoundingAnnotation : IResourceAnnotation;
}
