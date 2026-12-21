using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Threading;
using SharpCompress.Archives;
using SharpCompress.Common;
using SharpCompress.Readers;
using WinXplorer.Models;

namespace WinXplorer.Services
{
    /// <summary>
    /// Archives as folders: zip, 7z, rar, tar (+ .gz/.bz2/.xz) and zip-based formats (jar, apk, epub, nupkg...).
    /// A path like "D:\a\photos.zip\2023\img.jpg" points inside an archive. Browsing is read-only; files are
    /// extracted to a temporary folder when they are opened, dragged out or copied.
    /// New archives are written as .zip (Windows' own zip support, no extra code).
    /// </summary>
    public static class Archives
    {
        private sealed class Entry
        {
            public string Inner;          // "2023\img.jpg"
            public bool Dir;
            public long Size, Packed;
            public DateTime Modified;
            public bool Encrypted;
        }

        private sealed class Listing
        {
            public DateTime Stamp;
            public long Length;
            public Dictionary<string, List<Entry>> Children = new(StringComparer.OrdinalIgnoreCase); // folder ("" = root) → items
            public Dictionary<string, Entry> All = new(StringComparer.OrdinalIgnoreCase);
            public long Total, TotalPacked;
            public int Files, Folders;
            public bool Encrypted, Solid;
        }

        private static readonly Dictionary<string, Listing> _cache = new(StringComparer.OrdinalIgnoreCase);
        private static readonly object _lock = new();

        // ---------------- passwords ----------------
        /// <summary>Passwords typed for archives in this session (kept in memory only, never saved).</summary>
        private static readonly Dictionary<string, string> _passwords = new(StringComparer.OrdinalIgnoreCase);

        private static ReaderOptions Opts(string archive)
        {
            lock (_passwords) return new ReaderOptions { Password = _passwords.TryGetValue(archive, out var pw) ? pw : null };
        }

        public sealed class ArchiveLockedException : Exception { public ArchiveLockedException() : base(Loc.T("ArchivePassword")) { } }

        public static bool IsPasswordError(Exception ex)
        {
            for (var e = ex; e != null; e = e.InnerException)
                if (e is ArchiveLockedException || e is SharpCompress.Common.CryptographicException || e is System.Security.Cryptography.CryptographicException
                    || e.Message.Contains("password", StringComparison.OrdinalIgnoreCase) || e.Message.Contains("encrypt", StringComparison.OrdinalIgnoreCase))
                    return true;
            return false;
        }

        /// <summary>The archive's files (or its list itself) are locked with a password.</summary>
        public static bool NeedsPassword(string archive)
        {
            try { return Get(archive).Encrypted; }
            catch (Exception ex) { return IsPasswordError(ex); }
        }

        /// <summary>Archives whose password the user asked to keep until the archive is closed (no pane shows it any more).</summary>
        private static readonly HashSet<string> _remember = new(StringComparer.OrdinalIgnoreCase);

        private static bool HasPassword(string archive) { lock (_passwords) return _passwords.ContainsKey(archive); }
        private static void SetPassword(string archive, string pw, bool remember = false)
        {
            lock (_passwords)
            {
                if (pw == null) { _passwords.Remove(archive); _remember.Remove(archive); }
                else { _passwords[archive] = pw; if (remember) _remember.Add(archive); else _remember.Remove(archive); }
            }
            lock (_lock) _cache.Remove(archive);
        }

        private static List<string> ArchivesOf(IEnumerable<string> paths) =>
            paths.Select(p => IsArchive(p) && Split(p) is not { inner.Length: > 0 } ? p : Split(p)?.archive).Where(a => a != null).Distinct(StringComparer.OrdinalIgnoreCase).ToList();

