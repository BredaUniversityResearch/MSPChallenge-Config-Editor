# MSP Challenge config editor (phase 1) - Core (milestone M1, in progress)

Build/test (a .NET 10 SDK; with a .NET 9 SDK add `-p:MspTfm=net9.0`), from `tests/MspConfig.Core.Tests`:

    dotnet run                                   # unit tests
    dotnet run -- golden                                        # merge and round trip against the PHP tools' output
    dotnet run -- scriban <config.json> <expected.json.scriban> [include-file]   # Scriban sample comparison

`tests/golden.zip` (Git LFS; extracted to the git-ignored `tests/golden` by the runner) was produced with config-tools 6.0.5-pre (see `VERSION.txt`) from the six pinned configs of MSPChallenge-Server.
