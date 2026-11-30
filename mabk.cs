using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;
using MabkLib;

namespace MabkCli {
    class Program {
        const string TagBackupInfo = "{AF7750C4-A38C-400F-9A9C-5C3DAC0CA829}";
        const string TagSMS        = "{C6E1253A-3ED6-41EF-B37B-454EA43CF0A4}";
        const string TagCallLogs   = "{89D4DB68-4258-4002-8557-E65959C558B3}";
        const string TagContacts   = "{5A60E6A0-35DE-4EA5-926E-96C15B54DDF6}";

        static readonly string OAuthTempDir = Path.Combine(Path.GetTempPath(), "MabkExplorer_OAuth");
        static readonly string TokenFile    = Path.Combine(OAuthTempDir, "callback_token.txt");
        static readonly string ErrorFile    = Path.Combine(OAuthTempDir, "callback_error.txt");
        static readonly Encoding Utf8NoBom  = new UTF8Encoding(false);
        static readonly JavaScriptSerializer Json = new JavaScriptSerializer { MaxJsonLength = int.MaxValue };

        [STAThread]
        static int Main(string[] args) {
            if (args.Length >= 2 && args[0] == "--callback") {
                return HandleCallback(args[1]);
            }

            if (args.Length == 0 || args[0] == "-h" || args[0] == "--help") {
                PrintUsage();
                return args.Length == 0 ? 2 : 0;
            }

            string cmd = args[0].ToLowerInvariant();
            bool forceLogin = false;
            bool showCrc = false;
            string password = null;
            string filter = null;
            string destAndroid = "/storage/emulated/0/Download";
            var pos = new List<string>();

            for (int i = 1; i < args.Length; i++) {
                string a = args[i];
                if (a == "--login") forceLogin = true;
                else if (a == "--crc") showCrc = true;
                else if ((a == "--password" || a == "-p") && i + 1 < args.Length) password = args[++i];
                else if ((a == "--filter" || a == "-f") && i + 1 < args.Length) filter = args[++i];
                else if ((a == "--dest" || a == "-d") && i + 1 < args.Length) destAndroid = args[++i];
                else pos.Add(a);
            }

            if (cmd == "list" && pos.Count >= 1) {
                return RunList(pos[0], forceLogin, password, showCrc);
            }
            if (cmd == "extract" && pos.Count >= 2) {
                return RunExtract(pos[0], pos[1], forceLogin, password, filter);
            }
            if (cmd == "add" && pos.Count >= 2) {
                return RunAdd(pos[0], pos.GetRange(1, pos.Count - 1), destAndroid, forceLogin, password);
            }

            PrintUsage();
            return 2;
        }

        static void PrintUsage() {
            Console.WriteLine("mabk.exe - LMSA .mabk backup CLI (powered by MabkLib.dll)");
            Console.WriteLine("Usage:");
            Console.WriteLine("  mabk.exe list <file.mabk> [--crc] [--login] [--password <pw>]");
            Console.WriteLine("  mabk.exe extract <file.mabk> <outDir> [--login] [--password <pw>] [--filter <substr>]");
            Console.WriteLine("  mabk.exe add <file.mabk> <path1> [path2 ...] [--dest <androidDir>] [--login] [--password <pw>]");
        }

        static int HandleCallback(string rawUri) {
            try {
                Directory.CreateDirectory(OAuthTempDir);
                string token, failureReason;
                if (LenovoKeyFetcher.TryParseOAuthCallbackUri(rawUri, out token, out failureReason)) {
                    string tmp = TokenFile + ".tmp";
                    File.WriteAllText(tmp, token, Utf8NoBom);
                    if (File.Exists(TokenFile)) File.Delete(TokenFile);
                    File.Move(tmp, TokenFile);
                    return 0;
                }
                File.WriteAllText(ErrorFile, failureReason, Utf8NoBom);
                return 1;
            } catch (Exception) {
                try { File.WriteAllText(ErrorFile, "Unable to process the login callback.", Utf8NoBom); } catch { }
                return 1;
            }
        }

