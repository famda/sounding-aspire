#:property AspireUseCliBundle=true
#:package Aspire.Hosting.AppHost
#:package Aspire.Hosting.Kubernetes
#:project ../../Sounding.Aspire.Hosting

// Sounding's Kubernetes demo (samples/kubernetes in Sounding's repository: sounding.yaml, demo.yaml and
// node-agent.yaml), deployed to Docker Desktop's Kubernetes with `aspire deploy`. Every image comes from Docker Hub:
// nothing is built.
using Aspire.Hosting.Kubernetes;
using Aspire.Hosting.Kubernetes.Resources;
using Microsoft.Extensions.Configuration;
using YamlDotNet.Serialization;

var builder = DistributedApplication.CreateBuilder(args);

const string AgentImage = "agent-2.0.0";
// The dashboard's OTLP port, from the other namespaces.
const string DashboardOtlp = "http://dashboard.sounding:4318";

// `aspire deploy -- --gpu true` deploys the node agent of gpu/node-agent.yaml, which reads Docker Desktop's NVIDIA GPU.
// Run install-gpu-driver.ps1 first: it copies the driver files that agent mounts onto each node.
var gpu = builder.Configuration.GetValue<bool>("gpu");

// Every object names its namespace, so the release itself only needs one that exists.
builder.AddKubernetesEnvironment("k8s")
    .WithDashboard(false)
    .WithHelm(helm => helm.WithNamespace("default").WithReleaseName("sounding-demo"));

// Generated on the first deploy; Aspire keeps it in its deployment state for the next ones.
var password = builder.AddParameter("sounding-db-password",
    new GenerateParameterDefault { MinLength = 32, Special = false }, secret: true, persist: true);
var database = builder.AddConnectionString("sounding",
    ReferenceExpression.Create($"Host=db.sounding.svc.cluster.local;Database=sounding;Username=sounding;Password={password}"));

#region sounding: PostgreSQL and the dashboard, under the restricted Pod Security Standard

builder.AddContainer("db", "postgres", "18-alpine")
    .WithEnvironment("POSTGRES_DB", "sounding")
    .WithEnvironment("POSTGRES_USER", "sounding")
    .WithEnvironment("POSTGRES_PASSWORD", password)
    .WithEndpoint(port: 5432, targetPort: 5432, scheme: "tcp", name: "tcp")
    .PublishAsKubernetesService(resource =>
    {
        var deployment = AsDeployment(resource);
        var pod = deployment.Spec.Template;
        var statefulSet = new StatefulSet
        {
            Metadata = deployment.Metadata,
            Spec = new StatefulSetSpecV1 { ServiceName = "db", Selector = deployment.Spec.Selector, Template = pod }
        };
        statefulSet.Spec.VolumeClaimTemplates.Add(new PersistentVolumeClaim
        {
            Metadata = new ObjectMetaV1 { Name = "data" },
            Spec = new PersistentVolumeClaimSpecV1
            {
                AccessModes = { "ReadWriteOnce" },
                Resources = new VolumeResourceRequirementsV1 { Requests = { ["storage"] = "5Gi" } }
            }
        });
        resource.Workload = statefulSet;
        Place(resource, "sounding", "db");

        pod.Spec.AutomountServiceAccountToken = false;
        // 70 is the postgres user of the Alpine image.
        pod.Spec.SecurityContext = new PodSecurityContextV1
        {
            RunAsUser = 70, RunAsGroup = 70, FsGroup = 70, RunAsNonRoot = true,
            SeccompProfile = new SeccompProfileV1 { Type = "RuntimeDefault" }
        };
        var postgres = pod.Spec.Containers[0];
        postgres.Name = "postgres";
        postgres.ReadinessProbe = new ProbeV1 { Exec = PgIsReady(), PeriodSeconds = 5 };
        postgres.LivenessProbe = new ProbeV1 { Exec = PgIsReady(), PeriodSeconds = 10, FailureThreshold = 6 };
        postgres.Resources = Resources(requestCpu: "100m", requestMemory: "256Mi", limitMemory: "1Gi");
        postgres.SecurityContext = Restricted();
        Mount(pod, postgres, "data", "/var/lib/postgresql", source: null);
        Mount(pod, postgres, "run", "/var/run/postgresql", new VolumeV1 { EmptyDir = new EmptyDirVolumeSourceV1() });
        Mount(pod, postgres, "tmp", "/tmp", new VolumeV1 { EmptyDir = new EmptyDirVolumeSourceV1() });

        resource.AdditionalResources.Add(Namespace("sounding", new()
        {
            ["pod-security.kubernetes.io/enforce"] = "restricted",
            ["pod-security.kubernetes.io/warn"] = "restricted"
        }));
        resource.AdditionalResources.Add(Namespace("sounding-node", new()
        {
            ["pod-security.kubernetes.io/enforce"] = "privileged",
            ["sounding-agents"] = "true"
        }));
        resource.AdditionalResources.Add(Namespace("demo", new() { ["sounding-agents"] = "true" }));

        // Only the dashboard may connect.
        resource.AdditionalResources.Add(new NetworkPolicy
        {
            Metadata = new ObjectMetaV1 { Name = "db", Namespace = "sounding" },
            Spec = new NetworkPolicySpec
            {
                PodSelector = App("db"),
                Ingress =
                [
                    new NetworkPolicyIngressRule
                    {
                        From = [new NetworkPolicyPeer { PodSelector = App("dashboard") }],
                        Ports = [new NetworkPolicyPort { Port = 5432 }]
                    }
                ]
            }
        });
    });

