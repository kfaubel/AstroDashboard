# Astrophotography Dashboard

A C# WPF application for scanning and analyzing astrophotography data from FITS files organized in a hierarchical directory structure.

## Features

- **Hierarchical Project Structure**: Browse telescope → project → night organization
- **Exposure Summary**: View filter-specific exposure statistics with sorting
- **Toggle Date Visibility**: Show/hide dates in the summary by default
- **Filter Statistics**: L, R, G, B, S, H, O filters with automatic grouping
- **Exposure Time Calculations**: Automatically parse and sum exposure times from filenames
- **RMS/HFR Metrics**: Parses RMS and HFR values from FITS filenames and shows averages
- **Subtotals & Grand Totals**: Per-filter totals and complete session totals

## Project Architecture

AstroDashboard is a .NET 8 WPF application using the MVVM pattern:

- `MainViewModel` owns the multi-root scan state and tree hierarchy.
- `DirectoryScanner` parses the storage/telescope/project/Data/NIGHT/FITS structure.
- `PathStateService` persists local preferences and configured storage-directory paths.
- The settings dialog maintains an ordered list of storage roots.
- The display hierarchy is **Storage -> Telescope -> Project -> Filter/Night**.
- The application watches configured roots for file-system changes and triggers a debounced refresh when changes are detected.
- For watcher-triggered updates, the app refreshes structure first so renamed/moved rows appear quickly, then fills in detailed metrics and sizes.
- A periodic fallback refresh runs every minute to recover from missed file-system events.
- At startup and manual refresh, the app first loads Storage, Telescope, and Project structure immediately, then fills in detailed metrics and night rows.
- The main window shows separate night rows for each frame folder: LIGHT is named by night only; DARK, BIAS, and FLAT append their folder names.
- Skeleton rows are replaced by detailed rows after the full scan; auto-refresh never downgrades the tree back to skeleton values.
- The main window rebuilds after each project's detail scan so project values appear progressively.

## Capture Sync Mappings

- Open **Settings** and add one or more source-to-destination directory mappings.
- A source root is expected to contain `yyyy-MM-dd/<target>/Data/NIGHT-yyyy-MM-dd/<frame-type>`.
- Supported frame folder names are `LIGHT`, `DARK`, `BIAS`, and `FLAT`.
- Click **Sync** to copy missing supported frame folders to `<destination>/<target>/Data/<night>/<type>`.
- Existing destination type folders are skipped, preserving files that have been culled after a previous Sync.
- Before copying starts, the Sync window previews each planned copy (including file count) and provides **Proceed** or **Cancel**.
- The Sync window opens immediately and first shows a short **Calculating...** phase while it builds the copy list and total data size.
- The heading shows `Ready to copy <n> folder(s) (<size>)` before you proceed.
- The preview grid includes a left **Copy** checkbox column (default checked), plus **Select All** / **Select None** controls; only checked rows are copied.
- During copy, the window shows current file activity, file-level progress, a lightweight ETA, and folder/error counts.
- Files and nested directories are copied only as part of a destination folder that did not already exist.

## Building the Application

### Prerequisites
- .NET 8.0 SDK or later

### Build Instructions

```bash
cd C:\Users\ken\Development\AstroDashboard
dotnet build
```

### Running the Application

**Option 1: From command line with path argument**
```bash
dotnet run -- "C:\path\to\data"
```

**Option 2: From command line without arguments (uses current directory)**
```bash
dotnet run
```

**Option 3: Run the compiled executable**
```bash
.\bin\Debug\net8.0-windows\AstroDashboard.exe "C:\path\to\data"
```

**Option 4: From the GUI**
1. Run the application
2. Enter the path in the text box at the top
3. Click "Refresh"

## Application Updates

- AstroDashboard checks GitHub Releases at startup by default.
- Use **Check for Updates** to check manually at any time.
- When a newer release is found, the app asks before downloading.
- The downloaded Windows installer is verified against the asset size and launched with a restart-not-recommended option.
- Startup checks can be disabled in Settings.

## Release Scripts

This repository includes two release helpers in the project root:

- `release.cmd` for quick usage from Command Prompt
- `release.ps1` for full control in PowerShell
- `release.sh` for Bash shells (Git Bash, WSL, etc.)

Both scripts update the version in `AstroDashboard.csproj`, commit the change, create a Git tag, and push the current branch and tag.

When the tag is pushed, GitHub Actions workflow `.github/workflows/release.yml` is triggered automatically and performs a Release publish build.

Release workflow outputs:

- A Release build for `win-x64`
- A zipped package: `AstroDashboard-vX.Y.Z-win-x64.zip`
- An installer executable: `AstroDashboard-Setup-X.Y.Z.exe`
- A GitHub Release entry with release notes and attached zip asset

The workflow also supports manual runs (`workflow_dispatch`) with an option to include or skip installer generation.

### Quick Release (CMD)

```bat
release.cmd
```

Default bump type is `patch`.

To choose the bump type:

```bat
release.cmd major
release.cmd minor
release.cmd patch
```

### PowerShell Release

```powershell
.\release.ps1 -BumpType patch
```

### Bash Release

```bash
./release.sh patch
./release.sh minor
./release.sh major
```

