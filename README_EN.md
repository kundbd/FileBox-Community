<p align="center">
  <img src="docs/images/filebox.svg" alt="FileBox Logo" width="84" height="84" />
</p>

<h1 align="center">FileBox Community Edition</h1>

<p align="center">
  <strong>“Why create an account just to extract a file?”</strong>
</p>

<p align="center">
  <a href="README.md">简体中文</a> ·
  <a href="https://github.com/kundbd/FileBox-Community/releases">Releases</a> ·
  <a href="docs/FEATURES.md">Features &amp; Limits (ZH)</a> ·
  <a href="docs/BUILD.md">Build &amp; Offline Guide (ZH)</a> ·
  <a href="docs/CLI.md">CLI (ZH)</a> ·
  <a href="docs/TROUBLESHOOTING.md">Troubleshooting (ZH)</a>
</p>

---

**FileBox Community Edition** is a free, open-source, offline-first Windows desktop utility for archive management, local image and document conversion, rule-based file organization, and optional Windows Explorer integration.

- **Free & open source**: No ads, no subscriptions, no paywalls, and no commercial size or count quotas.
- **No accounts, local-first**: No sign-up, login, or device binding. All local features work completely offline. No telemetry or file uploads.
- **Respects your machine**: Never hijacks your default file associations. Context menu integration is opt-in, scoped to the current user, and uninstalls cleanly. No background update checks (links open your browser only when you click them).
- **Self-sufficient build**: Zero private packages, zero proprietary DLLs, zero license servers. Anyone can clone, restore from public NuGet.org, build, test, and maintain the project independently.

## Screenshots

<p align="center">
  <img src="docs/images/minimal-dark-en.png" alt="FileBox Community Edition - Minimal Dark English UI" width="49%" />
  <img src="docs/images/minimal-light.png" alt="FileBox Community Edition - Minimal Light UI" width="49%" />
</p>

<p align="center">
  <img src="docs/images/space-workbench.png" alt="FileBox Community Edition - Space Workbench Theme" width="49%" />
  <img src="docs/images/editorial-workbench.png" alt="FileBox Community Edition - Editorial Theme" width="49%" />
</p>

## Download & Requirements

Download the latest Windows x64 preview packages from [GitHub Releases](https://github.com/kundbd/FileBox-Community/releases):

- **Portable ZIP**: Extract the entire `FileBox` folder and run `FileBox.exe`.
- **Setup EXE**: Per-user installer (no administrator privileges required; Explorer context menu is unchecked by default).
- **`SHA256SUMS.txt`**: Preview builds are currently unsigned—verify the SHA-256 checksum before running.

> **Runtime requirement**: Windows 10/11 x64 and Microsoft **[.NET 10 Desktop Runtime (x64)](https://dotnet.microsoft.com/download/dotnet/10.0)** (required by both `FileBox.exe` and generated self-extracting `.exe` archives). For air-gapped machines, download Microsoft's offline runtime installer in advance or place the extracted runtime inside a local `FileBox\runtime\` folder (see [docs/BUILD.md](docs/BUILD.md)).

## Key Features

- **Archives**: Extract ZIP, RAR/RAR5 (read-only), 7z, TAR, TAR.GZ, TAR.BZ2, TAR.XZ, GZ, BZ2, and XZ. Create ZIP (with optional AES-256 encryption, filename protection, split volumes, or self-extracting `.exe`), non-solid 7z, TAR, TAR.GZ, TAR.BZ2, and GZ. Includes in-app preview, search, selective extraction, ZIP comment preservation, damaged ZIP recovery, UTF-8/GBK filename handling, and zip-bomb / path-traversal / overwrite safety guards.
- **Image & Document Conversion**: Local offline image conversion (PNG, JPEG, BMP, GIF, TIFF—first frame only for multi-frame files, protecting originals) and image-to-PDF merging via Windows imaging components. Optional offline document/spreadsheet/presentation conversion using your locally installed **Microsoft Office** or **LibreOffice**.
- **File Assistant & Local Automation**: Preview-and-confirm local classification rules with in-session undo, local multi-step workflows, task scheduler queue with retry/cancel, folder watching, and opt-in scheduled extraction via Windows Task Scheduler.
- **Desktop Experience**: 12 native WPF themes, Light/Dark modes, Simplified Chinese / Traditional Chinese / English live switching, high-DPI support, drag-and-drop, system tray, floating drop widget, and offline Help Center.
- **CLI**: Non-interactive `--archive create | check | extract | recover` with `--json` output for scripting.

## Building from Source

Requires Windows x64, Git, and [.NET SDK 10.0.405 x64](https://dotnet.microsoft.com/download/dotnet/10.0) (pinned in [global.json](global.json)):

```powershell
git clone https://github.com/kundbd/FileBox-Community.git
Set-Location FileBox-Community
dotnet restore FileBox.sln --locked-mode --configfile NuGet.Config
dotnet build FileBox.sln -c Debug --no-restore
dotnet test src/UnZipTool.Tests -c Debug --no-build --no-restore
dotnet run --project src/UnZipTool.App -c Debug --no-build
```

To build Release packages (PowerShell 7.2+; Inno Setup 6 optional for the installer):

```powershell
./scripts/Build-Release.ps1 -PortableOnly
# Or both portable ZIP and setup EXE:
./scripts/Build-Release.ps1
```

## Contributing & Security

- Contributions in English or Chinese are welcome—see [CONTRIBUTING.md](CONTRIBUTING.md).
- To report a security issue privately, see [SECURITY.md](SECURITY.md).
- Release history is tracked in [CHANGELOG.md](CHANGELOG.md).

## License & Third-Party Notices

- Original FileBox code is licensed under the **[MIT License](LICENSE)**.
- Third-party runtime and build dependencies (SharpCompress, SharpZipLib, CommunityToolkit.Mvvm, ModernWpfUI, .NET apphost, Inno Setup, etc.) retain their original copyrights and licenses. See [THIRD_PARTY_NOTICES](THIRD_PARTY_NOTICES) and [licenses/](licenses/) for complete texts.
- Note on RAR: RAR decoding is provided via SharpCompress's UnRAR-derived decoder under its original read-only restrictions. FileBox does not include a RAR encoder and does not relicense third-party restricted code under MIT.
