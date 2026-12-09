#:property AspireUseCliBundle=true
#:package Aspire.Hosting.AppHost
#:package Aspire.Hosting.Docker
#:package Aspire.Hosting.PostgreSQL
#:project ../../Sounding.Aspire.Hosting

// Sounding's Compose demo (samples/compose/docker-compose.yml in Sounding's repository, with the gpu profile) and the
// Sounding stack it reports to (db and dashboard), deployed to the local Docker engine with `aspire deploy`. The shop
// it monitors is in ../shop. Container names match the Sounding demo's, so the dashboard shows the same names.
using Aspire.Hosting.Docker;
using Aspire.Hosting.Docker.Resources.ComposeNodes;
using Aspire.Hosting.Docker.Resources.ServiceNodes;
using Aspire.Hosting.Docker.Resources.ServiceNodes.Swarm;
using Aspire.Hosting.Pipelines;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using YamlDotNet.RepresentationModel;

var builder = DistributedApplication.CreateBuilder(args);
var samples = Path.GetFullPath(Path.Combine(builder.AppHostDirectory, "..", "shop"));

// `aspire deploy -- --gpu true` gives Ollama the NVIDIA GPU; without it, the model runs on the CPU.
var gpu = builder.Configuration.GetValue<bool>("gpu");

var compose = builder.AddDockerComposeEnvironment("compose")
    .WithDashboard(false)
    .ConfigureComposeFile(file =>
    {
        // Aspire names the Compose project itself; the demo's container names keep the dashboard's names the same.
        foreach (var (name, service) in file.Services)
        {
            service.ContainerName = name is "db" or "dashboard" ? $"sounding-{name}-1" : $"sounding-samples-{name}-1";
        }

        // The simulated users reach the shop from a network of their own, through its published port.
        file.Networks["outside"] = new Network { Name = "outside" };
    });

#region Sounding

// Generated on the first deploy; Aspire keeps it in its deployment state for the next ones.
var password = builder.AddParameter("sounding-db-password",
    new GenerateParameterDefault { MinLength = 32, Special = false }, secret: true, persist: true);

var db = builder.AddPostgres("db", builder.AddParameter("sounding-db-user", "sounding"), password, port: 5432)
    .WithImageTag("18-alpine")
    .WithEnvironment("POSTGRES_DB", "sounding")
    .WithDataVolume("pgdata")
    .WithEndpoint("tcp", endpoint => endpoint.IsExternal = true)
    .PublishAsDockerComposeService((_, service) =>
    {
        service.Restart = "unless-stopped";
        service.Healthcheck = new Healthcheck
        {
            Test = ["CMD-SHELL", "pg_isready -U sounding -d sounding"],
            Interval = "2s",
            Timeout = "3s",
            Retries = 30,
            StartPeriod = "0s"
        };
    });

// The demo's connection string: keepalives notice a database restart between samples.
var database = builder.AddConnectionString("sounding",
    ReferenceExpression.Create($"{db.AddDatabase("sounding-db", "sounding").Resource.ConnectionStringExpression};Keepalive=10"));

// Only its pages are published; the agents reach its OTLP port inside the Compose network.
var dashboard = builder.AddSoundingDashboard("dashboard", database, port: 8080)
    .WithEndpoint("http", endpoint => endpoint.IsExternal = true)
    .PublishAsDockerComposeService((_, service) =>
    {
        service.Restart = "unless-stopped";
        service.DependsOn["db"] = new ServiceDependency { Condition = "service_healthy" };
    });

#endregion

#region Samples

var shopDb = Sample(builder.AddContainer("shop-db", "postgres", "18.6-alpine"))
    .WithEnvironment("POSTGRES_DB", "shop")
    .WithEnvironment("POSTGRES_USER", "shop")
    .WithEnvironment("POSTGRES_PASSWORD", "Sounding-Sample-1")
    .WithVolume("shop-db", "/var/lib/postgresql");

var cache = Sample(builder.AddContainer("cache", "redis", "8.10.3")
    .WithArgs("redis-server", "--save", "", "--maxmemory", "64mb", "--maxmemory-policy", "allkeys-lru"));

var ollama = Sample(builder.AddContainer("ollama", "ollama/ollama", "0.40.16"), cpus: "8", memory: "8G")
    // The assistant's answers are a sentence: a small context keeps the model well inside the memory limit.
    .WithEnvironment("OLLAMA_CONTEXT_LENGTH", "4096")
    .WithVolume("ollama-models", "/root/.ollama");

var catalogApi = Api("catalog-api", "catalog").WaitFor(shopDb).WaitFor(cache);
var ordersApi = Api("orders-api", "orders").WaitFor(shopDb).WaitFor(cache);
var assistantApi = Api("assistant-api", "assistant")
    .WithEnvironment("OLLAMA_MODEL", "qwen3.5:9b")
    .WaitFor(ollama);

