// Renderforge 1.7.1.0 (9c8802f 2026-12-28) (c) 2026 Morgott, https://github.com/UberMorgott/PhoenixPoint-Mod-Renderforge
// CC BY-NC 4.0, see Renderforge/LICENSE. Changed for TFTV: namespace, taken out of PureLogic.cs. Imported by script; don't edit here.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Threading;

namespace TFTV.Renderforge
{
    internal sealed class SaveMetaCacheEntry
    {
        public string Key;
        public long FileLength;
        public long LastWriteUtcTicks;
        public int SavegameVersion;
        public ulong ContentHash;

        public string Name;
        public long SaveCreatedBinary;
        public int BuildRevisionNumber;
        public string LevelDefGuid;
        public string[] LevelScenePaths;

        public string GameIdGuid;
        public int GameStartedIndex;
        public long IngameTimeBinary;
        public string UserSetName;
        public int SaveType;
        public string DifficultyDefGuid;
        public bool IsTacticalSave;
        public string[] EnabledDlcGuids;
        public long PlayTimeTicks;
        public string[] ModIds;
        public string[] ModVersions;
    }

    internal sealed class SaveMetaCacheStore
    {
        internal const uint Magic = 0x5246534Du;       // "RFSM"
        internal const ushort FormatVersion = 2;
        internal const int ChecksumOffset = 16;        // Checksum covers EnvFingerprint (bytes 16..23) + payload (bytes 24..end)
        internal const int HeaderBytes = 24;
        internal const int MaxEntries = 2048;
        internal const int MaxFileBytes = 4 * 1024 * 1024;
        internal const int MaxScenesPerSave = 64;
        internal const int MaxDlcPerSave = 64;
        internal const int MaxModsPerSave = 512;
        internal const int MaxStringChars = 1024;

        private static int _tmpSeq;

        private readonly object _sync = new object();
        private readonly object _ioSync = new object();
        private readonly Dictionary<string, SaveMetaCacheEntry> _entries =
            new Dictionary<string, SaveMetaCacheEntry>(StringComparer.OrdinalIgnoreCase);
        private bool _dirty;
        private long _generation;

        internal int Count
        {
            get { lock (_sync) return _entries.Count; }
        }

        internal bool IsDirty
        {
            get { lock (_sync) return _dirty; }
        }

        internal static string BuildKey(string rootDir, string fileName)
        {
            string r = (rootDir ?? string.Empty).Replace('\\', '/').TrimEnd('/');
            string f = (fileName ?? string.Empty).Replace('\\', '/').TrimStart('/');
            if (r.Length == 0) return f.ToLowerInvariant();
            return (r + "/" + f).ToLowerInvariant();
        }

        internal static bool IsValidEntry(SaveMetaCacheEntry e)
        {
            if (e == null || e.FileLength < 0) return false;
            if (!IsValidBoundedString(e.Key, allowEmpty: false)) return false;
            if (!IsValidBoundedString(e.Name, allowEmpty: true)) return false;
            if (!IsValidBoundedString(e.LevelDefGuid, allowEmpty: true)) return false;
            if (!IsValidBoundedString(e.GameIdGuid, allowEmpty: true)) return false;
            if (!IsValidBoundedString(e.UserSetName, allowEmpty: true)) return false;
            if (!IsValidBoundedString(e.DifficultyDefGuid, allowEmpty: true)) return false;
            if (!IsValidStringArray(e.LevelScenePaths, MaxScenesPerSave)) return false;
            if (!IsValidStringArray(e.EnabledDlcGuids, MaxDlcPerSave)) return false;

            int modIdLen = e.ModIds != null ? e.ModIds.Length : 0;
            int modVerLen = e.ModVersions != null ? e.ModVersions.Length : 0;
            if (modIdLen != modVerLen || modIdLen > MaxModsPerSave) return false;
            for (int i = 0; i < modIdLen; i++)
            {
                if (!IsValidBoundedString(e.ModIds[i], allowEmpty: true)
                    || !IsValidBoundedString(e.ModVersions[i], allowEmpty: true))
                    return false;
            }

            DateTime dtCheck;
            if (!TryDateTimeFromBinary(e.SaveCreatedBinary, out dtCheck)
                || !TryDateTimeFromBinary(e.IngameTimeBinary, out dtCheck))
                return false;

            return true;
        }

