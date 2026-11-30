# MABK Explorer

A standalone, zero-dependency **7-Zip-style GUI**, **CLI**, and **.NET library** for opening, browsing, verifying, extracting, and modifying `.mabk` Android backup archives created by **Lenovo Software Fix** (formerly *Lenovo Moto Smart Assistant / Rescue and Smart Assistant / LMSA*).

Built on .NET Framework 4.x using only built-in Windows/.NET libraries — no Lenovo software installation or third-party DLLs required.

---

## Components

| File | Description |
| :--- | :--- |
| `MabkExplorer.exe` | 7-Zip-style Windows Forms GUI archive explorer |
| `mabk.exe` | Command-line tool (`list`, `extract`, `add`) |
| `MabkLib.dll` | Self-contained `.mabk` reader/writer/crypto library |
| `build.ps1` | One-command build script using built-in `csc.exe` |

---

## Features

- **First-Run Key Cache (Offline Afterwards)**: On first use with a non-passworded backup, sign in once via **Login (Refresh Keys)** (or `--login` in CLI) to fetch `AESKey`/`AESIV` from Lenovo's API via `SoftwareFix://callback`. Keys are cached locally in `keys.json` beside the executables using the existing `AesKeyBase64` and `AesIVBase64` properties; the file is written with readable two-space indentation (or keys may be supplied via `MABK_AES_KEY` / `MABK_AES_IV` environment variables), so all subsequent runs work 100% offline.
- **Password-Protected Backups**: Supports V3 password-protected `.mabk` archives via PBKDF2-HMAC-SHA1 + SHA-512 verification.
- **Optional Lenovo ID Key Refresh**: Includes a **Login (Refresh Keys)** button (and `--login` CLI flag / automatic fallback) that temporarily registers `SoftwareFix://callback`, opens Lenovo ID OAuth in your browser, and caches `AESKey`/`AESIV` from Lenovo's API to `keys.json` beside the executables.
- **7-Zip-Style GUI (`MabkExplorer.exe`)**:
  - Folder tree (`Storage\`, `Contacts\`, `SMS\`, `CallLogs\`) and sortable file list (`Name`, `Size`, `Stored Size`, `CRC32`, `Type`, `Modified`, `Created`).
  - Live filter (`Ctrl+F`), `Up` / `Backspace` navigation, and **Backup Info** dialog (`Ctrl+I` or **Info** button) showing parsed `backup_info.json` fields and category totals.
  - Virtual `backup_info.json` and `metadata.json` visible directly at the archive root.
  - Double-click any file to extract a preview to `%TEMP%\MabkExplorer_Preview\` and open it with its default Windows app.
  - **Streaming CRC32**: Computes IEEE 802.3 CRC32 hashes lazily in the background for the active folder without writing temp files.
  - **Accurate Timestamps**: Displays and restores `CreateDateTime` / `LastModifyDateTime` for `Storage\`, JSON `"date"` for `SMS\` and `CallLogs\`, and vCard `REV:` (or backup date) for `Contacts\`.
  - **Extract Selected / Extract All**: Reconstructs original Android paths (`Storage\...`), vCard contact names (`<FN>_<Id>.vcf`), JSON logs, and file timestamps.
  - **Add Files**: Add individual files or entire folders via **Add Files...** or **drag-and-drop**.

---

## GUI Usage

1. **Open an archive**:
   - Launch `MabkExplorer.exe` and press `Ctrl+O` (or click **Open...**),
   - Drag and drop a `.mabk` file onto `MabkExplorer.exe` or onto the open window, or
   - Pass the path as an argument:
     ```powershell
     .\MabkExplorer.exe "C:\ProgramData\RSA\Backup\backup.mabk"
     ```
2. **Add files by drag-and-drop**:
   - While an archive is open, drag any non-`.mabk` files or folders onto the window to add them into the currently open virtual folder.
3. **Keyboard shortcuts**:
   - `Ctrl+O` — Open `.mabk` file
   - `Ctrl+F` — Focus filter box
   - `Ctrl+I` — Open Backup Info dialog
   - `Backspace` — Go up one folder

---

## CLI Usage (`mabk.exe`)

```powershell
# List archive summary and categories
.\mabk.exe list "C:\ProgramData\RSA\Backup\backup.mabk"

# List with per-file CRC32, real size, and stored size
.\mabk.exe list "C:\ProgramData\RSA\Backup\backup.mabk" --crc

# Extract entire archive (preserving folders, filenames, and timestamps)
.\mabk.exe extract "C:\ProgramData\RSA\Backup\backup.mabk" ".\extracted"

# Extract only matching paths/names
.\mabk.exe extract "C:\ProgramData\RSA\Backup\backup.mabk" ".\extracted" --filter "WhatsApp Images"

# Add files or folders into an archive
.\mabk.exe add "backup.mabk" "photo.jpg" "notes.txt" --dest "/storage/emulated/0/Download"
```

### Common CLI Flags
- `--password <pw>` / `-p <pw>` — Password for password-protected V3 `.mabk` backups
- `--login` — Fetch `AESKey` and `AESIV` via Lenovo ID OAuth login
- `--filter <substr>` / `-f <substr>` — Filter extracted entries by path/name substring (`extract`)
- `--dest <androidDir>` / `-d <androidDir>` — Target Android folder (`add`, default `/storage/emulated/0/Download`)
- `--crc` — Compute and print per-file CRC32 (`list`)

---

## Building from Source

Requires Windows with .NET Framework 4.x (`C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe`) and PowerShell:

```powershell
pwsh -NoProfile -File .\build.ps1
```

This compiles `MabkLib.dll`, `MabkExplorer.exe`, and `mabk.exe`.

---

## Documentation

- [docs/FORMAT.md](docs/FORMAT.md) — Reverse-engineered `.mabk` container, encryption, chunking, and metadata format
- [docs/API.md](docs/API.md) — `MabkLib.dll` public API reference and C#/PowerShell examples
- [LICENSE.md](LICENSE.md) — MIT License
- [THIRDPARTY.md](THIRDPARTY.md) — Third-party notices, standards, and trademark attributions

---

## Credits & Disclaimer

- Format analysis and clean-room implementation (`MabkLib.cs`, `MabkExplorer.cs`, `mabk.cs`) developed for interoperability and personal backup recovery.
- This project is **not affiliated with, endorsed by, or sponsored by Lenovo Group Limited or Motorola Mobility LLC**. All trademarks belong to their respective owners; see [THIRDPARTY.md](THIRDPARTY.md).
