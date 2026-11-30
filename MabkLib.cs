using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Numerics;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;
using Microsoft.Win32;

namespace MabkLib {
    public static class MabkCrypto {
        public static string KeyCachePath {
            get {
                return Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "keys.json");
            }
        }

        public static bool TryLoadCachedKeys(out byte[] key, out byte[] iv) {
            key = null;
            iv = null;

            string envKey = Environment.GetEnvironmentVariable("MABK_AES_KEY");
            string envIV  = Environment.GetEnvironmentVariable("MABK_AES_IV");
            if (!string.IsNullOrEmpty(envKey) && !string.IsNullOrEmpty(envIV)) {
                try {
                    key = Convert.FromBase64String(envKey.Trim());
                    iv  = Convert.FromBase64String(envIV.Trim());
                    return key.Length > 0 && iv.Length == 16;
                } catch {
                    key = null; iv = null;
                }
            }

            try {
                if (File.Exists(KeyCachePath)) {
                    var js = new JavaScriptSerializer();
                    var dict = js.Deserialize<Dictionary<string, string>>(File.ReadAllText(KeyCachePath, Encoding.UTF8));
                    string kb, ib;
                    if (dict != null && dict.TryGetValue("AesKeyBase64", out kb) && dict.TryGetValue("AesIVBase64", out ib) &&
                        !string.IsNullOrEmpty(kb) && !string.IsNullOrEmpty(ib)) {
                        key = Convert.FromBase64String(kb);
                        iv  = Convert.FromBase64String(ib);
                        return key.Length > 0 && iv.Length == 16;
                    }
                }
            } catch {
                key = null; iv = null;
            }
            return false;
        }

        public static void SaveCachedKeys(byte[] key, byte[] iv) {
            if (key == null || iv == null) return;
            string dir = Path.GetDirectoryName(KeyCachePath);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            var js = new JavaScriptSerializer();
            string json = "{\n" +
                "  \"AesKeyBase64\": " + js.Serialize(Convert.ToBase64String(key)) + ",\n" +
                "  \"AesIVBase64\": " + js.Serialize(Convert.ToBase64String(iv)) + "\n" +
                "}";
            File.WriteAllText(KeyCachePath, json, new UTF8Encoding(false));
        }

        public static byte[] DefaultKey {
            get { byte[] k, v; return TryLoadCachedKeys(out k, out v) ? k : null; }
        }

        public static byte[] DefaultIV {
            get { byte[] k, v; return TryLoadCachedKeys(out k, out v) ? v : null; }
        }

        public static long GetEncryptByteLength(long plaintextByteLength, bool chunked) {
            if (plaintextByteLength <= 0) return 0;
            if (chunked) {
                long chunks = plaintextByteLength / 1596L;
                if (plaintextByteLength > chunks * 1596L) chunks++;
                return chunks * 1616L;
            }
            return (plaintextByteLength / 16L) * 16L + 16L;
        }

        public static byte[] DecryptAesCbc(byte[] cipher, byte[] key, byte[] iv) {
            using (var aes = Aes.Create()) {
                aes.BlockSize = 128;
                aes.Mode = CipherMode.CBC;
                aes.Padding = PaddingMode.PKCS7;
                aes.Key = key;
                aes.IV = iv;
                using (var dec = aes.CreateDecryptor())
                using (var ms = new MemoryStream())
                using (var cs = new CryptoStream(ms, dec, CryptoStreamMode.Write)) {
                    cs.Write(cipher, 0, cipher.Length);
                    cs.FlushFinalBlock();
                    return ms.ToArray();
                }
            }
        }

