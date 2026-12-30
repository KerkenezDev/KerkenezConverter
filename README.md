# Kerkenez Converter

<p align="left">
  <img src="assets/KerkenezConverter.png" alt="Kerkenez Converter" width="96" />
</p>

Local-first desktop and CLI file conversion suite for Windows (.NET 10, MIT).

## Architecture

- `src/Kerkenez.Converter.Core` (`net10.0-windows10.0.19041.0`) — Shared engines, tool definitions, batch runner, dependency detection, and GitHub Release CLI installer/updater (no UI code).
- `src/Kerkenez.Converter.Cli` (`kconv.exe`) — Thin CLI over `Core` built with `System.CommandLine` (`2.0.16`).
- `src/Kerkenez.Converter.App` (`KerkenezConverter.exe`) — Thin WPF MVVM Fluent desktop shell (`ThemeMode="System"`, `CommunityToolkit.Mvvm`).
- `tests/Kerkenez.Converter.Tests` — Unit, architecture boundary, repository compliance, and CLI tests (`xUnit`).

## Separate Release Binaries

`KerkenezConverter.exe` and `kconv.exe` are built at the same time and published together in the same GitHub Release as **separate** framework-dependent single-file executables (`--self-contained false`, `-p:PublishSingleFile=true`, `-p:IncludeNativeLibrariesForSelfExtract=true`).

- The desktop app includes an install/update action (and `KerkenezInstaller` uses the same layout) that downloads `kconv.exe` directly from GitHub Releases into `%LOCALAPPDATA%\Programs\Kerkenez\bin\kconv.exe` and registers it on user `PATH`.
- Distribution artifacts are built and published exclusively via GitHub Actions (`.github/workflows/release.yml`).

## Install & Uninstall (`KerkenezInstaller` Compatible)

```powershell
# Install / update via KerkenezInstaller
KerkenezInstaller --install KerkenezConverter
KerkenezInstaller --update KerkenezConverter

# Desktop app uninstall (also wired to Windows Settings -> Apps)
KerkenezConverter.exe --uninstall
KerkenezConverter.exe --uninstall --quiet
KerkenezConverter.exe --uninstall --keep-data --keep-cli

# Companion CLI uninstall (preserves sibling Kerkenez CLIs in Programs\Kerkenez\bin)
kconv --uninstall --dry-run --json
kconv uninstall --quiet [--keep-data] [--keep-cli]
```

Startup automatically registers/heals `HKCU\Software\Microsoft\Windows\CurrentVersion\Uninstall\KerkenezConverter` (`Publisher = KerkenezDev`, `DisplayIcon = <exePath>,0`, `UninstallString`, `QuietUninstallString`) and heals existing Start Menu / Desktop shortcuts without recreating shortcuts you removed.

## Development

```powershell
dotnet restore KerkenezConverter.slnx
dotnet build KerkenezConverter.slnx -c Release --no-restore -warnaserror
dotnet test tests/Kerkenez.Converter.Tests/Kerkenez.Converter.Tests.csproj -c Release --no-build
dotnet run --project src/Kerkenez.Converter.Cli/Kerkenez.Converter.Cli.csproj -c Release --no-build -- info --json
```

## License

MIT — see [LICENSE](LICENSE) and [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md).
