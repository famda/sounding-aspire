# How the samples work

What happens between the AppHost and the running containers, for each sample. For the commands, see the
[cheatsheet](CHEATSHEET.md).

## Sounding in one minute

Sounding has three parts. An **agent** runs inside each container you watch and records its CPU, memory, disk,
network and GPU use. It sends what it records to the **dashboard** over OTLP. The dashboard keeps it in a
**PostgreSQL database** and shows every container and host in one place. Read more in
[how Sounding works](https://famda.github.io/sounding/concepts/how-sounding-works/).

The agent is a small bundle in `/opt/sounding`. A container runs it by starting through `/opt/sounding/run`, followed
by its usual command. The image needs no other change.

## What the integration does

Two calls in an AppHost set this up:

- **`AddSoundingDashboard`** runs the dashboard image, gives it the database's connection string, and opens its OTLP
  port (4318) for the agents.
- **`WithSounding`** adds the agent to a container:
  1. It looks at the container's image to find how it starts (its entrypoint and command).
  2. It builds a new image from it: the same image, plus the agent bundle, starting through `/opt/sounding/run`.
  3. It points the agent at the dashboard's OTLP port.
  4. It shares the host's `/proc`, read-only, so the agent can also report the host's network. Pass
     `hostAccess: false` to turn that off.

  For a container built from your own Dockerfile, add the agent in the Dockerfile instead. `WithSounding` then only
  does steps 3 and 4.

This is what [setting Sounding up with Docker Compose](https://famda.github.io/sounding/deployment/docker-compose/)
does by hand, and what sharing `/proc` in
[show host network, disk and GPU](https://famda.github.io/sounding/operate/show-host-network-disk-and-gpu/) adds.

## The shop

The local and Compose samples watch the same small shop, in [shop/](shop/):

```mermaid
flowchart LR
    users["users (outside)"] -->|port 8088| proxy
    proxy --> ui --> catalog[catalog-api]
    proxy --> catalog
    proxy --> orders[orders-api] --> catalog
    proxy --> assistant[assistant-api] --> ollama
    catalog --> cache & shopdb[shop-db]
    orders --> shopdb
```

`users` plays the visitors: every few seconds it opens a page, reads an item and places an order, and from time to
time asks the assistant, which answers with `qwen3.5:9b` on Ollama. Every shop container has the agent.

## Running locally: `aspire run`

The [local](local/apphost.cs) sample runs the shop and Sounding on your machine, plus two tools for Sounding's AI
features: the MCP inspector and a chat app connected to Sounding. Aspire starts the containers and opens its own
dashboard, where you can follow each one. Stop it with Ctrl+C; the volumes keep the data for the next run.

The database password is generated on the first run and kept in the AppHost's user secrets.

## Deploying: `aspire deploy`

`aspire deploy` turns the AppHost into files for a target, then applies them. It runs as a list of steps:

1. **Build.** Builds the images the AppHost needs: here, the images `WithSounding` creates and the shop's APIs.
2. **Publish.** Writes the files for the target into `aspire-output`: a `docker-compose.yaml`, or a Helm chart.
3. **Prepare.** Fills in the values: image names and parameters, such as the database password.
4. **Push.** Sends the built images to a registry, when the target needs one.
5. **Apply.** Runs `docker compose up`, or `helm upgrade --install`.

`aspire publish` stops after step 2, so you can read the files before anything runs.

The database password is generated on the first deploy. Aspire keeps the values of an AppHost's parameters, so the
next deploy reuses it and updates what is running in place. `aspire destroy` removes it.

## The Compose sample

[compose/apphost.cs](compose/apphost.cs) deploys the shop and Sounding (`db` and `dashboard`) as one Docker Compose
project, published on ports 8080 (Sounding), 8088 (the shop) and 5432 (Sounding's database).

- **Container names.** Aspire names the Compose project itself (`aspire-compose-<id>`), so each container gets a fixed
  name, such as `sounding-samples-proxy-1`. Sounding shows containers by name.
- **Limits.** Each shop container has a CPU and memory limit, so Sounding can show how close it is to them. The APIs
  have no swap: at their memory limit, the kernel stops the process instead of swapping.
- **Visitors from outside.** `users` sits on a network of its own and calls the shop through the host's port 8088,
  so Sounding sees requests arriving from outside.
- **The GPU.** With `--gpu true`, Ollama reserves the NVIDIA GPU, and Sounding shows how much of it the model uses.
  Aspire's Compose model has no setting for a GPU reservation or a swap limit, so a step in the AppHost adds them to
  `docker-compose.yaml` before it starts.

## The Kubernetes sample

[kubernetes/apphost.cs](kubernetes/apphost.cs) deploys Sounding and a small workload to Docker Desktop's Kubernetes
as one Helm release, in three namespaces.

| Namespace | What runs there | Why |
|---|---|---|
| `sounding` | `db` (PostgreSQL, a StatefulSet with a 5 GiB volume) and `dashboard` (2 replicas) | Runs under the [restricted Pod Security Standard](https://famda.github.io/sounding/deployment/kubernetes/#pod-security-standards). Network policies let only the dashboard reach the database, and only agents reach the dashboard, on its OTLP port. |
| `sounding-node` | `node-agent`, one per node (a DaemonSet) | Reports each node: its network, disks and, with `--gpu true`, its GPU. Reading the node needs privileges, so it has a namespace of its own. |
| `demo` | `web` (nginx) and `client` (busybox), 2 replicas each, one per node | The workload Sounding watches: each client calls the `web` Service every two seconds. |

How it fits together:

- **The agent in `web` and `client`.** An init container copies the agent from the agent image when each pod
  starts, so only Docker Hub images are used and nothing is built or pushed. This is the
  [copy it in when the pod starts](https://famda.github.io/sounding/deployment/kubernetes/#or-copy-it-in-when-the-pod-starts)
  option.
- **Which pod is which.** Each container gets its node, pod and namespace from Kubernetes, so Sounding names it
  `demo/web` and groups it under its node. See
  [configure the agents](https://famda.github.io/sounding/deployment/kubernetes/#3-configure-the-agents-and-deploy)
  and [Sounding on Kubernetes](https://famda.github.io/sounding/concepts/kubernetes/).
- **The GPU.** Docker Desktop's Kubernetes has no GPU support of its own. `install-gpu-driver.ps1` copies the NVIDIA
  driver files onto each node, and with `--gpu true` the node agent reads the GPU through them. See
  [monitor GPUs on Kubernetes](https://famda.github.io/sounding/dashboard/monitor-gpus/#on-kubernetes).
- **Objects Aspire doesn't model.** Aspire's Kubernetes model has no DaemonSet, network policy or disruption budget,
  so the AppHost defines them, and sets each object's namespace itself.
- **The release.** Helm keeps the release record in `default`. Every object names its own namespace, and deleting
  the release deletes all three namespaces.

The dashboard has no sign-in and isn't exposed outside the cluster; `kubectl port-forward` reaches it. See
[secure Sounding](https://famda.github.io/sounding/operate/secure-sounding/).

## Compared with Sounding's own demos

The Compose and Kubernetes samples deploy the same applications as Sounding's
[Compose demo](https://github.com/famda/sounding/tree/main/samples/compose) and
[Kubernetes demo](https://famda.github.io/sounding/get-started/kubernetes-demo/), and Sounding shows the same
containers, limits, nodes and calls. What differs is how they get there:

| | Sounding's demos | These samples |
|---|---|---|
| Started with | `docker compose up`, `kubectl apply` | `aspire deploy` |
| Agent in the shop's images | Added by a shared Dockerfile | Added by `WithSounding` |
| Agent in `web` and `client` | Built into the images | Copied in by an init container |
| Settings for the agents | One shared config map per namespace | One per workload, which Aspire generates |
| Database password | Chosen by you | Generated by the AppHost |
| GPU | Added when an NVIDIA GPU is found, or with a separate node agent file | Added with `--gpu true` |