        public static byte[] EncryptAesCbc(byte[] plain, byte[] key, byte[] iv) {
            using (var aes = Aes.Create()) {
                aes.BlockSize = 128;
                aes.Mode = CipherMode.CBC;
                aes.Padding = PaddingMode.PKCS7;
                aes.Key = key;
                aes.IV = iv;
                using (var enc = aes.CreateEncryptor())
                using (var ms = new MemoryStream())
                using (var cs = new CryptoStream(ms, enc, CryptoStreamMode.Write)) {
                    cs.Write(plain, 0, plain.Length);
                    cs.FlushFinalBlock();
                    return ms.ToArray();
                }
            }
        }
    }

    public static class MabkCrc32 {
        static readonly uint[] Table = CreateTable();

        static uint[] CreateTable() {
            var t = new uint[256];
            for (uint i = 0; i < 256; i++) {
                uint c = i;
                for (int k = 0; k < 8; k++) c = (c & 1) != 0 ? (0xEDB88320u ^ (c >> 1)) : (c >> 1);
                t[i] = c;
            }
            return t;
        }

        public static uint Update(uint crc, byte[] buf, int offset, int count) {
            uint c = ~crc;
            for (int i = 0; i < count; i++) {
                c = Table[(c ^ buf[offset + i]) & 0xFF] ^ (c >> 8);
            }
            return ~c;
        }

        public static uint Compute(byte[] data) {
            if (data == null || data.Length == 0) return 0;
            return Update(0u, data, 0, data.Length);
        }
    }

    public sealed class MabkIndexEntry {
        public int Id { get; set; }
        public int ParentId { get; set; }
        public long ResourceOffset { get; set; }
        public long ResourceLength { get; set; }
        public long ResourceStreamOffset { get; set; }
        public long ResourceStreamLength { get; set; }
    }

    public sealed class MabkResource {
        public int Id { get; set; }
        public int ParentId { get; set; }
        public string Name { get; set; }
        public string Value { get; set; }
        public string Tag { get; set; }
        public long AssociatedStreamSize { get; set; }
        public Dictionary<string, string> Attributes { get; set; }
    }

    public sealed class MabkFileToAdd {
        public string LocalPath { get; set; }
        public string AndroidPath { get; set; }
        public string CategoryTag { get; set; }
        public DateTime Created { get; set; }
        public DateTime Modified { get; set; }
    }

    sealed class BackupStorageHead {
        public int il { get; set; }
    }

    sealed class RawIndexEntry {
        public int id { get; set; }
        public int pd { get; set; }
        public long ro { get; set; }
        public long rl { get; set; }
        public long rso { get; set; }
        public long rsl { get; set; }
    }

    sealed class RawResource {
        public int id { get; set; }
        public int pd { get; set; }
        public string n { get; set; }
        public string v { get; set; }
        public string t { get; set; }
        public long ass { get; set; }
        public Dictionary<string, string> attr { get; set; }
    }

    public sealed class MabkArchive : IDisposable {
        const int HeadBlockSize = 1616;
        const int StreamChunkCipherSize = 1616;
        const int FileHeaderSize = 48;

        readonly FileStream _fs;
        readonly string _path;
        readonly JavaScriptSerializer _json;
        byte[] _key;
        byte[] _iv;
        int _pwBlockSize;
        byte[] _pwSalt;
        byte[] _pwIV;
        byte[] _pwHash;
        long _resourceInfoOffset;
        List<MabkIndexEntry> _index = new List<MabkIndexEntry>();
        readonly Dictionary<int, MabkIndexEntry> _indexById = new Dictionary<int, MabkIndexEntry>();

        public string FilePath { get { return _path; } }
        public long FileSize { get { return _fs.Length; } }
        public bool IsPasswordProtected { get; private set; }
        public bool CanRead { get; private set; }
        public long ResourceInfoOffset { get { return _resourceInfoOffset; } }
        public int IndexCount { get { return _index.Count; } }

        public MabkArchive(string path, byte[] key = null, byte[] iv = null) {
            _path = path;
            _key = key ?? MabkCrypto.DefaultKey;
            _iv = iv ?? MabkCrypto.DefaultIV;
            _json = new JavaScriptSerializer { MaxJsonLength = int.MaxValue };
            _fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            Prepare();
        }

        void Prepare() {
            if (_fs.Length < HeadBlockSize + 1) {
                throw new InvalidDataException("File is too small to be a valid .mabk archive.");
            }

            _fs.Seek(-1, SeekOrigin.End);
            int flag = _fs.ReadByte();
            if (flag == 1) {
                IsPasswordProtected = true;
                _pwBlockSize = 97;
                if (_fs.Length < 97 + HeadBlockSize) throw new InvalidDataException("Truncated password block.");
                _fs.Seek(-97, SeekOrigin.End);
                byte[] pwBytes = ReadExact(97);
                _pwSalt = new byte[16];
                _pwIV = new byte[16];
                _pwHash = new byte[64];
                Buffer.BlockCopy(pwBytes, 0, _pwSalt, 0, 16);
                Buffer.BlockCopy(pwBytes, 16, _pwIV, 0, 16);
                Buffer.BlockCopy(pwBytes, 32, _pwHash, 0, 64);
                CanRead = false;
                return;
            }

            if (_key == null || _iv == null) {
                throw new InvalidOperationException("No encryption keys cached. Sign in with Lenovo ID (--login) or set MABK_AES_KEY / MABK_AES_IV.");
            }

            if (flag == 0) {
                _pwBlockSize = 1;
                try {
                    LoadIndex();
                    CanRead = true;
                    return;
                } catch {
                    // Fallback to non-V3 (no trailing byte) just in case
                }
            }

            _pwBlockSize = 0;
            LoadIndex();
            CanRead = true;
        }

        public bool CheckPassword(string password) {
            if (!IsPasswordProtected) return true;
            if (string.IsNullOrEmpty(password)) return false;

            try {
                byte[] pwBytes = Encoding.UTF8.GetBytes(password);
                using (var kdf = new Rfc2898DeriveBytes(pwBytes, _pwSalt, 1000)) {
                    byte[] derivedKey = kdf.GetBytes(32);
                    using (var sha = SHA512.Create()) {
                        byte[] check = sha.ComputeHash(derivedKey);
                        if (check.Length != _pwHash.Length) return false;
                        int diff = 0;
                        for (int i = 0; i < check.Length; i++) diff |= check[i] ^ _pwHash[i];
                        if (diff != 0) return false;
                    }
                    _key = derivedKey;
                    _iv = _pwIV;
                }
                LoadIndex();
                CanRead = true;
                return true;
            } catch {
                CanRead = false;
                return false;
            }
        }

        void LoadIndex() {
            int tailOffset = HeadBlockSize + _pwBlockSize;
            if (_fs.Length < tailOffset) throw new InvalidDataException("File format error.");

            _fs.Seek(-tailOffset, SeekOrigin.End);
            byte[] headEnc = ReadExact(HeadBlockSize);
            byte[] headDec = MabkCrypto.DecryptAesCbc(headEnc, _key, _iv);
            int headJsonLen = BitConverter.ToInt32(headDec, 0);
            if (headJsonLen <= 0 || headJsonLen > headDec.Length - 4) {
                throw new InvalidDataException("Invalid storage head length.");
            }
            string headJson = Encoding.UTF8.GetString(headDec, 4, headJsonLen);
            var head = _json.Deserialize<BackupStorageHead>(headJson);
            if (head == null || head.il <= 0 || head.il + tailOffset > _fs.Length) {
                throw new InvalidDataException("Invalid index byte length.");
            }

            _fs.Seek(-(head.il + tailOffset), SeekOrigin.End);
            byte[] idxEnc = ReadExact(head.il);
            byte[] idxDec = MabkCrypto.DecryptAesCbc(idxEnc, _key, _iv);
            string idxJson = Encoding.UTF8.GetString(idxDec);
            var rawList = _json.Deserialize<List<RawIndexEntry>>(idxJson) ?? new List<RawIndexEntry>();

            _index = new List<MabkIndexEntry>(rawList.Count);
            _indexById.Clear();
            long streamTotal = 0;
            foreach (var r in rawList) {
                var entry = new MabkIndexEntry {
                    Id = r.id,
                    ParentId = r.pd,
                    ResourceOffset = r.ro,
                    ResourceLength = r.rl,
                    ResourceStreamOffset = r.rso,
                    ResourceStreamLength = r.rsl
                };
                _index.Add(entry);
                _indexById[entry.Id] = entry;
                streamTotal += MabkCrypto.GetEncryptByteLength(entry.ResourceStreamLength, true);
            }
            _resourceInfoOffset = FileHeaderSize + streamTotal;
            if (_resourceInfoOffset < FileHeaderSize || _resourceInfoOffset >= _fs.Length) {
                throw new InvalidDataException("Computed ResourceInfoOffset out of bounds: " + _resourceInfoOffset);
            }
        }

        public List<MabkResource> LoadAllResources() {
            if (!CanRead) throw new InvalidOperationException("Archive is locked or cannot be read.");
            var list = new List<MabkResource>(_index.Count);
            foreach (var entry in _index) {
                long encLen = MabkCrypto.GetEncryptByteLength(entry.ResourceLength, false);
                _fs.Seek(_resourceInfoOffset + entry.ResourceOffset, SeekOrigin.Begin);
                byte[] enc = ReadExact((int)encLen);
                byte[] dec = MabkCrypto.DecryptAesCbc(enc, _key, _iv);
                string json = Encoding.UTF8.GetString(dec).TrimEnd(' ', '\0');
                var rr = _json.Deserialize<RawResource>(json);
                if (rr != null) {
                    list.Add(new MabkResource {
                        Id = rr.id,
                        ParentId = rr.pd,
                        Name = rr.n,
                        Value = rr.v,
                        Tag = rr.t,
                        AssociatedStreamSize = rr.ass,
                        Attributes = rr.attr
                    });
                }
            }
            return list;
        }

        public void CopyStreamTo(int resourceId, Stream dest) {
            if (!CanRead) throw new InvalidOperationException("Archive is locked.");
            MabkIndexEntry entry;
            if (!_indexById.TryGetValue(resourceId, out entry)) {
                throw new KeyNotFoundException("Resource ID not found: " + resourceId);
            }
            if (entry.ResourceStreamLength <= 0) return;

            _fs.Seek(entry.ResourceStreamOffset, SeekOrigin.Begin);
            long remaining = entry.ResourceStreamLength;
            byte[] chunkBuf = new byte[StreamChunkCipherSize];

            while (remaining > 0) {
                int read = ReadUpTo(chunkBuf, 0, StreamChunkCipherSize);
                if (read <= 0) break;
                byte[] cipher = (read == StreamChunkCipherSize) ? chunkBuf : Slice(chunkBuf, 0, read);
                byte[] plain = MabkCrypto.DecryptAesCbc(cipher, _key, _iv);
                if (plain.Length < 4) throw new InvalidDataException("Corrupt stream chunk.");
                int validLen = BitConverter.ToInt32(plain, 0);
                if (validLen < 0 || validLen > plain.Length - 4) {
                    throw new InvalidDataException("Invalid chunk payload length: " + validLen);
                }
                int toWrite = (int)Math.Min(validLen, remaining);
                if (toWrite > 0) {
                    dest.Write(plain, 4, toWrite);
                    remaining -= toWrite;
                }
            }
        }

        public long GetPackedSize(int resourceId) {
            MabkIndexEntry entry;
            if (!_indexById.TryGetValue(resourceId, out entry)) return 0;
            return MabkCrypto.GetEncryptByteLength(entry.ResourceStreamLength, true);
        }

        public uint ComputeStreamCrc32(int resourceId, CancellationToken ct) {
            if (!CanRead) throw new InvalidOperationException("Archive is locked.");
            MabkIndexEntry entry;
            if (!_indexById.TryGetValue(resourceId, out entry)) {
                throw new KeyNotFoundException("Resource ID not found: " + resourceId);
            }
            if (entry.ResourceStreamLength <= 0) return 0u;

            _fs.Seek(entry.ResourceStreamOffset, SeekOrigin.Begin);
            long remaining = entry.ResourceStreamLength;
            byte[] chunkBuf = new byte[StreamChunkCipherSize];
            uint crc = 0u;

            while (remaining > 0) {
                ct.ThrowIfCancellationRequested();
                int read = ReadUpTo(chunkBuf, 0, StreamChunkCipherSize);
                if (read <= 0) break;
                byte[] cipher = (read == StreamChunkCipherSize) ? chunkBuf : Slice(chunkBuf, 0, read);
                byte[] plain = MabkCrypto.DecryptAesCbc(cipher, _key, _iv);
                if (plain.Length < 4) throw new InvalidDataException("Corrupt stream chunk.");
                int validLen = BitConverter.ToInt32(plain, 0);
                if (validLen < 0 || validLen > plain.Length - 4) {
                    throw new InvalidDataException("Invalid chunk payload length: " + validLen);
                }
                int toHash = (int)Math.Min(validLen, remaining);
                if (toHash > 0) {
                    crc = MabkCrc32.Update(crc, plain, 4, toHash);
                    remaining -= toHash;
                }
            }
            return crc;
        }

        public byte[] ReadResourceBytes(int resourceId) {
            using (var ms = new MemoryStream()) {
                CopyStreamTo(resourceId, ms);
                return ms.ToArray();
            }
        }

        byte[] ReadExact(int count) {
            byte[] buf = new byte[count];
            int total = 0;
            while (total < count) {
                int n = _fs.Read(buf, total, count - total);
                if (n <= 0) throw new EndOfStreamException("Unexpected end of .mabk file.");
                total += n;
            }
            return buf;
        }

        int ReadUpTo(byte[] buf, int offset, int count) {
            int total = 0;
            while (total < count) {
                int n = _fs.Read(buf, offset + total, count - total);
                if (n <= 0) break;
                total += n;
            }
            return total;
        }

        static byte[] Slice(byte[] src, int offset, int count) {
            byte[] dst = new byte[count];
            Buffer.BlockCopy(src, offset, dst, 0, count);
            return dst;
        }

        public static void AddFiles(
            string mabkPath,
            List<MabkFileToAdd> filesToAdd,
            byte[] key = null,
            byte[] iv = null,
            string password = null,
            Action<int, int, string> onProgress = null) {

            if (filesToAdd == null || filesToAdd.Count == 0) return;

            byte[] activeKey = key ?? MabkCrypto.DefaultKey;
            byte[] activeIV  = iv  ?? MabkCrypto.DefaultIV;
            byte[] pwTrailer = new byte[0];
            long resourceInfoOffset;
            List<RawIndexEntry> rawIndex;
            List<MabkResource> resources;

            using (var r = new MabkArchive(mabkPath, activeKey, activeIV)) {
                if (r.IsPasswordProtected) {
                    if (string.IsNullOrEmpty(password) || !r.CheckPassword(password)) {
                        throw new InvalidOperationException("Archive is password-protected or password is incorrect.");
                    }
                }
                if (!r.CanRead) throw new InvalidOperationException("Archive cannot be read with current keys.");

                activeKey = r._key;
                activeIV  = r._iv;
                resourceInfoOffset = r._resourceInfoOffset;
                resources = r.LoadAllResources();

                rawIndex = new List<RawIndexEntry>(r._index.Count);
                foreach (var e in r._index) {
                    rawIndex.Add(new RawIndexEntry {
                        id = e.Id, pd = e.ParentId, ro = e.ResourceOffset,
                        rl = e.ResourceLength, rso = e.ResourceStreamOffset, rsl = e.ResourceStreamLength
                    });
                }

                if (r._pwBlockSize > 0) {
                    r._fs.Seek(-r._pwBlockSize, SeekOrigin.End);
                    pwTrailer = r.ReadExact(r._pwBlockSize);
                }
            }

            var json = new JavaScriptSerializer { MaxJsonLength = int.MaxValue };
            int maxId = 0;
            var catByTag = new Dictionary<string, MabkResource>(StringComparer.OrdinalIgnoreCase);
            foreach (var res in resources) {
                if (res.Id > maxId) maxId = res.Id;
                if (res.ParentId == 0 && !string.IsNullOrEmpty(res.Tag)) {
                    catByTag[res.Tag] = res;
                }
            }

            using (var fs = new FileStream(mabkPath, FileMode.Open, FileAccess.ReadWrite, FileShare.None)) {
                long streamCursor = resourceInfoOffset;
                fs.Seek(streamCursor, SeekOrigin.Begin);

                byte[] plainChunk = new byte[1600];
                byte[] readBuf = new byte[1596];

                for (int idx = 0; idx < filesToAdd.Count; idx++) {
                    var item = filesToAdd[idx];
                    if (onProgress != null) onProgress(idx + 1, filesToAdd.Count, Path.GetFileName(item.LocalPath));

                    string tag = !string.IsNullOrEmpty(item.CategoryTag) ? item.CategoryTag : GuessCategoryTag(item.AndroidPath);
                    MabkResource catRes;
                    if (!catByTag.TryGetValue(tag, out catRes)) {
                        int catId = ++maxId;
                        catRes = new MabkResource {
                            Id = catId, ParentId = 0, Value = "0", Tag = tag, AssociatedStreamSize = 0
                        };
                        resources.Add(catRes);
                        rawIndex.Add(new RawIndexEntry {
                            id = catId, pd = 0, ro = 0, rl = 0, rso = streamCursor, rsl = 0
                        });
                        catByTag[tag] = catRes;
                    }

                    int catCount = 0;
                    int.TryParse(catRes.Value, out catCount);
                    catRes.Value = (catCount + 1).ToString();

                    int newId = ++maxId;
                    long fileStreamStart = streamCursor;
                    long filePlainLen = 0;

                    using (var inFs = new FileStream(item.LocalPath, FileMode.Open, FileAccess.Read, FileShare.Read)) {
                        filePlainLen = inFs.Length;
                        if (filePlainLen == 0) {
                            Array.Clear(plainChunk, 0, plainChunk.Length);
                            byte[] enc = MabkCrypto.EncryptAesCbc(plainChunk, activeKey, activeIV);
                            fs.Write(enc, 0, enc.Length);
                            streamCursor += enc.Length;
                        } else {
                            long rem = filePlainLen;
                            while (rem > 0) {
                                int n = inFs.Read(readBuf, 0, 1596);
                                if (n <= 0) break;
                                Array.Clear(plainChunk, 0, plainChunk.Length);
                                Buffer.BlockCopy(BitConverter.GetBytes(n), 0, plainChunk, 0, 4);
                                Buffer.BlockCopy(readBuf, 0, plainChunk, 4, n);
                                byte[] enc = MabkCrypto.EncryptAesCbc(plainChunk, activeKey, activeIV);
                                fs.Write(enc, 0, enc.Length);
                                streamCursor += enc.Length;
                                rem -= n;
                            }
                        }
                    }

                    var newRes = new MabkResource {
                        Id = newId,
                        ParentId = catRes.Id,
                        Value = item.AndroidPath,
                        Tag = "file",
                        AssociatedStreamSize = filePlainLen,
                        Attributes = new Dictionary<string, string> {
                            { "CreateDateTime", item.Created.ToString("yyyy-MM-dd HH:mm:ss") },
                            { "LastModifyDateTime", item.Modified.ToString("yyyy-MM-dd HH:mm:ss") }
                        }
                    };
                    resources.Add(newRes);
                    rawIndex.Add(new RawIndexEntry {
                        id = newId,
                        pd = catRes.Id,
                        ro = 0,
                        rl = 0,
                        rso = fileStreamStart,
                        rsl = filePlainLen
                    });
                }

                long newResourceInfoOffset = fs.Position;
                var idxById = new Dictionary<int, RawIndexEntry>(rawIndex.Count);
                foreach (var e in rawIndex) idxById[e.id] = e;

                long resOffset = 0;
                foreach (var res in resources) {
                    string resJson = SerializeResourceJson(json, res);
                    byte[] resBytes = Encoding.UTF8.GetBytes(resJson);
                    byte[] encRes = MabkCrypto.EncryptAesCbc(resBytes, activeKey, activeIV);
                    fs.Write(encRes, 0, encRes.Length);

                    RawIndexEntry ie;
                    if (idxById.TryGetValue(res.Id, out ie)) {
                        ie.ro = resOffset;
                        ie.rl = resBytes.Length;
                    }
                    resOffset += encRes.Length;
                }

                string idxJson = json.Serialize(rawIndex);
                byte[] idxEnc = MabkCrypto.EncryptAesCbc(Encoding.UTF8.GetBytes(idxJson), activeKey, activeIV);
                fs.Write(idxEnc, 0, idxEnc.Length);

                string headJson = "{\"il\":" + idxEnc.Length + "}";
                byte[] headJsonBytes = Encoding.UTF8.GetBytes(headJson);
                byte[] headPlain = new byte[1600];
                for (int i = 0; i < headPlain.Length; i++) headPlain[i] = 0x20;
                Buffer.BlockCopy(BitConverter.GetBytes(headJsonBytes.Length), 0, headPlain, 0, 4);
                Buffer.BlockCopy(headJsonBytes, 0, headPlain, 4, headJsonBytes.Length);
                byte[] headEnc = MabkCrypto.EncryptAesCbc(headPlain, activeKey, activeIV);
                fs.Write(headEnc, 0, headEnc.Length);

                if (pwTrailer.Length > 0) {
                    fs.Write(pwTrailer, 0, pwTrailer.Length);
                }
                fs.SetLength(fs.Position);
                fs.Flush(true);
            }
        }

        static string GuessCategoryTag(string androidPath) {
            string ext = (Path.GetExtension(androidPath) ?? "").ToLowerInvariant();
            switch (ext) {
                case ".jpg": case ".jpeg": case ".png": case ".gif": case ".webp": case ".bmp": case ".heic":
                    return "{773D71F7-CE8A-42D7-BE58-5F875DF58C16}";
                case ".mp3": case ".m4a": case ".aac": case ".wav": case ".ogg": case ".opus": case ".flac":
                    return "{242C8F16-6AC7-431B-BBF1-AE24373860F1}";
                case ".mp4": case ".mkv": case ".mov": case ".avi": case ".3gp": case ".webm":
                    return "{8BEBE14B-4E45-4D36-8726-8442E6242C01}";
                default:
                    return "{580C48C8-6CEF-4BBB-AF37-D880B349D142}";
            }
        }

        static string SerializeResourceJson(JavaScriptSerializer json, MabkResource res) {
            var d = new Dictionary<string, object> {
                { "id", res.Id },
                { "pd", res.ParentId }
            };
            if (!string.IsNullOrEmpty(res.Name)) d["n"] = res.Name;
            d["v"] = res.Value ?? "";
            d["t"] = res.Tag ?? "file";
            d["ass"] = res.AssociatedStreamSize;
            if (res.Attributes != null && res.Attributes.Count > 0) d["attr"] = res.Attributes;
            return json.Serialize(d);
        }

        public void Dispose() {
            _fs.Dispose();
        }
    }

    public static class LenovoKeyFetcher {
        const string BaseApiUrl = "https://lsa.lenovo.com/Interface";
        const string UserAgent  = "Mozilla/5.0 (Windows NT 6.3; WOW64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/51.0.2704.79 Safari/537.36";
        const string ClientVersion = "7.6.2.10";
        const string ClientLanguage = "en-US";
        const string WindowsInfo = "Windows 10, x64-based PC";

        static readonly string OAuthTempDir = Path.Combine(Path.GetTempPath(), "MabkExplorer_OAuth");
        static readonly string TokenFile    = Path.Combine(OAuthTempDir, "callback_token.txt");
        static readonly string ErrorFile    = Path.Combine(OAuthTempDir, "callback_error.txt");

        sealed class ApiResponse {
            public string code { get; set; }
            public string desc { get; set; }
            public string content { get; set; }
        }

        public static bool FetchKeysViaLogin(CancellationToken ct, out byte[] aesKey, out byte[] aesIV) {
            string failureReason;
            string stage;
            return FetchKeysViaLoginCore(ct, out aesKey, out aesIV, out failureReason, out stage);
        }

        public static bool FetchKeysViaLogin(CancellationToken ct, out byte[] aesKey, out byte[] aesIV, out string failureReason) {
            aesKey = null;
            aesIV = null;
            failureReason = null;

            string stage = null;
            try {
                return FetchKeysViaLoginCore(ct, out aesKey, out aesIV, out failureReason, out stage);
            } catch (WebException ex) {
                aesKey = null;
                aesIV = null;
                failureReason = DescribeWebRequestFailure(ex, stage);
                return false;
            } catch (Exception ex) {
                aesKey = null;
                aesIV = null;
                failureReason = "Lenovo ID login failed while " + stage + " (" + ex.GetType().Name + ").";
                return false;
            }
        }

        static bool FetchKeysViaLoginCore(CancellationToken ct, out byte[] aesKey, out byte[] aesIV, out string failureReason, out string stage) {
            aesKey = null;
            aesIV = null;
            failureReason = null;
            stage = "initializing the Lenovo API request";

            ServicePointManager.SecurityProtocol = SecurityProtocolType.Tls12 | SecurityProtocolType.Tls11 | SecurityProtocolType.Tls;
            stage = "retrieving Lenovo's public key";
            string pubXml = GetPublicKeyXml(out failureReason);
            if (string.IsNullOrEmpty(pubXml)) return false;

            stage = "retrieving the Lenovo ID login URL";
            string loginUrl = GetLoginUrl(pubXml, out failureReason);
            if (string.IsNullOrEmpty(loginUrl)) return false;

            stage = "waiting for the Lenovo ID callback";
            string token = WaitForOAuthToken(loginUrl, ct, out failureReason);
            if (string.IsNullOrEmpty(token)) return false;

            stage = "retrieving encryption keys";
            string encKey = GetEncryptionData("AESKey", token, pubXml, out failureReason);
            if (string.IsNullOrEmpty(encKey)) return false;
            string encIV = GetEncryptionData("AESIV", token, pubXml, out failureReason);
            if (string.IsNullOrEmpty(encIV)) return false;

            stage = "decrypting the Lenovo API response";
            aesKey = Encoding.UTF8.GetBytes(RsaDecryptByPublicKey(pubXml, encKey));
            aesIV = Encoding.UTF8.GetBytes(RsaDecryptByPublicKey(pubXml, encIV));
            MabkCrypto.SaveCachedKeys(aesKey, aesIV);
            return true;
        }

        public static bool TryParseOAuthCallbackUri(string rawUri, out string authorization, out string failureReason) {
            authorization = null;
            failureReason = null;
            if (string.IsNullOrEmpty(rawUri)) {
                failureReason = "The login callback URI was empty.";
                return false;
            }

            try {
                int fragmentIndex = rawUri.IndexOf('#');
                int queryIndex = rawUri.IndexOf('?');
                if (queryIndex >= 0 && (fragmentIndex < 0 || queryIndex < fragmentIndex)) {
                    int queryEnd = fragmentIndex >= 0 ? fragmentIndex : rawUri.Length;
                    ParseOAuthParameters(rawUri.Substring(queryIndex + 1, queryEnd - queryIndex - 1), ref authorization);
                }
                if (fragmentIndex >= 0) {
                    ParseOAuthParameters(rawUri.Substring(fragmentIndex + 1), ref authorization);
                }
            } catch (Exception) {
                authorization = null;
                failureReason = "The login callback URI could not be parsed.";
                return false;
            }

            if (string.IsNullOrWhiteSpace(authorization)) {
                failureReason = "Missing Authorization parameter in callback query or fragment.";
                return false;
            }
            if (authorization.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase)) {
                authorization = authorization.Substring(7).Trim();
            }
            if (string.IsNullOrWhiteSpace(authorization)) {
                failureReason = "The login callback contained an empty Authorization value.";
                return false;
            }
            return true;
        }

        static void ParseOAuthParameters(string parameters, ref string authorization) {
            if (parameters.StartsWith("?", StringComparison.Ordinal)) parameters = parameters.Substring(1);
            foreach (string part in parameters.Split(new[] { '&' }, StringSplitOptions.RemoveEmptyEntries)) {
                int eq = part.IndexOf('=');
                string key = Uri.UnescapeDataString((eq >= 0 ? part.Substring(0, eq) : part).Replace('+', ' '));
                if (eq < 0 || !string.Equals(key, "Authorization", StringComparison.OrdinalIgnoreCase)) continue;
                string value = Uri.UnescapeDataString(part.Substring(eq + 1).Replace('+', ' '));
                if (!string.IsNullOrWhiteSpace(value)) authorization = value;
            }
        }

        static string GetPublicKeyXml(out string failureReason) {
            failureReason = null;
            var resp = SendRequest(BaseApiUrl + "/common/rsa.jhtml", "POST", "", null, null);
            if (!TryValidateApiResponse(resp, "public-key request", out failureReason)) return null;
            string keyData = !string.IsNullOrEmpty(resp.desc) ? resp.desc : resp.content;
            if (string.IsNullOrEmpty(keyData)) {
                failureReason = "Lenovo API returned an empty public key.";
                return null;
            }
            string publicKeyXml = X509PublicKeyToXml(keyData);
            if (string.IsNullOrEmpty(publicKeyXml)) {
                failureReason = "Lenovo API returned an unsupported public key encoding.";
                return null;
            }
            return publicKeyXml;
        }

        static string GetLoginUrl(string pubXml, out string failureReason) {
            failureReason = null;
            string body = new JavaScriptSerializer().Serialize(new Dictionary<string, object> {
                { "client", new Dictionary<string, object> { { "version", ClientVersion } } },
                { "dparams", new Dictionary<string, object> { { "key", "TIP_URL" } } },
                { "language", ClientLanguage },
                { "windowsInfo", WindowsInfo }
            });
            var resp = SendRequest(BaseApiUrl + "/dictionary/getApiInfo.jhtml", "POST", body, null, pubXml);
            if (!TryValidateApiResponse(resp, "login URL request", out failureReason)) return null;
            if (string.IsNullOrEmpty(resp.content)) {
                failureReason = "Lenovo API returned an empty login URL.";
                return null;
            }
            string loginUrl = resp.content.Trim();
            if (!IsSupportedLoginUrl(loginUrl)) {
                failureReason = "Lenovo API returned an invalid HTTP(S) login URL; the browser was not started.";
                return null;
            }
            return loginUrl;
        }

        static bool IsSupportedLoginUrl(string loginUrl) {
            Uri parsedUrl;
            return Uri.TryCreate(loginUrl, UriKind.Absolute, out parsedUrl) &&
                (parsedUrl.Scheme == Uri.UriSchemeHttp || parsedUrl.Scheme == Uri.UriSchemeHttps);
        }

        static string GetEncryptionData(string field, string token, string pubXml, out string failureReason) {
            failureReason = null;
            var resp = SendRequest(BaseApiUrl + "/common/getEncryptionData.jhtml", "POST", field, token, pubXml);
            if (!TryValidateApiResponse(resp, field + " request", out failureReason)) return null;
            if (string.IsNullOrEmpty(resp.desc)) {
                failureReason = "Lenovo API returned empty " + field + " data.";
                return null;
            }
            return resp.desc;
        }

        static bool TryValidateApiResponse(ApiResponse resp, string requestName, out string failureReason) {
            failureReason = null;
            if (resp == null) {
                failureReason = "Lenovo API returned no response for the " + requestName + ".";
                return false;
            }
            if (resp.code != "0000") {
                string code = string.IsNullOrEmpty(resp.code) ? "unknown" : resp.code;
                if (code.Length > 32) code = "invalid";
                foreach (char c in code) {
                    if (!char.IsLetterOrDigit(c) && c != '-' && c != '_') {
                        code = "invalid";
                        break;
                    }
                }
                failureReason = "Lenovo API rejected the " + requestName + " (code " + code + ").";
                return false;
            }
            return true;
        }

        static string DescribeWebRequestFailure(WebException ex, string stage) {
            var response = ex.Response as HttpWebResponse;
            if (response != null) return "Lenovo API request failed while " + stage + " (HTTP " + (int)response.StatusCode + ").";
            return "Lenovo API request failed while " + stage + " (" + ex.Status + ").";
        }

        static string WaitForOAuthToken(string loginUrl, CancellationToken ct, out string failureReason) {
            failureReason = null;
            try {
                try {
                    string exePath = Assembly.GetEntryAssembly().Location;
                    Directory.CreateDirectory(OAuthTempDir);
                    if (File.Exists(TokenFile)) File.Delete(TokenFile);
                    if (File.Exists(ErrorFile)) File.Delete(ErrorFile);

                    using (RegistryKey root = Registry.CurrentUser.CreateSubKey(@"Software\Classes\SoftwareFix")) {
                        root.SetValue("", "URL:SoftwareFix Protocol");
                        root.SetValue("URL Protocol", "");
                        using (RegistryKey cmd = root.CreateSubKey(@"shell\open\command")) {
                            cmd.SetValue("", "\"" + exePath + "\" --callback \"%1\"");
                        }
                    }
                } catch (Exception ex) {
                    failureReason = "Could not prepare the Lenovo login callback handler (" + ex.GetType().Name + "); the browser was not started.";
                    return null;
                }

                try {
                    Process.Start(new ProcessStartInfo(loginUrl) { UseShellExecute = true });
                } catch (Exception ex) {
                    failureReason = "Could not open Lenovo ID login in the default browser (" + ex.GetType().Name + ").";
                    return null;
                }

                DateTime deadline = DateTime.UtcNow.AddMinutes(5);
                while (DateTime.UtcNow < deadline && !ct.IsCancellationRequested) {
                    if (File.Exists(TokenFile)) {
                        Thread.Sleep(150);
                        string tok = File.ReadAllText(TokenFile, Encoding.UTF8).Trim();
                        File.Delete(TokenFile);
                        if (string.IsNullOrEmpty(tok)) {
                            failureReason = "The login callback returned an empty Authorization value.";
                            return null;
                        }
                        return tok;
                    }
                    if (File.Exists(ErrorFile)) {
                        failureReason = ReadCallbackFailure();
                        File.Delete(ErrorFile);
                        return null;
                    }
                    Thread.Sleep(250);
                }
                failureReason = ct.IsCancellationRequested
                    ? "Lenovo ID login was cancelled."
                    : "Timed out waiting for the Lenovo ID login callback.";
                return null;
            } finally {
                try { Registry.CurrentUser.DeleteSubKeyTree(@"Software\Classes\SoftwareFix", false); } catch { }
            }
        }

        static string ReadCallbackFailure() {
            string message = File.ReadAllText(ErrorFile, Encoding.UTF8).Trim();
            if (message == "Missing Authorization parameter in callback query or fragment." ||
                message == "The login callback URI could not be parsed." ||
                message == "The login callback contained an empty Authorization value." ||
                message == "Unable to process the login callback.") {
                return "Lenovo login callback failed: " + message;
            }
            return "Lenovo login callback failed without a usable Authorization parameter.";
        }

        static ApiResponse SendRequest(string url, string method, string body, string jwtToken, string pubXml) {
            var req = (HttpWebRequest)WebRequest.Create(url);
            req.Method = method;
            req.ContentType = "application/json";
            req.UserAgent = UserAgent;
            req.Timeout = 20000;
            req.Headers.Add("Cache-Control", "no-cache");
            req.Headers.Add("Request-Tag", "lmsa");
            req.Headers.Add("clientUUID", Guid.NewGuid().ToString("N"));
            req.Headers.Add("clientVersion", ClientVersion);
            req.Headers.Add("language", ClientLanguage);
            if (!string.IsNullOrEmpty(jwtToken) && !string.IsNullOrEmpty(pubXml)) {
                string auth = "Bearer " + jwtToken;
                req.Headers.Add("Authorization", auth);
                string ts = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds().ToString();
                int lastSlash = url.LastIndexOf('/');
                string seg = lastSlash >= 0 ? url.Substring(lastSlash + 1) : url;
                string fingerPlain = ts + "|" + auth + "|" + seg;
                req.Headers.Add("X-Device-Fingerprint", RsaEncryptByPublicKey(pubXml, fingerPlain));
            }
            if (body != null) {
                byte[] bytes = Encoding.UTF8.GetBytes(body);
                req.ContentLength = bytes.Length;
                using (var s = req.GetRequestStream()) s.Write(bytes, 0, bytes.Length);
            }
            using (var resp = (HttpWebResponse)req.GetResponse())
            using (var rs = resp.GetResponseStream())
            using (var sr = new StreamReader(rs, Encoding.UTF8)) {
                string json = sr.ReadToEnd();
                return new JavaScriptSerializer { MaxJsonLength = int.MaxValue }.Deserialize<ApiResponse>(json);
            }
        }

        static string RsaEncryptByPublicKey(string xmlPub, string plain) {
            using (var rsa = new RSACryptoServiceProvider()) {
                rsa.FromXmlString(xmlPub);
                byte[] data = Encoding.UTF8.GetBytes(plain);
                byte[] enc = rsa.Encrypt(data, false);
                return Convert.ToBase64String(enc);
            }
        }

        // Public-key RSA decryption (PKCS#1 v1.5 type 1 padding: 0x00 0x01 0xFF... 0x00 <data>)
        static string RsaDecryptByPublicKey(string xmlPub, string base64Cipher) {
            using (var rsa = new RSACryptoServiceProvider()) {
                rsa.FromXmlString(xmlPub);
                var p = rsa.ExportParameters(false);
                int k = p.Modulus.Length;
                byte[] cipher = Convert.FromBase64String(base64Cipher);

                BigInteger c = ToPositiveBigInt(cipher);
                BigInteger e = ToPositiveBigInt(p.Exponent);
                BigInteger n = ToPositiveBigInt(p.Modulus);
                BigInteger m = BigInteger.ModPow(c, e, n);

                byte[] em = ToFixedBigEndian(m, k);
                int idx = 0;
                while (idx < em.Length && em[idx] == 0x00) idx++;
                if (idx < em.Length && (em[idx] == 0x01 || em[idx] == 0x02)) {
                    idx++;
                    while (idx < em.Length && em[idx] != 0x00) idx++;
                    if (idx < em.Length && em[idx] == 0x00) idx++;
                }
                return Encoding.UTF8.GetString(em, idx, em.Length - idx);
            }
        }

        static BigInteger ToPositiveBigInt(byte[] bigEndian) {
            byte[] le = new byte[bigEndian.Length + 1];
            for (int i = 0; i < bigEndian.Length; i++) le[bigEndian.Length - 1 - i] = bigEndian[i];
            return new BigInteger(le);
        }

        static byte[] ToFixedBigEndian(BigInteger val, int len) {
            byte[] le = val.ToByteArray();
            byte[] be = new byte[len];
            int copy = Math.Min(le.Length, len);
            for (int i = 0; i < copy; i++) be[len - 1 - i] = le[i];
            return be;
        }

        static string X509PublicKeyToXml(string base64Der) {
            byte[] x509 = Convert.FromBase64String(base64Der);
            byte[] oid = { 0x06, 0x09, 0x2A, 0x86, 0x48, 0x86, 0xF7, 0x0D, 0x01, 0x01, 0x01, 0x05, 0x00 };
            using (var ms = new MemoryStream(x509))
            using (var br = new BinaryReader(ms)) {
                if (br.ReadUInt16() == 0x8130) br.ReadByte();
                else if (ms.Position >= 2) { ms.Position -= 2; if (br.ReadUInt16() == 0x8230) br.ReadInt16(); else return null; }

                byte[] seq = br.ReadBytes(oid.Length + 2);
                if (seq.Length != oid.Length + 2 || seq[0] != 0x30 || seq[1] != oid.Length) return null;
                for (int i = 0; i < oid.Length; i++) if (seq[i + 2] != oid[i]) return null;

                ushort twobytes = br.ReadUInt16();
                if (twobytes == 0x8103) br.ReadByte();
                else if (twobytes == 0x8203) br.ReadInt16();
                else return null;

                if (br.ReadByte() != 0x00) return null;
                twobytes = br.ReadUInt16();
                if (twobytes == 0x8130) br.ReadByte();
                else if (twobytes == 0x8230) br.ReadInt16();
                else return null;

                if (br.ReadUInt16() != 0x0202 && ms.CanRead) {
                    ms.Position -= 2;
                    twobytes = br.ReadUInt16();
                    int modLen = (twobytes == 0x8102) ? br.ReadByte() : (twobytes == 0x8202 ? ((br.ReadByte() << 8) | br.ReadByte()) : (twobytes >> 8));
                    byte[] mod = br.ReadBytes(modLen);
                    if (mod.Length > 0 && mod[0] == 0x00) {
                        byte[] trimmed = new byte[mod.Length - 1];
                        Buffer.BlockCopy(mod, 1, trimmed, 0, trimmed.Length);
                        mod = trimmed;
                    }
                    br.ReadByte(); // 0x02
                    int expLen = br.ReadByte();
                    byte[] exp = br.ReadBytes(expLen);
                    return string.Format("<RSAKeyValue><Modulus>{0}</Modulus><Exponent>{1}</Exponent></RSAKeyValue>",
                        Convert.ToBase64String(mod), Convert.ToBase64String(exp));
                }
            }
            return null;
        }
    }
}
