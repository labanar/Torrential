# Spec 49: Upgrade to .NET 11

[Feature #49](https://github.com/labanar/Torrential/issues/49) on `feature/49-upgrade-to-net-11`

> **Pitch.** Upgrade to .NET 11

## Outcome

1. A Release build of `Torrential.sln` produces `net11.0` assemblies for all six source projects and both test projects. Both test suites run and pass on .NET 11.
2. The web image builds with the .NET 11 SDK and runs on ASP.NET Core 11. With fresh storage, it serves the Torrential HTML at `/` and an empty torrent list at `/torrents` on container port 8080.

## How it works

Set `TargetFramework` to `net11.0` in all eight project files. Keep the sample's AOT settings and the web project's Vite build. Limit package and source changes to those needed for .NET 11 compatibility.

In `src/Torrential.Web/Dockerfile`, use `mcr.microsoft.com/dotnet/aspnet:11.0` for the first stage named `base` and `mcr.microsoft.com/dotnet/sdk:11.0` for `build`. Keep the Node frontend stage, the published assets, curl for the health check and the existing entry point. Preserve frontend behavior, API contracts, storage paths and Compose configuration.

## Validation loop

**Running it**

Run commands from the repository root. For the solution, use the .NET 11 SDK, Node.js and npm. For the image, start Docker and reserve localhost port 18080. Use a new container without mounted volumes so the check starts with an empty database. No .NET 10 baseline or separate host web launch is required.

The single Phase upgrades the solution and its packaged runtime together so the Docker SDK can publish the retargeted web project. The web check inspects the HTTP response for the existing frontend. This Phase changes no screens or interactions.

Depends on: nothing

Requires: `dotnet` 11, `node`, `npm`, `docker`, `curl`

UI surface: none

**The agent proves:**

| Check | What is done | Passes when | Evidence | Proves | Requires |
| --- | --- | --- | --- | --- | --- |
| 1.1 | Run `dotnet --version`, then `dotnet build Torrential.sln -c Release` and `dotnet test Torrential.sln -c Release --no-build --logger trx`. | The SDK is 11.x. The build succeeds with all eight outputs under `Release/net11.0`. Both `Torrential.Core.Tests` and `Torrential.Tests` execute tests on .NET 11 and pass without failures or aborted runs. | SDK version, Release build log showing all eight output paths, test transcript and one fresh passing TRX report per suite. | Outcome 1 | `dotnet` 11, `node`, `npm` |
| 1.2 | Run `docker build -f src/Torrential.Web/Dockerfile -t tor49 .` then `docker run --rm -p 127.0.0.1:18080:8080 --name tor49 tor49`. Once listening, use a second terminal to run `docker exec tor49 dotnet --list-runtimes`, `curl -i http://127.0.0.1:18080/` and `curl -i http://127.0.0.1:18080/torrents`. Finish with `docker stop tor49`. | The image builds using the 11.0 SDK. The container lists both Microsoft.NETCore.App and Microsoft.AspNetCore.App at 11.x. Both requests return HTTP 200. The root returns HTML with the Torrential title and the root element. The torrent list returns JSON with `data` equal to `[]`. | Docker build log showing both .NET image tags, runtime listing and both HTTP responses including status, headers and bodies. | Outcome 2 | `docker`, `curl` |

**The operator reviews and tries:**

Review the eight build paths and both TRX summaries. Compare the Docker build tags with the installed runtimes and inspect both response bodies.

1. Repeat the three commands in Check 1.1 and confirm both suites pass.
2. Repeat the Docker build and run commands in Check 1.2 with fresh storage. In another terminal, repeat the runtime and curl commands.
3. Open [Torrential](http://127.0.0.1:18080/) and confirm the web UI loads. Open [the torrent list](http://127.0.0.1:18080/torrents) and confirm the empty `data` array. Run `docker stop tor49`.

## Decisions

None recorded.
