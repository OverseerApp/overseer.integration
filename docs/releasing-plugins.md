# Releasing an Overseer Server Plugin

This guide explains how to release your Overseer server plugin and make it available to other users.

## Prerequisites

Before releasing your plugin, make sure you have developed and tested it thoroughly. See
[development.md](development.md) for information about developing a plugin.

You will need a GitHub account, as your plugin must exist in a GitHub repository.

## Plugin Release Structure

You can use the
[Overseer Print Guard release workflow](https://github.com/OverseerApp/overseer.print-guard/blob/main/.github/workflows/release.yml)
as an example of how to automate your build process.

### Building Your Plugin

1. Build your C# library in production mode:
   ```bash
   dotnet build -c Release
   ```

2. The build output will be located in your project's `bin/Release` directory.

### Creating a Release Package

1. Create a zip archive containing the build output from your plugin.
2. Place all the build artifacts in the **root** of the zip archive (not in a subdirectory).
3. Include your `plugin.json` manifest in the **root** of the zip archive alongside the assembly.
   Overseer reads the manifest to find the entry point, validate the contract range, and check the
   declared capabilities before loading any code. A package without a manifest will not install.

### Publishing on GitHub

1. Create a new GitHub release in your plugin's repository.
2. Add the zip archive as an artifact to the release.
3. Use semantic versioning for your release tag (e.g., `v1.0.0`).
4. Publish the package's SHA-256 checksum, either in the release body or as a separate asset. The
   reference workflow emits it as `Package SHA-256: <hash>` in the release body:

   ```bash
   sha256sum Overseer.MyPlugin-v1.0.0.zip | cut -d' ' -f1
   ```

## Adding to the Plugin Registry

To make your plugin discoverable and available in Overseer:

1. Create a pull request in the
   [Overseer Plugin Registry](https://github.com/OverseerApp/overseer.plugin-registry) repository.
2. Add an entry with your plugin's `name`, `author`, `description`, `license`, `githubRepository`,
   and the `contract` range your plugin supports (for example `"2"`).
3. Add the `sha256` of the published zip. Overseer verifies the downloaded package against this value
   before extracting it, and a package is never trusted to provide its own checksum.
4. Once your PR is merged, your plugin will be available in Overseer for all users.

```json
{
  "name": "My Plugin",
  "author": "You",
  "description": "What the plugin does.",
  "license": "AGPL-3.0",
  "githubRepository": "https://github.com/you/overseer.myplugin",
  "contract": "2",
  "sha256": "lowercase hex digest of the release zip"
}
```

> Because the checksum is pinned in the registry, re-uploading a release asset requires updating the
> registry entry too. Tag a new version instead of overwriting an existing release.