var ui = Sample(builder.AddContainer("ui", "node", "26.13.0-alpine")
    .WithBindMount(Path.Combine(samples, "platform", "ui.mjs"), "/app/server.mjs", isReadOnly: true)
    .WithEntrypoint("node")
    .WithArgs("/app/server.mjs"))
    .WaitFor(catalogApi);

var proxy = Sample(builder.AddContainer("proxy", "nginx", "1.31.8-alpine")
    .WithBindMount(Path.Combine(samples, "platform", "proxy.conf"), "/etc/nginx/conf.d/default.conf", isReadOnly: true)
    .WithHttpEndpoint(port: 8088, targetPort: 80, name: "http")
    .WithExternalHttpEndpoints())
    .WaitFor(ui)
    .WaitFor(catalogApi)
    .WaitFor(ordersApi);

// Simulated customers, outside the platform and without an agent, as in the demo.
// Compose interpolates $, so the script escapes it as $$, as the demo does.
builder.AddContainer("users", "curlimages/curl", "8.23.0")
    .WithEnvironment("ASSISTANT", "1")
    .WithArgs("sh", "-c", """
        n=0
        delay=30
        next=0
        while :; do
          n=$((n + 1))
          item=$((n % 24 + 1))
          curl -s -o /dev/null http://host.docker.internal:8088/
          curl -s -o /dev/null http://host.docker.internal:8088/api/catalog/items/$item
          curl -s -o /dev/null -H 'content-type: application/json' -d "{\"item\": $item, \"qty\": 2}" http://host.docker.internal:8088/api/orders
          curl -s -o /dev/null http://host.docker.internal:8088/api/orders
          now=$(date +%s)
          if [ "$ASSISTANT" = 1 ] && [ $now -ge $next ]; then
            code=$(curl -s -o /dev/null -w '%{http_code}' -H 'content-type: application/json' \
              -d '{"prompt": "Suggest a gift under 20 euros in one sentence."}' http://host.docker.internal:8088/api/assistant)
            if [ "$code" = 200 ]; then delay=30; else delay=$((delay * 2 > 300 ? 300 : delay * 2)); fi
            next=$((now + delay))
          fi
          sleep 3
        done

        """.Replace("$", "$$"))
    .WaitFor(proxy)
    .PublishAsDockerComposeService((_, service) =>
    {
        service.Restart = "unless-stopped";
        service.Networks = ["outside"];
        service.ExtraHosts["host.docker.internal"] = "host-gateway";
    });

#endregion

// Aspire's Compose model has no GPU reservation or swap limit, so they're added to the generated file.
builder.Pipeline.AddStep("complete-compose-file", context =>
{
    var directory = context.Services.GetRequiredService<IPipelineOutputService>().GetOutputDirectory();
    CompleteComposeFile(Path.Combine(directory, "docker-compose.yaml"), gpu);
    return Task.CompletedTask;
}, dependsOn: "publish-compose", requiredBy: new[] { "publish", "prepare-compose" });

builder.Build().Run();

IResourceBuilder<ContainerResource> Api(string name, string role) =>
    Sample(builder.AddDockerfile(name, Path.Combine(samples, "api")))
        .WithEnvironment("API_ROLE", role)
        .WithEnvironment("SHOP_DB_PASSWORD", "Sounding-Sample-1");

// The demo's x-sample settings: the agent, the host's /proc (WithSounding) and disk, limits and restarts.
IResourceBuilder<ContainerResource> Sample(IResourceBuilder<ContainerResource> sample, string cpus = "1", string memory = "512M") =>
    sample.WithSounding(dashboard)
        .PublishAsDockerComposeService((_, service) =>
        {
            service.Restart = "unless-stopped";
            service.Volumes.Add(new Volume
            {
                Name = "host-disk",
                Type = "bind",
                Source = "/var/lib/sounding/disk",
                Target = "/host/disk",
                ReadOnly = true
            });
            service.Deploy = new Deploy { Resources = new Resources { Limits = new ResourceSpec { Cpus = cpus, Memory = memory } } };
        });

static void CompleteComposeFile(string path, bool gpu)
{
    var yaml = new YamlStream();
    using (var reader = File.OpenText(path))
    {
        yaml.Load(reader);
    }

    var services = (YamlMappingNode)((YamlMappingNode)yaml.Documents[0].RootNode)["services"];

    if (gpu)
    {
        var resources = (YamlMappingNode)((YamlMappingNode)((YamlMappingNode)services["ollama"])["deploy"])["resources"];
        resources.Children["reservations"] = new YamlMappingNode(
            "devices", new YamlSequenceNode(new YamlMappingNode(
                "driver", "nvidia",
                "count", "all",
                "capabilities", new YamlSequenceNode(new YamlScalarNode("gpu")))));
    }

    // No swap: at the memory limit the kernel stops the process instead of swapping, as on most servers.
    foreach (var api in new[] { "catalog-api", "orders-api", "assistant-api" })
    {
        ((YamlMappingNode)services[api]).Children["memswap_limit"] = new YamlScalarNode("512M");
    }

    using var writer = File.CreateText(path);
    yaml.Save(writer, assignAnchors: false);
}
