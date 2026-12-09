#:property AspireUseCliBundle=true
#:package Aspire.Hosting.AppHost
#:package Aspire.Hosting.PostgreSQL
#:package Aspire.Hosting.Redis
#:package CommunityToolkit.Aspire.Hosting.Ollama
#:project ../../Sounding.Aspire.Hosting

using Microsoft.Extensions.Configuration;

var builder = DistributedApplication.CreateBuilder(new DistributedApplicationOptions
{
    Args = args,
    DashboardApplicationName = "Sounding Sample"
});

const string OllamaVersion = "0.40.16";
const string Model = "qwen3.5:9b";

// `aspire run -- --gpu true` gives Ollama the NVIDIA GPU; without it, the models run on the CPU.
var gpu = builder.Configuration.GetValue<bool>("gpu");

#region Sounding

var sounding = AddDashboardGroup("Sounding")
    .WithIconName("BrainCircuit");

// Generated on the first run and kept in the AppHost's user secrets.
var soundingPassword = builder.AddParameter("sounding-password",
        new GenerateParameterDefault { MinLength = 32, Special = false }, secret: true, persist: true)
    .WithIconName("BrainCircuit")
    .WithParentRelationship(sounding);

var soundingPostgres = builder.AddPostgres("sounding-postgres", password: soundingPassword)
    .WithImageTag("18-alpine")
    .WithDataVolume("sounding-aspire-sample-postgres")
    .WithIconName("BrainCircuit")
    .WithParentRelationship(sounding);

var database = soundingPostgres.AddDatabase("sounding-db")
    .WithIconName("BrainCircuit");

var soundingDashboard = builder.AddSoundingDashboard("sounding-dashboard", database)
    .WithContainerNetworkAlias("dashboard")
    .WithIconName("BrainCircuit")
    .WithParentRelationship(sounding);

#endregion

#region Monitored

var monitored = AddDashboardGroup("Monitored");
var samplesDirectory = Path.GetFullPath(Path.Combine(builder.AppHostDirectory, "..", "shop"));
var shopUser = builder.AddParameter("shop-user", "shop")
    .WithParentRelationship(monitored);

var shopPostgres = builder.AddPostgres("shop-db", userName: shopUser, password: soundingPassword)
    .WithImageTag("18.6-alpine")
    .WithContainerNetworkAlias("shop-db")
    .WithDataVolume("sounding-aspire-sample-shop-db")
    .WithContainerRuntimeArgs("--cpus=1", "--memory=512m", "--restart=unless-stopped")
    .WithSounding(soundingDashboard)
    .WithParentRelationship(monitored);

var shopDatabase = shopPostgres.AddDatabase("shop");

#pragma warning disable ASPIRECERTIFICATES001
var cache = builder.AddRedis("cache")
    .WithImageTag("8.10.3")
    .WithPassword(null)
    // Aspire serves Redis over TLS on 6379 by default; the shop APIs (shared with the Compose sample) speak plain Redis.
    .WithoutHttpsCertificate()
    .WithContainerNetworkAlias("cache")
    .WithArgs("""--save "" --maxmemory 64mb --maxmemory-policy allkeys-lru""")
    .WithContainerRuntimeArgs("--cpus=1", "--memory=512m", "--restart=unless-stopped")
    .WithSounding(soundingDashboard)
    .WithParentRelationship(monitored);
#pragma warning restore ASPIRECERTIFICATES001

var ollama = builder.AddOllama("ollama")
    .WithImageTag(OllamaVersion)
    .WithContainerNetworkAlias("ollama")
    .WithDataVolume("sounding-aspire-sample-ollama-models")
    .WithGpu(gpu)
    .WithContainerRuntimeArgs("--cpus=8", "--memory=8g", "--restart=unless-stopped")
    .WithSounding(soundingDashboard)
    .WithParentRelationship(monitored);

var assistantModel = ollama.AddModel("assistant-model", Model);

var catalogApi = AddShopApi("catalog-api", "catalog")
    .WithHttpHealthCheck("/api/catalog/items");

