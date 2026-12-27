# Contributing

Use .NET 10 and the Dalamud API 15 development files. Set DALAMUD_HOME to the directory containing Dalamud.dll and run `./build.ps1` in PowerShell 7. The build runs the logic, isolated standalone and multi-engine tests. Run `dotnet run --project tests -c Release` without DALAMUD_HOME for the SDK-free subset.

Include a regression test for routing changes. Document the game area, plugin versions, mode, expected outcome and actual outcome for in-game tests. Keep character names and local paths out of reports.

Maintainers update the project and manifest versions together, record changes in CHANGELOG.md and tag the reviewed main commit as vX.Y.Z. A matching tag publishes the tested ZIP and checksum.