        static MabkArchive OpenArchive(string path, bool forceLogin, string password) {
            if (!File.Exists(path)) throw new FileNotFoundException("Backup file not found: " + path);

            byte[] key = MabkCrypto.DefaultKey;
            byte[] iv  = MabkCrypto.DefaultIV;

            if (forceLogin) {
                Console.WriteLine("Waiting for Lenovo ID login in browser...");
                string failureReason;
                if (!LenovoKeyFetcher.FetchKeysViaLogin(CancellationToken.None, out key, out iv, out failureReason)) {
                    throw new Exception("Lenovo ID login failed: " + failureReason);
                }
            }

            for (int attempt = 0; attempt < 2; attempt++) {
                MabkArchive archive = null;
                try {
                    archive = new MabkArchive(path, key, iv);
                    if (archive.IsPasswordProtected && !archive.CanRead) {
                        if (string.IsNullOrEmpty(password)) {
                            archive.Dispose();
                            throw new Exception("Archive is password-protected. Pass --password <pw>.");
                        }
                        if (!archive.CheckPassword(password)) {
                            archive.Dispose();
                            throw new Exception("Incorrect backup password.");
                        }
                    }
                    if (!archive.CanRead) {
                        archive.Dispose();
                        throw new Exception("Archive cannot be read with current keys.");
                    }
                    return archive;
                } catch (Exception ex) {
                    if (archive != null) try { archive.Dispose(); } catch { }
                    if (attempt == 0 && !forceLogin && string.IsNullOrEmpty(password)) {
                        Console.WriteLine("Default keys failed (" + ex.Message + "). Waiting for Lenovo ID login...");
                        string failureReason;
                        if (LenovoKeyFetcher.FetchKeysViaLogin(CancellationToken.None, out key, out iv, out failureReason)) continue;
                        Console.Error.WriteLine("Lenovo ID login failed: " + failureReason);
                    }
                    throw;
                }
            }
            throw new Exception("Failed to open archive.");
        }

        static int RunList(string path, bool forceLogin, string password, bool showCrc) {
            try {
                using (var archive = OpenArchive(path, forceLogin, password)) {
                    var resources = archive.LoadAllResources();
                    Console.WriteLine("File:          " + path);
                    Console.WriteLine("Size:          " + FormatSize(archive.FileSize));
                    Console.WriteLine("Password:      " + archive.IsPasswordProtected);
                    Console.WriteLine("Resources:     " + resources.Count);

                    long fileCount = 0, payloadBytes = 0, packedBytes = 0;
                    foreach (var r in resources) {
                        if (r.AssociatedStreamSize > 0) {
                            fileCount++;
                            payloadBytes += r.AssociatedStreamSize;
                            packedBytes += archive.GetPackedSize(r.Id);
                        }
                        if (r.ParentId == 0) {
                            string val = r.Value ?? "";
                            if (val.Length > 100) val = val.Substring(0, 100) + "...";
                            Console.WriteLine("  [Root] Id=" + r.Id + " Tag=" + r.Tag + " Value=" + val);
                        }
                    }
                    Console.WriteLine("Files:         " + fileCount + " (Real: " + FormatSize(payloadBytes) + ", Packed: " + FormatSize(packedBytes) + ")");
                    if (showCrc) {
                        foreach (var r in resources) {
                            if (r.AssociatedStreamSize <= 0) continue;
                            uint crc = archive.ComputeStreamCrc32(r.Id, CancellationToken.None);
                            string label = !string.IsNullOrEmpty(r.Value) && r.Value.Contains("/") ? r.Value : ("id_" + r.Id);
                            Console.WriteLine(string.Format("  {0:X8}  {1,12}  {2,12}  {3}", crc, r.AssociatedStreamSize, archive.GetPackedSize(r.Id), label));
                        }
                    }
                }
                return 0;
            } catch (Exception ex) {
                Console.Error.WriteLine("Error: " + ex.Message);
                return 1;
            }
        }