var ordersApi = AddShopApi("orders-api", "orders")
    .WaitFor(catalogApi)
    .WithHttpHealthCheck("/api/orders");

var assistantApi = AddShopApi("assistant-api", "assistant")
    .WithEnvironment("OLLAMA_MODEL", Model)
    .WaitFor(assistantModel);

var ui = builder.AddContainer("ui", "node", "26.13.0-alpine")
    .WithContainerNetworkAlias("ui")
    .WithBindMount(Path.Combine(samplesDirectory, "platform", "ui.mjs"), "/app/server.mjs", isReadOnly: true)
    .WithEntrypoint("node")
    .WithArgs("/app/server.mjs")
    .WithHttpEndpoint(targetPort: 3000, name: "http")
    .WithHttpHealthCheck("/")
    .WithEnvironment("CATALOG_URL", catalogApi.GetEndpoint("http"))
    .WithContainerRuntimeArgs("--cpus=1", "--memory=512m", "--restart=unless-stopped")
    .WaitFor(catalogApi)
    .WithSounding(soundingDashboard)
    .WithParentRelationship(monitored);

var proxy = builder.AddContainer("proxy", "nginx", "1.31.8-alpine")
    .WithBindMount(Path.Combine(samplesDirectory, "platform", "proxy.conf"),
        "/etc/nginx/conf.d/default.conf", isReadOnly: true)
    .WithHttpEndpoint(targetPort: 80, name: "http")
    .WithHttpHealthCheck("/")
    .WithContainerRuntimeArgs("--cpus=1", "--memory=512m", "--restart=unless-stopped")
    .WaitFor(ui)
    .WaitFor(catalogApi)
    .WaitFor(ordersApi)
    .WaitFor(assistantApi)
    .WithSounding(soundingDashboard)
    .WithParentRelationship(monitored);

builder.AddContainer("users", "curlimages/curl", "8.23.0")
    .WithEntrypoint("/bin/sh")
    .WithArgs("-c", """
        n=0
        delay=30
        next=0
        while :; do
          n=$((n + 1))
          item=$((n % 24 + 1))
          curl -s -o /dev/null "$SHOP_URL/"
          curl -s -o /dev/null "$SHOP_URL/api/catalog/items/$item"
          curl -s -o /dev/null -H 'content-type: application/json' \
            -d "{\"item\": $item, \"qty\": 2}" "$SHOP_URL/api/orders"
          curl -s -o /dev/null "$SHOP_URL/api/orders"
          now=$(date +%s)
          if [ $now -ge $next ]; then
            code=$(curl -s -o /dev/null -w '%{http_code}' -H 'content-type: application/json' \
              -d '{"prompt": "Suggest a gift under 20 euros in one sentence."}' "$SHOP_URL/api/assistant")
            if [ "$code" = 200 ]; then delay=30; else delay=$((delay * 2 > 300 ? 300 : delay * 2)); fi
            next=$((now + delay))
          fi
          sleep 3
        done
        """)
    .WithEnvironment(context =>
    {
        // Locally, use the host's published port so Sounding observes arrivals from outside the shop.
        var endpoint = proxy.GetEndpoint("http");
        context.EnvironmentVariables["SHOP_URL"] = context.ExecutionContext.IsRunMode
            ? $"http://host.docker.internal:{endpoint.Port}"
            : endpoint;
    })
    .WithContainerRuntimeArgs("--add-host=host.docker.internal:host-gateway", "--restart=unless-stopped")
    .WaitFor(proxy)
    .WithParentRelationship(monitored);

IResourceBuilder<ContainerResource> AddShopApi(string name, string role) =>
    // The sample Dockerfile copies the agent itself, so WithSounding only connects it to the dashboard.
    builder.AddDockerfile(name, Path.Combine(samplesDirectory, "api"))
        .WithContainerNetworkAlias(name)
        .WithHttpEndpoint(targetPort: 8080, name: "http")
        .WithEnvironment("API_ROLE", role)
        .WithEnvironment("SHOP_DB_PASSWORD", soundingPassword)
        .WithContainerRuntimeArgs("--cpus=1", "--memory=512m", "--memory-swap=512m", "--restart=unless-stopped")
        .WithSounding(soundingDashboard)
        .WaitFor(shopDatabase)
        .WaitFor(cache)
        .WithParentRelationship(monitored);