builder.AddSoundingDashboard("dashboard", database, port: 8080)
    .PublishAsKubernetesService(resource =>
    {
        var deployment = AsDeployment(resource);
        deployment.Spec.Replicas = 2;
        Place(resource, "sounding", "dashboard");

        var pod = deployment.Spec.Template;
        pod.Spec.AutomountServiceAccountToken = false;
        pod.Spec.SecurityContext = new PodSecurityContextV1
        {
            RunAsNonRoot = true,
            SeccompProfile = new SeccompProfileV1 { Type = "RuntimeDefault" }
        };
        pod.Spec.TopologySpreadConstraints.Add(SpreadAcrossNodes("dashboard", "ScheduleAnyway"));
        var dashboard = pod.Spec.Containers[0];
        // Ready while it reads the database; restarted only if the process stops answering.
        dashboard.ReadinessProbe = new ProbeV1 { HttpGet = new HttpGetActionV1 { Path = "/readyz", Port = 8080 }, PeriodSeconds = 5 };
        dashboard.LivenessProbe = new ProbeV1 { HttpGet = new HttpGetActionV1 { Path = "/healthz", Port = 8080 }, PeriodSeconds = 10, FailureThreshold = 3 };
        dashboard.Resources = Resources(requestCpu: "100m", requestMemory: "256Mi", limitMemory: "768Mi");
        dashboard.SecurityContext = Restricted();
        Mount(pod, dashboard, "tmp", "/tmp", new VolumeV1 { EmptyDir = new EmptyDirVolumeSourceV1() });

        resource.AdditionalResources.Add(new PodDisruptionBudget
        {
            Metadata = new ObjectMetaV1 { Name = "dashboard", Namespace = "sounding" },
            Spec = new PodDisruptionBudgetSpec { MinAvailable = 1, Selector = App("dashboard") }
        });
        // The dashboard has no sign-in: only agents in namespaces labelled sounding-agents=true, and only on the OTLP
        // port; kubectl port-forward still reaches the pages.
        resource.AdditionalResources.Add(new NetworkPolicy
        {
            Metadata = new ObjectMetaV1 { Name = "dashboard", Namespace = "sounding" },
            Spec = new NetworkPolicySpec
            {
                PodSelector = App("dashboard"),
                Ingress =
                [
                    new NetworkPolicyIngressRule
                    {
                        From = [new NetworkPolicyPeer { NamespaceSelector = Labels("sounding-agents", "true") }],
                        Ports = [new NetworkPolicyPort { Port = 4318 }]
                    }
                ]
            }
        });
    });