        /// <summary>
        /// Asks for the password (UI thread) of every locked archive among <paramref name="paths"/> that has none yet.
        /// The password is checked in the prompt itself (a wrong one is said there and asked again). False when the user cancelled.
        /// </summary>
        public static bool AskPasswords(IEnumerable<string> paths, bool wrong = false)
        {
            ReleaseClosed();
            foreach (var a in ArchivesOf(paths))
            {
                if (!wrong && HasPassword(a)) continue;
                if (!wrong && !NeedsPassword(a)) continue;
                var r = Views.PasswordPrompt.Ask(Path.GetFileName(a), wrong, pw => CheckPassword(a, pw));
                if (r == null) return false;
                SetPassword(a, r.Value.password, r.Value.remember);
            }
            return true;
        }

        /// <summary>
        /// Runs <paramref name="work"/> (extracting from archives, UI thread) after asking for the passwords it needs;
        /// a wrong password is asked again. Cancelling throws <see cref="OperationCanceledException"/>.
        /// Passwords not marked "don't ask again" are forgotten afterwards – the next action asks again.
        /// </summary>
        public static T Unlocked<T>(IEnumerable<string> paths, Func<T> work)
        {
            var list = paths.ToList();
            try
            {
                if (!AskPasswords(list)) throw new OperationCanceledException();
                for (int i = 0; ; i++)
                {
                    try { return work(); }
                    catch (Exception ex) when (i < 4 && IsPasswordError(ex))
                    {
                        if (!AskPasswords(list.Where(p => Split(p) is { } sp && NeedsPasswordQuiet(sp.archive)), true)) throw new OperationCanceledException();
                    }
                }
            }
            finally { Release(list); }
        }

        public static void ForgetPasswords(IEnumerable<string> paths)
        {
            foreach (var a in ArchivesOf(paths)) SetPassword(a, null);
        }

        /// <summary>After an action: passwords typed only for it are forgotten (the archive's list stays readable).</summary>
        public static void Release(IEnumerable<string> paths)
        {
            lock (_passwords)
                foreach (var a in ArchivesOf(paths))
                    if (!_remember.Contains(a)) _passwords.Remove(a);
        }

        /// <summary>"Don't ask again until the archive is closed": forgets the passwords of archives no pane shows any more.</summary>
        public static void ReleaseClosed()
        {
            List<string> kept;
            lock (_passwords) { if (_remember.Count == 0) return; kept = _remember.ToList(); }
            var open = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            try
            {
                foreach (var w in System.Windows.Application.Current?.Windows.OfType<WinXplorer.MainWindow>() ?? Enumerable.Empty<WinXplorer.MainWindow>())
                    foreach (var p in w.VM?.AllPanes ?? Enumerable.Empty<ViewModels.PaneViewModel>())
                        if (p?.Path is { } path && path.Length > 3) foreach (var a in kept) if (path.StartsWith(a, StringComparison.OrdinalIgnoreCase) && (path.Length == a.Length || path[a.Length] == '\\')) open.Add(a);
            }
            catch { return; }
            lock (_passwords)
                foreach (var a in kept.Where(a => !open.Contains(a))) { _passwords.Remove(a); _remember.Remove(a); }
        }

        /// <summary>
        /// Does <paramref name="pw"/> open the archive? Reads its smallest locked file and compares the checksum:
        /// a wrong zip password often "works" and gives garbage instead of an error.
        /// </summary>
        public static bool CheckPassword(string archive, string pw)
        {
            try
            {
                if (IsTarCompressed(archive)) return true;
                using var a = ArchiveFactory.OpenArchive(archive, new ReaderOptions { Password = pw });
                var files = a.Entries.Where(e => !e.IsDirectory).ToList();   // encrypted names: a wrong password fails here
                if (files.Count == 0) return !(new FileInfo(archive).Length > 64 && Path.GetExtension(archive).ToLowerInvariant() is ".7z" or ".rar");
                if (a.IsSolid)
                {
                    using var r = a.ExtractAllEntries();
                    while (r.MoveToNextEntry())
                    {
                        if (r.Entry.IsDirectory) continue;
                        using var c = new CrcStream();
                        r.WriteEntryTo(c);
                        return r.Entry.Crc == 0 || (uint)r.Entry.Crc == c.Crc;
                    }
                    return true;
                }
                var e = files.OrderBy(x => x.IsEncrypted ? 0 : 1).ThenBy(x => x.Size).First();
                using (var c = new CrcStream())
                {
                    using (var s = e.OpenEntryStream()) s.CopyTo(c);
                    return e.Crc == 0 || (uint)e.Crc == c.Crc;
                }
            }
            catch { return false; }
        }