        static int RunAdd(string mabkPath, List<string> inputs, string destAndroid, bool forceLogin, string password) {
            try {
                if (!File.Exists(mabkPath)) throw new FileNotFoundException("Backup file not found: " + mabkPath);

                string destBase = "/" + destAndroid.Replace('\\', '/').Trim('/');
                var items = new List<MabkFileToAdd>();
                foreach (string p in inputs) {
                    if (File.Exists(p)) {
                        var fi = new FileInfo(p);
                        items.Add(new MabkFileToAdd {
                            LocalPath = p,
                            AndroidPath = destBase + "/" + fi.Name,
                            Created = fi.CreationTime,
                            Modified = fi.LastWriteTime
                        });
                    } else if (Directory.Exists(p)) {
                        string dirName = Path.GetFileName(p.TrimEnd('\\', '/'));
                        foreach (string f in Directory.GetFiles(p, "*", SearchOption.AllDirectories)) {
                            var fi = new FileInfo(f);
                            string rel = f.Substring(p.Length).TrimStart('\\', '/').Replace('\\', '/');
                            items.Add(new MabkFileToAdd {
                                LocalPath = f,
                                AndroidPath = destBase + "/" + dirName + "/" + rel,
                                Created = fi.CreationTime,
                                Modified = fi.LastWriteTime
                            });
                        }
                    } else {
                        Console.Error.WriteLine("Warning: not found, skipping: " + p);
                    }
                }

                if (items.Count == 0) {
                    Console.Error.WriteLine("No input files found to add.");
                    return 1;
                }

                byte[] key = MabkCrypto.DefaultKey;
                byte[] iv  = MabkCrypto.DefaultIV;
                if (forceLogin) {
                    Console.WriteLine("Waiting for Lenovo ID login in browser...");
                    string failureReason;
                    if (!LenovoKeyFetcher.FetchKeysViaLogin(CancellationToken.None, out key, out iv, out failureReason)) {
                        throw new Exception("Lenovo ID login failed: " + failureReason);
                    }
                }

                try {
                    MabkArchive.AddFiles(mabkPath, items, key, iv, password, (done, total, name) => {
                        Console.WriteLine(string.Format("[{0}/{1}] Adding {2}", done, total, name));
                    });
                } catch (Exception ex) {
                    if (!forceLogin && string.IsNullOrEmpty(password)) {
                        Console.WriteLine("Default keys failed (" + ex.Message + "). Waiting for Lenovo ID login...");
                        string failureReason;
                        if (LenovoKeyFetcher.FetchKeysViaLogin(CancellationToken.None, out key, out iv, out failureReason)) {
                            MabkArchive.AddFiles(mabkPath, items, key, iv, password, (done, total, name) => {
                                Console.WriteLine(string.Format("[{0}/{1}] Adding {2}", done, total, name));
                            });
                        } else {
                            throw new Exception("Lenovo ID login failed: " + failureReason, ex);
                        }
                    } else {
                        throw;
                    }
                }

                Console.WriteLine("Added " + items.Count + " file(s) -> " + mabkPath + " (" + FormatSize(new FileInfo(mabkPath).Length) + ")");
                return 0;
            } catch (Exception ex) {
                Console.Error.WriteLine("Error: " + ex.Message);
                return 1;
            }
        }

