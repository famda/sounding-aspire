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
    /// Adds the Sounding dashboard, which shows what every container with the Sounding agent reports. Agents send
    /// to its <c>otlp</c> endpoint (OTLP/HTTP, port 4318); its pages, REST API and MCP server are on its <c>http</c>
    /// endpoint.
    /// </summary>
    /// <param name="builder">The <see cref="IDistributedApplicationBuilder"/>.</param>
    /// <param name="name">The name of the resource.</param>
    /// <param name="database">The PostgreSQL database (14 or later) where the dashboard keeps what the agents send.</param>
    /// <param name="port">The host port for the dashboard's pages. A random port is used when omitted.</param>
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
            .WithHttpEndpoint(
                targetPort: SoundingDefaults.OtlpPort,
                name: SoundingDashboardResource.OtlpEndpointName)
            .WithUrlForEndpoint(SoundingDashboardResource.OtlpEndpointName, url => url.DisplayLocation = UrlDisplayLocation.DetailsOnly)
            .WithHttpHealthCheck(SoundingDefaults.DashboardReadinessPath, endpointName: SoundingDashboardResource.PrimaryEndpointName)
            .WithEnvironment(SoundingDefaults.ConnectionStringVariable, database)
            .WaitFor(database);
    }

    /// <summary>
    /// Runs the Sounding agent inside a container resource, so the dashboard shows its CPU, memory, disk, network
    /// and GPU use. An image is rebuilt from the original with the agent bundle added and the Sounding launcher
    /// in front of its entrypoint; the original command, entrypoint override and arguments are kept. A resource
    /// built from a Dockerfile is only connected to the dashboard: its Dockerfile adds the agent.
    /// </summary>
    /// <typeparam name="T">The container resource type.</typeparam>
    /// <param name="builder">The container resource builder.</param>
    /// <param name="dashboard">The Sounding dashboard the agent sends its data to.</param>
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
    /// The agent sends to the dashboard's <c>otlp</c> endpoint (<c>SOUNDING_OTLP_ENDPOINT</c>), not to the
    /// <c>OTEL_EXPORTER_OTLP_*</c> destination Aspire gives the container's application, and asks the dashboard for
    /// packet captures (<c>SOUNDING_DASHBOARD_URL</c>). To send through an OpenTelemetry Collector, or to run the agent
    /// without a Sounding dashboard, pass the endpoint it sends to instead.
    /// </para>
    /// <para>
    /// Host access and process details apply when the AppHost runs, and in what the Docker Compose and Kubernetes
    /// publishers generate. On Kubernetes, the agent also gets the node and pod identity from the Downward API; the
    /// <c>/proc</c> host path needs a namespace whose Pod Security Standard allows host paths (privileged). Azure
    /// Container Apps gives containers no access to their host, so neither setting applies there.
    /// </para>
    /// </remarks>
    public static IResourceBuilder<T> WithSounding<T>(
        this IResourceBuilder<T> builder,
        IResourceBuilder<SoundingDashboardResource> dashboard,
        string? agentImage = null,
        bool hostAccess = true,
        bool processDetails = false)
        where T : ContainerResource
    {
        ArgumentNullException.ThrowIfNull(builder);
        ArgumentNullException.ThrowIfNull(dashboard);

        return AddAgent(builder, agentImage, hostAccess, processDetails, agent => agent
            .WithEnvironment(SoundingDefaults.OtlpEndpointVariable, dashboard.Resource.OtlpEndpoint)
            .WithCaptures(dashboard));
    }

    /// <summary>
    /// Runs the Sounding agent inside a container resource and sends what it measures to an OTLP endpoint in the
    /// AppHost, such as an OpenTelemetry Collector, instead of straight to a Sounding dashboard. The image is rebuilt
    /// as with <see cref="WithSounding{T}(IResourceBuilder{T}, IResourceBuilder{SoundingDashboardResource}, string?, bool, bool)"/>.
    /// </summary>
    /// <typeparam name="T">The container resource type.</typeparam>
    /// <param name="builder">The container resource builder.</param>
    /// <param name="otlpEndpoint">The OTLP/HTTP endpoint the agent sends to, for example a collector's
    /// <c>GetEndpoint("otlp")</c>. The resource that owns it is waited for.</param>
    /// <param name="dashboard">The Sounding dashboard the agent asks for packet captures, when the collector forwards
    /// to one. Without it, there are no captures.</param>
    /// <param name="agentImage">The image to copy the agent bundle from. Defaults to the agent image matching this integration.</param>
    /// <param name="hostAccess">Mounts the host's <c>/proc</c> read-only at <c>/host/proc</c>, so the agent can report the
    /// host's network. On by default; pass <see langword="false"/> to keep the container from reading the host.</param>
    /// <param name="processDetails">Grants <c>SYS_PTRACE</c>, which lets the agent read processes another user runs in the
    /// container. Grant it only where needed.</param>
    /// <returns>A reference to the <see cref="IResourceBuilder{T}"/>.</returns>
    /// <example>
    /// <code lang="csharp">
    /// var collector = builder.AddContainer("collector", "otel/opentelemetry-collector-contrib")
    ///     .WithHttpEndpoint(targetPort: 4318, name: "otlp");
    ///
    /// builder.AddRedis("cache")
    ///     .WithSounding(collector.GetEndpoint("otlp"));
    /// </code>
    /// </example>
    public static IResourceBuilder<T> WithSounding<T>(
        this IResourceBuilder<T> builder,
        EndpointReference otlpEndpoint,
        IResourceBuilder<SoundingDashboardResource>? dashboard = null,
        string? agentImage = null,
        bool hostAccess = true,
        bool processDetails = false)
        where T : ContainerResource
    {
        ArgumentNullException.ThrowIfNull(builder);
        ArgumentNullException.ThrowIfNull(otlpEndpoint);

        var target = builder.ApplicationBuilder.CreateResourceBuilder(otlpEndpoint.Resource);
        return AddAgent(builder, agentImage, hostAccess, processDetails, agent => agent
            .WithEnvironment(SoundingDefaults.OtlpEndpointVariable, otlpEndpoint)
            .WaitFor(target)
            .WithCaptures(dashboard));
    }

    /// <summary>
    /// Runs the Sounding agent inside a container resource and sends what it measures to an OTLP endpoint outside
    /// the AppHost, such as a hosted OpenTelemetry backend. The image is rebuilt as with
    /// <see cref="WithSounding{T}(IResourceBuilder{T}, IResourceBuilder{SoundingDashboardResource}, string?, bool, bool)"/>.
    /// </summary>
    /// <typeparam name="T">The container resource type.</typeparam>
    /// <param name="builder">The container resource builder.</param>
    /// <param name="otlpEndpoint">The OTLP/HTTP endpoint URL the agent sends to, for example from a parameter.</param>
    /// <param name="dashboard">The Sounding dashboard the agent asks for packet captures, when the backend forwards
    /// to one. Without it, there are no captures.</param>
    /// <param name="agentImage">The image to copy the agent bundle from. Defaults to the agent image matching this integration.</param>
    /// <param name="hostAccess">Mounts the host's <c>/proc</c> read-only at <c>/host/proc</c>, so the agent can report the
    /// host's network. On by default; pass <see langword="false"/> to keep the container from reading the host.</param>
    /// <param name="processDetails">Grants <c>SYS_PTRACE</c>, which lets the agent read processes another user runs in the
    /// container. Grant it only where needed.</param>
    /// <returns>A reference to the <see cref="IResourceBuilder{T}"/>.</returns>
    /// <remarks>
    /// Headers the backend needs, such as an API key, go in <c>SOUNDING_OTLP_HEADERS</c>.
    /// </remarks>
    public static IResourceBuilder<T> WithSounding<T>(
        this IResourceBuilder<T> builder,
        ReferenceExpression otlpEndpoint,
        IResourceBuilder<SoundingDashboardResource>? dashboard = null,
        string? agentImage = null,
        bool hostAccess = true,
        bool processDetails = false)
        where T : ContainerResource
    {
        ArgumentNullException.ThrowIfNull(builder);
        ArgumentNullException.ThrowIfNull(otlpEndpoint);

        return AddAgent(builder, agentImage, hostAccess, processDetails, agent => agent
            .WithEnvironment(SoundingDefaults.OtlpEndpointVariable, otlpEndpoint)
            .WithCaptures(dashboard));
    }

    // The agent asks the dashboard for packet captures directly, wherever it sends its data.
    private static IResourceBuilder<T> WithCaptures<T>(
        this IResourceBuilder<T> builder,
        IResourceBuilder<SoundingDashboardResource>? dashboard)
        where T : ContainerResource =>
        dashboard is null
            ? builder
            : builder.WithEnvironment(SoundingDefaults.DashboardUrlVariable, dashboard.Resource.OtlpEndpoint)
                .WaitFor(dashboard);

    private static IResourceBuilder<T> AddAgent<T>(
        IResourceBuilder<T> builder,
        string? agentImage,
        bool hostAccess,
        bool processDetails,
        Action<IResourceBuilder<T>> connect)
        where T : ContainerResource
    {
        agentImage ??= SoundingContainerImageTags.AgentImage;
        SoundingImage.ValidateImageReference(agentImage);

        if (builder.Resource.Annotations.OfType<SoundingAnnotation>().Any())
        {
            throw new InvalidOperationException($"'{builder.Resource.Name}' already has Sounding enabled.");
        }

        if (builder.Resource.Annotations.OfType<DockerfileBuildAnnotation>().Any())
        {
            return ConnectAgent(builder, hostAccess, processDetails, connect);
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

        ConnectAgent(builder.WithDockerfileFactory(".", factory), hostAccess, processDetails, connect);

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
        bool hostAccess,
        bool processDetails,
        Action<IResourceBuilder<T>> connect)
        where T : ContainerResource
    {
        connect(builder.WithAnnotation(new SoundingAnnotation()));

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
