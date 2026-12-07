// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.
using FSO.Files.Formats.IFF;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace FSO.Content.TS1
{
    /// <summary>
    /// The content of one file of a save transaction. Phase 1 writes it to a temporary file before any existing
    /// save is touched (FS-01).
    /// </summary>
    internal abstract class SavePayload
    {
        public abstract void WriteTo(Stream stream);
    }

    /// <summary>An IFF written by its chunk writers: a file Dayframe builds or edits.</summary>
    internal sealed class IffPayload : SavePayload
    {
        public IffFile File { get; }

        public IffPayload(IffFile file)
        {
            File = file;
        }

        public override void WriteTo(Stream stream)
        {
            if (File == null) throw new InvalidDataException("No IFF to write.");
            File.Write(stream);
        }
    }

    /// <summary>
    /// Bytes written exactly as given. A native lot (a template or the session's base copy) is restored this way:
    /// its chunks are never re-serialized, so chunk types without a writer and unknown chunks stay as they were (FS-01).
    /// </summary>
    internal sealed class RawPayload : SavePayload
    {
        private readonly byte[] Bytes;

        public RawPayload(byte[] bytes)
        {
            Bytes = bytes ?? throw new ArgumentNullException(nameof(bytes));
        }

        public override void WriteTo(Stream stream)
        {
            stream.Write(Bytes, 0, Bytes.Length);
        }
    }

    // Prepare every file before touching existing saves. Roll back completed
    // replacements on ordinary IO failure. FS-08: the transaction is also recorded
    // in a manifest next to its files, so a save cut short (crash, killed process,
    // power cut) is finished at the next start: before the commit point every file
    // goes back to its old content, after it every file keeps the new content.
    internal static class TS1SaveTransaction
    {
        // FS-08: the manifest's name carries its state: prepared (".json"), past the commit point (".committed.json"),
        // or being undone (".rollback.json"). A manifest is written as ".json.part" and renamed, so it is never partial.
        private const string ManifestPrefix = ".dayframe-txn-";
        private const string PreparedExtension = ".json";
        private const string CommittedExtension = ".committed.json";
        private const string RollbackExtension = ".rollback.json";
        private const string PartialExtension = ".json.part";
        private static readonly Regex ManifestName = new Regex(@"^\.dayframe-txn-[0-9a-f]{32}(\.committed|\.rollback)?\.json$", RegexOptions.IgnoreCase);
        private static readonly Regex MarkerName = new Regex(@"\.dayframe-[0-9a-f]{32}\.(tmp|bak)$", RegexOptions.IgnoreCase);
        // Saves of this process whose rollback could not finish. The next save finishes them first, so a later start
        // never puts an old backup over newer files.
        private static readonly List<string> PendingRollbacks = new List<string>();

        private sealed class PendingFile
        {
            public string Path;
            public string Temporary;
            public string Backup;
            public bool Existed;
            public bool ReplacementAttempted;
            public bool Applied;
            public bool Restored;
        }

        public static void Commit(IDictionary<string, IffFile> files, Action<string, string, string> replace = null)
        {
            CommitCore(AsPayloads(files), replace, null);
        }

        public static void Commit(IDictionary<string, SavePayload> files, Action<string, string, string> replace = null)
        {
            CommitCore(files, replace, null);
        }

        public static void CommitCreation(IDictionary<string, IffFile> files, ISet<string> newFiles)
        {
            CommitCore(AsPayloads(files), null, newFiles);
        }

        public static void CommitCreation(IDictionary<string, SavePayload> files, ISet<string> newFiles)
        {
            CommitCore(files, null, newFiles);
        }

        /// <summary>Errors no handler should catch: the process cannot go on safely after them.</summary>
        internal static bool IsFatal(Exception error)
        {
            return error is OutOfMemoryException || error is StackOverflowException || error is AccessViolationException
                || error is System.Threading.ThreadAbortException || error is InsufficientExecutionStackException;
        }

        private static List<KeyValuePair<string, SavePayload>> AsPayloads(IDictionary<string, IffFile> files)
        {
            // Keeps the caller's order: files are replaced in this order and rolled back in reverse.
            return files.Select(file => new KeyValuePair<string, SavePayload>(file.Key, new IffPayload(file.Value))).ToList();
        }

        /// <summary>
        /// Run at startup (InitSpecific), before the neighbourhood is read. FS-08: every save recorded under rootPath that
        /// was cut short is finished: kept when it had passed its commit point (or had replaced every file), undone
        /// otherwise. Then leftovers no transaction refers to: an unfinished temporary file is removed; a backup whose
        /// file exists is stale and removed, so it can never bring an old file back; a backup whose file is missing (a
        /// save cut short inside File.Replace before FS-08) is moved back, as before.
        /// </summary>
        public static int RecoverInterruptedTransactions(string rootPath)
        {
            if (string.IsNullOrEmpty(rootPath) || !Directory.Exists(rootPath)) return 0;
            rootPath = Path.GetFullPath(rootPath);
            int recovered = 0;
            var referenced = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            bool allManifestsRead = true;
            foreach (var manifest in Directory.EnumerateFiles(rootPath, ManifestPrefix + "*", SearchOption.AllDirectories).ToList())
            {
                var name = Path.GetFileName(manifest);
                if (name.EndsWith(PartialExtension, StringComparison.OrdinalIgnoreCase))
                {
                    // Written before phase 2 began: no original was touched yet.
                    Console.Error.WriteLine("Save recovery removed an unfinished transaction record: " + manifest);
                    Cleanup(manifest);
                    continue;
                }
                if (!ManifestName.IsMatch(name)) continue;
                List<PendingFile> items;
                try
                {
                    items = ReadManifest(manifest, rootPath);
                }
                catch (Exception error) when (!IsFatal(error))
                {
                    // Its files are unknown, so no leftover is touched below; the record is kept for a later start.
                    allManifestsRead = false;
                    Console.Error.WriteLine("Save recovery could not read " + manifest + "; it is kept: " + error.Message);
                    continue;
                }
                foreach (var item in items)
                {
                    referenced.Add(item.Temporary);
                    referenced.Add(item.Backup);
                }
                try
                {
                    FinishManifest(manifest, items);
                    recovered++;
                    lock (PendingRollbacks) PendingRollbacks.RemoveAll(p => p.Equals(manifest, StringComparison.OrdinalIgnoreCase));
                }
                catch (Exception error) when (!IsFatal(error))
                {
                    Console.Error.WriteLine("Save recovery could not finish " + manifest + "; it is kept for the next start: " + error.Message);
                }
            }
            if (!allManifestsRead) return recovered;

            foreach (var marker in Directory.EnumerateFiles(rootPath, "*.dayframe-*", SearchOption.AllDirectories).ToList())
            {
                if (!MarkerName.IsMatch(marker) || referenced.Contains(Path.GetFullPath(marker))) continue;
                var targetPath = marker.Substring(0, marker.LastIndexOf(".dayframe-", StringComparison.OrdinalIgnoreCase));
                if (marker.EndsWith(".tmp", StringComparison.OrdinalIgnoreCase))
                {
                    // Phase 1 of a save cut short before its manifest: the original was never touched.
                    Console.Error.WriteLine("Save recovery removed an unfinished temporary file: " + marker);
                    Cleanup(marker);
                }
                else if (File.Exists(targetPath))
                {
                    // FS-08: a backup no transaction refers to is stale. Removed now, it can never resurrect an old file.
                    Console.Error.WriteLine("Save recovery removed a stale backup: " + marker);
                    Cleanup(marker);
                }
                else
                {
                    File.Move(marker, targetPath);
                    recovered++;
                }
            }
            return recovered;
        }

        private static void CommitCore(IEnumerable<KeyValuePair<string, SavePayload>> files, Action<string, string, string> replace, ISet<string> newFiles)
        {
            replace = replace ?? File.Replace;
            // FS-08: a save of this session whose rollback failed is undone before anything new is written.
            FinishPendingRollbacks();
            var pending = new List<PendingFile>();
            string manifest = null;
            bool committed = false;
            bool rolledBack = false;
            try
            {
                foreach (var file in files)
                {
                    var createOnly = newFiles != null && newFiles.Contains(file.Key);
                    if (createOnly && (File.Exists(file.Key) || Directory.Exists(file.Key)))
                        throw new IOException("New character destination already exists: " + file.Key);
                    var suffix = ".dayframe-" + Guid.NewGuid().ToString("N");
                    var item = new PendingFile
                    {
                        Path = file.Key,
                        Temporary = file.Key + suffix + ".tmp",
                        Backup = file.Key + suffix + ".bak",
                        // New characters must never replace a destination, including
                        // one created by another writer during serialization.
                        Existed = !createOnly && File.Exists(file.Key)
                    };
                    pending.Add(item);
                    WriteTemporary(item, file.Value);
                }

                // FS-08: every new file is on disk; record the transaction before any original is touched.
                manifest = WriteManifest(pending);

                foreach (var item in pending)
                {
                    if (item.Existed)
                    {
                        // ReplaceFileW can move the old target to Backup before throwing.
                        item.ReplacementAttempted = true;
                        replace(item.Temporary, item.Path, item.Backup);
                    }
                    else File.Move(item.Temporary, item.Path);
                    item.Applied = true;
                }
                // FS-08: the commit point. From here a recovery keeps the new files.
                if (manifest != null) manifest = Rename(manifest, CommittedExtension);
                committed = true;
            }
            catch (Exception failure)
            {
                // FS-08: from here a recovery undoes this save too, even if the rollback below is cut short.
                if (manifest != null) manifest = TryRename(manifest, RollbackExtension);
                var rollbackErrors = new List<Exception>();
                for (int i = pending.Count - 1; i >= 0; i--)
                {
                    var item = pending[i];
                    if (!item.Applied && !(item.ReplacementAttempted && File.Exists(item.Backup))) continue;
                    try
                    {
                        if (item.Existed)
                        {
                            // Keep the recovery copy intact even if restoration itself fails.
                            File.Copy(item.Backup, item.Temporary, true);
                            if (File.Exists(item.Path)) replace(item.Temporary, item.Path, null);
                            else File.Move(item.Temporary, item.Path);
                        }
                        else File.Delete(item.Path);
                        item.Restored = true;
                    }
                    catch (Exception rollback)
                    {
                        // Retain the backup for recovery if rollback itself fails.
                        rollbackErrors.Add(new IOException("Save rollback failed; recovery copy: " + item.Backup, rollback));
                    }
                }
                if (rollbackErrors.Count > 0)
                {
                    // FS-08: the manifest stays, with the backups it needs, so the next save of this session or the next
                    // start finishes the rollback.
                    if (manifest != null) lock (PendingRollbacks) PendingRollbacks.Add(manifest);
                    rollbackErrors.Insert(0, failure);
                    throw new IOException("Save failed and rollback was incomplete; preserve the reported recovery copies.",
                        new AggregateException(rollbackErrors));
                }
                rolledBack = true;
                throw;
            }
            finally
            {
                // An unfinished rollback keeps its files as they are: the manifest describes them for the recovery.
                var unfinished = manifest != null && !committed && !rolledBack;
                foreach (var item in pending)
                {
                    if (!unfinished) Cleanup(item.Temporary);
                    if (committed || !item.ReplacementAttempted || item.Restored) Cleanup(item.Backup);
                }
                // FS-08: the record goes last, once the commit or the rollback is complete.
                if (manifest != null && !unfinished) Cleanup(manifest);
            }
        }

        /// <summary>FS-08: writes the manifest of a prepared transaction in the folder that holds all its files.</summary>
        private static string WriteManifest(List<PendingFile> pending)
        {
            if (pending.Count == 0) return null;
            var directory = CommonDirectory(pending.Select(item => item.Path));
            var id = Guid.NewGuid().ToString("N");
            var path = Path.Combine(directory, ManifestPrefix + id + PreparedExtension);
            var partial = Path.Combine(directory, ManifestPrefix + id + PartialExtension);
            try
            {
                using (var stream = new FileStream(partial, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    using (var json = new Utf8JsonWriter(stream, new JsonWriterOptions { Indented = true }))
                    {
                        json.WriteStartObject();
                        json.WriteNumber("Format", 1);
                        json.WriteStartArray("Files");
                        foreach (var item in pending)
                        {
                            // Relative to the manifest, so a copied folder never points back at the original files.
                            json.WriteStartObject();
                            json.WriteString("Target", Relative(directory, item.Path));
                            json.WriteString("Temporary", Relative(directory, item.Temporary));
                            json.WriteString("Backup", Relative(directory, item.Backup));
                            json.WriteBoolean("Existed", item.Existed);
                            json.WriteEndObject();
                        }
                        json.WriteEndArray();
                        json.WriteEndObject();
                    }
                    stream.Flush(true);
                }
                File.Move(partial, path);
                return path;
            }
            catch (Exception error) when (!IsFatal(error))
            {
                Cleanup(partial);
                if (error is IOException) throw;
                throw new IOException("Save could not record its transaction: " + error.Message, error);
            }
        }

        private static List<PendingFile> ReadManifest(string manifest, string rootPath)
        {
            var directory = Path.GetDirectoryName(Path.GetFullPath(manifest));
            var items = new List<PendingFile>();
            using (var document = JsonDocument.Parse(File.ReadAllBytes(manifest)))
            {
                foreach (var file in document.RootElement.GetProperty("Files").EnumerateArray())
                {
                    var item = new PendingFile
                    {
                        Path = Resolve(directory, rootPath, file.GetProperty("Target").GetString()),
                        Temporary = Resolve(directory, rootPath, file.GetProperty("Temporary").GetString()),
                        Backup = Resolve(directory, rootPath, file.GetProperty("Backup").GetString()),
                        Existed = file.GetProperty("Existed").GetBoolean()
                    };
                    // Only this transaction's own markers, named after their file, are ever touched.
                    if (!IsMarkerOf(item.Temporary, item.Path, ".tmp") || !IsMarkerOf(item.Backup, item.Path, ".bak"))
                        throw new InvalidDataException("Save transaction lists unexpected files: " + manifest);
                    items.Add(item);
                }
            }
            return items;
        }

        /// <summary>
        /// FS-08: finishes one recorded transaction. Past its commit point it keeps the new files. While prepared, it keeps
        /// them only when every file was replaced. Otherwise, and always for a rollback, every backup goes back, files that
        /// did not exist before are removed, and temporary files are deleted. The manifest is deleted last.
        /// </summary>
        private static void FinishManifest(string manifest, List<PendingFile> items)
        {
            var name = Path.GetFileName(manifest);
            bool keep = name.EndsWith(CommittedExtension, StringComparison.OrdinalIgnoreCase)
                || (!name.EndsWith(RollbackExtension, StringComparison.OrdinalIgnoreCase) && items.All(IsReplaced));
            if (keep)
            {
                foreach (var item in items)
                {
                    DeleteIfPresent(item.Backup);
                    DeleteIfPresent(item.Temporary);
                }
            }
            else
            {
                for (int i = items.Count - 1; i >= 0; i--) Undo(items[i]);
            }
            File.Delete(manifest);
            Console.Error.WriteLine("Save recovery " + (keep ? "completed" : "undid") + " an interrupted save of " + items.Count + " file(s): " + manifest);
        }

        private static bool IsReplaced(PendingFile item)
        {
            return item.Existed
                ? !File.Exists(item.Temporary) && File.Exists(item.Backup)
                : !File.Exists(item.Temporary) && File.Exists(item.Path);
        }

        private static void Undo(PendingFile item)
        {
            if (item.Existed)
            {
                if (File.Exists(item.Backup))
                {
                    if (File.Exists(item.Path)) File.Replace(item.Backup, item.Path, null);
                    else File.Move(item.Backup, item.Path);
                }
            }
            else if (!File.Exists(item.Temporary) && File.Exists(item.Path))
            {
                // It did not exist before this save, and its temporary file is gone: this save moved it into place.
                File.Delete(item.Path);
            }
            DeleteIfPresent(item.Temporary);
        }

        private static void FinishPendingRollbacks()
        {
            lock (PendingRollbacks)
            {
                foreach (var manifest in PendingRollbacks.ToList())
                {
                    try
                    {
                        if (File.Exists(manifest)) FinishManifest(manifest, ReadManifest(manifest, Path.GetDirectoryName(manifest)));
                    }
                    catch (Exception error) when (!IsFatal(error))
                    {
                        throw new IOException("An earlier save that failed could not be undone yet, so nothing new was saved: " + error.Message, error);
                    }
                    PendingRollbacks.Remove(manifest);
                }
            }
        }

        private static string Rename(string manifest, string extension)
        {
            var renamed = manifest.Substring(0, manifest.Length - PreparedExtension.Length) + extension;
            File.Move(manifest, renamed);
            return renamed;
        }

        private static string TryRename(string manifest, string extension)
        {
            try
            {
                return Rename(manifest, extension);
            }
            catch (Exception error) when (!IsFatal(error))
            {
                // The rollback still runs now; only a crash during it would leave the record in its prepared state.
                Console.Error.WriteLine("Save could not mark " + manifest + " for rollback: " + error.Message);
                return manifest;
            }
        }

        private static string CommonDirectory(IEnumerable<string> paths)
        {
            string common = null;
            foreach (var path in paths)
            {
                var directory = Path.GetDirectoryName(Path.GetFullPath(path));
                if (common == null) common = directory;
                while (common != null && !IsWithin(common, directory)) common = Path.GetDirectoryName(common);
                if (common == null) return Path.GetDirectoryName(Path.GetFullPath(paths.First()));
            }
            return common;
        }

        private static bool IsWithin(string directory, string path)
        {
            var root = Path.GetFullPath(directory).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
            var full = Path.GetFullPath(path).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
            return full.StartsWith(root, StringComparison.OrdinalIgnoreCase);
        }

        private static string Relative(string directory, string path)
        {
            return Path.GetRelativePath(directory, path).Replace('\\', '/');
        }

        private static string Resolve(string directory, string rootPath, string relative)
        {
            if (string.IsNullOrEmpty(relative) || Path.IsPathRooted(relative))
                throw new InvalidDataException("Save transaction lists an invalid path: " + relative);
            var full = Path.GetFullPath(Path.Combine(directory, relative));
            // Never act outside the folder being recovered, whatever a manifest says.
            if (!IsWithin(rootPath, full)) throw new InvalidDataException("Save transaction lists a file outside " + rootPath + ": " + full);
            return full;
        }

        private static bool IsMarkerOf(string marker, string target, string extension)
        {
            return marker.StartsWith(target + ".dayframe-", StringComparison.OrdinalIgnoreCase)
                && marker.EndsWith(extension, StringComparison.OrdinalIgnoreCase) && MarkerName.IsMatch(marker);
        }

        private static void DeleteIfPresent(string path)
        {
            if (File.Exists(path)) File.Delete(path);
        }

        // Phase 1 writes only new temporary files and never touches an existing save, so a failure here leaves every
        // original as it was. A failure that is not an IO error (a chunk without a writer, a serializer fault) is
        // reported as one, so callers handle it like any save error and keep the lot open (FS-05).
        private static void WriteTemporary(PendingFile item, SavePayload payload)
        {
            try
            {
                using (var stream = new FileStream(item.Temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    if (payload == null) throw new InvalidDataException("Nothing to write.");
                    payload.WriteTo(stream);
                    stream.Flush(true);
                }
            }
            catch (Exception error) when (!(error is IOException) && !IsFatal(error))
            {
                throw new IOException("Save serialization failed for " + item.Path + ": " + error.Message, error);
            }
        }

        private static void Cleanup(string path)
        {
            try { if (File.Exists(path)) File.Delete(path); }
            catch (IOException error) { Console.Error.WriteLine("Save cleanup retained " + path + ": " + error.Message); }
            catch (UnauthorizedAccessException error) { Console.Error.WriteLine("Save cleanup retained " + path + ": " + error.Message); }
        }
    }
}