#endregion

#region sounding-node: the node agent, reporting each node's network, disks and, with --gpu, its GPU

var nodeAgent = builder.AddContainer("node-agent", "famda/sounding", AgentImage)
    .WithEnvironment("SOUNDING_OTLP_ENDPOINT", DashboardOtlp);
if (gpu)
{
    nodeAgent.WithEnvironment("SOUNDING_NVIDIA_SMI_PATH", "/usr/lib/wsl/bin/nvidia-smi")
        .WithEnvironment("LD_LIBRARY_PATH", "/usr/lib/wsl/lib");
}

nodeAgent.PublishAsKubernetesService(resource =>
    {
        var deployment = AsDeployment(resource);
        var pod = deployment.Spec.Template;
        resource.Workload = new DaemonSet
        {
            Metadata = deployment.Metadata,
            Spec = new DaemonSetSpec { Selector = deployment.Spec.Selector, Template = pod }
        };
        Place(resource, "sounding-node", "node-agent");

        pod.Spec.AutomountServiceAccountToken = false;
        pod.Spec.Tolerations.Add(new TolerationV1 { Operator = "Exists" });
        var agent = pod.Spec.Containers[0];
        agent.Resources = Resources(requestCpu: "50m", requestMemory: "64Mi", limitMemory: "256Mi");
        AddIdentity(agent);
        Mount(pod, agent, "proc", "/host/proc", HostPath("/proc"), readOnly: true);
        Mount(pod, agent, "sys", "/host/sys", HostPath("/sys"), readOnly: true);
        Mount(pod, agent, "disk", "/host/disk", HostPath("/"), readOnly: true);
        if (!gpu)
        {
            agent.SecurityContext = new SecurityContextV1 { RunAsUser = 0, Capabilities = new CapabilitiesV1 { Add = { "SYS_PTRACE" } } };
            return;
        }

        // Privileged: without a device plugin (none supports WSL), that is the only way to reach the GPU (/dev/dxg).
        agent.SecurityContext = new SecurityContextV1 { Privileged = true, RunAsUser = 0 };
        Mount(pod, agent, "dxg", "/dev/dxg", HostPath("/dev/dxg", "CharDevice"));
        Mount(pod, agent, "driver", "/usr/lib/wsl", HostPath("/opt/wsl-gpu", "Directory"), readOnly: true);
    });

#endregion

#region demo: two web servers and two clients, one of each per node

// The demo builds the agent into these Docker Hub images. Without a registry to push a built image to, an init
// container copies the agent in when the pod starts instead.
DemoApp(builder.AddContainer("web", "nginx", "1.31.8-alpine")
        .WithEntrypoint("/opt/sounding/run")
        .WithArgs("/docker-entrypoint.sh", "nginx", "-g", "daemon off;")
        .WithHttpEndpoint(port: 80, targetPort: 80, name: "http"),
    cpu: "500m", memory: "128Mi");
DemoApp(builder.AddContainer("client", "busybox", "1.37")
        .WithEntrypoint("/opt/sounding/run")
        .WithArgs("sh", "-c", "while true; do wget -q -O /dev/null http://web/; sleep 2; done"),
    cpu: "100m", memory: "64Mi");

#endregion

builder.Build().Run();

