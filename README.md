# MSP Challenge config editor (phase 1) - milestones M1 (core) done, M2 (folder store and tree) in progress

Build/test (a .NET 10 SDK; with a .NET 9 SDK add `-p:MspTfm=net9.0`), from `tests/MspConfig.Core.Tests`:

    dotnet test                                  # all tests (xUnit)
    dotnet test --filter Golden                  # only merge and round trip against the PHP tools' output
    dotnet test --filter ScribanTests            # Scriban generator incl. the NS_Basic whole-file sample

`tests/golden.zip` (a plain zip; extracted to the git-ignored `tests/golden` by the tests) was produced with the config tools version in `golden/VERSION.txt` from the six pinned configs of MSPChallenge-Server.

## Updating the golden data

`./update-golden.sh` rebuilds `tests/golden.zip` from the six pinned configs of MSPChallenge-Server and the output of the
config tools. It expects the tools in `../MSPChallenge-Config-Tools` (or pass the folder, or it asks). Needs git, PHP 8.4,
composer and a Bash (Git Bash, WSL, Linux). Then run `dotnet test --filter Golden`.

## Quick start (no source needed)

`run.ps1` works on its own: it asks for the settings, writes `.editor.env` and a `docker-compose.yml` next to it and pulls the
published image. Copy the one-liner for your system into an empty folder.

On Windows (PowerShell):

```
Invoke-WebRequest -Uri "https://raw.githubusercontent.com/BredaUniversityResearch/MSPChallenge-Config-Editor/refs/heads/main/run.ps1" -OutFile "run.ps1"; .\run.ps1
```

On Linux (tested on Ubuntu/Debian):

```
sudo apt-get update ; sudo apt-get install -y wget && wget -q -N https://raw.githubusercontent.com/BredaUniversityResearch/MSPChallenge-Config-Editor/refs/heads/main/{run-ps1.sh,run.ps1} && sudo bash run-ps1.sh run.ps1
```

## Running the editor (M2)

    pwsh ./run.ps1          # asks for the settings, writes .editor.env, starts docker compose (-Reconfigure, -Build, -Rebuild = no cache, -Down)
    # or without the script: MSP_CONFIG_DIR=/path/to/configs docker compose --env-file .editor.env up --build   (all settings: .env.example)

Every sub folder of `MSP_CONFIG_DIR` is a root. See `docs/m2-folder-store.md` for the folder service, the stores, safety
notes and the manual test list. Projects: `src/MspConfig.Core` (no I/O), `MspConfig.Stores` (directory and HTTP stores),
`MspConfig.Server` (folder service + static host), `MspConfig.Editor.UI` (Razor components), `MspConfig.Web`
(WebAssembly host). `dotnet test` from the repo root covers Core, the stores and the folder service; the Razor library
compiles but has no component tests yet.
