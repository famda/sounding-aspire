# Samples cheatsheet

Commands to run the samples, deploy the demos, and manage their containers with `docker` and `kubectl`. For what
each step does, see [how the samples work](HOW-IT-WORKS.md).

| Sample | Runs on | Command |
|---|---|---|
| [local](local/apphost.cs) | Your machine, through the Aspire dashboard | `aspire run` |
| [compose](compose/apphost.cs) | Docker, as a Docker Compose project | `aspire deploy` |
| [kubernetes](kubernetes/apphost.cs) | Docker Desktop's Kubernetes, as a Helm release | `aspire deploy` |

## Before you start

- **[Docker Desktop](https://docs.docker.com/desktop/).**
- **The [Aspire CLI](https://aspire.dev).**
- **Kubernetes demo only:** Kubernetes turned on in Docker Desktop (a **kind** cluster with **2 nodes**), and
  [Helm](https://helm.sh/docs/intro/install/), which `aspire deploy` uses to install the demo: `winget install
  Helm.Helm` on Windows, `brew install helm` on macOS, or Helm's install script on Linux.

The commands are PowerShell. On macOS and Linux, run them in PowerShell 7 (`pwsh`) or adapt them to your shell.
Commands that change folder start from the repository root.

The samples generate their database password on first use. Nothing to set.

### With an NVIDIA GPU

Each sample runs without a GPU. To include one, add `-- --gpu true` to `aspire run` or `aspire deploy`:

| Sample | With `--gpu true` | Needs |
|---|---|---|
| local, compose | Ollama runs its model on the GPU, and Sounding shows the GPU's use | An NVIDIA GPU that Docker can use |
| kubernetes | The node agents report the GPU | Windows, an NVIDIA GPU, and `install-gpu-driver.ps1` run first (below) |

## Local

```powershell
cd src\samples\local
aspire run
```

The Aspire dashboard opens in your browser, with every container and Sounding's dashboard. Press Ctrl+C to stop; the
volumes keep the data for the next run.

## Docker Compose

Ports 8080, 8088 and 5432 must be free.

### Deploy

```powershell
cd src\samples\compose
docker pull famda/sounding:agent-latest   # the images copy the agent from this tag
aspire deploy --apphost apphost.cs
```

| Open | Address |
|---|---|
| Sounding | <http://localhost:8080> |
| The shop | <http://localhost:8088> |

### Manage the containers

```powershell
# What's running: 11 containers
docker ps --filter name=sounding --format "table {{.Names}}\t{{.Status}}\t{{.Ports}}"

# The Compose project Aspire created
docker compose ls

# CPU and memory now
docker stats --no-stream (docker ps -q --filter name=sounding)

# A container's output, the agent's messages included (Ctrl+C to stop following)
docker logs -f sounding-samples-catalog-api-1

# A shell inside a container (type exit to leave)
docker exec -it sounding-samples-shop-db-1 sh

# Restart a container: Sounding records the restart in its events
docker restart sounding-samples-orders-api-1

# The assistant's model, and whether it runs on the CPU or the GPU
docker exec sounding-samples-ollama-1 ollama ps
```

The first time the shop's assistant answers, Ollama downloads `qwen3.5:9b`, about 7 GB. Right after a deploy, the
agents may log that they can't reach the database until it accepts connections.

### Tear down

```powershell
cd src\samples\compose
aspire destroy --apphost apphost.cs --yes

# The volumes stay: both databases and the model. Remove them for a fresh start.
docker volume ls --filter name=aspire-compose -q | ForEach-Object { docker volume rm $_ }
```

`aspire destroy` uses the `aspire-output` folder the deploy wrote, so keep it until then. Without it, remove the
project by name:

```powershell
docker compose ls --all
docker compose -p <name> down --volumes
```

## Kubernetes

### Deploy

```powershell
cd src\samples\kubernetes
aspire deploy --apphost apphost.cs
```

With the GPU, copy the NVIDIA driver files onto the nodes first, once, and again after a cluster reset or a driver
update:

```powershell
cd src\samples\kubernetes
.\install-gpu-driver.ps1
aspire deploy --apphost apphost.cs -- --gpu true
```

### Manage the pods

```powershell
# Everything, with the node each pod runs on
kubectl get pods -A -o wide | Select-String 'NAME|sounding|demo'

# Watch pods change as you scale or roll out (Ctrl+C to stop)
kubectl get pods -n demo --watch

# The Helm release Aspire installed
helm list -n default
helm status sounding-demo -n default

# A pod's output, the agent's messages included
kubectl -n demo logs deploy/web
kubectl -n sounding-node logs ds/node-agent

# The init container that copied the agent in: no output when the copy worked
kubectl -n demo logs deploy/web -c sounding-agent

# Why a pod is pending or restarting: its events are at the end
kubectl -n demo describe pod <pod>

# A shell inside a container (type exit to leave)
kubectl -n demo exec -it deploy/web -- sh

# Scale the web servers, then back
kubectl -n demo scale deployment web --replicas=3
kubectl -n demo scale deployment web --replicas=2

# Replace the clients' pods, as a new version would
kubectl -n demo rollout restart deployment client
kubectl -n demo rollout status deployment client

# Recent cluster events, newest last
kubectl get events -A --sort-by=.lastTimestamp
```

### Open Sounding

```powershell
kubectl -n sounding port-forward svc/dashboard 8081:8080
```

Keep it running and open <http://localhost:8081>. Port 8081 leaves 8080 to the Compose demo.

### Tear down

```powershell
cd src\samples\kubernetes
aspire destroy --apphost apphost.cs --yes
kubectl wait --for=delete ns/sounding ns/sounding-node ns/demo --timeout=180s
```

This deletes the three namespaces, with the database and its volume. `helm uninstall sounding-demo -n default` does the
same. If you ran `install-gpu-driver.ps1`, its files stay in `/opt/wsl-gpu` on each node.

## Preview a deploy

`aspire publish` writes the files `aspire deploy` would apply, and stops: nothing is built, pushed or started, and
what's running isn't touched. Docker must run, because it reads each image to write the files.

```powershell
cd src\samples\compose        # or src\samples\kubernetes
aspire publish --apphost apphost.cs -o aspire-preview    # add -- --gpu true for the GPU version

# The steps a deploy would run, without running them
aspire deploy --apphost apphost.cs --list-steps
```

| Sample | In `aspire-preview` |
|---|---|
| compose | `docker-compose.yaml`, a `.Dockerfile` for each image `WithSounding` builds, and `.env` with the parameter values |
| kubernetes | A Helm chart: `Chart.yaml`, `values.yaml` and `templates/` |

Check them with Docker's and Helm's own tools:

```powershell
# Compose: the image names are filled in only by a deploy, so give them a placeholder first
(Get-Content aspire-preview/.env) -replace '^(\w+_IMAGE)=$', '$1=preview' | Set-Content aspire-preview/.env
docker compose -f aspire-preview/docker-compose.yaml --env-file aspire-preview/.env config -q

# Kubernetes: the objects Helm would install, without touching the cluster
helm template sounding-demo aspire-preview --namespace default
```

`.env` can hold real values, such as the database password: keep `aspire-preview` out of version control.

## Clean up afterwards

```powershell
# Images the Compose deploys built: each has an aspire-deploy-<time> tag and a content tag
$built = 'assistant-api', 'cache', 'catalog-api', 'ollama', 'orders-api', 'proxy', 'shop-db', 'ui'
docker images --format '{{.Repository}}:{{.Tag}}' | Where-Object { ($_ -split ':')[0] -in $built } | ForEach-Object { docker rmi $_ }

# The local sample's volumes
docker volume ls --filter name=sounding-aspire-sample -q | ForEach-Object { docker volume rm $_ }
```

### Where the passwords are

The samples generate their passwords once and keep them:

- **local:** in the AppHost's user secrets. `aspire secret list --apphost local/apphost.cs`, from `src\samples`, shows
  them.
- **compose and kubernetes:** in Aspire's deployment state, in plain text, under `.aspire/deployments` in your home
  folder.

A new password doesn't match a database volume created with the old one, so remove the volumes when you remove a
password.
