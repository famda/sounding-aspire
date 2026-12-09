<h1 align="center">
  <picture>
    <source media="(prefers-color-scheme: dark)" srcset="assets/sounding-aspire-dark.svg">
    <img src="assets/sounding-aspire-light.svg" width="444" alt="Sounding loves Aspire">
  </picture>
</h1>
<!-- <h1 align="center">Sounding.Aspire.Hosting</h1> -->

An [Aspire](https://aspire.dev) integration for [Sounding](https://famda.github.io/sounding/): see the CPU, memory,
disk, network and GPU use of your AppHost's containers and their host in one dashboard.

```csharp
var database = builder.AddPostgres("postgres").AddDatabase("sounding-db");

var sounding = builder.AddSoundingDashboard("sounding", database);

builder.AddRedis("cache")
    .WithSounding(sounding);
```

`AddSoundingDashboard` runs the dashboard. `WithSounding` adds the Sounding agent to a container, keeps its entrypoint,
and points it at the dashboard. It works when the AppHost runs locally and in what `aspire publish` and `aspire deploy`
generate for Docker Compose and Kubernetes. See the [package README](src/Sounding.Aspire.Hosting/README.md) for the options.

## Repository

| Path | Contents |
|---|---|
| [src/Sounding.Aspire.Hosting](src/Sounding.Aspire.Hosting) | The package |
| [src/Sounding.Aspire.Hosting.Tests](src/Sounding.Aspire.Hosting.Tests) | Its tests |
| [src/samples](src/samples) | A local sample, and Sounding's Compose and Kubernetes demos deployed with Aspire |

## Build and test

Requires the .NET 11 SDK: the package targets .NET 10 and 11. The `RequiresDocker` tests start containers.

```shell
dotnet build src/Sounding.Aspire.Hosting.slnx
dotnet test src/Sounding.Aspire.Hosting.slnx --filter "Category!=RequiresDocker"
```

## Samples

Requires Docker and the Aspire CLI. The [cheatsheet](src/samples/CHEATSHEET.md) has the commands to run, deploy,
manage and tear down each one; [how the samples work](src/samples/HOW-IT-WORKS.md) explains what happens underneath.

## Release

Publishing a GitHub release tagged `vX.Y.Z` runs [publish.yml](.github/workflows/publish.yml), which tests the package
and pushes it to nuget.org.

## License

[MIT](LICENSE)