        /// <summary>Counts a CRC-32 of what is written to it (the checksum archives keep for each file).</summary>
        private sealed class CrcStream : Stream
        {
            private static readonly uint[] Table = Enumerable.Range(0, 256).Select(i =>
            {
                uint c = (uint)i;
                for (int k = 0; k < 8; k++) c = (c & 1) != 0 ? 0xEDB88320 ^ (c >> 1) : c >> 1;
                return c;
            }).ToArray();
            private uint _crc = 0xFFFFFFFF;
            public uint Crc => ~_crc;
            public static uint Of(string file)
            {
                using var c = new CrcStream();
                using (var f = File.OpenRead(file)) f.CopyTo(c);
                return c.Crc;
            }
            public override void Write(byte[] buffer, int offset, int count)
            {
                var crc = _crc;
                for (int i = offset; i < offset + count; i++) crc = Table[(crc ^ buffer[i]) & 0xFF] ^ (crc >> 8);
                _crc = crc;
            }
            public override bool CanRead => false; public override bool CanSeek => false; public override bool CanWrite => true;
            public override long Length => 0; public override long Position { get => 0; set { } }
            public override void Flush() { }
            public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
            public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
            public override void SetLength(long value) { }
        }

        private static bool NeedsPasswordQuiet(string archive) => HasPassword(archive) || NeedsPassword(archive);

        public static bool IsArchive(string path) => !string.IsNullOrEmpty(path) && FileTypes.Archive.Contains(Path.GetExtension(path));

        /// <summary>Splits "D:\x\a.zip\sub\f.txt" into ("D:\x\a.zip", "sub\f.txt"). Null when the path is not inside an archive.</summary>
        public static (string archive, string inner)? Split(string path)
        {
            if (string.IsNullOrEmpty(path) || path.Length < 4) return null;
            var p = path.TrimEnd('\\');
            int i = p.Length;
            while (i > 3)
            {
                var head = p[..i];
                if (IsArchive(head) && File.Exists(head)) return (head, i < p.Length ? p[(i + 1)..] : "");
                i = p.LastIndexOf('\\', i - 1);
                if (i < 0) break;
            }
            return null;
        }

        public static bool IsInside(string path) => Split(path) is { } s && (s.inner.Length > 0 || IsArchive(path));

        private static bool IsTarCompressed(string path)
        {
            var n = Path.GetFileName(path).ToLowerInvariant();
            return n.EndsWith(".tgz") || n.EndsWith(".tbz2") || n.EndsWith(".txz") || n.Contains(".tar.");
        }

