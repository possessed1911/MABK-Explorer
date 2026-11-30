# `.mabk` Backup Format Specification

This document describes the proprietary `.mabk` container format created by **Lenovo Software Fix** (formerly *LMSA* / *Rescue and Smart Assistant*), as implemented in `MabkLib.cs`.

---

## 1. High-Level File Layout (V3)

```text
+-------------------------------------------------------------------+ 0x00
| 48-byte Header (3 x 16-byte AES blocks, constant across backups)  |
+-------------------------------------------------------------------+ 0x30 (48)
| Encrypted File Stream Chunks                                      |
|   Each file stream is split into 1596-byte plaintext chunks,      |
|   prefixed with 4-byte int32 length, zero-padded to 1600 bytes,   |
|   and encrypted with AES-CBC + PKCS#7 -> 1616 bytes per chunk.    |
+-------------------------------------------------------------------+ ResourceInfoOffset
| Encrypted BackupResource JSON Headers                             |
|   One AES-CBC encrypted JSON object per resource (padded to 16n). |
+-------------------------------------------------------------------+ EOF - pwBlockSize - 1616 - il
| Encrypted BackupStorageIndex JSON Array (`il` bytes)              |
+-------------------------------------------------------------------+ EOF - pwBlockSize - 1616
| Encrypted BackupStorageHead (1616 bytes)                          |
|   [4-byte int32 len][{"il": <IndexByteLength>}][spaces to 1600]   |
+-------------------------------------------------------------------+ EOF - pwBlockSize
| PWInfo Trailer (`pwBlockSize` = 1 byte if 0x00, 97 bytes if 0x01) |
+-------------------------------------------------------------------+ EOF
```

> **Note**: `.mabk` does **not** compress file data and does **not** store per-file checksums (CRC32/MD5/SHA).

---

## 2. Stream Chunking & Why `Stored Size > Size`

Each file's plaintext stream is divided into blocks of up to **1,596 bytes**:

1. `4 bytes`: little-endian `int32` valid payload length (`0..1596`)
2. `1596 bytes`: payload bytes (zero-padded if shorter)
3. **1,600 bytes** total plaintext → AES-CBC with PKCS#7 padding adds a full **16-byte** padding block → **1,616 bytes** ciphertext per chunk.

Formula for stored byte length:
- **Chunked stream** (`chunked = true`):
  $$\text{chunks} = \left\lceil \frac{\text{plainLen}}{1596} \right\rceil, \quad \text{storedLen} = \text{chunks} \times 1616$$
- **Non-chunked metadata block** (`chunked = false`):
  $$\text{storedLen} = \left(\left\lfloor \frac{\text{plainLen}}{16} \right\rfloor + 1\right) \times 16$$

Because of the 4-byte chunk header + 16-byte PKCS#7 padding per 1,596 bytes (~1.25% overhead) and minimum 1,616-byte allocation for small files (e.g. SMS JSONs, vCards), `Stored Size` is always slightly larger than `Size`.

---

## 3. Encryption & Password Protection

- **Cipher**: AES-CBC, 128-bit block size, PKCS#7 padding.
- **Unpassworded backups** (trailing byte `0x00`, `pwBlockSize = 1`):
  - Uses Software Fix's default AES-256 key (32 bytes) and 16-byte IV.
  - Software Fix normally fetches these at runtime from `https://lsa.lenovo.com/Interface/common/getEncryptionData.jhtml` (RSA-encrypted with the server's public key, requiring a Lenovo ID JWT).
- **Password-protected backups** (trailing byte `0x01`, `pwBlockSize = 97`):
  - Last 97 bytes: `[16-byte Salt][16-byte IV][64-byte SHA-512(derivedKey)][1-byte 0x01]`.
  - Key derivation: `PBKDF2-HMAC-SHA1` (`Rfc2898DeriveBytes`) with 1,000 iterations over UTF-8 password bytes and the 16-byte salt → 32-byte AES key.

---

## 4. JSON Structures

### `BackupStorageHead`
```json
{"il": 172272}
```
- `il`: Byte length of the encrypted `BackupStorageIndex` array immediately preceding `BackupStorageHead`.

### `BackupStorageIndex` Entry
| Key | Type | Meaning |
| :--- | :--- | :--- |
| `id` | `int` | Unique resource ID |
| `pd` | `int` | Parent resource ID (`0` for top-level categories) |
| `ro` | `long` | Offset of resource JSON relative to `ResourceInfoOffset` |
| `rl` | `long` | Plaintext byte length of resource JSON |
| `rso` | `long` | Absolute file offset of the encrypted stream (already includes the 48-byte header) |
| `rsl` | `long` | Plaintext byte length of the associated stream (`0` for folders/metadata) |

### `BackupResource` Entry
| Key | Type | Meaning |
| :--- | :--- | :--- |
| `id` | `int` | Resource ID |
| `pd` | `int` | Parent ID |
| `n` | `string` | Optional name |
| `v` | `string` | Value (JSON for `BackupInfo`, item count for category roots, Android path for files, `"1"` for SMS/CallLog/Contact items) |
| `t` | `string` | Tag (`"file"` or category GUID) |
| `ass` | `long` | Associated stream size (plaintext bytes) |
| `attr` | `object` | Optional attributes (`CreateDateTime`, `LastModifyDateTime` in `yyyy-MM-dd HH:mm:ss`) |

---

## 5. Known Category GUIDs

| GUID | Category | Stream Payload Format |
| :--- | :--- | :--- |
| `{AF7750C4-A38C-400F-9A9C-5C3DAC0CA829}` | Backup Info | No stream; `v` holds JSON (`ModelName`, `AndroidVersion`, `BackupDateTime`, `Notes`, etc.) |
| `{C6E1253A-3ED6-41EF-B37B-454EA43CF0A4}` | SMS | UTF-8 JSON per message (`date` in Unix ms, `address`, `body`, `type`) |
| `{89D4DB68-4258-4002-8557-E65959C558B3}` | Call Logs | UTF-8 JSON per call (`date` in `yyyy/MM/dd HH:mm:ss`, `contact`, `callType`, `duration`) |
| `{5A60E6A0-35DE-4EA5-926E-96C15B54DDF6}` | Contacts | UTF-8 vCard (`.vcf`, `VERSION:4.0`, `FN:`, `TEL:`, etc.) |
| `{580C48C8-6CEF-4BBB-AF37-D880B349D142}` | Files / Downloads | Raw file bytes; `v` holds Android path |
| `{773D71F7-CE8A-42D7-BE58-5F875DF58C16}` | Images | Raw image bytes; `v` holds Android path |
| `{242C8F16-6AC7-431B-BBF1-AE24373860F1}` | Audio | Raw audio bytes; `v` holds Android path |
| `{8BEBE14B-4E45-4D36-8726-8442E6242C01}` | Videos | Raw video bytes; `v` holds Android path |