        static int RunExtract(string path, string outDir, bool forceLogin, string password, string filter) {
            try {
                using (var archive = OpenArchive(path, forceLogin, password)) {
                    var resources = archive.LoadAllResources();
                    Directory.CreateDirectory(outDir);

                    DateTime backupTs = ParseFallbackBackupDate(path);
                    var byParent = new Dictionary<int, List<MabkResource>>();
                    foreach (var r in resources) {
                        List<MabkResource> list;
                        if (!byParent.TryGetValue(r.ParentId, out list)) {
                            list = new List<MabkResource>();
                            byParent[r.ParentId] = list;
                        }
                        list.Add(r);
                    }

                    List<MabkResource> topLevel;
                    if (byParent.TryGetValue(0, out topLevel)) {
                        foreach (var r in topLevel) {
                            if (string.Equals(r.Tag, TagBackupInfo, StringComparison.OrdinalIgnoreCase) && !string.IsNullOrEmpty(r.Value)) {
                                try {
                                    var info = Json.Deserialize<Dictionary<string, object>>(r.Value);
                                    DateTime parsed;
                                    object dObj;
                                    if (info != null && info.TryGetValue("DateTime", out dObj) && dObj != null && DateTime.TryParse(dObj.ToString(), out parsed)) {
                                        backupTs = parsed;
                                    }
                                    File.WriteAllText(Path.Combine(outDir, "backup_info.json"), FormatSimpleJson(info), Utf8NoBom);
                                } catch { }
                            }
                        }
                    }

                    int filesExtracted = 0, errors = 0;
                    long totalBytes = 0;
                    if (topLevel != null) {
                        ExtractTree(archive, byParent, topLevel, null, outDir, backupTs, filter, ref filesExtracted, ref totalBytes, ref errors);
                    }

                    File.WriteAllText(Path.Combine(outDir, "metadata.json"), Json.Serialize(resources), Utf8NoBom);
                    Console.WriteLine("Extracted " + filesExtracted + " files (" + FormatSize(totalBytes) + "), " + errors + " errors -> " + outDir);
                    return errors > 0 ? 1 : 0;
                }
            } catch (Exception ex) {
                Console.Error.WriteLine("Error: " + ex.Message);
                return 1;
            }
        }

        static void ExtractTree(
            MabkArchive archive,
            Dictionary<int, List<MabkResource>> byParent,
            List<MabkResource> children,
            string topCategoryTag,
            string outDir,
            DateTime backupTs,
            string filter,
            ref int filesExtracted,
            ref long totalBytes,
            ref int errors) {

            foreach (var res in children) {
                string categoryTag = topCategoryTag ?? res.Tag;

                if (res.AssociatedStreamSize > 0) {
                    bool match = string.IsNullOrEmpty(filter) ||
                                 (!string.IsNullOrEmpty(res.Value) && res.Value.IndexOf(filter, StringComparison.OrdinalIgnoreCase) >= 0) ||
                                 (!string.IsNullOrEmpty(res.Name) && res.Name.IndexOf(filter, StringComparison.OrdinalIgnoreCase) >= 0);
                    if (match) {
                        try {
                            string outFile;
                            DateTime cTime = backupTs, mTime = backupTs;

                            if (!string.IsNullOrEmpty(res.Value) && res.Value.Contains("/")) {
                                outFile = ResolveStoragePath(outDir, res);
                                using (var fs = File.Create(outFile)) archive.CopyStreamTo(res.Id, fs);
                                totalBytes += res.AssociatedStreamSize;
                                GetStorageTimestamps(res, backupTs, out cTime, out mTime);
                            } else if (string.Equals(categoryTag, TagSMS, StringComparison.OrdinalIgnoreCase)) {
                                byte[] data = archive.ReadResourceBytes(res.Id);
                                totalBytes += data.Length;
                                string dir = Path.Combine(outDir, "SMS");
                                Directory.CreateDirectory(dir);
                                outFile = GetUniqueFilePath(dir, "sms_" + res.Id + ".json");
                                File.WriteAllBytes(outFile, data);
                                cTime = mTime = ExtractSmsTimestamp(data, backupTs);
                            } else if (string.Equals(categoryTag, TagCallLogs, StringComparison.OrdinalIgnoreCase)) {
                                byte[] data = archive.ReadResourceBytes(res.Id);
                                totalBytes += data.Length;
                                string dir = Path.Combine(outDir, "CallLogs");
                                Directory.CreateDirectory(dir);
                                outFile = GetUniqueFilePath(dir, "call_" + res.Id + ".json");
                                File.WriteAllBytes(outFile, data);
                                cTime = mTime = ExtractCallLogTimestamp(data, backupTs);
                            } else if (string.Equals(categoryTag, TagContacts, StringComparison.OrdinalIgnoreCase)) {
                                byte[] data = archive.ReadResourceBytes(res.Id);
                                totalBytes += data.Length;
                                string dir = Path.Combine(outDir, "Contacts");
                                Directory.CreateDirectory(dir);
                                string fn = ExtractVCardFn(data, 80);
                                outFile = GetUniqueFilePath(dir, fn != null ? (fn + "_" + res.Id + ".vcf") : ("contact_" + res.Id + ".vcf"));
                                File.WriteAllBytes(outFile, data);
                                cTime = mTime = ExtractVCardRev(data, backupTs);
                            } else {
                                byte[] data = archive.ReadResourceBytes(res.Id);
                                totalBytes += data.Length;
                                string dir = Path.Combine(outDir, "Other_" + res.ParentId);
                                Directory.CreateDirectory(dir);
                                outFile = GetUniqueFilePath(dir, "res_" + res.Id);
                                File.WriteAllBytes(outFile, data);
                            }

                            File.SetCreationTime(outFile, cTime);
                            File.SetLastWriteTime(outFile, mTime);
                            filesExtracted++;
                            if (filesExtracted % 100 == 0) {
                                Console.WriteLine("Progress: " + filesExtracted + " files (" + FormatSize(totalBytes) + ")");
                            }
                        } catch (Exception ex) {
                            errors++;
                            Console.Error.WriteLine("Error extracting Id=" + res.Id + ": " + ex.Message);
                        }
                    }
                }

                List<MabkResource> sub;
                if (byParent.TryGetValue(res.Id, out sub)) {
                    ExtractTree(archive, byParent, sub, categoryTag, outDir, backupTs, filter, ref filesExtracted, ref totalBytes, ref errors);
                }
            }
        }