        private static Listing Get(string archive)
        {
            var fi = new FileInfo(archive);
            lock (_lock)
                if (_cache.TryGetValue(archive, out var c) && c.Stamp == fi.LastWriteTimeUtc && c.Length == fi.Length) return c;

            var l = new Listing { Stamp = fi.LastWriteTimeUtc, Length = fi.Length };
            void Add(string key, bool dir, long size, long packed, DateTime? mod, bool enc)
            {
                if (string.IsNullOrEmpty(key)) return;
                var inner = key.Replace('/', '\\').Trim('\\');
                if (inner.Length == 0 || inner.Split('\\').Any(s => s is ".." or ".")) return;
                if (l.All.ContainsKey(inner)) { if (!dir) l.All[inner].Size = size; return; }
                // parent folders that have no entry of their own
                var parent = Path.GetDirectoryName(inner) ?? "";
                if (parent.Length > 0 && !l.All.ContainsKey(parent)) Add(parent, true, 0, 0, null, false);
                var e = new Entry { Inner = inner, Dir = dir, Size = dir ? 0 : size, Packed = packed, Modified = mod ?? DateTime.MinValue, Encrypted = enc };
                l.All[inner] = e;
                if (!l.Children.TryGetValue(parent, out var list)) l.Children[parent] = list = new List<Entry>();
                list.Add(e);
                if (dir) l.Folders++; else { l.Files++; l.Total += size; l.TotalPacked += packed; }
                if (enc) l.Encrypted = true;
            }

            if (IsTarCompressed(archive))
            {
                using var fs = File.OpenRead(archive);
                using var r = ReaderFactory.OpenReader(fs, Opts(archive));
                while (r.MoveToNextEntry())
                    Add(r.Entry.Key, r.Entry.IsDirectory, r.Entry.Size, r.Entry.CompressedSize, r.Entry.LastModifiedTime, r.Entry.IsEncrypted);
            }
            else try
            {
                using var a = ArchiveFactory.OpenArchive(archive, Opts(archive));
                try { l.Solid = a.IsSolid; } catch { }
                foreach (var e in a.Entries)
                {
                    var key = e.Key;
                    // single-file .gz / .bz2 / .xz: the file inside has the archive's name without the extension
                    if (string.IsNullOrEmpty(key)) key = Path.GetFileNameWithoutExtension(archive);
                    Add(key, e.IsDirectory, e.Size, e.CompressedSize, e.LastModifiedTime, e.IsEncrypted);
                }
            }
            // a wrong password for encrypted names reads as garbage ("data error", "crc"…): it is the password
            catch (Exception) when (HasPassword(archive)) { throw new ArchiveLockedException(); }
            // 7z / rar with encrypted names: without the password nothing at all can be read from it
            if (l.All.Count == 0 && fi.Length > 64
                && Path.GetExtension(archive).ToLowerInvariant() is ".7z" or ".rar")
                throw new ArchiveLockedException();
            // read with a password: locked, even when the entries don't say so (7z with encrypted names)
            if (HasPassword(archive)) l.Encrypted = true;
            lock (_lock)
            {
                if (_cache.Count > 6) _cache.Clear();
                _cache[archive] = l;
            }
            return l;
        }

        /// <summary>Solid 7z / rar: single files can only be reached by decompressing everything before them.</summary>
        public static bool IsSolid(string archive) { try { return Get(archive).Solid; } catch { return false; } }

        /// <summary>The items of a folder inside an archive, as FileItems with virtual paths.</summary>
        public static List<FileItem> List(string path, CancellationToken ct)
        {
            var (archive, inner) = Split(path) ?? throw new DirectoryNotFoundException(path);
            var l = Get(archive);
            if (!l.Children.TryGetValue(inner, out var list))
            {
                if (inner.Length == 0) return new List<FileItem>();
                throw new DirectoryNotFoundException(path);
            }
            var stamp = File.GetLastWriteTime(archive);
            return list.Select(e => new FileItem
            {
                Name = Path.GetFileName(e.Inner),
                FullPath = archive + "\\" + e.Inner,
                IsDirectory = e.Dir,
                Size = e.Size,
                Modified = e.Modified == DateTime.MinValue ? stamp : e.Modified,
                Attributes = (uint)(e.Dir ? 0x10 : 0x20) | 0x1, // read-only
                InArchive = true,
            }).ToList();
        }

        /// <summary>"12 files, 3 folders · 4.1 MB (packed 1.2 MB)" and the first entries, for the preview panel.</summary>
        public static (int files, int folders, long total, long packed, bool encrypted, List<(string path, long size, DateTime mod, bool dir)> entries) Summary(string archive, int max)
        {
            var l = Get(archive);
            var entries = l.All.Values.OrderBy(e => e.Inner, StringComparer.OrdinalIgnoreCase).Take(max)
                .Select(e => (e.Inner, e.Size, e.Modified, e.Dir)).ToList();
            return (l.Files, l.Folders, l.Total, l.TotalPacked, l.Encrypted, entries);
        }

        // ---------------- extracting ----------------
        private static string TempRoot => Path.Combine(Path.GetTempPath(), "WinXplorer", "archives");

