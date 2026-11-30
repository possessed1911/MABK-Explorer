# Third-Party Notices & Attributions

## Runtime Dependencies

**MABK Explorer (`MabkExplorer.exe`, `mabk.exe`, `MabkLib.dll`) has zero third-party or external runtime dependencies.**

It compiles against and runs exclusively on standard **Microsoft .NET Framework 4.x** system assemblies (`mscorlib`, `System`, `System.Drawing`, `System.Numerics`, `System.Web.Extensions`, `System.Windows.Forms`).

---

## Standards & Algorithms Implemented

- **AES-CBC (FIPS 197)** & **PKCS#7 Padding (RFC 5652)** — Provided by `System.Security.Cryptography.Aes`.
- **PBKDF2-HMAC-SHA1 (RFC 2898)** & **SHA-512 (FIPS 180-4)** — Provided by `Rfc2898DeriveBytes` and `SHA512`.
- **RSA PKCS#1 v1.5 (RFC 8017)** — Standard modular exponentiation (`System.Numerics.BigInteger.ModPow`) and `RSACryptoServiceProvider` for optional Lenovo ID API key exchange.
- **CRC32 (IEEE 802.3)** — Clean-room 256-entry lookup table implementation (`MabkCrc32`).

---

## Trademarks & Interoperability Notice

- **Microsoft**, **Windows**, and **.NET Framework** are trademarks of Microsoft Corporation.
- **Lenovo**, **Motorola**, **Software Fix**, **Rescue and Smart Assistant (RSA)**, and **Lenovo Moto Smart Assistant (LMSA)** are trademarks of Lenovo Group Limited and/or Motorola Mobility LLC.
- **7-Zip** is a trademark of Igor Pavlov (referenced solely to describe the familiar two-pane archive-explorer UI style).

This software is an independent clean-room implementation created for interoperability and personal backup data recovery. It is **not affiliated with, endorsed by, or supported by Lenovo or Motorola**.
