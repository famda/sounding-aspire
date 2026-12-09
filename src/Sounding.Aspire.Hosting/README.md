# Sounding.Aspire.Hosting library

Provides extension methods and resource definitions for an Aspire AppHost to run [Sounding](https://famda.github.io/sounding/):
a dashboard that shows the CPU, memory, disk, network and GPU use of your containers and their host, live and for the
last 24 hours. An agent inside each monitored container sends what it measures to the dashboard over OTLP; the
dashboard keeps it in a PostgreSQL database.

## Getting Started

### Install the package

In your AppHost project, install the package using the following command:

```dotnetcli
dotnet add package Sounding.Aspire.Hosting
```

### Example usage

In the _Program.cs_ file of your AppHost project, add the dashboard and the agent:

```csharp
var database = builder.AddPostgres("postgres").AddDatabase("sounding-db");

var sounding = builder.AddSoundingDashboard("sounding", database);

builder.AddRedis("cache")
    .WithSounding(sounding);
```

- `AddSoundingDashboard` runs the dashboard. It has two endpoints: `http` for its pages, the REST API (`/api/v1`) and
  the MCP server (`/mcp`, `McpUrlExpression` on the resource), and `otlp` (port 4318, `OtlpEndpoint` on the resource),
  where agents send their data. Its connection string is `Endpoint=<dashboard URL>`. Only the dashboard connects to
  the database.
- `WithSounding` rebuilds a container's image with the agent added and its entrypoint kept, and points the agent at
  the dashboard's `otlp` endpoint (`SOUNDING_OTLP_ENDPOINT`). For a resource built from a Dockerfile, add the agent to
  the Dockerfile; `WithSounding` then only connects it to the dashboard:

  ```dockerfile
  COPY --from=famda/sounding:agent-2.0.0 /opt/sounding /opt/sounding
  ENTRYPOINT ["/opt/sounding/run", "<your entrypoint>"]
  ```

- `WithSounding` also mounts the host's `/proc` read-only at `/host/proc`, so the agent can report the host's network.
  Pass `hostAccess: false` to keep a container from reading the host, and `processDetails: true` to grant
  `SYS_PTRACE`, which lets the agent read processes another user runs in the container.

Containers need cgroup v2 on x86-64 or ARM64 Linux.

### Sounding's data and the Aspire dashboard

The agent sends to the Sounding dashboard only. It ignores the `OTEL_EXPORTER_OTLP_*` settings Aspire gives the
container's application, so Sounding's data stays out of the Aspire dashboard, and your application's telemetry stays
out of Sounding.

To also send Sounding's data somewhere else, such as the Aspire dashboard or another OpenTelemetry backend, put an
[OpenTelemetry Collector](https://opentelemetry.io/docs/collector/) in between. Pass `WithSounding` the collector's
endpoint, and the dashboard for packet captures, which the agent asks the dashboard for directly. Have the collector
forward everything to the dashboard's `otlp` endpoint:

```csharp
var collector = builder.AddContainer("collector", "otel/opentelemetry-collector-contrib", "0.140.0")
    .WithBindMount("collector.yaml", "/etc/otelcol-contrib/config.yaml", isReadOnly: true)
    .WithHttpEndpoint(targetPort: 4318, name: "otlp")
    .WithEnvironment("SOUNDING_DASHBOARD", sounding.Resource.OtlpEndpoint);

builder.AddRedis("cache")
    .WithSounding(collector.GetEndpoint("otlp"), sounding);
```

```yaml
# collector.yaml
receivers:
  otlp:
    protocols:
      http: { endpoint: 0.0.0.0:4318 }
exporters:
  otlphttp/sounding: { endpoint: "${env:SOUNDING_DASHBOARD}" }
service:
  pipelines:
    logs: { receivers: [otlp], exporters: [otlphttp/sounding] }
    metrics: { receivers: [otlp], exporters: [otlphttp/sounding] }
```

Add your other backend as a second exporter. Leave the per-second `sounding.tick` records out of its logs pipeline:
they are what the dashboard stores, and noise anywhere else. See
[use Sounding with your OpenTelemetry tools](https://famda.github.io/sounding/operate/opentelemetry-tools/)
for the filters.

### Without the Sounding dashboard

The agent doesn't need the Sounding dashboard: pass `WithSounding` only the OTLP/HTTP endpoint to send to, such as a
collector that forwards to your own OpenTelemetry backend. There's then no database or dashboard to run, and no
packet captures.

```csharp
var collector = builder.AddContainer("collector", "otel/opentelemetry-collector-contrib", "0.140.0")
    .WithBindMount("collector.yaml", "/etc/otelcol-contrib/config.yaml", isReadOnly: true)
    .WithHttpEndpoint(targetPort: 4318, name: "otlp");

builder.AddRedis("cache")
    .WithSounding(collector.GetEndpoint("otlp")); // waits for the collector
```

For an endpoint outside the AppHost, pass a `ReferenceExpression`, for example
`.WithSounding(ReferenceExpression.Create($"{otlpUrl}"))` with `otlpUrl` a parameter, and put any headers the backend
needs in `SOUNDING_OTLP_HEADERS`.

### Publishing

Host access and process details carry over to what `aspire publish` and `aspire deploy` generate:

| Target | What `WithSounding` adds |
|---|---|
| Docker Compose | A read-only `/proc:/host/proc` bind mount, and `cap_add: [SYS_PTRACE]` with `processDetails`. |
| Kubernetes | The node and pod identity from the Downward API (`SOUNDING_HOST_ID`, `SOUNDING_POD_*`), a read-only `/proc` host path, and the `SYS_PTRACE` capability with `processDetails`. Host paths need a namespace with the privileged Pod Security Standard; pass `hostAccess: false` for a baseline or restricted namespace. |
| Azure Container Apps | Nothing: Container Apps gives containers no access to their host, so Sounding shows each container but not its host's network. |

The agents reach the dashboard's `otlp` endpoint inside the deployment, so it doesn't need to be published. Make only
the pages external, with `.WithEndpoint("http", endpoint => endpoint.IsExternal = true)`:
`WithExternalHttpEndpoints()` would publish the OTLP port too.

Publishing inspects each image to rebuild it with the agent, so it needs Docker or Podman. On Kubernetes, Aspire pushes
the rebuilt images, so the environment needs a container registry the cluster pulls from.

When the AppHost runs locally, each container is named after its resource in Sounding. Deployed, the agent names it as
it would without Aspire: the Compose container name, or `namespace/workload` on Kubernetes.

## Additional Information

- [Sounding documentation](https://famda.github.io/sounding/)
- [Secure Sounding](https://famda.github.io/sounding/operate/secure-sounding/): the dashboard has no built-in
  authentication, and anything that reaches its OTLP port can send it data.