        /// <summary>Where an archive's files are extracted for opening (one folder per archive version).</summary>
        private static string TempFor(string archive)
        {
            var fi = new FileInfo(archive);
            // stable across runs (string.GetHashCode isn't): the same archive reuses its folder
            uint h = 2166136261;
            foreach (var c in archive.ToLowerInvariant() + "|" + fi.LastWriteTimeUtc.Ticks) h = (h ^ c) * 16777619;
            var key = h.ToString("X8");
            return Path.Combine(TempRoot, Path.GetFileNameWithoutExtension(archive) + "-" + key);
        }

        /// <summary>
        /// Where <see cref="Materialize"/> will put these items – without extracting anything yet
        /// (dragging out of an archive: the files are only extracted when they are dropped).
        /// </summary>
        public static List<string> FuturePaths(IEnumerable<string> paths)
        {
            var result = new List<string>();
            foreach (var p in paths)
            {
                if (Split(p) is not { } s || s.inner.Length == 0) { result.Add(p); continue; }
                var dir = TempFor(s.archive);
                var full = Path.Combine(dir, Norm(s.inner));
                Directory.CreateDirectory(Path.GetDirectoryName(full)!);
                result.Add(full);
            }
            return result;
        }

        /// <summary>
        /// Real files for items inside archives (extracted to a temporary folder) – for opening, drag &amp; drop, copy.
        /// Paths outside archives are returned unchanged.
        /// </summary>
        public static List<string> Materialize(IEnumerable<string> paths)
        {
            var result = new List<string>();
            foreach (var g in paths.GroupBy(p => Split(p)?.archive ?? "", StringComparer.OrdinalIgnoreCase))
            {
                if (g.Key.Length == 0) { result.AddRange(g); continue; }
                var dir = TempFor(g.Key);
                var wanted = g.Select(p => Split(p)!.Value.inner).Where(i => i.Length > 0).ToList();
                try { Directory.CreateDirectory(dir); Directory.SetLastWriteTime(dir, DateTime.Now); } catch { }   // in use: not cleaned up yet
                // locked archives: always fresh (a file left by a wrong password must not be handed out again)
                bool locked; try { locked = Get(g.Key).Encrypted; } catch { locked = true; }
                ExtractTo(g.Key, dir, wanted, overwrite: locked);
                result.AddRange(wanted.Select(w => Path.Combine(dir, w)));
            }
            return result;
        }

