# FilesUpdater

I started FilesUpdater to see how quickly I could install, update, and repair a game. It includes a command-line tool that packages the game files and a desktop client that syncs an installation from an HTTP server or CDN.

## How it works

`FilesCompiler` builds a manifest (`snapshot.upack`) and compresses each file with Zstandard. Large files are split into fixed-size 99.5 MiB chunks. `FilesUpdater` uses the manifest and XXH3 to decide which local files it can keep. If a file is missing or has changed, the client downloads the entire file. For large files, it downloads chunks in parallel and can resume after an interruption.

FilesUpdater is written in C# for .NET 11 (preview) and uses Photino.NET for the desktop UI on Windows and Linux. The client can verify the manifest's ECDSA signature with an embedded public key.

## Usage

Run the following commands from the repository root. Building requires the .NET 11 SDK and three files from the external `CSharp Shared` directory (`AnsiHelper.cs`, `IniReader.cs`, and `Crc32CAlgorithm.cs`).

1. Edit [`FilesUpdater/updater.config.json`](FilesUpdater/updater.config.json). Set `endpoint` to the base URL for the packages, `installPath` to a dedicated game directory, and `proyectName` to a project identifier. The client removes extra files from the managed directory. List save files and other local data under `excludedFiles` or `excludedDirectories`.
2. Package the game and upload the contents of `packages/` to your endpoint, preserving the directory structure.

   ```sh
   dotnet run -c Release --project FilesCompiler -- compile FilesUpdater/updater.config.json ./game ./packages
   ```

3. Use the generated `ecdsa_key.der` as the public key in the repository root and keep `ecdsa.key` private so you can sign future releases. Build and run the client with the embedded configuration.

   ```sh
   dotnet run -c Release --project FilesUpdater
   ```

## Next steps

The planned move to content-defined chunking (CDC) will let the client reuse parts of a file across versions and download only the changed chunks. See [the design notes](ideas/).

## License

[GPL-3.0](LICENSE.md).
