# ATISPlugin

Support for up to four ATIS in [vatSys](https://virtualairtrafficsystem.com/).

Note VATSIM code of conduct C7(a): A controller may make no more than four additional connections to the VATSIM Network to provide an airport voice ATIS at facilities which have an ATIS in real life.

#### Installation

This plugin is included by default in the Australia and Pacific profiles.

Install using the [vatSys Launcher](https://github.com/badvectors/vatSysLauncher).

#### Messages from other plugins

Other vatSys plugins can open the editor, and more, with vatSysToolbox messages. See [docs/plugin-messages.md](docs/plugin-messages.md).

#### Building

The plugin uses [vatSysToolbox](https://github.com/YuKitsune/vatSysToolbox), which comes from GitHub Packages. GitHub Packages needs a token even to read a package, so add one once to your own NuGet settings (not to the repository):

1. On GitHub, make a classic personal access token (Settings > Developer settings > Personal access tokens > Tokens (classic)) with only the `read:packages` scope.
2. In PowerShell, run:

   ```powershell
   dotnet nuget add source "https://nuget.pkg.github.com/YuKitsune/index.json" --name "YuKitsune" --username "YOUR_GITHUB_USERNAME" --password "YOUR_TOKEN"
   ```

The build merges the toolbox into `ATISPlugin.dll`, so it doesn't ship as a separate file.

The release workflow reads the token from the `TOOLBOX_PACKAGES_TOKEN` repository secret.
