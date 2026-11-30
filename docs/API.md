# `MabkLib.dll` API Reference

`MabkLib.dll` provides a self-contained .NET Framework 4.x API (namespace `MabkLib`) for reading, hashing, extracting, and appending files to `.mabk` backups.

---

## Core Types

### `MabkArchive : IDisposable`
Opens and reads/modifies `.mabk` archives.

```csharp
public MabkArchive(string path, byte[] key = null, byte[] iv = null)
```
- Opens `path` read-only. Uses `MabkCrypto.DefaultKey` / `DefaultIV` if omitted.
- **Properties**:
  - `FilePath` (`string`), `FileSize` (`long`)
  - `IsPasswordProtected` (`bool`), `CanRead` (`bool`)
  - `ResourceInfoOffset` (`long`), `IndexCount` (`int`)
- **Methods**:
  - `bool CheckPassword(string password)` — Unlocks a password-protected V3 archive.
  - `List<MabkResource> LoadAllResources()` — Decrypts and returns all resource metadata entries.
  - `long GetPackedSize(int resourceId)` — Returns the encrypted byte size stored in the `.mabk` file.
  - `void CopyStreamTo(int resourceId, Stream dest)` — Streams and decrypts a resource directly to `dest`.
  - `byte[] ReadResourceBytes(int resourceId)` — Returns the decrypted bytes of a resource.
  - `uint ComputeStreamCrc32(int resourceId, CancellationToken ct)` — Computes IEEE 802.3 CRC32 in streaming fashion without writing temp files.
  - `static void AddFiles(string mabkPath, List<MabkFileToAdd> filesToAdd, byte[] key = null, byte[] iv = null, string password = null, Action<int, int, string> onProgress = null)` — Appends new files to an existing `.mabk` archive and rewrites the metadata/index tail.

---

### `MabkCrypto`
- `KeyCachePath` (`string`) — `keys.json` beside the executables (`AppDomain.CurrentDomain.BaseDirectory`)
- `bool TryLoadCachedKeys(out byte[] key, out byte[] iv)` — Loads from `MABK_AES_KEY`/`MABK_AES_IV` env vars or `KeyCachePath`
- `void SaveCachedKeys(byte[] key, byte[] iv)` — Writes keys to `KeyCachePath`
- `DefaultKey` (`byte[]`) / `DefaultIV` (`byte[]`) — Cached key/IV (or `null` if not cached)
- `long GetEncryptByteLength(long plaintextByteLength, bool chunked)`
- `byte[] DecryptAesCbc(byte[] cipher, byte[] key, byte[] iv)`
- `byte[] EncryptAesCbc(byte[] plain, byte[] key, byte[] iv)`

---

### `MabkCrc32`
- `uint Update(uint crc, byte[] buf, int offset, int count)`
- `uint Compute(byte[] data)`

---

### `MabkResource` & `MabkFileToAdd`
- `MabkResource`: `Id`, `ParentId`, `Name`, `Value`, `Tag`, `AssociatedStreamSize`, `Attributes` (`Dictionary<string, string>`).
- `MabkFileToAdd`: `LocalPath`, `AndroidPath`, `CategoryTag` (optional), `Created`, `Modified`.

---

### `LenovoKeyFetcher`
```csharp
public static bool FetchKeysViaLogin(CancellationToken ct, out byte[] aesKey, out byte[] aesIV)
```
Temporarily registers `HKCU\Software\Classes\SoftwareFix` pointing to `Assembly.GetEntryAssembly().Location --callback "%1"`, opens the Lenovo ID OAuth login URL in the default browser, catches the callback token, and fetches/RSA-decrypts `AESKey` and `AESIV` from `lsa.lenovo.com`.

---

## Examples

### C#
```csharp
using System.IO;
using System.Threading;
using MabkLib;

using (var archive = new MabkArchive(@"C:\ProgramData\RSA\Backup\backup.mabk")) {
    foreach (var res in archive.LoadAllResources()) {
        if (res.AssociatedStreamSize > 0) {
            uint crc = archive.ComputeStreamCrc32(res.Id, CancellationToken.None);
            // ...
        }
    }
}
```

### PowerShell
```powershell
[System.Reflection.Assembly]::LoadFrom((Resolve-Path '.\MabkLib.dll')) | Out-Null
$archive = New-Object MabkLib.MabkArchive('C:\ProgramData\RSA\Backup\backup.mabk')
$resources = $archive.LoadAllResources()
$resources.Count
$archive.Dispose()
```
