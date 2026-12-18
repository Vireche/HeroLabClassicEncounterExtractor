# Hero Lab Classic Encounter Extractor

Windows tools for extracting encounter portfolios from Hero Lab Classic libraries,
converting supported portfolios for Hero Lab Online (HLO), and uploading them to
an HLO campaign.

**The uploader is experimental.** Single-file and nested two-file imports have
been tested, but HLO can change its interface and imports can fail or require
further adjustments. Start with a test campaign and check results manually.

## Requirements

- 64-bit Windows, the .NET 8 Desktop Runtime, and the WebView2 Runtime.
- For conversion of protected portfolios: a licensed 64-bit Hero Lab Classic 8.9h
  session running with Pathfinder loaded. The converter checks the installed
  executable against the supported versions. Extraction alone does not require
  Classic to be running.
- For uploading: a Hero Lab Online account and an appropriate Pathfinder 1
  campaign, with the necessary content available to the account.
- For building: the .NET 8 SDK and the .NET Framework compiler included with
  Windows. The build restores the WebView2 package.

## Releases

Publishing a GitHub release runs the Windows build and tests, then attaches
`HeroLabClassicEncounterExtractor-windows-x64.zip` to the release. Extract the
entire archive and run the applications from its `artifacts` folder; keep the
files and subfolders together. The runtime and Classic requirements above still
apply. The automated tests do not include licensed Hero Lab content.

## Build

Run `build.cmd` from the project directory. It builds the converter helpers and
publishes the extractor and uploader under `artifacts`. The applications are
framework-dependent; install the runtimes above on machines where they run.

Run tests with `dotnet test HeroLabClassicEncounterExtractor.slnx -c Release`.
For an additional real-library check, set `HLC_TEST_LIBRARY` to an `.hl` path.
To exercise protected conversion, also set `HLC_CONVERSION_TEST_LIBRARY` and
`HLC_CONVERSION_TEST_ENTRY` (the entry's exact library-relative path), run
Classic with the appropriate license, and copy `HlcConvert.exe` and
`Decoder32.exe` from `artifacts` into
`tests\HlcExtractor.Gui.Tests\bin\Release\net8.0-windows` before running the
tests. These optional checks require locally licensed content; none is included.

## Extract and convert

Run `artifacts\HlcExtractor.exe`. Enter the full path to an `.hl` file or the
name of an installed library, and select a **new**, non-existing output folder
whose parent already exists. Leave conversion checked to convert the portfolios
for HLO, or uncheck it to extract the original portfolios. The extractor preserves
the library's folder hierarchy and verifies each entry's size and checksum.

Conversion uses the locally installed Classic executable and its running licensed
session. Be sure to have Herolab running and the pathfinder game system loaded
The helper copies a required routine from the verified executable at
runtime; that routine is not included in this project. Check
`conversion-report.txt` for failures. Conversion and HLO compatibility are not
guaranteed for all libraries, characters, or Classic versions. Keep your
originals and verify imported characters.

## Upload (experimental)

Run `artifacts\uploader\HloUploader.exe`, sign in within the embedded browser,
open a Pathfinder 1 campaign's Prepared Encounters page or folder, and select the
root directory containing converted `.por` files. The uploader attempts to
recreate its subfolders and import the portfolios into encounters. It asks for a
shorter name when an encounter name is 50 characters or longer, and asks whether
to skip existing encounters rather than overwriting them. Do not navigate or
interact with the embedded browser while an upload is in progress.

Example of an imported folder hierarchy in HLO's Prepared Encounters:

![Prepared Encounters showing an imported chapter and its nested folders](docs/prepared-encounters-example.png)

The uploader keeps a local job journal in
`%LOCALAPPDATA%\HlcEncounterUploader\jobs`. If an upload is interrupted, inspect
the campaign and journal before attempting recovery: a partially created
encounter or import may already exist. Do not remove or edit the journal without
understanding the state of the corresponding encounter. The embedded browser
profile is stored locally under `%LOCALAPPDATA%\HlcEncounterUploader\browser`.

## License and attribution

The project is licensed under GPL-2.0-only; see [LICENSE](LICENSE). The Greenleaf
decoder is based on `archivelib` 0.2.0 by Opal Symes, also GPL-2.0-only; its
license is included in [ARCHIVELIB-LICENSE.md](ARCHIVELIB-LICENSE.md). The decoder
includes fixes for position-table traversal and resetting lookup tables.

Hero Lab and its content are not included. Use this software and any extracted or
converted content only within your applicable licenses and permissions.