        /// <summary>
        /// Extracts the whole archive (inner = null) or the given items (files, or folders with everything below)
        /// into <paramref name="target"/>, keeping their folder structure relative to the archive's root.
        /// </summary>
        public static void ExtractTo(string archive, string target, IList<string> inner, bool overwrite = true, Action<int> progress = null)
        {
            Directory.CreateDirectory(target);
            var full = Path.GetFullPath(target).TrimEnd('\\') + "\\";
            bool Want(string key)
            {
                if (inner == null) return true;
                key = key.Replace('/', '\\').Trim('\\');
                foreach (var i in inner)
                    if (string.Equals(key, i, StringComparison.OrdinalIgnoreCase) || key.StartsWith(i + "\\", StringComparison.OrdinalIgnoreCase)) return true;
                return false;
            }
            int n = 0;
            bool locked = HasPassword(archive);
            void Write(string key, bool dir, Action<string> writeFile, bool enc = false, long crc = 0)
            {
                if (string.IsNullOrEmpty(key)) key = Path.GetFileNameWithoutExtension(archive);
                var rel = key.Replace('/', '\\').Trim('\\');
                if (!Want(rel)) return;
                var dest = Path.GetFullPath(Path.Combine(target, rel));
                if (!dest.StartsWith(full, StringComparison.OrdinalIgnoreCase)) return; // "..\..\" entries: never outside the target
                if (dir) { Directory.CreateDirectory(dest); return; }
                if (!overwrite && File.Exists(dest)) return;
                Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
                try
                {
                    writeFile(dest);
                    // a wrong zip password can "work" and give garbage: the checksum tells
                    if ((enc || locked) && crc != 0 && CrcStream.Of(dest) != (uint)crc) throw new ArchiveLockedException();
                }
                catch (Exception ex)
                {
                    // a wrong password or a broken entry leaves an empty / half file behind: never keep it
                    try { File.Delete(dest); } catch { }
                    // from a locked archive anything but a disk error ("size does not match", "data error"…) is the password
                    if ((enc || locked) && ex is not ArchiveLockedException && ex is not UnauthorizedAccessException && ex.GetType() != typeof(IOException)
                        && ex is not DirectoryNotFoundException && ex is not PathTooLongException) throw new ArchiveLockedException();
                    throw;
                }
                progress?.Invoke(++n);
            }
            var opts = new ExtractionOptions { Overwrite = true, PreserveFileTime = true, ExtractFullPath = false };

            if (IsTarCompressed(archive) || Path.GetExtension(archive).Equals(".7z", StringComparison.OrdinalIgnoreCase) && inner == null)
            {
                // streaming: one pass (fast for solid 7z and compressed tar)
                using var fs = File.OpenRead(archive);
                using var r = IsTarCompressed(archive) ? ReaderFactory.OpenReader(fs, Opts(archive)) : ArchiveFactory.OpenArchive(fs, Opts(archive)).ExtractAllEntries();
                while (r.MoveToNextEntry())
                    Write(r.Entry.Key, r.Entry.IsDirectory, dest => r.WriteEntryToFile(dest, opts), r.Entry.IsEncrypted, r.Entry.Crc);
                return;
            }
            using var a = ArchiveFactory.OpenArchive(archive, Opts(archive));
            if (a.IsSolid)
            {
                // solid 7z / rar: random access to an entry decompresses wrongly ("crc mismatch") and re-reads the
                // whole stream for every file – read it once, in order, and stop when every wanted file is out
                var left = inner == null ? null : new HashSet<string>(inner.Select(Norm), StringComparer.OrdinalIgnoreCase);
                bool onlyFiles = left != null && left.All(i => a.Entries.Any(e => !e.IsDirectory && string.Equals(Norm(e.Key), i, StringComparison.OrdinalIgnoreCase)));
                using var r = a.ExtractAllEntries();
                while (r.MoveToNextEntry())
                {
                    var k = Norm(r.Entry.Key);
                    Write(r.Entry.Key, r.Entry.IsDirectory, dest => r.WriteEntryToFile(dest, opts), r.Entry.IsEncrypted, r.Entry.Crc);
                    if (onlyFiles && left.Remove(k) && left.Count == 0) break;
                }
                return;
            }
            foreach (var e in a.Entries)
                Write(e.Key, e.IsDirectory, dest => e.WriteToFile(dest, opts), e.IsEncrypted, e.Crc);
        }

        private static string Norm(string k) => (k ?? "").Replace('/', Path.DirectorySeparatorChar).Trim(Path.DirectorySeparatorChar);

        /// <summary>Folder name for "Extract here": "photos.zip" → "photos", "x.tar.gz" → "x".</summary>
        public static string BaseName(string archive)
        {
            var n = Path.GetFileName(archive);
            foreach (var e in new[] { ".tar.gz", ".tar.bz2", ".tar.xz", ".tar.zst" })
                if (n.EndsWith(e, StringComparison.OrdinalIgnoreCase)) return n[..^e.Length];
            return Path.GetFileNameWithoutExtension(n);
        }

