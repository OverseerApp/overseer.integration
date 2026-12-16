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

### Building and Publishing Your Plugin

1. Publish your C# library in `Release` mode so NuGet runtime dependencies and `.deps.json` are included:
   ```bash
   dotnet publish -c Release -o ./publish
   ```

2. The publish output will be located in the `./publish` directory.

### Creating a Release Package

1. Copy your `plugin.json` manifest (with `.version` matching the release version) into `./publish/plugin.json`.
   Overseer reads the manifest to find the entry point, validate the contract range, and check the
   declared capabilities before loading any code. A package without a manifest will not install.
2. Create a zip archive containing the contents of `./publish` at the **root** of the zip archive (not inside a subdirectory).

### Publishing on GitHub

1. Create a new GitHub release in your plugin's repository using semantic versioning for the tag (e.g., `v1.0.0`).
2. Attach **only one** `.zip` archive as a release asset. Overseer reads the SHA-256 digest that GitHub
   computes for that zip asset and verifies the downloaded package against it before extracting.
3. Optionally include the package's SHA-256 checksum in the release notes for human verification:

   ```bash
   sha256sum Overseer.MyPlugin-v1.0.0.zip | cut -d' ' -f1
   ```

## Adding to the Plugin Registry

To make your plugin discoverable and available in Overseer:

1. Create a pull request in the
   [Overseer Plugin Registry](https://github.com/OverseerApp/overseer.plugin-registry) repository.
2. Add an entry to `plugins.json` with your plugin's `id` (matching `id` in `plugin.json`), `name`,
   `author`, `description`, `license`, `githubRepository`, and the `contract` major version or range
   your plugin supports (for example `"2"`).
3. Once your PR is merged, your plugin will be available in Overseer for all users, and Overseer will
   automatically discover new GitHub releases and verify each release asset's SHA-256 digest from GitHub.

```json
{
  "id": "overseer.myplugin",
  "name": "My Plugin",
  "author": "You",
  "description": "What the plugin does.",
  "license": "AGPL-3.0",
  "githubRepository": "https://github.com/you/overseer.myplugin",
  "contract": "2"
}
```