void DemoApp(IResourceBuilder<ContainerResource> app, string cpu, string memory)
{
    var name = app.Resource.Name;
    // The node agent reports the machine; the cluster's ranges (Docker Desktop's) name the same pod on every node.
    app.WithEnvironment("SOUNDING_OTLP_ENDPOINT", DashboardOtlp)
        .WithEnvironment("SOUNDING_SAMPLE_HOST", "false")
        .WithEnvironment("SOUNDING_CLUSTER_NETWORKS", "10.244.0.0/16,10.96.0.0/16")
        .PublishAsKubernetesService(resource =>
        {
            var deployment = AsDeployment(resource);
            deployment.Spec.Replicas = 2;
            Place(resource, "demo", name);

            // One replica per node, the control plane included (Docker Desktop's kind cluster has two nodes).
            var pod = deployment.Spec.Template;
            pod.Spec.Tolerations.Add(new TolerationV1 { Key = "node-role.kubernetes.io/control-plane", Operator = "Exists", Effect = "NoSchedule" });
            pod.Spec.TopologySpreadConstraints.Add(SpreadAcrossNodes(name, "DoNotSchedule"));
            var container = pod.Spec.Containers[0];
            container.Resources = new ResourceRequirementsV1 { Limits = { ["cpu"] = cpu, ["memory"] = memory } };
            AddIdentity(container);

            // Runs as root so the copy keeps a permission the agent's network reader needs.
            pod.Spec.InitContainers.Add(new ContainerV1
            {
                Name = "sounding-agent",
                Image = $"famda/sounding:{AgentImage}",
                Command = { "cp", "-a", "/opt/sounding/.", "/sounding/" },
                SecurityContext = new SecurityContextV1 { RunAsUser = 0 },
                VolumeMounts = { new VolumeMountV1 { Name = "sounding", MountPath = "/sounding" } }
            });
            Mount(pod, container, "sounding", "/opt/sounding", new VolumeV1 { EmptyDir = new EmptyDirVolumeSourceV1() });
        });
}

// Aspire picks a Deployment or a StatefulSet; the demo's kind is set from there.
static Deployment AsDeployment(KubernetesResource resource)
{
    var deployment = resource.Workload switch
    {
        Deployment existing => existing,
        StatefulSet statefulSet => new Deployment
        {
            Metadata = statefulSet.Metadata,
            Spec = new DeploymentSpecV1 { Selector = statefulSet.Spec.Selector, Template = statefulSet.Spec.Template }
        },
        _ => throw new InvalidOperationException($"'{resource.Name}' has no workload.")
    };

    // Kubernetes' defaults, as in the demo's manifests: 25% surge, rounded up, and 25% unavailable, rounded down.
    deployment.Spec.Strategy = new DeploymentStrategyV1
    {
        Type = "RollingUpdate",
        RollingUpdate = new RollingUpdateDeploymentV1 { MaxSurge = 1, MaxUnavailable = 0 }
    };
    deployment.Spec.RevisionHistoryLimit = 10;
    resource.Workload = deployment;
    return deployment;
}

// Puts the resource's objects in the demo's namespace under the demo's names, with its app label.
static void Place(KubernetesResource resource, string ns, string name)
{
    var workload = resource.Workload!;
    workload.Metadata.Name = name;
    workload.Metadata.Namespace = ns;
    workload.PodTemplate.Metadata.Labels["app"] = name;
    if (resource.Service is { } service)
    {
        service.Metadata.Name = name;
        service.Metadata.Namespace = ns;
    }

    if (resource.ConfigMap is { } config)
    {
        config.Metadata.Namespace = ns;
    }

    if (resource.Secret is { } secret)
    {
        secret.Metadata.Namespace = ns;
    }
}

static void Mount(PodTemplateSpecV1 pod, ContainerV1 container, string name, string path, VolumeV1? source, bool readOnly = false)
{
    if (source is not null)
    {
        source.Name = name;
        pod.Spec.Volumes.Add(source);
    }

    container.VolumeMounts.Add(new VolumeMountV1 { Name = name, MountPath = path, ReadOnly = readOnly ? true : null });
}

static ExecActionV1 PgIsReady() => new() { Command = { "pg_isready", "-U", "sounding", "-d", "sounding" } };

static VolumeV1 HostPath(string path, string? type = null) =>
    new() { HostPath = new HostPathVolumeSourceV1 { Path = path, Type = type! } };