        internal void Clear()
        {
            lock (_sync)
            {
                _entries.Clear();
                _dirty = false;
                _generation++;
            }
        }

        internal bool TryGet(
            string key,
            long fileLength,
            long lastWriteUtcTicks,
            int savegameVersion,
            ulong contentHash,
            out SaveMetaCacheEntry entry)
        {
            if (string.IsNullOrEmpty(key) || fileLength < 0)
            {
                entry = null;
                return false;
            }
            lock (_sync)
            {
                SaveMetaCacheEntry found;
                if (_entries.TryGetValue(key, out found)
                    && found.FileLength == fileLength
                    && found.LastWriteUtcTicks == lastWriteUtcTicks
                    && found.SavegameVersion == savegameVersion
                    && found.ContentHash == contentHash)
                {
                    entry = found;
                    return true;
                }
            }
            entry = null;
            return false;
        }

        internal bool Put(SaveMetaCacheEntry entry)
        {
            if (!IsValidEntry(entry)) return false;
            lock (_sync)
            {
                _entries[entry.Key] = entry;
                if (_entries.Count > MaxEntries)
                    EvictOldestLocked(_entries.Count - MaxEntries);
                _dirty = true;
                _generation++;
            }
            return true;
        }

        internal bool Remove(string key)
        {
            if (string.IsNullOrEmpty(key)) return false;
            lock (_sync)
            {
                if (_entries.Remove(key))
                {
                    _dirty = true;
                    _generation++;
                    return true;
                }
                return false;
            }
        }

        internal bool TryLoadFromFile(string path, ulong expectedEnvFingerprint = 0)
        {
            if (string.IsNullOrEmpty(path)) return false;
            try
            {
                if (!File.Exists(path)) return false;
                var fi = new FileInfo(path);
                if (fi.Length < HeaderBytes || fi.Length > MaxFileBytes) return false;
                byte[] data = File.ReadAllBytes(path);
                List<SaveMetaCacheEntry> parsed;
                ulong envFingerprint;
                if (!TryDeserialize(data, out parsed, out envFingerprint) || envFingerprint != expectedEnvFingerprint)
                {
                    lock (_sync) { _entries.Clear(); _dirty = false; _generation++; }
                    return false;
                }
                lock (_sync)
                {
                    _entries.Clear();
                    for (int i = 0; i < parsed.Count; i++)
                        _entries[parsed[i].Key] = parsed[i];
                    _dirty = false;
                    _generation++;
                }
                return true;
            }
            catch (Exception)
            {
                lock (_sync) { _entries.Clear(); _dirty = false; _generation++; }
                return false;
            }
        }

