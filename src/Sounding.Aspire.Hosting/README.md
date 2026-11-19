# Sounding.Aspire.Hosting library

Provides extension methods and resource definitions for an Aspire AppHost to run [Sounding](https://famda.github.io/sounding/):
a dashboard that shows the CPU, memory, disk, network and GPU use of your containers and their host, live and for the
last 24 hours. An agent inside each monitored container writes to a PostgreSQL database; the dashboard reads it.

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
    .WithSounding(database);
```

- `AddSoundingDashboard` runs the dashboard. Its connection string is `Endpoint=<dashboard URL>`; the REST API is at
  `/api/v1` and the MCP server at `/mcp` (`McpUrlExpression` on the resource).
- `WithSounding` rebuilds a container's image with the agent added and its entrypoint kept. For a resource built
  from a Dockerfile, add the agent to the Dockerfile; `WithSounding` then only connects it to the database:

  ```dockerfile
  COPY --from=famda/sounding:agent-1.0.0 /opt/sounding /opt/sounding
  ENTRYPOINT ["/opt/sounding/run", "<your entrypoint>"]
  ```

- `WithSounding` also mounts the host's `/proc` read-only at `/host/proc`, so the agent can report the host's network.
  Pass `hostAccess: false` to keep a container from reading the host, and `processDetails: true` to grant
  `SYS_PTRACE`, which lets the agent read processes another user runs in the container.

Containers need cgroup v2 on x86-64 or ARM64 Linux.

### Publishing

Host access and process details carry over to what `aspire publish` and `aspire deploy` generate:

| Target | What `WithSounding` adds |
|---|---|
| Docker Compose | A read-only `/proc:/host/proc` bind mount, and `cap_add: [SYS_PTRACE]` with `processDetails`. |
| Kubernetes | The node and pod identity from the Downward API (`SOUNDING_HOST_ID`, `SOUNDING_POD_*`), a read-only `/proc` host path, and the `SYS_PTRACE` capability with `processDetails`. Host paths need a namespace with the privileged Pod Security Standard; pass `hostAccess: false` for a baseline or restricted namespace. |
| Azure Container Apps | Nothing: Container Apps gives containers no access to their host, so Sounding shows each container but not its host's network. |

Publishing inspects each image to rebuild it with the agent, so it needs Docker or Podman. On Kubernetes, Aspire pushes
the rebuilt images, so the environment needs a container registry the cluster pulls from.

When the AppHost runs locally, each container is named after its resource in Sounding. Deployed, the agent names it as
it would without Aspire: the Compose container name, or `namespace/workload` on Kubernetes.

## Additional Information

- [Sounding documentation](https://famda.github.io/sounding/)
- [Secure Sounding](https://famda.github.io/sounding/operate/secure-sounding/): the dashboard has no built-in
  authentication.
