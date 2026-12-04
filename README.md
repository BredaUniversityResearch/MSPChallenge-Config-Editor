# MSP Challenge config editor (phase 1) - Core, milestone M1 (in progress)

Build/test (a .NET 10 SDK; with a .NET 9 SDK add `-p:MspTfm=net9.0`):

    cd tests/MspConfig.Core.Tests && dotnet run
    dotnet run -- scriban <config.json> <expected.json.scriban> [include-file]   # sample comparison