static void AddIdentity(ContainerV1 container)
{
    foreach (var (variable, field) in new[]
    {
        ("SOUNDING_HOST_ID", "spec.nodeName"), ("SOUNDING_POD_NAMESPACE", "metadata.namespace"),
        ("SOUNDING_POD_NAME", "metadata.name"), ("SOUNDING_POD_UID", "metadata.uid")
    })
    {
        container.Env.Add(new EnvVarV1 { Name = variable, ValueFrom = new EnvVarSourceV1 { FieldRef = new ObjectFieldSelectorV1 { FieldPath = field } } });
    }

    container.Env.Add(new EnvVarV1 { Name = "SOUNDING_POD_CONTAINER", Value = container.Name });
}

static ResourceRequirementsV1 Resources(string requestCpu, string requestMemory, string limitMemory) =>
    new() { Requests = { ["cpu"] = requestCpu, ["memory"] = requestMemory }, Limits = { ["memory"] = limitMemory } };

static SecurityContextV1 Restricted() => new()
{
    AllowPrivilegeEscalation = false,
    ReadOnlyRootFilesystem = true,
    Capabilities = new CapabilitiesV1 { Drop = { "ALL" } }
};

static TopologySpreadConstraintV1 SpreadAcrossNodes(string app, string whenUnsatisfiable) => new()
{
    MaxSkew = 1,
    TopologyKey = "kubernetes.io/hostname",
    WhenUnsatisfiable = whenUnsatisfiable,
    LabelSelector = App(app)
};

static LabelSelectorV1 App(string app) => Labels("app", app);

static LabelSelectorV1 Labels(string key, string value) => new() { MatchLabels = { [key] = value } };

static Namespace Namespace(string name, Dictionary<string, string> labels) =>
    new() { Metadata = new ObjectMetaV1 { Name = name, Labels = labels } };

// Kubernetes objects Aspire's model doesn't include.
sealed class DaemonSet() : Workload("apps/v1", "DaemonSet")
{
    [YamlMember(Alias = "spec")] public DaemonSetSpec Spec { get; set; } = new();
    [YamlIgnore] public override PodTemplateSpecV1 PodTemplate => Spec.Template;
}

sealed class DaemonSetSpec
{
    [YamlMember(Alias = "selector")] public LabelSelectorV1 Selector { get; set; } = new();
    [YamlMember(Alias = "template")] public PodTemplateSpecV1 Template { get; set; } = new();
}

sealed class NetworkPolicy() : BaseKubernetesResource("networking.k8s.io/v1", "NetworkPolicy")
{
    [YamlMember(Alias = "spec")] public NetworkPolicySpec Spec { get; set; } = new();
}

sealed class NetworkPolicySpec
{
    [YamlMember(Alias = "podSelector")] public LabelSelectorV1 PodSelector { get; set; } = new();
    [YamlMember(Alias = "policyTypes")] public List<string> PolicyTypes { get; set; } = ["Ingress"];
    [YamlMember(Alias = "ingress")] public List<NetworkPolicyIngressRule>? Ingress { get; set; }
}

sealed class NetworkPolicyIngressRule
{
    [YamlMember(Alias = "from")] public List<NetworkPolicyPeer> From { get; set; } = [];
    [YamlMember(Alias = "ports")] public List<NetworkPolicyPort> Ports { get; set; } = [];
}

sealed class NetworkPolicyPeer
{
    [YamlMember(Alias = "podSelector")] public LabelSelectorV1? PodSelector { get; set; }
    [YamlMember(Alias = "namespaceSelector")] public LabelSelectorV1? NamespaceSelector { get; set; }
}

sealed class NetworkPolicyPort
{
    [YamlMember(Alias = "port")] public int Port { get; set; }
}

sealed class PodDisruptionBudget() : BaseKubernetesResource("policy/v1", "PodDisruptionBudget")
{
    [YamlMember(Alias = "spec")] public PodDisruptionBudgetSpec Spec { get; set; } = new();
}

sealed class PodDisruptionBudgetSpec
{
    [YamlMember(Alias = "minAvailable")] public int MinAvailable { get; set; }
    [YamlMember(Alias = "selector")] public LabelSelectorV1 Selector { get; set; } = new();
}
