using Aspire.Hosting.Docker;
using ComposeService = Aspire.Hosting.Docker.Resources.ComposeNodes.Service;
using Aspire.Hosting.Kubernetes;
using Aspire.Hosting.Kubernetes.Resources;

namespace Sounding.Aspire.Hosting.Tests;

public class SoundingPublishTests
{
    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public void PublisherCustomizationsFollowTheEnvironmentsInTheModel(bool compose, bool kubernetes)
    {
        var builder = DistributedApplication.CreateBuilder(["--operation", "publish"]);
        if (compose)
        {
            builder.AddDockerComposeEnvironment("compose");
        }

        if (kubernetes)
        {
            builder.AddKubernetesEnvironment("k8s");
        }

        var app = builder.AddContainer("app", "busybox", "1.37");

        SoundingResourceBuilderExtensions.AddPublisherCustomizations(
            app, new DistributedApplicationModel(builder.Resources), hostAccess: true, processDetails: false);

        Assert.Equal(compose ? 1 : 0, app.Resource.Annotations.OfType<DockerComposeServiceCustomizationAnnotation>().Count());
        Assert.Equal(kubernetes ? 1 : 0, app.Resource.Annotations.OfType<KubernetesServiceCustomizationAnnotation>().Count());
    }

    [Fact]
    public void ComposeServiceGetsTheHostProcAndProcessDetails()
    {
        var service = new ComposeService { Name = "app" };

        SoundingResourceBuilderExtensions.ConfigureComposeService(service, hostAccess: true, processDetails: true);

        var volume = Assert.Single(service.Volumes);
        Assert.Equal("bind", volume.Type);
        Assert.Equal("/proc", volume.Source);
        Assert.Equal("/host/proc", volume.Target);
        Assert.True(volume.ReadOnly);
        Assert.Equal(["SYS_PTRACE"], service.CapAdd);
    }

    [Fact]
    public void ComposeServiceIsUnchangedWhenOptedOut()
    {
        var service = new ComposeService { Name = "app" };

        SoundingResourceBuilderExtensions.ConfigureComposeService(service, hostAccess: false, processDetails: false);

        Assert.Empty(service.Volumes);
        Assert.Empty(service.CapAdd);
    }

    [Fact]
    public void KubernetesWorkloadGetsIdentityHostProcAndProcessDetails()
    {
        var (resource, pod, container) = CreateKubernetesResource();

        SoundingResourceBuilderExtensions.ConfigureKubernetesWorkload(resource, hostAccess: true, processDetails: true);

        Assert.Equal("spec.nodeName", Field(container, "SOUNDING_HOST_ID"));
        Assert.Equal("metadata.namespace", Field(container, "SOUNDING_POD_NAMESPACE"));
        Assert.Equal("metadata.name", Field(container, "SOUNDING_POD_NAME"));
        Assert.Equal("metadata.uid", Field(container, "SOUNDING_POD_UID"));
        Assert.Equal("app", Assert.Single(container.Env, e => e.Name == "SOUNDING_POD_CONTAINER").Value);

        var volume = Assert.Single(pod.Volumes);
        Assert.Equal("/proc", volume.HostPath!.Path);
        var mount = Assert.Single(container.VolumeMounts);
        Assert.Equal(volume.Name, mount.Name);
        Assert.Equal("/host/proc", mount.MountPath);
        Assert.True(mount.ReadOnly);
        Assert.Equal(["SYS_PTRACE"], container.SecurityContext!.Capabilities!.Add);
    }

    [Fact]
    public void KubernetesWorkloadKeepsIdentityWhenHostAccessIsOptedOut()
    {
        var (resource, pod, container) = CreateKubernetesResource();

        SoundingResourceBuilderExtensions.ConfigureKubernetesWorkload(resource, hostAccess: false, processDetails: false);

        Assert.Equal("spec.nodeName", Field(container, "SOUNDING_HOST_ID"));
        Assert.Empty(pod.Volumes);
        Assert.Empty(container.VolumeMounts);
        Assert.Null(container.SecurityContext);
    }

    private static (KubernetesResource Resource, PodSpecV1 Pod, ContainerV1 Container) CreateKubernetesResource()
    {
        var builder = DistributedApplication.CreateBuilder();
        var target = builder.AddContainer("app", "busybox", "1.37").Resource;
        var resource = new KubernetesResource("app", target, new KubernetesEnvironmentResource("k8s"));
        var deployment = new Deployment();
        var container = new ContainerV1 { Name = "app" };
        deployment.Spec.Template.Spec.Containers.Add(new ContainerV1 { Name = "sidecar" });
        deployment.Spec.Template.Spec.Containers.Add(container);
        resource.Workload = deployment;
        return (resource, deployment.Spec.Template.Spec, container);
    }

    private static string Field(ContainerV1 container, string name) =>
        Assert.Single(container.Env, e => e.Name == name).ValueFrom!.FieldRef!.FieldPath!;
}