#endregion

#region Tools

var tools = AddDashboardGroup("Tools")
    .WithIconName("BoxToolbox");
var soundingMcpUrl = soundingDashboard.Resource.McpUrlExpression;

var inspector = builder.AddContainer("mcp-inspector", "modelcontextprotocol/inspector", "2.15.0")
    .WithImageRegistry("ghcr.io")
    .WithIconName("BoxToolbox")
    .WithHttpEndpoint(targetPort: 6274, name: "http")
    .WithHttpHealthCheck("/")
    .WithEnvironment("DANGEROUSLY_BIND_ALL_INTERFACES", "true")
    .WithEnvironment("DANGEROUSLY_OMIT_AUTH", "true")
    .WithEnvironment("MCP_CATALOG_PATH", "/home/node/.mcp-inspector/mcp.json")
    .WithEnvironment("MCP_INSPECTOR_SECRET_STORE", "memory")
    .WithContainerFiles(
        "/home/node/.mcp-inspector",
        Path.GetFullPath(Path.Combine(builder.AppHostDirectory, "..", "shop", "mcp.json")),
        defaultOwner: 1000,
        defaultGroup: 1000)
    .WithParentRelationship(tools)
    .WaitFor(soundingDashboard);

inspector.WithEnvironment(context =>
{
    var endpoint = inspector.GetEndpoint("http");
    context.EnvironmentVariables["ALLOWED_ORIGINS"] = context.ExecutionContext.IsRunMode
        ? $"{endpoint.Url},http://127.0.0.1:{endpoint.Port}"
        : endpoint;
});

// Inspector validates Origin, so its dashboard link must use the allowlisted localhost address.
inspector.WithUrls(context =>
{
    var endpoint = inspector.GetEndpoint("http");
    context.Urls.Clear();
    context.Urls.Add(new ResourceUrlAnnotation { Url = endpoint.Url, Endpoint = endpoint });
});

var chatOllama = builder.AddOllama("chat-ollama")
    .WithImageTag(OllamaVersion)
    .WithDataVolume("sounding-aspire-sample-models")
    .WithGpu(gpu)
    .WithIconName("BoxToolbox")
    .WithParentRelationship(tools);

var model = chatOllama.AddModel("chat-model", Model)
    .WithIconName("BoxToolbox");

chatOllama.WithOpenWebUI(webUi => webUi
    .WithImageTag("v0.13.3")
    .WithIconName("BoxToolbox")
    .WithDataVolume("sounding-aspire-sample-webui")
    .WithEnvironment("TOOL_SERVER_CONNECTIONS", ReferenceExpression.Create($$"""
        [{
            "type": "mcp",
            "url": "{{soundingMcpUrl}}",
            "path": "",
            "auth_type": "none",
            "key": "",
            "config": { "enable": true },
            "info": { "id": "sounding", "name": "Sounding" }
          }]
        """))
    .WithEnvironment("DEFAULT_MODEL_METADATA", """{"toolIds":["server:mcp:sounding"]}""")
    .WithParentRelationship(tools)
    .WaitFor(model)
    .WaitFor(soundingDashboard),
    containerName: "open-webui");

#endregion

IResourceBuilder<DashboardGroupResource> AddDashboardGroup(string name) =>
    builder.AddResource(new DashboardGroupResource(name))
        .ExcludeFromManifest()
        .WithInitialState(new CustomResourceSnapshot
        {
            ResourceType = "Group",
            State = KnownResourceStates.Running,
            Properties = []
        });

builder.Build().Run();

sealed class DashboardGroupResource(string name) : Resource(name);

static class OllamaGpu
{
    public static IResourceBuilder<OllamaResource> WithGpu(this IResourceBuilder<OllamaResource> ollama, bool gpu) =>
        gpu ? ollama.WithGPUSupport(OllamaGpuVendor.Nvidia) : ollama;
}
