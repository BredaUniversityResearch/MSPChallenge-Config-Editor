# MSP Challenge config editor (phase 1) - Core (milestone M1, in progress)

Build/test (a .NET 10 SDK; with a .NET 9 SDK add `-p:MspTfm=net9.0`), from `tests/MspConfig.Core.Tests`:

    dotnet run                                   # unit tests
    dotnet run -- golden                                        # merge and round trip against the PHP tools' output
    dotnet run -- scriban <config.json> <expected.json.scriban> [include-file]   # Scriban sample comparison

`tests/golden.zip` (a plain zip; extracted to the git-ignored `tests/golden` by the runner) was produced with the config tools version in `golden/VERSION.txt` from the six pinned configs of MSPChallenge-Server.

## Updating the golden data

`./update-golden.sh` rebuilds `tests/golden.zip` from the six pinned configs of MSPChallenge-Server and the output of the
config tools. It expects the tools in `../MSPChallenge-Config-Tools` (or pass the folder, or it asks). Needs git, PHP 8.4,
composer and a Bash (Git Bash, WSL, Linux). Then run `dotnet run -- golden` in `tests/MspConfig.Core.Tests`.