        internal bool TrySaveToFile(string path, ulong envFingerprint = 0, bool onlyIfDirty = true)
        {
            if (string.IsNullOrEmpty(path)) return false;
            lock (_ioSync)
            {
                byte[] data;
                long snapshotGen;
                lock (_sync)
                {
                    if (onlyIfDirty && !_dirty) return false;
                    if (_entries.Count > MaxEntries)
                        EvictOldestLocked(_entries.Count - MaxEntries);
                    data = Serialize(_entries.Values, envFingerprint);
                    if (data == null || data.Length > MaxFileBytes) return false;
                    snapshotGen = _generation;
                }

                string tmpPath = null;
                try
                {
                    string dir = Path.GetDirectoryName(path);
                    if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir))
                        Directory.CreateDirectory(dir);

                    int pid;
                    try { pid = Process.GetCurrentProcess().Id; } catch (Exception) { pid = 0; }
                    int seq = Interlocked.Increment(ref _tmpSeq);
                    tmpPath = path + "." + pid + "." + seq + ".tmp";

                    using (var fs = new FileStream(tmpPath, FileMode.Create, FileAccess.Write, FileShare.None))
                    {
                        fs.Write(data, 0, data.Length);
                        fs.Flush(true);
                    }

                    if (File.Exists(path))
                    {
                        try
                        {
                            File.Replace(tmpPath, path, null, true);
                        }
                        catch (FileNotFoundException) when (!File.Exists(path))
                        {
                            File.Move(tmpPath, path);
                        }
                    }
                    else
                    {
                        File.Move(tmpPath, path);
                    }
                    tmpPath = null;

                    lock (_sync)
                    {
                        if (_generation == snapshotGen)
                            _dirty = false;
                    }
                    return true;
                }
                catch (Exception)
                {
                    if (tmpPath != null)
                    {
                        try { if (File.Exists(tmpPath)) File.Delete(tmpPath); } catch (Exception) { }
                    }
                    return false;
                }
            }
        }

        internal static byte[] Serialize(ICollection<SaveMetaCacheEntry> entries, ulong envFingerprint = 0)
        {
            if (entries == null) return null;
            int count = entries.Count;
            if (count > MaxEntries) return null;

            byte[] body;
            using (var ms = new MemoryStream(Math.Max(256, 8 + count * 192)))
            using (var bw = new BinaryWriter(ms, Encoding.UTF8, true))
            {
                bw.Write(envFingerprint);
                foreach (SaveMetaCacheEntry e in entries)
                {
                    if (!IsValidEntry(e)) return null;

                    bw.Write(e.Key);
                    bw.Write(e.FileLength);
                    bw.Write(e.LastWriteUtcTicks);
                    bw.Write(e.SavegameVersion);
                    bw.Write(e.ContentHash);

                    bw.Write(e.Name ?? string.Empty);
                    bw.Write(e.SaveCreatedBinary);
                    bw.Write(e.BuildRevisionNumber);
                    bw.Write(e.LevelDefGuid ?? string.Empty);
                    WriteStringArray(bw, e.LevelScenePaths);

                    bw.Write(e.GameIdGuid ?? string.Empty);
                    bw.Write(e.GameStartedIndex);
                    bw.Write(e.IngameTimeBinary);
                    bw.Write(e.UserSetName ?? string.Empty);
                    bw.Write(e.SaveType);
                    bw.Write(e.DifficultyDefGuid ?? string.Empty);
                    bw.Write(e.IsTacticalSave);
                    WriteStringArray(bw, e.EnabledDlcGuids);
                    bw.Write(e.PlayTimeTicks);

                    int modCount = e.ModIds != null ? e.ModIds.Length : 0;
                    bw.Write(modCount);
                    for (int i = 0; i < modCount; i++)
                    {
                        bw.Write(e.ModIds[i] ?? string.Empty);
                        bw.Write(e.ModVersions[i] ?? string.Empty);
                    }
                }
                bw.Flush();
                body = ms.ToArray();
            }

            uint checksum = ComputeFnv1a32(body, 0, body.Length);
            byte[] full = new byte[ChecksumOffset + body.Length];
            using (var ms = new MemoryStream(full, true))
            using (var bw = new BinaryWriter(ms, Encoding.UTF8, true))
            {
                bw.Write(Magic);
                bw.Write(FormatVersion);
                bw.Write((ushort)0);
                bw.Write(count);
                bw.Write(checksum);
                bw.Write(body, 0, body.Length);
            }
            return full;
        }

        internal static bool TryDeserialize(byte[] data, out List<SaveMetaCacheEntry> entries, out ulong envFingerprint)
        {
            entries = null;
            envFingerprint = 0;
            if (data == null || data.Length < HeaderBytes || data.Length > MaxFileBytes) return false;
            try
            {
                using (var ms = new MemoryStream(data, false))
                using (var br = new BinaryReader(ms, Encoding.UTF8, true))
                {
                    uint magic = br.ReadUInt32();
                    if (magic != Magic) return false;
                    ushort version = br.ReadUInt16();
                    if (version != FormatVersion) return false;
                    ushort flags = br.ReadUInt16();
                    if (flags != 0) return false;
                    int count = br.ReadInt32();
                    if (count < 0 || count > MaxEntries) return false;
                    uint expectedChecksum = br.ReadUInt32();

                    uint actualChecksum = ComputeFnv1a32(data, ChecksumOffset, data.Length - ChecksumOffset);
                    if (actualChecksum != expectedChecksum) return false;

                    ulong parsedEnvFingerprint = br.ReadUInt64();
                    var list = new List<SaveMetaCacheEntry>(count);
                    for (int i = 0; i < count; i++)
                    {
                        string key;
                        if (!TryReadBoundedString(br, out key) || key.Length == 0) return false;
                        long fileLen = br.ReadInt64();
                        if (fileLen < 0) return false;
                        long mtimeTicks = br.ReadInt64();
                        int saveVer = br.ReadInt32();
                        ulong contentHash = br.ReadUInt64();

                        string name, levelDefGuid, gameIdGuid, userSetName, diffGuid;
                        string[] scenes, dlcs;
                        if (!TryReadBoundedString(br, out name)) return false;
                        long saveCreatedBin = br.ReadInt64();
                        int buildRev = br.ReadInt32();
                        if (!TryReadBoundedString(br, out levelDefGuid)) return false;
                        if (!TryReadStringArray(br, MaxScenesPerSave, out scenes)) return false;

                        if (!TryReadBoundedString(br, out gameIdGuid)) return false;
                        int gameStartIdx = br.ReadInt32();
                        long ingameTimeBin = br.ReadInt64();
                        if (!TryReadBoundedString(br, out userSetName)) return false;
                        int saveType = br.ReadInt32();
                        if (!TryReadBoundedString(br, out diffGuid)) return false;
                        bool isTactical = br.ReadBoolean();
                        if (!TryReadStringArray(br, MaxDlcPerSave, out dlcs)) return false;
                        long playTimeTicks = br.ReadInt64();

                        int modCount = br.ReadInt32();
                        if (modCount < 0 || modCount > MaxModsPerSave) return false;
                        string[] modIds = modCount == 0 ? Array.Empty<string>() : new string[modCount];
                        string[] modVers = modCount == 0 ? Array.Empty<string>() : new string[modCount];
                        for (int m = 0; m < modCount; m++)
                        {
                            if (!TryReadBoundedString(br, out modIds[m]) || !TryReadBoundedString(br, out modVers[m]))
                                return false;
                        }

                        DateTime dtCheck;
                        if (!TryDateTimeFromBinary(saveCreatedBin, out dtCheck)
                            || !TryDateTimeFromBinary(ingameTimeBin, out dtCheck))
                            return false;

                        list.Add(new SaveMetaCacheEntry
                        {
                            Key = key,
                            FileLength = fileLen,
                            LastWriteUtcTicks = mtimeTicks,
                            SavegameVersion = saveVer,
                            ContentHash = contentHash,
                            Name = name,
                            SaveCreatedBinary = saveCreatedBin,
                            BuildRevisionNumber = buildRev,
                            LevelDefGuid = levelDefGuid,
                            LevelScenePaths = scenes,
                            GameIdGuid = gameIdGuid,
                            GameStartedIndex = gameStartIdx,
                            IngameTimeBinary = ingameTimeBin,
                            UserSetName = userSetName,
                            SaveType = saveType,
                            DifficultyDefGuid = diffGuid,
                            IsTacticalSave = isTactical,
                            EnabledDlcGuids = dlcs,
                            PlayTimeTicks = playTimeTicks,
                            ModIds = modIds,
                            ModVersions = modVers,
                        });
                    }

                    if (ms.Position != data.Length) return false;
                    envFingerprint = parsedEnvFingerprint;
                    entries = list;
                    return true;
                }
            }
            catch (Exception)
            {
                return false;
            }
        }

        internal static bool TryDateTimeFromBinary(long binary, out DateTime dt)
        {
            try
            {
                dt = DateTime.FromBinary(binary);
                return true;
            }
            catch (Exception)
            {
                dt = default(DateTime);
                return false;
            }
        }

        internal static uint ComputeFnv1a32(byte[] data, int offset, int length)
        {
            uint hash = 2166136261u;
            int end = offset + length;
            for (int i = offset; i < end; i++)
            {
                hash ^= data[i];
                hash *= 16777619u;
            }
            return hash;
        }

        internal const ulong Fnv1a64OffsetBasis = 14695981039346656037UL;
        private const ulong Fnv1a64Prime = 1099511628211UL;

        internal static ulong MixFnv1a64Bytes(ulong hash, byte[] data, int offset, int length)
        {
            int end = offset + length;
            for (int i = offset; i < end; i++)
            {
                hash ^= data[i];
                hash *= Fnv1a64Prime;
            }
            return hash;
        }

        internal static ulong MixFnv1a64Int64(ulong hash, long value)
        {
            ulong u = unchecked((ulong)value);
            for (int i = 0; i < 8; i++)
            {
                hash ^= (byte)(u & 0xFFUL);
                hash *= Fnv1a64Prime;
                u >>= 8;
            }
            return hash;
        }

        internal static ulong MixFnv1a64String(ulong hash, string value)
        {
            if (value != null)
            {
                for (int i = 0; i < value.Length; i++)
                {
                    char c = value[i];
                    hash ^= (byte)(c & 0xFF);
                    hash *= Fnv1a64Prime;
                    hash ^= (byte)((c >> 8) & 0xFF);
                    hash *= Fnv1a64Prime;
                }
            }
            hash ^= 0xFFUL;
            hash *= Fnv1a64Prime;
            return hash;
        }

        private void EvictOldestLocked(int removeCount)
        {
            if (removeCount <= 0 || _entries.Count == 0) return;
            var all = new List<SaveMetaCacheEntry>(_entries.Values);
            all.Sort((a, b) => a.LastWriteUtcTicks.CompareTo(b.LastWriteUtcTicks));
            int n = Math.Min(removeCount, all.Count);
            for (int i = 0; i < n; i++)
                _entries.Remove(all[i].Key);
        }

        private static bool IsValidBoundedString(string value, bool allowEmpty)
        {
            if (string.IsNullOrEmpty(value)) return allowEmpty;
            return value.Length <= MaxStringChars;
        }

        private static bool IsValidStringArray(string[] arr, int maxLen)
        {
            if (arr == null) return true;
            if (arr.Length > maxLen) return false;
            for (int i = 0; i < arr.Length; i++)
            {
                if (arr[i] != null && arr[i].Length > MaxStringChars)
                    return false;
            }
            return true;
        }

        private static void WriteStringArray(BinaryWriter bw, string[] arr)
        {
            int n = arr != null ? arr.Length : 0;
            bw.Write(n);
            for (int i = 0; i < n; i++)
                bw.Write(arr[i] ?? string.Empty);
        }

        private static bool TryReadStringArray(BinaryReader br, int maxLen, out string[] arr)
        {
            int n = br.ReadInt32();
            if (n < 0 || n > maxLen) { arr = null; return false; }
            if (n == 0) { arr = Array.Empty<string>(); return true; }
            arr = new string[n];
            for (int i = 0; i < n; i++)
            {
                if (!TryReadBoundedString(br, out arr[i])) { arr = null; return false; }
            }
            return true;
        }

        private static bool TryReadBoundedString(BinaryReader br, out string value)
        {
            value = br.ReadString();
            if (value == null || value.Length > MaxStringChars)
            {
                value = null;
                return false;
            }
            return true;
        }
    }
}