        static DateTime ParseFallbackBackupDate(string mabkPath) {
            DateTime dt;
            if (DateTime.TryParseExact(Path.GetFileNameWithoutExtension(mabkPath), "yyyyMMddHHmmss", CultureInfo.InvariantCulture, DateTimeStyles.None, out dt)) return dt;
            return File.GetLastWriteTime(mabkPath);
        }

        static void GetStorageTimestamps(MabkResource res, DateTime fallback, out DateTime cDt, out DateTime mDt) {
            mDt = fallback;
            cDt = DateTime.MinValue;
            if (res.Attributes != null) {
                string lm, cr;
                DateTime tmp;
                if (res.Attributes.TryGetValue("LastModifyDateTime", out lm) &&
                    DateTime.TryParseExact(lm, "yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture, DateTimeStyles.None, out tmp)) mDt = tmp;
                if (res.Attributes.TryGetValue("CreateDateTime", out cr) &&
                    DateTime.TryParseExact(cr, "yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture, DateTimeStyles.None, out tmp)) cDt = tmp;
            }
            if (cDt == DateTime.MinValue) cDt = mDt;
        }

        static string ResolveStoragePath(string outDir, MabkResource res) {
            string rel = (res.Value ?? "").Replace('\\', '/');
            const string emu = "/storage/emulated/0/";
            if (rel.StartsWith(emu, StringComparison.OrdinalIgnoreCase)) rel = rel.Substring(emu.Length);
            else rel = rel.TrimStart('/');
            string[] parts = rel.Split(new[] { '/' }, StringSplitOptions.RemoveEmptyEntries);
            string dir = Path.Combine(outDir, "Storage");
            if (parts.Length == 0) { Directory.CreateDirectory(dir); return GetUniqueFilePath(dir, "res_" + res.Id); }
            for (int i = 0; i < parts.Length - 1; i++) {
                if (parts[i] == "." || parts[i] == "..") continue;
                dir = Path.Combine(dir, SanitizeSegment(parts[i]));
            }
            Directory.CreateDirectory(dir);
            return GetUniqueFilePath(dir, SanitizeSegment(parts[parts.Length - 1]));
        }

        static string SanitizeSegment(string seg) {
            char[] invalid = Path.GetInvalidFileNameChars();
            var sb = new StringBuilder(seg.Length);
            foreach (char c in seg) sb.Append((Array.IndexOf(invalid, c) >= 0 || c < 32) ? '_' : c);
            string clean = sb.ToString().Trim().TrimEnd('.');
            return string.IsNullOrEmpty(clean) ? "_" : clean;
        }

        static string GetUniqueFilePath(string dir, string fileName) {
            string candidate = Path.Combine(dir, fileName);
            if (!File.Exists(candidate) && !Directory.Exists(candidate)) return candidate;
            string stem = Path.GetFileNameWithoutExtension(fileName);
            string ext = Path.GetExtension(fileName);
            for (int i = 1; ; i++) {
                string alt = Path.Combine(dir, stem + "_" + i + ext);
                if (!File.Exists(alt) && !Directory.Exists(alt)) return alt;
            }
        }

        static string ExtractVCardFn(byte[] bytes, int maxLen) {
            using (var sr = new StringReader(Encoding.UTF8.GetString(bytes))) {
                string line;
                while ((line = sr.ReadLine()) != null) {
                    if (line.StartsWith("FN:", StringComparison.OrdinalIgnoreCase)) {
                        string fn = line.Substring(3).Trim();
                        if (!string.IsNullOrEmpty(fn)) {
                            string clean = SanitizeSegment(fn);
                            return clean.Length > maxLen ? clean.Substring(0, maxLen) : clean;
                        }
                    }
                }
            }
            return null;
        }

        static DateTime ExtractVCardRev(byte[] bytes, DateTime fallback) {
            using (var sr = new StringReader(Encoding.UTF8.GetString(bytes))) {
                string line;
                while ((line = sr.ReadLine()) != null) {
                    if (line.StartsWith("REV:", StringComparison.OrdinalIgnoreCase)) {
                        DateTime dt;
                        if (DateTime.TryParse(line.Substring(4).Trim(), out dt)) return dt;
                        break;
                    }
                }
            }
            return fallback;
        }

        static DateTime ExtractSmsTimestamp(byte[] bytes, DateTime fallback) {
            try {
                var obj = Json.Deserialize<Dictionary<string, object>>(Encoding.UTF8.GetString(bytes));
                object d; long ms;
                if (obj != null && obj.TryGetValue("date", out d) && d != null && long.TryParse(d.ToString(), out ms))
                    return DateTimeOffset.FromUnixTimeMilliseconds(ms).LocalDateTime;
            } catch { }
            return fallback;
        }

        static DateTime ExtractCallLogTimestamp(byte[] bytes, DateTime fallback) {
            try {
                var obj = Json.Deserialize<Dictionary<string, object>>(Encoding.UTF8.GetString(bytes));
                object d; DateTime dt;
                if (obj != null && obj.TryGetValue("date", out d) && d != null &&
                    DateTime.TryParseExact(d.ToString(), "yyyy/MM/dd HH:mm:ss", CultureInfo.InvariantCulture, DateTimeStyles.None, out dt))
                    return dt;
            } catch { }
            return fallback;
        }

        static string FormatSimpleJson(Dictionary<string, object> dict) {
            var sb = new StringBuilder();
            sb.AppendLine("{");
            int idx = 0;
            foreach (var kv in dict) {
                string val = kv.Value == null ? "null" : ("\"" + kv.Value.ToString().Replace("\\", "\\\\").Replace("\"", "\\\"") + "\"");
                sb.Append("  \"").Append(kv.Key).Append("\": ").Append(val);
                if (++idx < dict.Count) sb.Append(",");
                sb.AppendLine();
            }
            sb.Append("}");
            return sb.ToString();
        }

        static string FormatSize(long bytes) {
            if (bytes < 1024) return bytes + " B";
            if (bytes < 1024 * 1024) return (bytes / 1024.0).ToString("F1") + " KB";
            if (bytes < 1024L * 1024 * 1024) return (bytes / (1024.0 * 1024.0)).ToString("F2") + " MB";
            return (bytes / (1024.0 * 1024.0 * 1024.0)).ToString("F2") + " GB";
        }
    }
}