        // ---------------- creating ----------------
        /// <summary>Writes the given files / folders into a new .zip.</summary>
        public static void CreateZip(string zip, IList<string> sources, Action<long, long> progress = null, CancellationToken ct = default)
        {
            var tmp = zip + ".part";
            try
            {
                // first the list (folders, files with sizes) so the progress can be told in bytes
                var dirs = new List<string>();
                var files = new List<(string path, string rel, long size)>();
                long total = 0;
                foreach (var src in sources)
                {
                    var s = src.TrimEnd('\\');
                    var baseDir = Path.GetDirectoryName(s) ?? "";
                    if (Directory.Exists(s))
                    {
                        var opt = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, AttributesToSkip = FileAttributes.ReparsePoint };
                        dirs.Add(Rel(baseDir, s) + "/");
                        foreach (var d in Directory.EnumerateDirectories(s, "*", opt)) dirs.Add(Rel(baseDir, d) + "/");
                        foreach (var f in new DirectoryInfo(s).EnumerateFiles("*", opt))
                        {
                            ct.ThrowIfCancellationRequested();
                            if (string.Equals(f.FullName, tmp, StringComparison.OrdinalIgnoreCase) || string.Equals(f.FullName, zip, StringComparison.OrdinalIgnoreCase)) continue;
                            files.Add((f.FullName, Rel(baseDir, f.FullName), f.Length)); total += f.Length;
                        }
                    }
                    else if (File.Exists(s)) { var l = new FileInfo(s).Length; files.Add((s, Path.GetFileName(s), l)); total += l; }
                }
                long done = 0;
                var buf = new byte[1 << 20];
                using (var fs = new FileStream(tmp, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 20))
                using (var z = new ZipArchive(fs, ZipArchiveMode.Create))
                {
                    foreach (var d in dirs) z.CreateEntry(d);
                    foreach (var (path, rel, _) in files)
                    {
                        ct.ThrowIfCancellationRequested();
                        var e = z.CreateEntry(rel, Level(path));
                        try { e.LastWriteTime = File.GetLastWriteTime(path); } catch { }
                        using var input = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1 << 16);
                        using var output = e.Open();
                        int n;
                        while ((n = input.Read(buf, 0, buf.Length)) > 0)
                        {
                            ct.ThrowIfCancellationRequested();
                            output.Write(buf, 0, n);
                            done += n;
                            progress?.Invoke(done, total);
                        }
                    }
                }
                progress?.Invoke(total, total);
                File.Move(tmp, zip, true);
            }
            catch
            {
                try { File.Delete(tmp); } catch { }
                throw;
            }

            static string Rel(string baseDir, string p) => Path.GetRelativePath(baseDir, p).Replace('\\', '/');
            // already-compressed files: store them (fast, they wouldn't get smaller)
            static CompressionLevel Level(string f) => FileTypes.Archive.Contains(Path.GetExtension(f)) || FileTypes.Video.Contains(Path.GetExtension(f))
                || Path.GetExtension(f).ToLowerInvariant() is ".jpg" or ".jpeg" or ".png" or ".mp3" or ".m4a" or ".webp" or ".heic" or ".docx" or ".xlsx" or ".pptx"
                ? CompressionLevel.NoCompression : CompressionLevel.Optimal;
        }

        /// <summary>Removes temporary extractions older than a day (called at startup).</summary>
        /// <summary>Removes copies taken out of archives (and folders left empty) – once they were copied where they belong.</summary>
        public static void DeleteTemp(IEnumerable<string> paths)
        {
            var root = TempRoot.TrimEnd('\\') + "\\";
            foreach (var p in paths)
            {
                if (p == null || !p.StartsWith(root, StringComparison.OrdinalIgnoreCase)) continue;
                try { if (Directory.Exists(p)) Directory.Delete(p, true); else if (File.Exists(p)) File.Delete(p); } catch { }
                // empty parents up to the archives folder
                for (var d = Path.GetDirectoryName(p); d != null && d.StartsWith(root, StringComparison.OrdinalIgnoreCase); d = Path.GetDirectoryName(d))
                {
                    try { if (Directory.EnumerateFileSystemEntries(d).Any()) break; Directory.Delete(d); } catch { break; }
                }
            }
        }

        /// <summary>
        /// Files taken out of archives to open, drag or copy them are temporary: a folder not used for
        /// <paramref name="olderThan"/> (default one hour) is deleted. Runs at start and when a window closes.
        /// </summary>
        public static void CleanTemp(TimeSpan? olderThan = null)
        {
            var age = olderThan ?? TimeSpan.FromHours(1);
            try
            {
                if (!Directory.Exists(TempRoot)) return;
                foreach (var d in Directory.GetDirectories(TempRoot))
                    if (DateTime.Now - Directory.GetLastWriteTime(d) > age)
                        try { Directory.Delete(d, true); } catch { }   // files still open in a program stay until next time
            }
            catch { }
        }
    }
}