The Bash wrapper accepts exactly one parameter and forwards it to `release.ps1`.

Supported bump types:

- `major`
- `minor`
- `patch`

Optional parameters:

```powershell
.\release.ps1 -BumpType minor -ProjectFile AstroDashboard.csproj -DefaultVersion 0.1.0
```

Notes:

- If `<Version>` is missing in the project file, the script adds it using `DefaultVersion` before bumping.
- The script also sets `<AssemblyVersion>` and `<FileVersion>` to `x.y.z.0`.
- The script runs a local `dotnet build -c Release` validation before commit/tag/push.
- You will be prompted to confirm before changes are applied.

### Building the Installer Locally (Optional)

```powershell
dotnet publish AstroDashboard.csproj -c Release -r win-x64 --self-contained false -o publish
"C:\Program Files (x86)\Inno Setup 6\ISCC.exe" "/DMyAppVersion=1.2.3" installer.iss
```

Installer output path:

- `installer-output/AstroDashboard-Setup-X.Y.Z.exe`

## Directory Structure

The application expects data organized as follows:

```
RootDirectory/
├── Telescope1/
│   ├── ProjectA/
│   │   └── Data/
│   │       ├── NIGHT_2026-06-10/
│   │       │   └── LIGHT/
│   │       │       └── 2026-06-10_03-01-05_L_RMS_7.78_HFR_1.84_ECC_0.77_FWHM_5.78_Stars_479_100_120.00s_-10.00C_0202.fits
│   │       └── NIGHT_2026-06-11/
│   │           └── LIGHT/
│   │               └── 2026-06-11_02-30-00_R_RMS_6.45_HFR_1.56_ECC_0.82_FWHM_5.12_Stars_498_110_60.00s_-10.00C_0301.fits
│   └── ProjectB/
│       └── Data/
│           └── ...
└── Telescope2/
    └── ProjectC/
        └── Data/
            └── ...
```

## FITS Filename Format

The application parses FITS filenames using this pattern:
```
YYYY-MM-DD_HH-MM-SS_[FILTER]_..._[EXPOSURE]s_.._.fits
```

Example:
```
2026-06-10_03-01-05_L_RMS_7.78_HFR_1.84_ECC_0.77_FWHM_5.78_Stars_479_100_120.00s_-10.00C_0202.fits
```

- **Date**: `2026-06-10` (extracted from filename)
- **Filter**: `L` (single letter: L, R, G, B, S, H, or O)
- **Exposure**: `120.00s` (parsed as seconds, converted to minutes in display)
- **RMS**: token value after `RMS` (for example, `RMS_7.78`)
- **HFR**: token value after `HFR` (for example, `HFR_1.84`)

## UI Layout

### Single Summary Window
- One hierarchical tree that combines folder structure and summary data
- Hierarchy: Telescope → Project → Filter → Night
- Columns: **Name**, **Files**, **Minutes**
- Added metrics column: **Avg RMS / HFR** (shown for project/target, filter, and night rows)
- Added project and night folder size in GB, shown in the **Size (GB)** column
- Files and minutes are right-aligned for easy comparison
- Project rows are bold
- Project names show a trailing `★` when the project folder contains visible subfolders besides `Data`

### Toolbar
- **Browse Button**: Pick a top-level directory
- **Text Box**: View or edit the root directory path
- **Refresh Button**: Re-scan the entered directory
- Last selected top-level directory is restored on next app launch

## Test Data

A sample test directory structure has been created at:
```
C:\Users\ken\Development\AstroDashboard\TestData\
```

With test FITS files in:
```
TestData/Telescope1/ProjectA/Data/NIGHT_2026-06-10/LIGHT/
```

To test the application:
1. Run the application
2. Enter `C:\Users\ken\Development\AstroDashboard\TestData` in the text box
3. Click "Refresh"

## How It Works

1. **Directory Scanning**: Recursively searches for `Data` folders
2. **Path Extraction**: Extracts telescope and project names from directory paths above `Data`
3. **Night Parsing**: Finds `NIGHT_YYYY-MM-DD` folders within `Data`
4. **File Parsing**: Scans `LIGHT` subdirectories for `.fits` files
5. **Regex Matching**: Parses filename patterns to extract date, filter, and exposure time
6. **Aggregation**: Groups data by filter and date for summary display
7. **Sorting**: Displays results sorted by filter, then by date

## Data Ignored

Files that don't match the expected filename pattern are silently ignored. Only properly formatted FITS files are included in the summary.

## Troubleshooting

### No data appears
- Verify the directory path exists and contains the expected structure
- Check that FITS files follow the correct naming pattern
- Ensure `Data` and `NIGHT_YYYY-MM-DD` directories are properly named

### Exposure time seems wrong
- Verify that the exposure time in the filename is in the format `###.##s` (e.g., `120.00s`)
- Check that the exposure time appears after the filter letter

### Files not found
- Ensure `.fits` extension is lowercase
- Verify that FITS files are in `Data/NIGHT_YYYY-MM-DD/LIGHT/` structure

## Dependencies

- .NET 8.0 Windows Desktop
- System.Collections
- System.IO
- WPF Framework
