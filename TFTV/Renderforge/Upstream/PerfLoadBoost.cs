// Renderforge 1.7.1.0 (9c8802f 2026-12-28) (c) 2026 Morgott, https://github.com/UberMorgott/PhoenixPoint-Mod-Renderforge
// CC BY-NC 4.0, see Renderforge/LICENSE. Changed for TFTV: namespace. Imported by script; don't edit here.
using System;
using System.Collections;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Linq.Expressions;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using System.Text;
using Base;
using Base.Assets;
using Base.Core;
using Base.Defs;
using Base.Levels;
using Base.Platforms;
using Base.Serialization;
using Base.Serialization.General;
using Base.Serialization.Streams;
using Base.Utils;
using Base.Utils.Dbg;
using Base.Utils.Maths;
using HarmonyLib;
using PhoenixPoint.Common.Game;
using PhoenixPoint.Common.Levels;
using PhoenixPoint.Common.Levels.Params;
using PhoenixPoint.Common.Saves;
using PhoenixPoint.Common.UI;
using PhoenixPoint.Geoscape;
using PhoenixPoint.Geoscape.Entities;
using PhoenixPoint.Geoscape.Entities.Sites;
using PhoenixPoint.Geoscape.Events;
using PhoenixPoint.Geoscape.Levels;
using PhoenixPoint.Tactical.Levels;
using PhoenixPoint.Tactical.Levels.Mist;
using UnityEngine;

namespace TFTV.Renderforge
{
    /// <summary>Verified safe loading-screen and save/load accelerators.
    /// Batch 1 (gated on PerfFixes.BitLoadBoost):
    /// 1) TacticalNavLinkCreator EXIT rebuild skip (Playing->Loaded) + cached ProceduralNavLinks parent Transform,
    /// 2) GeoLevelController illustration roots retention across Tactical transitions (Hints, Research Icons, Site Encounters),
    /// 3) Application.backgroundLoadingPriority = ThreadPriority.High during Level.State.Loading (restored via Level.LoadCrt try/finally + SetState + Reset),
    /// 4) 2-entry full-byte-verified GZip decompression LRU cache for .zsav FileStream &amp; embedded MemoryStream reads,
    /// 5) Bulk byte[] binary serialization/deserialization fast-path (bit-for-bit [03, val] parity),
    /// 6) DefRepository single-pass AssureGuid2Def, O(1) order-preserving GetAllDefs cache &amp; HashSet IsRuntimeDef.
    /// Batch 2 (gated on PerfFixes.BitLoadBoost2):
    /// 7) AssetsManager.GetAssetReferencesFromObject cached per-Type reflection metadata &amp; public compiled getters + bounded leaf pruning,
    /// 8) GeoLandNavigationData..ctor O(N^3)->O(V+E) order-preserving adjacency graph build,
    /// 9) TacticalVoxelMatrix.GenerateVoxelMatrix fresh-map exact 1-hit Physics.RaycastNonAlloc (zero CastResult/buffer alloc),
    /// 10) Serializer hot-paths: ReadEnum name map, BinReadStream unboxed primitive fast-paths, ReadCollection &amp; SerializationMember verified public compiled delegates,
    /// 11) CommonDecorationsActivator EXIT skip, MistRendererSystem.HeightMapData cache &amp; Texture2D leak fix.</summary>
    internal static class PerfLoadBoost
    {
        private const int MaxGzipCacheEntries = 2;
        private const int MaxGzipCachedBytes = 64 * 1024 * 1024;
        private const int BulkChunkPairs = 4096;

        // ---- Stats reported via PerfFixes.GetStats()
        private static long _navExitSkips;
        private static long _navLinkFastCreates;
        private static long _geoRetains;
        private static long _geoRetainReuses;
        private static long _geoRetainedRoots;
        private static long _bgPriorityBoosts;
        private static long _gzipHits;
        private static long _gzipMisses;
        private static long _byteArrWrites;
        private static long _byteArrReads;
        private static long _byteArrBytes;
        private static long _defAllHits;
        private static long _defRuntimeHits;

        // ---- Batch 2 stats (gated on PerfFixes.BitLoadBoost2)
        private static long _assetWalkRoots;
        private static long _assetWalkPruned;
        private static long _geoNavSites;
        private static long _geoNavEdges;
        private static long _voxCastsRun;
        private static long _srzEnumHits;
        private static long _srzBinHits;
        private static long _srzCollHits;
        private static long _srzMemHits;
        private static long _decExitSkips;
        private static long _hmapHits;
        private static long _hmapMisses;

        // =====================================================================
        // 1) TacticalNavLinkCreator — cached ProceduralNavLinks parent
        // =====================================================================
        private static Transform _cachedNavLinksParent;
        private static string _cachedNavLinksParentPath;

        internal static readonly MethodInfo NavLinkOnLevelStateChangedMethod = AccessTools.Method(
            typeof(TacticalNavLinkCreator),
            nameof(TacticalNavLinkCreator.OnLevelStateChanged),
            new[] { typeof(Level), typeof(Level.State), typeof(Level.State) });

        internal static readonly MethodInfo NavLinkCreateNavLinksMethod = AccessTools.Method(
            typeof(TacticalNavLinkCreator),
            "CreateNavLinks",
            new[] { typeof(Bounds), typeof(TacticalNavLinkCreator.NavLinksOfAgent) });

        internal static readonly MethodInfo UnityUtilFindOrCreateMethod = AccessTools.Method(
            typeof(UnityUtil),
            nameof(UnityUtil.FindOrCreate),
            new[] { typeof(string), typeof(bool) });

        internal static readonly MethodInfo FastFindOrCreateNavLinkMethod = AccessTools.Method(
            typeof(PerfLoadBoost),
            nameof(FastFindOrCreateNavLink),
            new[] { typeof(string), typeof(bool) });

        internal static bool HandleNavLinkStateChanged(Level.State prevState, Level.State state)
        {
            if (state == Level.State.Loading || state == Level.State.Unloading || state == Level.State.NotLoaded)
            {
                _cachedNavLinksParent = null;
                _cachedNavLinksParentPath = null;
            }
            if (!PerfFixes.IsOn(PerfFixes.BitLoadBoost))
                return true;
            if (state == Level.State.Loaded && prevState != Level.State.Loading)
            {
                _navExitSkips++;
                return false;
            }
            return true;
        }

        internal static GameObject FastFindOrCreateNavLink(string path, bool canCreate)
        {
            if (!PerfFixes.IsOn(PerfFixes.BitLoadBoost) || !canCreate || string.IsNullOrEmpty(path))
                return UnityUtil.FindOrCreate(path, canCreate);

            string navRoot = NavMeshMap.NavigableRootPath;
            if (string.IsNullOrEmpty(navRoot))
                return UnityUtil.FindOrCreate(path, canCreate);

            string parentPath = navRoot + "/ProceduralNavLinks";
            if (path.Length <= parentPath.Length + 1
                || path[parentPath.Length] != '/'
                || !path.StartsWith(parentPath, StringComparison.Ordinal))
            {
                return UnityUtil.FindOrCreate(path, canCreate);
            }

            string childName = path.Substring(parentPath.Length + 1);
            if (childName.IndexOf('/') >= 0)
                return UnityUtil.FindOrCreate(path, canCreate);

            if (_cachedNavLinksParent == null
                || !string.Equals(_cachedNavLinksParentPath, parentPath, StringComparison.Ordinal)
                || !_cachedNavLinksParent.gameObject.scene.IsValid()
                || !_cachedNavLinksParent.gameObject.scene.isLoaded)
            {
                GameObject parentGo = UnityUtil.FindOrCreate(parentPath, true);
                if (parentGo == null)
                    return UnityUtil.FindOrCreate(path, canCreate);
                _cachedNavLinksParent = parentGo.transform;
                _cachedNavLinksParentPath = parentPath;
            }

            GameObject go = new GameObject(childName);
            go.transform.SetParent(_cachedNavLinksParent, worldPositionStays: false);
            _navLinkFastCreates++;
            return go;
        }

        // =====================================================================
        // 2) GeoLevelController — Geo illustration roots retention
        // =====================================================================
        private static readonly AccessTools.FieldRef<AssetsReferencesLoader, HashSet<object>> _loaderOwnedRootsRef =
            CreateFieldRef<AssetsReferencesLoader, HashSet<object>>("_ownedRoots");

        // Accessed via reflection so Renderforge does not need a compile-time ref to Unity.Addressables.
        private static readonly FieldInfo _researchIconField =
            AccessTools.Field(typeof(ResearchViewElementDef), "ResearchIcon");

        internal static readonly MethodInfo GeoOnDestroyMethod = AccessTools.Method(
            typeof(GeoLevelController), "OnDestroy");

        internal static readonly MethodInfo GeoOnLevelLoadedMethod = AccessTools.Method(
            typeof(GeoLevelController), "OnLevelLoaded", new[] { typeof(Level) });

        internal static readonly MethodInfo GeoOnLevelStartMethod = AccessTools.Method(
            typeof(GeoLevelController), "OnLevelStart", new[] { typeof(Level) });

        internal static readonly MethodInfo GeoWarmStuffHereMethod = AccessTools.Method(
            typeof(GeoLevelController), nameof(GeoLevelController.WarmStuffHere));

        internal static readonly MethodInfo GeoPreloadMoveNextMethod =
            GetIteratorMoveNext(AccessTools.Method(typeof(GeoLevelController), "PreloadAssets", new[] { typeof(GeoscapeGameParams) }));

        internal static readonly MethodInfo SaveMgrOnReturnToMainMenuMethod = AccessTools.Method(
            typeof(PhoenixSaveManager), nameof(PhoenixSaveManager.OnReturnToMainMenu));

        internal static readonly MethodInfo SaveMgrOnGoingToMainMenuMethod = AccessTools.Method(
            typeof(PhoenixSaveManager), nameof(PhoenixSaveManager.OnGoingToMainMenu));

        internal static readonly MethodInfo SaveMgrDeleteCurrentGeoMethod = AccessTools.Method(
            typeof(PhoenixSaveManager), nameof(PhoenixSaveManager.DeleteCurrentGeoscapeRecord));

        private static AssetsReferencesLoader _retainedGeoLoader;
        private static bool _suppressGeoRetain;

        internal static bool GeoRetainReady => _loaderOwnedRootsRef != null;

        internal static void SuppressAndReleaseGeoRetain()
        {
            _suppressGeoRetain = true;
            ReleaseRetainedGeoLoader();
        }

        internal static void ReleaseRetainedGeoLoader()
        {
            AssetsReferencesLoader loader = _retainedGeoLoader;
            _retainedGeoLoader = null;
            if (loader == null)
                return;
            try
            {
                loader.Dispose();
            }
            catch (Exception)
            {
                // AssetsManager may already be torn down on application quit.
            }
        }

        internal static void HandleGeoOnDestroy(GeoLevelController geo)
        {
            if (!PerfFixes.IsOn(PerfFixes.BitLoadBoost) || _suppressGeoRetain)
            {
                ReleaseRetainedGeoLoader();
                return;
            }
            if (geo == null || geo.AssetsLoader == null || _retainedGeoLoader != null)
                return;
            if (geo.AssetsLoader.IsLoading || geo.AssetsLoader.LoadedCount == 0)
                return;
            if (_loaderOwnedRootsRef == null)
                return;

            GameObject gameGo = GameUtl.Game();
            if (gameGo == null || gameGo.GetComponent<Game>() == null || GameUtl.GameComponent<AssetsManager>() == null)
                return;

            HashSet<object> owned = _loaderOwnedRootsRef(geo.AssetsLoader);
            if (owned == null || owned.Count == 0)
                return;

            List<object> roots = new List<object>(256);
            HashSet<object> seen = new HashSet<object>();

            GeoscapeTutorial tutorial = geo.GetComponent<GeoscapeTutorial>();
            if (tutorial != null && tutorial.TutorialStepsDef != null && tutorial.TutorialStepsDef.Hints != null)
            {
                List<GeoscapeTutorialStep> hints = tutorial.TutorialStepsDef.Hints;
                for (int i = 0; i < hints.Count; i++)
                {
                    object h = hints[i];
                    if (h != null && owned.Contains(h) && seen.Add(h))
                        roots.Add(h);
                }
            }

            PhoenixGame phoenixGame = GameUtl.GameComponent<PhoenixGame>();
            DefRepository repo = phoenixGame != null ? phoenixGame.Repo : null;
            if (repo != null)
            {
                if (_researchIconField != null)
                {
                    foreach (ResearchViewElementDef def in GetAllDefsCached<ResearchViewElementDef>(repo))
                    {
                        if (def == null) continue;
                        object icon = _researchIconField.GetValue(def);
                        if (icon != null && owned.Contains(icon) && seen.Add(icon))
                            roots.Add(icon);
                    }
                }
                foreach (SiteEncountersArtCollectionDef def in GetAllDefsCached<SiteEncountersArtCollectionDef>(repo))
                {
                    if (def != null && owned.Contains(def) && seen.Add(def))
                        roots.Add(def);
                }
            }

            if (roots.Count == 0)
                return;

            AssetsReferencesLoader loader = null;
            try
            {
                loader = new AssetsReferencesLoader();
                loader.StartLoadingRoots(roots, "Renderforge.GeoIllustrations");
                _retainedGeoLoader = loader;
                _geoRetains++;
                _geoRetainedRoots = roots.Count;
            }
            catch (Exception)
            {
                if (loader != null)
                {
                    try { loader.Dispose(); }
                    catch (Exception) { }
                }
            }
        }

        internal static void HandleGeoOnLevelLoaded()
        {
            _suppressGeoRetain = false;
            if (_retainedGeoLoader != null)
            {
                _geoRetainReuses++;
                ReleaseRetainedGeoLoader();
            }
        }

        // =====================================================================
        // 3) backgroundLoadingPriority boost during Level.State.Loading
        // =====================================================================
        internal static readonly MethodInfo LevelSetStateMethod = AccessTools.Method(
            typeof(Level), "SetState", new[] { typeof(Level.State) });

        internal static readonly MethodInfo LevelLoadCrtMethod = AccessTools.Method(
            typeof(Level), nameof(Level.LoadCrt), new[] { typeof(LevelSceneBinding) });

        private static readonly AccessTools.FieldRef<Level, bool> _levelInTransitionRef =
            CreateFieldRef<Level, bool>("_inStateTransition");

        private static bool _bgPriorityBoosted;
        private static UnityEngine.ThreadPriority _savedBgPriority;
        private static Level _bgBoostLevel;

        private static void RestoreBackgroundPriority()
        {
            if (!_bgPriorityBoosted)
                return;
            _bgPriorityBoosted = false;
            _bgBoostLevel = null;
            try
            {
                Application.backgroundLoadingPriority = _savedBgPriority;
            }
            catch (Exception) { }
        }

        internal static void HandleLevelSetStatePrefix(Level level, Level.State state)
        {
            if (level == null || level.CurrentState == state)
                return;
            if (_levelInTransitionRef != null && _levelInTransitionRef(level))
                return;

            // Release retained Geoscape illustrations when entering Menu or Game Summary.
            if (state == Level.State.Loading
                && (level.LevelParams is MenuLevelParams || level.LevelParams is GameSummaryParams))
            {
                _suppressGeoRetain = true;
                ReleaseRetainedGeoLoader();
            }

            if (!PerfFixes.IsOn(PerfFixes.BitLoadBoost))
            {
                RestoreBackgroundPriority();
                return;
            }

            if (state == Level.State.Loading)
            {
                if (!_bgPriorityBoosted)
                {
                    _savedBgPriority = Application.backgroundLoadingPriority;
                    _bgPriorityBoosted = true;
                }
                _bgBoostLevel = level;
                Application.backgroundLoadingPriority = UnityEngine.ThreadPriority.High;
                _bgPriorityBoosts++;
            }
            else if (state == Level.State.Playing
                || (level == _bgBoostLevel && state != Level.State.Loaded))
            {
                RestoreBackgroundPriority();
            }
        }

        internal static void HandleLevelSetStateFinalizer(Exception ex)
        {
            if (ex != null)
            {
                RestoreBackgroundPriority();
            }
        }

        internal static void HandleLevelLoadCrtPostfix(Level level, ref IEnumerator<NextUpdate> result)
        {
            if (result == null || !PerfFixes.IsOn(PerfFixes.BitLoadBoost))
                return;
            result = WrapLoadCrt(level, result);
        }

        private static IEnumerator<NextUpdate> WrapLoadCrt(Level level, IEnumerator<NextUpdate> inner)
        {
            try
            {
                while (inner.MoveNext())
                {
                    yield return inner.Current;
                }
            }
            finally
            {
                try
                {
                    inner.Dispose();
                }
                finally
                {
                    if (_bgBoostLevel == level)
                    {
                        RestoreBackgroundPriority();
                    }
                }
            }
        }

        // =====================================================================
        // 4) 2-entry GZip Decompression LRU Cache (exact compressed-byte verified)
        // =====================================================================
        private sealed class GzipCacheEntry
        {
            public bool IsFile;
            public string NormalizedPath;
            public string FileName;
            public byte[] CompressedData;
            public byte[] Data;
            public int Length;
        }

        private static readonly object _gzipLock = new object();
        private static readonly GzipCacheEntry[] _gzipLru = new GzipCacheEntry[MaxGzipCacheEntries];

        internal static readonly MethodInfo SerializerReadMethod = AccessTools.Method(
            typeof(Serializer),
            nameof(Serializer.Read),
            new[]
            {
                typeof(string),
                typeof(Stream),
                typeof(bool),
                typeof(Serializer.ProcessSectionsDelegate),
                typeof(ByRef<bool>)
            });

        internal static readonly MethodInfo SerializerWriteSectionsMethod = AccessTools.Method(
            typeof(Serializer),
            nameof(Serializer.Write),
            new[]
            {
                typeof(IList<IWriteSection>),
                typeof(string),
                typeof(Stream),
                typeof(bool),
                typeof(ByRef<bool>),
                typeof(TimeSlice)
            });

        internal static readonly MethodInfo PlatformDataWithRecordMethod = AccessTools.Method(
            typeof(PlatformData),
            nameof(PlatformData.WithRecord),
            new[]
            {
                typeof(string),
                typeof(PlatformData.OpenMode),
                typeof(Func<Stream, IEnumerator<NextUpdate>>),
                typeof(ByRef<bool>),
                typeof(bool)
            });

        internal static readonly MethodInfo PlatformDataDeleteRecordMethod = AccessTools.Method(
            typeof(PlatformData),
            nameof(PlatformData.DeleteRecord),
            new[] { typeof(string), typeof(ByRef<bool>) });

        internal static readonly MethodInfo PlatformDataMoveRecordMethod = AccessTools.Method(
            typeof(PlatformData),
            nameof(PlatformData.MoveRecord),
            new[] { typeof(string), typeof(string), typeof(ByRef<bool>) });

        private static bool IsZippedExtension(string ext)
        {
            return ext != null && ext.Length > 1 && (ext[1] == 'z' || ext[1] == 'Z');
        }

        private static string StripZipFlag(string ext)
        {
            return ext.Remove(1, 1);
        }

        private static string NormalizePath(string path)
        {
            return string.IsNullOrEmpty(path) ? string.Empty : path.Replace('\\', '/');
        }

        private static void PromoteLru(int index)
        {
            if (index <= 0)
                return;
            GzipCacheEntry hit = _gzipLru[index];
            for (int i = index; i > 0; i--)
                _gzipLru[i] = _gzipLru[i - 1];
            _gzipLru[0] = hit;
        }

        private static void InsertLru(GzipCacheEntry entry)
        {
            for (int i = MaxGzipCacheEntries - 1; i > 0; i--)
                _gzipLru[i] = _gzipLru[i - 1];
            _gzipLru[0] = entry;
        }

        internal static void EvictGzipByName(string pathOrName)
        {
            if (string.IsNullOrEmpty(pathOrName))
                return;
            string norm = NormalizePath(pathOrName);
            string fileName = Path.GetFileName(norm);
            lock (_gzipLock)
            {
                for (int i = 0; i < MaxGzipCacheEntries; i++)
                {
                    GzipCacheEntry e = _gzipLru[i];
                    if (e != null && e.IsFile
                        && (string.Equals(e.NormalizedPath, norm, StringComparison.OrdinalIgnoreCase)
                            || (!string.IsNullOrEmpty(fileName)
                                && string.Equals(e.FileName, fileName, StringComparison.OrdinalIgnoreCase))))
                    {
                        _gzipLru[i] = null;
                    }
                }
            }
        }

        internal static void EvictAllGzipFiles()
        {
            lock (_gzipLock)
            {
                for (int i = 0; i < MaxGzipCacheEntries; i++)
                {
                    if (_gzipLru[i] != null && _gzipLru[i].IsFile)
                        _gzipLru[i] = null;
                }
            }
        }

        internal static void EvictAllGzipMemory()
        {
            lock (_gzipLock)
            {
                for (int i = 0; i < MaxGzipCacheEntries; i++)
                {
                    if (_gzipLru[i] != null && !_gzipLru[i].IsFile)
                        _gzipLru[i] = null;
                }
            }
        }

        private static void ClearGzipCache()
        {
            lock (_gzipLock)
            {
                for (int i = 0; i < MaxGzipCacheEntries; i++)
                    _gzipLru[i] = null;
            }
        }

        private static unsafe bool BytesEqual(byte[] a, int aOff, byte[] b, int bOff, int len)
        {
            if (len == 0)
                return true;
            if (a == null || b == null || aOff < 0 || bOff < 0 || aOff + len > a.Length || bOff + len > b.Length)
                return false;

            fixed (byte* pa0 = &a[aOff])
            fixed (byte* pb0 = &b[bOff])
            {
                byte* pa = pa0;
                byte* pb = pb0;
                int i = 0;
                int limit8 = len & ~7;
                for (; i < limit8; i += 8)
                {
                    if (*(long*)(pa + i) != *(long*)(pb + i))
                        return false;
                }
                for (; i < len; i++)
                {
                    if (pa[i] != pb[i])
                        return false;
                }
                return true;
            }
        }

        private static bool TryDecompressGzip(byte[] compressed, int offset, int count, out byte[] data, out int length)
        {
            data = null;
            length = 0;
            int initCap = count > 0
                ? (int)Math.Min(Math.Max((long)count * 4L, 65536L), 4L * 1024L * 1024L)
                : 65536;
            try
            {
                MemoryStream dest = new MemoryStream(initCap);
                using (MemoryStream src = new MemoryStream(compressed, offset, count, writable: false))
                using (GZipStream gz = new GZipStream(src, CompressionMode.Decompress, leaveOpen: true))
                {
                    gz.CopyTo(dest, 65536);
                }
                if (dest.Length > int.MaxValue)
                    return false;
                data = dest.GetBuffer();
                length = (int)dest.Length;
                return true;
            }
            catch (Exception)
            {
                return false;
            }
        }

        private static GzipCacheEntry TryLookupGzipLru(byte[] compressed, int offset, int count)
        {
            lock (_gzipLock)
            {
                for (int i = 0; i < MaxGzipCacheEntries; i++)
                {
                    GzipCacheEntry e = _gzipLru[i];
                    if (e != null && e.CompressedData != null
                        && e.CompressedData.Length == count
                        && BytesEqual(e.CompressedData, 0, compressed, offset, count))
                    {
                        PromoteLru(i);
                        return e;
                    }
                }
            }
            return null;
        }

        internal static void HandleSerializerReadPrefix(ref string formatExtension, ref Stream stream, ref bool disposeStream)
        {
            if (!PerfFixes.IsOn(PerfFixes.BitLoadBoost))
                return;
            if (stream == null || !stream.CanSeek || stream.Position != 0L || !IsZippedExtension(formatExtension))
                return;

            FileStream fs = stream as FileStream;
            if (fs != null)
            {
                string normPath = NormalizePath(fs.Name);
                long fileSize;
                try { fileSize = fs.Length; }
                catch (Exception) { return; }
                if (fileSize < 18L || fileSize > MaxGzipCachedBytes)
                    return;

                int srcLen = (int)fileSize;
                byte[] raw = new byte[srcLen];
                try
                {
                    if (ReadExact(fs, raw, srcLen) != srcLen)
                    {
                        fs.Position = 0L;
                        return;
                    }
                }
                catch (Exception)
                {
                    try { fs.Position = 0L; }
                    catch (Exception) { }
                    return;
                }

                GzipCacheEntry hit = TryLookupGzipLru(raw, 0, srcLen);
                if (hit != null)
                {
                    _gzipHits++;
                    if (disposeStream)
                        stream.Dispose();
                    formatExtension = StripZipFlag(formatExtension);
                    stream = new MemoryStream(hit.Data, 0, hit.Length, writable: false);
                    disposeStream = true;
                    return;
                }

                byte[] decompressed;
                int decompressedLen;
                if (!TryDecompressGzip(raw, 0, srcLen, out decompressed, out decompressedLen))
                {
                    try { fs.Position = 0L; }
                    catch (Exception) { }
                    return;
                }

                _gzipMisses++;
                if (decompressedLen <= MaxGzipCachedBytes)
                {
                    GzipCacheEntry entry = new GzipCacheEntry
                    {
                        IsFile = true,
                        NormalizedPath = normPath,
                        FileName = Path.GetFileName(normPath),
                        CompressedData = raw,
                        Data = decompressed,
                        Length = decompressedLen
                    };
                    lock (_gzipLock) { InsertLru(entry); }
                }

                if (disposeStream)
                    stream.Dispose();
                formatExtension = StripZipFlag(formatExtension);
                stream = new MemoryStream(decompressed, 0, decompressedLen, writable: false);
                disposeStream = true;
                return;
            }

            MemoryStream ms = stream as MemoryStream;
            if (ms != null)
            {
                long len64 = ms.Length;
                if (len64 < 18L || len64 > MaxGzipCachedBytes)
                    return;

                int srcLen = (int)len64;
                byte[] srcBuf;
                int srcOff;
                bool ownsBuf;
                ArraySegment<byte> seg;
                if (ms.TryGetBuffer(out seg) && seg.Count == srcLen)
                {
                    srcBuf = seg.Array;
                    srcOff = seg.Offset;
                    ownsBuf = false;
                }
                else
                {
                    srcBuf = new byte[srcLen];
                    srcOff = 0;
                    ownsBuf = true;
                    int got = ReadExact(ms, srcBuf, srcLen);
                    ms.Position = 0L;
                    if (got != srcLen)
                        return;
                }

                GzipCacheEntry hit = TryLookupGzipLru(srcBuf, srcOff, srcLen);
                if (hit != null)
                {
                    _gzipHits++;
                    if (disposeStream)
                        stream.Dispose();
                    formatExtension = StripZipFlag(formatExtension);
                    stream = new MemoryStream(hit.Data, 0, hit.Length, writable: false);
                    disposeStream = true;
                    return;
                }

                byte[] decompressed;
                int decompressedLen;
                if (!TryDecompressGzip(srcBuf, srcOff, srcLen, out decompressed, out decompressedLen))
                {
                    try { ms.Position = 0L; }
                    catch (Exception) { }
                    return;
                }

                _gzipMisses++;
                if (decompressedLen <= MaxGzipCachedBytes)
                {
                    // Private copy prevents external in-place MemoryStream writes from mutating cached key bytes.
                    byte[] storedCompressed;
                    if (ownsBuf)
                    {
                        storedCompressed = srcBuf;
                    }
                    else
                    {
                        storedCompressed = new byte[srcLen];
                        Buffer.BlockCopy(srcBuf, srcOff, storedCompressed, 0, srcLen);
                    }
                    GzipCacheEntry entry = new GzipCacheEntry
                    {
                        IsFile = false,
                        CompressedData = storedCompressed,
                        Data = decompressed,
                        Length = decompressedLen
                    };
                    lock (_gzipLock) { InsertLru(entry); }
                }

                if (disposeStream)
                    stream.Dispose();
                formatExtension = StripZipFlag(formatExtension);
                stream = new MemoryStream(decompressed, 0, decompressedLen, writable: false);
                disposeStream = true;
            }
        }

        // =====================================================================
        // 5) Bulk byte[] Binary Serialization / Deserialization Fast-Path
        // =====================================================================
        private delegate bool ReadTypeAndCreateInstanceFn(
            ref object o,
            out SerializationType objType,
            SerializationReader reader,
            Type expectedType);

        internal static readonly MethodInfo WriteCollectionMethod = AccessTools.Method(
            typeof(SerializationType),
            "WriteCollection",
            new[] { typeof(SerializationType), typeof(object), typeof(SerializationWriter), typeof(bool) });

        internal static readonly MethodInfo ReadArrayMethod = AccessTools.Method(
            typeof(SerializationType),
            "ReadArray",
            new[] { typeof(SerializationType), typeof(object).MakeByRefType(), typeof(SerializationReader) });

        private static readonly Action<object, SerializationWriter, bool> _writeMembersFn =
            CreateMethodDelegate<Action<object, SerializationWriter, bool>>(
                AccessTools.Method(typeof(SerializationType), "WriteMembers",
                    new[] { typeof(object), typeof(SerializationWriter), typeof(bool) }));

        private static readonly ReadTypeAndCreateInstanceFn _readTypeAndCreateFn =
            CreateMethodDelegate<ReadTypeAndCreateInstanceFn>(
                AccessTools.Method(typeof(SerializationType), "ReadTypeAndCreateInstance",
                    new[] { typeof(object).MakeByRefType(), typeof(SerializationType).MakeByRefType(), typeof(SerializationReader), typeof(Type) }));

        private static readonly AccessTools.FieldRef<BinWriteStream, BinaryWriter> _binWriteWriterRef =
            CreateFieldRef<BinWriteStream, BinaryWriter>("_writer");

        private static readonly AccessTools.FieldRef<BinReadStream, BinaryReader> _binReadReaderRef =
            CreateFieldRef<BinReadStream, BinaryReader>("_reader");

        private static readonly AccessTools.FieldRef<SerializationType, List<SerializationType>> _callbackTypesRef =
            CreateFieldRef<SerializationType, List<SerializationType>>("_callbackTypes");

        private static readonly Type _binSectionDataType =
            typeof(BinReadStream).GetNestedType("SectionData", BindingFlags.NonPublic);

        private static readonly FieldInfo _sectionReadPosField =
            _binSectionDataType != null ? AccessTools.Field(_binSectionDataType, "ReadPos") : null;

        private static readonly FieldInfo _sectionEndPosField =
            _binSectionDataType != null ? AccessTools.Field(_binSectionDataType, "EndPos") : null;

        private static readonly MethodInfo _stockValidateSerializedObjectMethod = AccessTools.Method(
            typeof(SerializationComponent),
            "OnValidateSerializedObject",
            new[] { typeof(object), typeof(Type), typeof(MemberInfo) });

        private static Serializer.ValidateSerializedObjectHandler _verifiedStockValidator;

        private static readonly byte[] _bulkWriteScratch = new byte[BulkChunkPairs * 2];
        private static bool _inBulkWrite;

        private static readonly byte[] _bulkReadScratch = new byte[BulkChunkPairs * 2];
        private static bool _inBulkRead;

        internal static bool ByteArrayWriteReady =>
            WriteCollectionMethod != null && _writeMembersFn != null && _binWriteWriterRef != null;

        internal static bool ByteArrayReadReady =>
            ReadArrayMethod != null && _readTypeAndCreateFn != null && _binReadReaderRef != null
            && _binSectionDataType != null && _sectionReadPosField != null && _sectionEndPosField != null;

        private static bool HasAnyCallback(SerializationType st)
        {
            if (st.PreWriteCallback != null || st.PostReadCallback != null || st.ShouldSerializeMemberCallback != null)
                return true;
            if (_callbackTypesRef != null)
            {
                List<SerializationType> list = _callbackTypesRef(st);
                if (list != null && list.Count > 0)
                    return true;
            }
            return false;
        }

        private static bool IsStockOrNullValidator(Serializer.ValidateSerializedObjectHandler handler)
        {
            if (handler == null)
                return true;
            if (ReferenceEquals(handler, _verifiedStockValidator))
                return true;
            if (_stockValidateSerializedObjectMethod == null)
                return false;
            // Stock SerializationComponent.OnValidateSerializedObject only checks destroyed UnityEngine.Object
            // instances, which is a guaranteed no-op for byte elements; fall back to vanilla if any custom subscriber exists.
            if (handler.Method != _stockValidateSerializedObjectMethod || !(handler.Target is SerializationComponent))
                return false;
            Delegate[] invocationList = handler.GetInvocationList();
            if (invocationList == null || invocationList.Length != 1)
                return false;
            if (invocationList[0].Method != _stockValidateSerializedObjectMethod || !(invocationList[0].Target is SerializationComponent))
                return false;
            _verifiedStockValidator = handler;
            return true;
        }

        internal static bool HandleWriteCollectionPrefix(
            SerializationType serializationType,
            object o,
            SerializationWriter writer,
            bool insideCreateParam)
        {
            if (!PerfFixes.IsOn(PerfFixes.BitLoadBoost))
                return true;
            if (!(o is byte[] bytes) || serializationType == null || writer == null)
                return true;
            if (serializationType.Type != typeof(byte[]) || serializationType.ElementType == null || serializationType.ElementType.Type != typeof(byte))
                return true;
            if (!serializationType.ElementType.IsBasic || !serializationType.ElementType.IsEmbedded)
                return true;
            if (writer.Serializer == null
                || !IsStockOrNullValidator(writer.Serializer.ValidateSerializedObject)
                || HasAnyCallback(serializationType.ElementType))
                return true;

            BinWriteStream binWrite = writer.WriteStream as BinWriteStream;
            if (binWrite == null)
                return true;
            BinaryWriter bw = _binWriteWriterRef(binWrite);
            if (bw == null)
                return true;

            binWrite.OpenSection(withIDs: true);
            SerializationType runtimeType = writer.Serializer.GetSerializationType(typeof(byte[]));
            binWrite.WriteKey(SerializationID.TypeKey);
            writer.WriteType(runtimeType);
            _writeMembersFn(bytes, writer, insideCreateParam);
            binWrite.WriteKey(SerializationID.CollectionValuesKey);
            binWrite.OpenSection(withIDs: false);

            int len = bytes.Length;
            if (len > 0)
            {
                bool useScratch = !_inBulkWrite;
                byte[] chunk = useScratch ? _bulkWriteScratch : new byte[BulkChunkPairs * 2];
                if (useScratch) _inBulkWrite = true;
                try
                {
                    int offset = 0;
                    const byte byteTag = (byte)BinStream.ValueType.Byte; // 0x03
                    while (offset < len)
                    {
                        int n = len - offset;
                        if (n > BulkChunkPairs) n = BulkChunkPairs;
                        int outIdx = 0;
                        for (int i = 0; i < n; i++)
                        {
                            chunk[outIdx++] = byteTag;
                            chunk[outIdx++] = bytes[offset + i];
                        }
                        bw.Write(chunk, 0, outIdx);
                        offset += n;
                    }
                }
                finally
                {
                    if (useScratch) _inBulkWrite = false;
                }
            }

            binWrite.CloseSection();
            binWrite.CloseSection();

            if (len > 0)
            {
                _byteArrWrites++;
                _byteArrBytes += len;
            }
            return false;
        }

        internal static bool HandleReadArrayPrefix(
            SerializationType serializationType,
            ref object o,
            SerializationReader reader,
            ref bool __result)
        {
            if (!PerfFixes.IsOn(PerfFixes.BitLoadBoost))
                return true;
            if (serializationType == null || serializationType.Type != typeof(byte[]) || reader == null)
                return true;
            BinReadStream binRead = reader.ReadStream as BinReadStream;
            if (binRead == null)
                return true;

            if (binRead.ReadEmpty())
            {
                o = null;
                __result = true;
                return false;
            }
            if (!binRead.OpenSection(withIDs: true))
            {
                __result = false;
                return false;
            }

            SerializationType objType;
            bool flag = _readTypeAndCreateFn(ref o, out objType, reader, serializationType.Type);
            if (flag && o != null)
            {
                SerializationType elementType = objType.ElementType;
                binRead.ReadKey(SerializationID.CollectionValuesKey);
                flag = binRead.OpenSection(withIDs: false);
                if (flag)
                {
                    byte[] bytes = o as byte[];
                    if (bytes != null && elementType != null && elementType.Type == typeof(byte)
                        && elementType.IsBasic && !HasAnyCallback(elementType))
                    {
                        ReadByteArrayBulk(bytes, elementType, reader, binRead);
                    }
                    else
                    {
                        Array array = (Array)o;
                        int[] indices = new int[array.Rank];
                        for (int i = 0; i < array.Length; i++)
                        {
                            object o2 = null;
                            if (!elementType.Read(ref o2, reader))
                                break;
                            array.SetValue(o2, indices);
                            for (int d = array.Rank - 1; d >= 0; d--)
                            {
                                if (indices[d] < array.GetUpperBound(d))
                                {
                                    indices[d]++;
                                    break;
                                }
                                indices[d] = 0;
                            }
                        }
                    }
                    flag &= binRead.CloseSection();
                }
            }

            __result = flag & binRead.CloseSection();
            return false;
        }

        private static void ReadByteArrayBulk(
            byte[] bytes,
            SerializationType elementType,
            SerializationReader reader,
            BinReadStream binRead)
        {
            int len = bytes.Length;
            if (len == 0)
                return;

            ReadStream.Section sec = binRead.CurrentSection;
            BinaryReader br = _binReadReaderRef(binRead);
            if (sec == null || br == null || sec.GetType() != _binSectionDataType)
            {
                ReadByteArrayVanillaFallback(bytes, 0, elementType, reader);
                return;
            }

            long readPos = _binSectionRefsVerified ? _secReadPosRef(sec) : (long)_sectionReadPosField.GetValue(sec);
            long endPos = _binSectionRefsVerified ? _secEndPosRef(sec) : (long)_sectionEndPosField.GetValue(sec);
            if (readPos < 0L || readPos >= endPos)
            {
                ReadByteArrayVanillaFallback(bytes, 0, elementType, reader);
                return;
            }

            Stream baseStream = br.BaseStream;
            if (baseStream == null)
            {
                ReadByteArrayVanillaFallback(bytes, 0, elementType, reader);
                return;
            }

            int i = 0;
            bool useScratch = !_inBulkRead;
            byte[] chunk = useScratch ? _bulkReadScratch : new byte[BulkChunkPairs * 2];
            if (useScratch) _inBulkRead = true;
            try
            {
                baseStream.Position = readPos;
                const byte byteTag = (byte)BinStream.ValueType.Byte; // 0x03
                while (i < len)
                {
                    long availBytes = endPos - readPos;
                    if (availBytes < 2L)
                        break;

                    int pairs = len - i;
                    long availPairs = availBytes >> 1;
                    if (pairs > availPairs) pairs = (int)availPairs;
                    if (pairs > BulkChunkPairs) pairs = BulkChunkPairs;

                    int needBytes = pairs << 1;
                    int got = ReadExact(baseStream, chunk, needBytes);
                    int gotPairs = got >> 1;
                    if (gotPairs <= 0)
                        break;

                    bool tagMismatch = false;
                    int p = 0;
                    for (int k = 0; k < gotPairs; k++, p += 2)
                    {
                        if (chunk[p] != byteTag)
                        {
                            readPos += (long)k * 2L;
                            tagMismatch = true;
                            break;
                        }
                        bytes[i++] = chunk[p + 1];
                    }

                    if (tagMismatch)
                        break;

                    readPos += (long)gotPairs * 2L;
                    if (got < needBytes)
                        break;
                }
            }
            catch (IOException)
            {
                // Preserve exact vanilla BinReadStream.ReadInternal IOException handling via fallback.
            }
            finally
            {
                if (useScratch) _inBulkRead = false;
            }

            if (_binSectionRefsVerified)
                _secReadPosRef(sec) = readPos;
            else
                _sectionReadPosField.SetValue(sec, readPos);
            try { baseStream.Position = readPos; }
            catch (IOException) { }

            if (i < len)
                ReadByteArrayVanillaFallback(bytes, i, elementType, reader);

            if (i > 0)
            {
                _byteArrReads++;
                _byteArrBytes += i;
            }
        }

        private static int ReadExact(Stream s, byte[] buf, int count)
        {
            int total = 0;
            while (total < count)
            {
                int n = s.Read(buf, total, count - total);
                if (n <= 0)
                    break;
                total += n;
            }
            return total;
        }

        private static void ReadByteArrayVanillaFallback(byte[] bytes, int startIdx, SerializationType elementType, SerializationReader reader)
        {
            for (int i = startIdx; i < bytes.Length; i++)
            {
                object o2 = null;
                if (!elementType.Read(ref o2, reader))
                    break;
                bytes[i] = (byte)o2;
            }
        }

        // =====================================================================
        // 6) DefRepository — Type-Bucket GetAllDefs Cache + HashSet IsRuntimeDef
        // =====================================================================
        private sealed class DefRepoCache
        {
            public int GuidCount = -1;
            public Dictionary<Type, List<BaseDef>> ExactBuckets;
            public Dictionary<Type, ReadOnlyCollection<BaseDef>> ExactViews;
            public Dictionary<Type, ReadOnlyCollection<BaseDef>> InheritedViews;
            public Dictionary<Type, object> TypedViews;

            public int RuntimeCount = -1;
            public HashSet<BaseDef> RuntimeSet;
        }

        private static ConditionalWeakTable<DefRepository, DefRepoCache> _defCaches =
            new ConditionalWeakTable<DefRepository, DefRepoCache>();

        private static readonly AccessTools.FieldRef<DefRepository, Dictionary<string, BaseDef>> _defGuid2DefRef =
            CreateFieldRef<DefRepository, Dictionary<string, BaseDef>>("_guid2Def");

        private static readonly AccessTools.FieldRef<DefRepository, MultiDictionary<Type, BaseDef>> _defRuntimeDefsRef =
            CreateFieldRef<DefRepository, MultiDictionary<Type, BaseDef>>("_runtimeDefs");

        private static readonly Action<DefRepository> _defAssureGuid2DefFn =
            CreateMethodDelegate<Action<DefRepository>>(AccessTools.Method(typeof(DefRepository), "AssureGuid2Def"));

        internal static readonly MethodInfo DefAssureGuid2DefMethod = AccessTools.Method(
            typeof(DefRepository), "AssureGuid2Def");

        internal static readonly MethodInfo DefGetAllDefsByTypeMethod = AccessTools.Method(
            typeof(DefRepository), nameof(DefRepository.GetAllDefs), new[] { typeof(Type), typeof(bool) });

        internal static readonly MethodInfo DefGetAllDefsGenericMethod = FindGenericGetAllDefsMethod();

        internal static readonly MethodInfo GetAllDefsCachedGenericMethod = AccessTools.Method(
            typeof(PerfLoadBoost), nameof(GetAllDefsCached));

        internal static readonly MethodInfo DefIsRuntimeDefMethod = AccessTools.Method(
            typeof(DefRepository), nameof(DefRepository.IsRuntimeDef), new[] { typeof(BaseDef) });

        internal static readonly MethodInfo DefCreateRuntimeDefMethod = AccessTools.Method(
            typeof(DefRepository), nameof(DefRepository.CreateRuntimeDef), new[] { typeof(BaseDef), typeof(Type), typeof(string) });

        internal static readonly MethodInfo DefCreateDefMethod = AccessTools.Method(
            typeof(DefRepository), nameof(DefRepository.CreateDef), new[] { typeof(string), typeof(BaseDef), typeof(Type) });

        internal static readonly MethodInfo DefDestroyRuntimeDefMethod = AccessTools.Method(
            typeof(DefRepository), nameof(DefRepository.DestroyRuntimeDef), new[] { typeof(BaseDef) });

        internal static readonly MethodInfo DefDestroyDefMethod = AccessTools.Method(
            typeof(DefRepository), nameof(DefRepository.DestroyDef), new[] { typeof(BaseDef) });

        internal static readonly MethodInfo DefClearRuntimeDefsMethod = AccessTools.Method(
            typeof(DefRepository), nameof(DefRepository.ClearRuntimeDefs), new[] { typeof(Type), typeof(bool) });

        internal static readonly MethodInfo DefClearAllRuntimeDefsMethod = AccessTools.Method(
            typeof(DefRepository), nameof(DefRepository.ClearAllRuntimeDefs), Type.EmptyTypes);

        internal static readonly MethodInfo GeoEventSystemOnLevelStartMethod = AccessTools.Method(
            typeof(GeoscapeEventSystem), nameof(GeoscapeEventSystem.OnLevelStart));

        internal static bool DefRepoReady =>
            _defGuid2DefRef != null && _defRuntimeDefsRef != null && _defAssureGuid2DefFn != null;

        private static readonly ReadOnlyCollection<BaseDef> EmptyBaseDefView =
            new ReadOnlyCollection<BaseDef>(Array.Empty<BaseDef>());

        private static MethodInfo FindGenericGetAllDefsMethod()
        {
            MethodInfo[] methods = typeof(DefRepository).GetMethods(BindingFlags.Public | BindingFlags.Instance);
            for (int i = 0; i < methods.Length; i++)
            {
                MethodInfo m = methods[i];
                if (m.Name == nameof(DefRepository.GetAllDefs)
                    && m.IsGenericMethodDefinition
                    && m.GetParameters().Length == 0)
                {
                    return m;
                }
            }
            return null;
        }

        private static DefRepoCache GetDefCache(DefRepository repo)
        {
            return _defCaches.GetOrCreateValue(repo);
        }

        private static Dictionary<string, BaseDef> EnsureGuid2Def(DefRepository repo)
        {
            Dictionary<string, BaseDef> dict = _defGuid2DefRef(repo);
            if (dict == null)
            {
                _defAssureGuid2DefFn(repo);
                dict = _defGuid2DefRef(repo);
            }
            return dict;
        }

        private static DefRepoCache EnsureBuckets(DefRepository repo, out Dictionary<string, BaseDef> dict)
        {
            dict = EnsureGuid2Def(repo);
            if (dict == null)
                return null;

            DefRepoCache cache = GetDefCache(repo);
            if (cache.ExactBuckets != null && cache.GuidCount == dict.Count)
                return cache;

            var buckets = new Dictionary<Type, List<BaseDef>>(256);
            foreach (BaseDef def in dict.Values)
            {
                if (def == null) continue;
                Type t = def.GetType();
                List<BaseDef> list;
                if (!buckets.TryGetValue(t, out list))
                {
                    list = new List<BaseDef>(8);
                    buckets.Add(t, list);
                }
                list.Add(def);
            }

            cache.ExactBuckets = buckets;
            cache.ExactViews = new Dictionary<Type, ReadOnlyCollection<BaseDef>>(64);
            cache.InheritedViews = new Dictionary<Type, ReadOnlyCollection<BaseDef>>(64);
            cache.TypedViews = new Dictionary<Type, object>(64);
            cache.GuidCount = dict.Count;
            return cache;
        }

        internal static bool HandleAssureGuid2DefPrefix(DefRepository repo)
        {
            if (!PerfFixes.IsOn(PerfFixes.BitLoadBoost) || _defGuid2DefRef == null || repo == null)
                return true;
            if (_defGuid2DefRef(repo) != null)
                return false;
            if (repo.DefRepositoryDef == null || repo.DefRepositoryDef.AllDefs == null)
                return true;

            List<BaseDef> allDefs = repo.DefRepositoryDef.AllDefs;
            Dictionary<string, BaseDef> dict = new Dictionary<string, BaseDef>(allDefs.Count);
            bool hasDuplicate = false;
            string firstDupGuid = null;
            BaseDef firstDupItem = null;
            for (int i = 0; i < allDefs.Count; i++)
            {
                BaseDef item = allDefs[i];
                if (item == null) continue;
                BaseDef existing;
                if (dict.TryGetValue(item.Guid, out existing))
                {
                    Debug.LogError("Duplicated def GUIDs: " + existing + " " + item, item);
                    if (!hasDuplicate)
                    {
                        hasDuplicate = true;
                        firstDupGuid = item.Guid;
                        firstDupItem = item;
                    }
                    dict[item.Guid] = item;
                }
                else
                {
                    dict.Add(item.Guid, item);
                }
            }
            if (hasDuplicate)
                dict.Add(firstDupGuid, firstDupItem); // Throws ArgumentException identically to vanilla ToDictionary.
            _defGuid2DefRef(repo) = dict;
            return false;
        }

        internal static bool HandleGetAllDefsByTypePrefix(
            DefRepository repo,
            Type type,
            bool inherited,
            ref IEnumerable<BaseDef> __result)
        {
            if (!PerfFixes.IsOn(PerfFixes.BitLoadBoost) || !DefRepoReady || repo == null || type == null)
                return true;

            Dictionary<string, BaseDef> dict;
            DefRepoCache cache = EnsureBuckets(repo, out dict);
            if (cache == null)
                return true;

            if (!inherited)
            {
                ReadOnlyCollection<BaseDef> view;
                if (!cache.ExactViews.TryGetValue(type, out view))
                {
                    List<BaseDef> list;
                    view = cache.ExactBuckets.TryGetValue(type, out list) && list.Count > 0
                        ? new ReadOnlyCollection<BaseDef>(list.ToArray())
                        : EmptyBaseDefView;
                    cache.ExactViews[type] = view;
                }
                __result = view;
                _defAllHits++;
                return false;
            }

            ReadOnlyCollection<BaseDef> inheritedView;
            if (!cache.InheritedViews.TryGetValue(type, out inheritedView))
            {
                int total = 0;
                foreach (KeyValuePair<Type, List<BaseDef>> kv in cache.ExactBuckets)
                {
                    if (type.IsAssignableFrom(kv.Key))
                        total += kv.Value.Count;
                }
                if (total == 0)
                {
                    inheritedView = EmptyBaseDefView;
                }
                else
                {
                    // Scan _guid2Def.Values directly to preserve exact vanilla insertion order across subclasses.
                    BaseDef[] arr = new BaseDef[total];
                    int idx = 0;
                    foreach (BaseDef def in dict.Values)
                    {
                        if (type.IsInstanceOfType(def))
                            arr[idx++] = def;
                    }
                    inheritedView = new ReadOnlyCollection<BaseDef>(arr);
                }
                cache.InheritedViews[type] = inheritedView;
            }

            __result = inheritedView;
            _defAllHits++;
            return false;
        }

        public static IEnumerable<T> GetAllDefsCached<T>(DefRepository repo) where T : BaseDef
        {
            if (!PerfFixes.IsOn(PerfFixes.BitLoadBoost) || !DefRepoReady || repo == null)
                return repo.GetAllDefs<T>();

            Dictionary<string, BaseDef> dict;
            DefRepoCache cache = EnsureBuckets(repo, out dict);
            if (cache == null)
                return repo.GetAllDefs<T>();

            Type target = typeof(T);
            object boxed;
            if (cache.TypedViews.TryGetValue(target, out boxed))
            {
                _defAllHits++;
                return (ReadOnlyCollection<T>)boxed;
            }

            int total = 0;
            foreach (KeyValuePair<Type, List<BaseDef>> kv in cache.ExactBuckets)
            {
                if (target.IsAssignableFrom(kv.Key))
                    total += kv.Value.Count;
            }

            ReadOnlyCollection<T> view;
            if (total == 0)
            {
                view = new ReadOnlyCollection<T>(Array.Empty<T>());
            }
            else
            {
                // Scan _guid2Def.Values directly to preserve exact vanilla insertion order across subclasses.
                T[] arr = new T[total];
                int idx = 0;
                foreach (BaseDef def in dict.Values)
                {
                    if (def is T typed)
                        arr[idx++] = typed;
                }
                view = new ReadOnlyCollection<T>(arr);
            }

            cache.TypedViews[target] = view;
            _defAllHits++;
            return view;
        }

        internal static bool HandleIsRuntimeDefPrefix(DefRepository repo, BaseDef def, ref bool __result)
        {
            if (!PerfFixes.IsOn(PerfFixes.BitLoadBoost) || !DefRepoReady || repo == null || def == null)
                return true;

            MultiDictionary<Type, BaseDef> runtimeDefs = _defRuntimeDefsRef(repo);
            if (runtimeDefs == null)
                return true;

            if (runtimeDefs.Count == 0)
            {
                __result = false;
                _defRuntimeHits++;
                return false;
            }

            DefRepoCache cache = GetDefCache(repo);
            if (cache.RuntimeSet == null || cache.RuntimeCount != runtimeDefs.Count)
            {
                HashSet<BaseDef> set = new HashSet<BaseDef>();
                Dictionary<Type, List<BaseDef>> dict = runtimeDefs.GetListDictionary();
                if (dict != null)
                {
                    foreach (List<BaseDef> list in dict.Values)
                    {
                        for (int i = 0; i < list.Count; i++)
                            set.Add(list[i]);
                    }
                }
                cache.RuntimeSet = set;
                cache.RuntimeCount = runtimeDefs.Count;
            }

            __result = cache.RuntimeSet.Contains(def);
            _defRuntimeHits++;
            return false;
        }

        internal static void InvalidateDefBuckets(DefRepository repo)
        {
            if (repo == null) return;
            DefRepoCache cache;
            if (_defCaches.TryGetValue(repo, out cache))
            {
                cache.ExactBuckets = null;
                cache.GuidCount = -1;
                if (cache.ExactViews != null) cache.ExactViews.Clear();
                if (cache.InheritedViews != null) cache.InheritedViews.Clear();
                if (cache.TypedViews != null) cache.TypedViews.Clear();
            }
        }

        internal static void OnDefRuntimeAdded(DefRepository repo, BaseDef added)
        {
            if (repo == null) return;
            DefRepoCache cache;
            if (_defCaches.TryGetValue(repo, out cache))
            {
                cache.ExactBuckets = null;
                cache.GuidCount = -1;
                if (cache.ExactViews != null) cache.ExactViews.Clear();
                if (cache.InheritedViews != null) cache.InheritedViews.Clear();
                if (cache.TypedViews != null) cache.TypedViews.Clear();
                if (cache.RuntimeSet != null && added != null && _defRuntimeDefsRef != null)
                {
                    cache.RuntimeSet.Add(added);
                    MultiDictionary<Type, BaseDef> rd = _defRuntimeDefsRef(repo);
                    cache.RuntimeCount = rd != null ? rd.Count : -1;
                }
            }
        }

        internal static void OnDefRuntimeRemoved(DefRepository repo, BaseDef removed)
        {
            if (repo == null) return;
            DefRepoCache cache;
            if (_defCaches.TryGetValue(repo, out cache))
            {
                cache.ExactBuckets = null;
                cache.GuidCount = -1;
                if (cache.ExactViews != null) cache.ExactViews.Clear();
                if (cache.InheritedViews != null) cache.InheritedViews.Clear();
                if (cache.TypedViews != null) cache.TypedViews.Clear();
                if (cache.RuntimeSet != null && removed != null && _defRuntimeDefsRef != null)
                {
                    cache.RuntimeSet.Remove(removed);
                    MultiDictionary<Type, BaseDef> rd = _defRuntimeDefsRef(repo);
                    cache.RuntimeCount = rd != null ? rd.Count : -1;
                }
            }
        }

        internal static void OnDefRuntimeCleared(DefRepository repo, bool all)
        {
            if (repo == null) return;
            DefRepoCache cache;
            if (_defCaches.TryGetValue(repo, out cache))
            {
                cache.ExactBuckets = null;
                cache.GuidCount = -1;
                if (cache.ExactViews != null) cache.ExactViews.Clear();
                if (cache.InheritedViews != null) cache.InheritedViews.Clear();
                if (cache.TypedViews != null) cache.TypedViews.Clear();
                if (all && cache.RuntimeSet != null)
                {
                    cache.RuntimeSet.Clear();
                    cache.RuntimeCount = 0;
                }
                else
                {
                    cache.RuntimeSet = null;
                    cache.RuntimeCount = -1;
                }
            }
        }

        internal static IEnumerable<CodeInstruction> TranspileGetAllDefsCalls(IEnumerable<CodeInstruction> instructions)
        {
            if (DefGetAllDefsGenericMethod == null || GetAllDefsCachedGenericMethod == null)
                return instructions;

            List<CodeInstruction> list = new List<CodeInstruction>(instructions);
            for (int i = 0; i < list.Count; i++)
            {
                CodeInstruction ci = list[i];
                if (ci.opcode != OpCodes.Callvirt && ci.opcode != OpCodes.Call)
                    continue;
                MethodInfo mi = ci.operand as MethodInfo;
                if (mi == null || !mi.IsGenericMethod || mi.GetGenericMethodDefinition() != DefGetAllDefsGenericMethod)
                    continue;
                Type[] args = mi.GetGenericArguments();
                if (args == null || args.Length != 1)
                    continue;

                ci.opcode = OpCodes.Call;
                ci.operand = GetAllDefsCachedGenericMethod.MakeGenericMethod(args[0]);
            }
            return list;
        }

        // =====================================================================
        // 7) Batch 2: AssetsManager.GetAssetReferencesFromObject (4-arg)
        //    Cached per-Type reflection metadata ONLY (never values/deps)
        // =====================================================================
        private const int MaxLeafAnalysisDepth = 8;

        private enum AssetFieldKind : byte
        {
            AssetRef = 0,
            List = 1,
            Object = 2
        }

        private struct CachedAssetField
        {
            public Func<object, object> Getter;
            public Type FieldType;
            public AssetFieldKind Kind;
            public bool FieldIsSerializable;
        }

        private sealed class CachedAssetType
        {
            public CachedAssetField[] Fields;
            public int PrunedCount;
        }

        internal static readonly MethodInfo AssetRefs4ArgMethod = FindAssetRefs4ArgMethod();

        private static readonly Type _assetRefType = ResolveAssetRefType(AssetRefs4ArgMethod);

        private static readonly Func<object, string> _getAssetGuidFn =
            CompileObjectStringGetter(_assetRefType, "AssetGUID");

        private static readonly Func<object, object, bool> _addAssetRefFn =
            CompileHashSetAdd(AssetRefs4ArgMethod, _assetRefType);

        private static readonly ConcurrentDictionary<Type, bool> _isSerializableCache =
            new ConcurrentDictionary<Type, bool>();

        private static readonly ConcurrentDictionary<Type, bool> _isLeafNoRefCache =
            new ConcurrentDictionary<Type, bool>();

        private static readonly ConcurrentDictionary<Type, CachedAssetType> _assetTypeCache =
            new ConcurrentDictionary<Type, CachedAssetType>();

        internal static bool AssetWalkReady =>
            AssetRefs4ArgMethod != null
            && _assetRefType != null
            && _getAssetGuidFn != null
            && _addAssetRefFn != null;

        private static bool IsPublicAccessibleType(Type t)
        {
            if (t == null || t.IsByRef || t.IsPointer)
                return false;
            if (t.IsArray)
                return IsPublicAccessibleType(t.GetElementType());
            if (t.IsGenericType)
            {
                Type[] args = t.GetGenericArguments();
                for (int i = 0; i < args.Length; i++)
                {
                    if (!IsPublicAccessibleType(args[i]))
                        return false;
                }
            }
            Type cur = t;
            while (cur.IsNested)
            {
                if (!cur.IsNestedPublic)
                    return false;
                cur = cur.DeclaringType;
                if (cur == null)
                    return false;
            }
            return cur.IsPublic;
        }

        private static MethodInfo FindAssetRefs4ArgMethod()
        {
            MethodInfo[] methods = typeof(AssetsManager).GetMethods(BindingFlags.Instance | BindingFlags.NonPublic);
            for (int i = 0; i < methods.Length; i++)
            {
                MethodInfo m = methods[i];
                if (m.Name != "GetAssetReferencesFromObject")
                    continue;
                ParameterInfo[] ps = m.GetParameters();
                if (ps.Length == 4
                    && ps[0].ParameterType == typeof(object)
                    && ps[1].ParameterType.IsGenericType
                    && ps[1].ParameterType.GetGenericTypeDefinition() == typeof(HashSet<>)
                    && ps[2].ParameterType == typeof(HashSet<object>)
                    && ps[3].ParameterType == typeof(Type[]))
                {
                    return m;
                }
            }
            return null;
        }

        private static Type ResolveAssetRefType(MethodInfo method)
        {
            if (method == null) return null;
            ParameterInfo[] ps = method.GetParameters();
            if (ps.Length < 2 || !ps[1].ParameterType.IsGenericType) return null;
            Type[] args = ps[1].ParameterType.GetGenericArguments();
            return args.Length == 1 ? args[0] : null;
        }

        private static Func<object, string> CompileObjectStringGetter(Type ownerType, string propName)
        {
            if (ownerType == null || ownerType.IsValueType || !IsPublicAccessibleType(ownerType))
                return null;
            try
            {
                PropertyInfo prop = AccessTools.Property(ownerType, propName);
                MethodInfo getter = prop != null ? prop.GetGetMethod(nonPublic: false) : null;
                if (getter == null || !getter.IsPublic || getter.ReturnType != typeof(string))
                    return null;
                ParameterExpression pObj = Expression.Parameter(typeof(object), "o");
                Expression call = Expression.Call(Expression.Convert(pObj, ownerType), getter);
                return Expression.Lambda<Func<object, string>>(call, pObj).Compile();
            }
            catch (Exception)
            {
                return null;
            }
        }

        private static Func<object, object, bool> CompileHashSetAdd(MethodInfo assetRefsMethod, Type elemType)
        {
            if (assetRefsMethod == null || elemType == null || !IsPublicAccessibleType(elemType))
                return null;
            try
            {
                Type hashSetType = assetRefsMethod.GetParameters()[1].ParameterType;
                if (hashSetType.IsValueType || !IsPublicAccessibleType(hashSetType))
                    return null;
                MethodInfo addMethod = hashSetType.GetMethod("Add", new[] { elemType });
                if (addMethod == null || !addMethod.IsPublic || addMethod.ReturnType != typeof(bool))
                    return null;
                ParameterExpression pSet = Expression.Parameter(typeof(object), "s");
                ParameterExpression pItem = Expression.Parameter(typeof(object), "x");
                Expression call = Expression.Call(
                    Expression.Convert(pSet, hashSetType),
                    addMethod,
                    Expression.Convert(pItem, elemType));
                return Expression.Lambda<Func<object, object, bool>>(call, pSet, pItem).Compile();
            }
            catch (Exception)
            {
                return null;
            }
        }

        private static bool HasIListInterface(Type ft)
        {
            // Mirrors vanilla GetInterfaces().Any(i => typeof(IList).IsAssignableFrom(i)) exactly, including ft == typeof(IList).
            Type[] ifaces = ft.GetInterfaces();
            for (int i = 0; i < ifaces.Length; i++)
            {
                if (typeof(IList).IsAssignableFrom(ifaces[i]))
                    return true;
            }
            return false;
        }

        private static bool IsConcreteGenericList(Type t)
        {
            return t.IsGenericType && t.GetGenericTypeDefinition() == typeof(List<>);
        }

        private static bool IsSerializableTypeCached(Type t)
        {
            bool cached;
            if (_isSerializableCache.TryGetValue(t, out cached))
                return cached;
            // Exact vanilla parity: GetCustomAttribute<SerializableAttribute>() (NOT Type.IsSerializable).
            bool val = t.GetCustomAttribute<SerializableAttribute>() != null
                || typeof(ScriptableObject).IsAssignableFrom(t);
            _isSerializableCache[t] = val;
            return val;
        }

        private static bool IsLeafNoRefCached(Type t)
        {
            bool cached;
            if (_isLeafNoRefCache.TryGetValue(t, out cached))
                return cached;
            HashSet<Type> visiting = new HashSet<Type>();
            HashSet<Type> visitingGenericDefs = new HashSet<Type>();
            bool val = ComputeIsLeafNoRef(t, visiting, visitingGenericDefs, 0);
            _isLeafNoRefCache[t] = val;
            return val;
        }

        private static bool ComputeIsLeafNoRef(
            Type t,
            HashSet<Type> visiting,
            HashSet<Type> visitingGenericDefs,
            int depth)
        {
            if (t.IsPrimitive || t == typeof(string) || t.IsEnum || t == typeof(decimal))
                return true;
            if (depth >= MaxLeafAnalysisDepth)
                return false;
            if (!t.IsSealed && !t.IsValueType)
                return false;
            if (_assetRefType.IsAssignableFrom(t) || HasIListInterface(t))
                return false;
            bool cached;
            if (_isLeafNoRefCache.TryGetValue(t, out cached))
                return cached;
            if (!visiting.Add(t))
                return false;

            Type genericDef = t.IsGenericType ? t.GetGenericTypeDefinition() : null;
            if (genericDef != null && !visitingGenericDefs.Add(genericDef))
            {
                visiting.Remove(t);
                return false;
            }

            try
            {
                FieldInfo[] fields = t.GetFields(BindingFlags.Instance | BindingFlags.Public);
                for (int i = 0; i < fields.Length; i++)
                {
                    Type ft = fields[i].FieldType;
                    if (ft.IsPrimitive)
                        continue;
                    if (IsPrunableLeafList(ft, visiting, visitingGenericDefs, depth + 1))
                        continue;
                    if (!ComputeIsLeafNoRef(ft, visiting, visitingGenericDefs, depth + 1))
                        return false;
                }
                return true;
            }
            finally
            {
                if (genericDef != null)
                    visitingGenericDefs.Remove(genericDef);
                visiting.Remove(t);
            }
        }

        private static bool IsPrunableLeafList(
            Type ft,
            HashSet<Type> visiting,
            HashSet<Type> visitingGenericDefs,
            int depth)
        {
            if (depth >= MaxLeafAnalysisDepth)
                return false;
            Type elemType = null;
            if (ft.IsArray)
            {
                elemType = ft.GetElementType();
            }
            else if (IsConcreteGenericList(ft))
            {
                elemType = ft.GetGenericArguments()[0];
            }
            if (elemType == null)
                return false;
            return elemType.IsPrimitive || ComputeIsLeafNoRef(elemType, visiting, visitingGenericDefs, depth + 1);
        }

        private static bool IsPrunableLeafListCached(Type ft)
        {
            Type elemType = null;
            if (ft.IsArray)
            {
                elemType = ft.GetElementType();
            }
            else if (IsConcreteGenericList(ft))
            {
                elemType = ft.GetGenericArguments()[0];
            }
            if (elemType == null)
                return false;
            return elemType.IsPrimitive || IsLeafNoRefCached(elemType);
        }

        private static Func<object, object> CompileFieldGetter(FieldInfo fi)
        {
            if (!fi.IsPublic
                || fi.DeclaringType == null
                || fi.DeclaringType.IsValueType
                || !IsPublicAccessibleType(fi.DeclaringType)
                || !IsPublicAccessibleType(fi.FieldType))
            {
                return fi.GetValue;
            }
            try
            {
                ParameterExpression pObj = Expression.Parameter(typeof(object), "o");
                Expression target = fi.IsStatic ? null : Expression.Convert(pObj, fi.DeclaringType);
                Expression body = Expression.Convert(Expression.Field(target, fi), typeof(object));
                return Expression.Lambda<Func<object, object>>(body, pObj).Compile();
            }
            catch (Exception)
            {
                return fi.GetValue;
            }
        }

        private static CachedAssetType GetCachedAssetType(Type type)
        {
            CachedAssetType info;
            if (_assetTypeCache.TryGetValue(type, out info))
                return info;

            FieldInfo[] fields = type.GetFields(BindingFlags.Instance | BindingFlags.Public);
            List<CachedAssetField> kept = null;
            int pruned = 0;

            for (int i = 0; i < fields.Length; i++)
            {
                FieldInfo fi = fields[i];
                Type ft = fi.FieldType;
                if (ft.IsPrimitive)
                {
                    pruned++;
                    continue;
                }

                AssetFieldKind kind;
                if (_assetRefType.IsAssignableFrom(ft))
                {
                    kind = AssetFieldKind.AssetRef;
                }
                else if (HasIListInterface(ft))
                {
                    if (IsPrunableLeafListCached(ft))
                    {
                        pruned++;
                        continue;
                    }
                    kind = AssetFieldKind.List;
                }
                else
                {
                    if (IsLeafNoRefCached(ft))
                    {
                        pruned++;
                        continue;
                    }
                    kind = AssetFieldKind.Object;
                }

                if (kept == null)
                    kept = new List<CachedAssetField>(fields.Length - i);

                kept.Add(new CachedAssetField
                {
                    Getter = CompileFieldGetter(fi),
                    FieldType = ft,
                    Kind = kind,
                    FieldIsSerializable = kind == AssetFieldKind.Object && IsSerializableTypeCached(ft)
                });
            }

            info = new CachedAssetType
            {
                Fields = kept != null ? kept.ToArray() : Array.Empty<CachedAssetField>(),
                PrunedCount = pruned
            };
            _assetTypeCache[type] = info;
            return info;
        }

        private static bool IsTypeAllowed(Type type, Type[] allowedTypes)
        {
            for (int i = 0; i < allowedTypes.Length; i++)
            {
                if (allowedTypes[i].IsAssignableFrom(type))
                    return true;
            }
            return false;
        }

        internal static bool HandleGetAssetReferencesPrefix(
            object obj,
            object refs,
            HashSet<object> visitedObjects,
            Type[] allowedTypes)
        {
            if (!PerfFixes.IsOn(PerfFixes.BitLoadBoost2) || !AssetWalkReady)
                return true;
            if (obj == null || refs == null || visitedObjects == null)
                return true;

            _assetWalkRoots++;
            WalkAssetRefs(obj, refs, visitedObjects, allowedTypes);
            return false;
        }

        private static void WalkAssetListItem(
            object item,
            object refs,
            HashSet<object> visitedObjects,
            Type[] allowedTypes)
        {
            if (item == null)
                return;
            Type itemType = item.GetType();
            bool pass = allowedTypes == null
                ? IsSerializableTypeCached(itemType)
                : IsTypeAllowed(itemType, allowedTypes);
            if (pass)
                WalkAssetRefs(item, refs, visitedObjects, allowedTypes);
        }

        private static void WalkAssetRefs(
            object obj,
            object refs,
            HashSet<object> visitedObjects,
            Type[] allowedTypes)
        {
            if (!visitedObjects.Add(obj))
                return;

            if (_assetRefType.IsInstanceOfType(obj))
            {
                string guid = _getAssetGuidFn(obj);
                if (!string.IsNullOrEmpty(guid))
                    _addAssetRefFn(refs, obj);
                return;
            }

            CachedAssetType typeInfo = GetCachedAssetType(obj.GetType());
            _assetWalkPruned += typeInfo.PrunedCount;
            CachedAssetField[] fields = typeInfo.Fields;

            for (int i = 0; i < fields.Length; i++)
            {
                CachedAssetField f = fields[i];
                if (f.Kind == AssetFieldKind.AssetRef)
                {
                    object val = f.Getter(obj);
                    if (val != null)
                        WalkAssetRefs(val, refs, visitedObjects, allowedTypes);
                }
                else if (f.Kind == AssetFieldKind.List)
                {
                    IList list = (IList)f.Getter(obj);
                    if (list == null)
                        continue;
                    Array arr = list as Array;
                    bool canIndex = arr != null
                        ? (arr.Rank == 1 && arr.GetLowerBound(0) == 0)
                        : IsConcreteGenericList(list.GetType());
                    if (canIndex)
                    {
                        int count = list.Count;
                        for (int k = 0; k < count; k++)
                            WalkAssetListItem(list[k], refs, visitedObjects, allowedTypes);
                    }
                    else
                    {
                        foreach (object item in list)
                            WalkAssetListItem(item, refs, visitedObjects, allowedTypes);
                    }
                }
                else if (f.FieldIsSerializable
                    || (allowedTypes != null && IsTypeAllowed(f.FieldType, allowedTypes)))
                {
                    object val = f.Getter(obj);
                    if (val != null
                        && (allowedTypes == null || IsTypeAllowed(val.GetType(), allowedTypes)))
                    {
                        WalkAssetRefs(val, refs, visitedObjects, allowedTypes);
                    }
                }
            }
        }

        // =====================================================================
        // 8) Batch 2: GeoLandNavigationData..ctor O(N^3) -> O(V + E)
        // =====================================================================
        internal static readonly ConstructorInfo GeoLandNavCtor = AccessTools.Constructor(
            typeof(GeoLandNavigationData),
            new[] { typeof(GeoSitesMapper), typeof(IList<GeoSite>) });

        private static readonly FieldInfo _geoNavLandConnectedField =
            AccessTools.Field(typeof(GeoLandNavigationData), "_landConnectedSites");

        private static readonly FieldInfo _geoNavPosToSiteField =
            AccessTools.Field(typeof(GeoLandNavigationData), "_posToSiteMap");

        private static readonly AccessTools.FieldRef<GeoSitesMapper.GeoSiteEditorConnectionData, List<int>> _geoConnListRef =
            CreateFieldRef<GeoSitesMapper.GeoSiteEditorConnectionData, List<int>>("_connections");

        private static readonly AccessTools.FieldRef<GeoSitesMapper.GeoSiteLandPathData, Dictionary<int, int>> _geoSiteToListIdsRef =
            CreateFieldRef<GeoSitesMapper.GeoSiteLandPathData, Dictionary<int, int>>("_siteToListIds");

        internal static bool GeoNavReady =>
            GeoLandNavCtor != null
            && _geoNavLandConnectedField != null
            && _geoNavPosToSiteField != null
            && _geoConnListRef != null
            && _geoSiteToListIdsRef != null;

        internal static bool HandleGeoLandNavCtorPrefix(
            GeoLandNavigationData instance,
            GeoSitesMapper sitesMapper,
            IList<GeoSite> sites)
        {
            if (!PerfFixes.IsOn(PerfFixes.BitLoadBoost2) || !GeoNavReady)
                return true;
            if (instance == null || sitesMapper == null || sites == null
                || sitesMapper.GeoSitesPathData == null || sitesMapper.Sites == null)
                return true;

            int count = sites.Count;
            var landConnected = new Dictionary<GeoSite, HashSet<GeoSite>>(count);
            var posToSite = new Dictionary<Vector3, GeoSite>(count);
            var idToIndex = new Dictionary<int, int>(count);

            // Validate before mutating instance; any duplicate/null/unknown SiteId falls back cleanly to vanilla.
            for (int i = 0; i < count; i++)
            {
                GeoSite s = sites[i];
                if (s == null || posToSite.ContainsKey(s.WorldPosition) || landConnected.ContainsKey(s))
                    return true;
                posToSite.Add(s.WorldPosition, s);
                landConnected.Add(s, new HashSet<GeoSite>());
                if (s.SiteId != -1)
                {
                    if (idToIndex.ContainsKey(s.SiteId))
                        return true;
                    idToIndex.Add(s.SiteId, i);
                }
            }

            sitesMapper.GeoSitesPathData.BuildIdsFromExisting(sitesMapper.Sites);
            Dictionary<int, int> siteToListIds = _geoSiteToListIdsRef(sitesMapper.GeoSitesPathData);
            List<GeoSitesMapper.GeoSiteEditorConnectionData> connections = sitesMapper.GeoSitesPathData.Connections;
            if (siteToListIds == null || connections == null)
                return true;

            long edges = 0;
            if (idToIndex.Count > 0)
            {
                List<int> targetIndices = new List<int>(16);
                for (int i = 0; i < count; i++)
                {
                    GeoSite s = sites[i];
                    if (s.SiteId == -1)
                        continue;

                    int listIdx;
                    if (!siteToListIds.TryGetValue(s.SiteId, out listIdx)
                        || listIdx < 0
                        || listIdx >= connections.Count)
                    {
                        return true;
                    }

                    GeoSitesMapper.GeoSiteEditorConnectionData connData = connections[listIdx];
                    List<int> connList = connData != null ? _geoConnListRef(connData) : null;
                    if (connList == null)
                        return true;

                    targetIndices.Clear();
                    for (int k = 0; k < connList.Count; k++)
                    {
                        int tid = connList[k];
                        if (tid == -1)
                            continue;
                        int targetIdx;
                        if (idToIndex.TryGetValue(tid, out targetIdx))
                            targetIndices.Add(targetIdx);
                    }

                    // Sort target indices so HashSet<GeoSite> insertion order matches vanilla's ascending j loop identically.
                    if (targetIndices.Count > 1)
                        targetIndices.Sort();

                    HashSet<GeoSite> set = landConnected[s];
                    for (int t = 0; t < targetIndices.Count; t++)
                    {
                        if (set.Add(sites[targetIndices[t]]))
                            edges++;
                    }
                }
            }

            _geoNavLandConnectedField.SetValue(instance, landConnected);
            _geoNavPosToSiteField.SetValue(instance, posToSite);
            _geoNavSites += count;
            _geoNavEdges += edges;
            return false;
        }

        // =====================================================================
        // 9) Batch 2: TacticalVoxelMatrix.GenerateVoxelMatrix (fresh-map only)
        //    Exact per-voxel 1-hit Physics.RaycastNonAlloc (0 per-voxel alloc)
        // =====================================================================
        private static readonly RaycastHit[] _voxHitBuf = new RaycastHit[1];

        internal static readonly MethodInfo VoxelGenerateMethod = AccessTools.Method(
            typeof(TacticalVoxelMatrix),
            "GenerateVoxelMatrix",
            new[] { typeof(Bounds) });

        private static readonly AccessTools.FieldRef<TacticalVoxelMatrix, TacticalMap> _voxMapRef =
            CreateFieldRef<TacticalVoxelMatrix, TacticalMap>("_map");

        private static readonly AccessTools.FieldRef<TacticalVoxelMatrix, PhysicsCast> _voxCastRef =
            CreateFieldRef<TacticalVoxelMatrix, PhysicsCast>("_floorsWallsCast");

        private static readonly AccessTools.FieldRef<TacticalVoxelMatrix, Vector3Int> _voxDimsRef =
            CreateFieldRef<TacticalVoxelMatrix, Vector3Int>("_dimensions");

        private static readonly AccessTools.FieldRef<TacticalVoxelMatrix, TacticalVoxel[]> _voxVoxelsRef =
            CreateFieldRef<TacticalVoxelMatrix, TacticalVoxel[]>("_voxels");

        private static readonly AccessTools.FieldRef<TacticalVoxelMatrix, TacticalVoxel> _voxFirstVoxelRef =
            CreateFieldRef<TacticalVoxelMatrix, TacticalVoxel>("_firstVoxel");

        private static readonly Action<TacticalVoxelMatrix, Bounds> _voxSetBoundsFn =
            CreateMethodDelegate<Action<TacticalVoxelMatrix, Bounds>>(
                AccessTools.PropertySetter(typeof(TacticalVoxelMatrix), nameof(TacticalVoxelMatrix.Bounds)));

        private static readonly Action<TacticalVoxelMatrix> _voxLoadSoundBanksFn =
            CreateMethodDelegate<Action<TacticalVoxelMatrix>>(
                AccessTools.Method(typeof(TacticalVoxelMatrix), "LoadVoxelSoundBanks", Type.EmptyTypes));

        internal static bool VoxelGenReady =>
            VoxelGenerateMethod != null
            && _voxMapRef != null
            && _voxCastRef != null
            && _voxDimsRef != null
            && _voxVoxelsRef != null
            && _voxFirstVoxelRef != null
            && _voxSetBoundsFn != null
            && _voxLoadSoundBanksFn != null;

        internal static bool HandleGenerateVoxelMatrixPrefix(TacticalVoxelMatrix matrix, Bounds bounds)
        {
            if (!PerfFixes.IsOn(PerfFixes.BitLoadBoost2) || !VoxelGenReady || matrix == null)
                return true;
            if (matrix.VoxelMatrixData == null)
                return true;

            TacticalMap map = _voxMapRef(matrix);
            PhysicsCast cast = _voxCastRef(matrix);
            if (map == null || cast == null)
                return true;
            // Only replace the standard shape-less unfiltered downward raycast.
            if (cast.Shape != null || cast.FilterPredicate != null || cast.OrderByFunc != null)
                return true;

            Bounds bounds2 = matrix.Bounds;
            Bounds bounds3 = new Bounds
            {
                min = new Vector3(
                    Mathf.CeilToInt(bounds.min.x - 0.5f),
                    (float)Mathf.FloorToInt(bounds.min.y / 2.4f) * 2.4f,
                    Mathf.CeilToInt(bounds.min.z - 0.5f)),
                max = new Vector3(
                    Mathf.FloorToInt(bounds.max.x + 0.5f),
                    (float)Mathf.CeilToInt(bounds.max.y / 2.4f) * 2.4f,
                    Mathf.FloorToInt(bounds.max.z + 0.5f))
            };
            bool flag = Utl.Equals(bounds2, bounds3, 0.01f);
            Bounds activeBounds = flag ? bounds2 : bounds3;

            int dimX = Mathf.FloorToInt(activeBounds.size.x);
            int dimZ = Mathf.FloorToInt(activeBounds.size.z);
            int dimY = Mathf.FloorToInt(activeBounds.size.y / 2.4f * (float)matrix.VoxelMatrixData.VerticalBlobsPerFloor);
            if (dimX < 0 || dimY < 0 || dimZ < 0)
                return true;

            int expectedLen = dimX * dimY * dimZ;
            TacticalVoxel[] existing = _voxVoxelsRef(matrix);
            // Save deserialization path stays 100% vanilla.
            if (existing != null && flag && existing.Length == expectedLen)
                return true;

            List<Vector3> list = TacticalMap.PointsOnXZGrid(new Rect
            {
                xMin = activeBounds.min.x,
                yMin = activeBounds.min.z,
                xMax = activeBounds.max.x,
                yMax = activeBounds.max.z
            }, activeBounds.min.y).ToList();
            if (list.Count < dimX * dimZ)
                return true;

            if (!flag)
                _voxSetBoundsFn(matrix, bounds3);

            _voxDimsRef(matrix) = new Vector3Int(dimX, dimY, dimZ);
            TacticalVoxel[] voxels = new TacticalVoxel[expectedLen];
            _voxVoxelsRef(matrix) = voxels;

            float scaleY = matrix.BlobHeight;
            Vector3 scale = new Vector3(1f, scaleY, 1f);
            float maxDist = (float)Mathf.CeilToInt(map.Bounds.size.y / 2.4f) * 2.4f;
            cast.MaxDistance = maxDist;
            int layerMask = cast.LayerMask;
            QueryTriggerInteraction qti = cast.QueryTrigger;

            float bMinX = bounds.min.x;
            float bMaxX = bounds.max.x;
            float bMinZ = bounds.min.z;
            float bMaxZ = bounds.max.z;

            long run = 0;
            for (int z = 0; z < dimZ; z++)
            {
                int zRow = dimX * z;
                for (int x = 0; x < dimX; x++)
                {
                    Vector3 basePt = list[x + zRow];
                    if (basePt.x < bMinX || basePt.x > bMaxX || basePt.z < bMinZ || basePt.z > bMaxZ)
                        continue;

                    int colBase = dimY * (x + zRow);
                    for (int y = 0; y < dimY; y++)
                    {
                        Vector3 v = new Vector3(basePt.x, basePt.y + (float)y * scaleY, basePt.z);
                        if (!bounds.Contains(v))
                            continue;

                        run++;
                        if (Physics.RaycastNonAlloc(
                            new Ray(v + Vector3.up * scaleY, Vector3.down),
                            _voxHitBuf,
                            maxDist,
                            layerMask,
                            qti) > 0)
                        {
                            voxels[colBase + y] = new TacticalVoxel(matrix, new Vector3Int(x, y, z), v, scale);
                        }
                    }
                }
            }
            _voxHitBuf[0] = default(RaycastHit);
            _voxCastsRun += run;

            for (int i = 0; i < voxels.Length; i++)
            {
                if (voxels[i] != null)
                {
                    _voxFirstVoxelRef(matrix) = voxels[i];
                    break;
                }
            }
            if (_voxFirstVoxelRef(matrix) == null)
            {
                Diag.LogWarning("Cannot find valid positions for tactical voxels. This can be caused by incorrectly calculating of map bounds, no floors or walls in the map (or in wrong layers) or missing physics colliders on floors and walls");
            }
            _voxLoadSoundBanksFn(matrix);
            return false;
        }

        // =====================================================================
        // 10) Batch 2: Serializer hot-path de-boxing & verified public delegates
        //     ReadEnum, BinReadStream primitives, ReadCollection, SerializationMember
        // =====================================================================

        // --- 10a) SerializationType.ReadEnum
        internal static readonly MethodInfo SrzReadEnumMethod = AccessTools.Method(
            typeof(SerializationType),
            "ReadEnum",
            new[] { typeof(SerializationType), typeof(object).MakeByRefType(), typeof(SerializationReader) });

        private static readonly ConcurrentDictionary<Type, Dictionary<string, object>> _enumNameCache =
            new ConcurrentDictionary<Type, Dictionary<string, object>>();

        private static Dictionary<string, object> GetEnumNameMap(Type enumType)
        {
            Dictionary<string, object> map;
            if (_enumNameCache.TryGetValue(enumType, out map))
                return map;

            string[] names = Enum.GetNames(enumType);
            Array values = Enum.GetValues(enumType);
            map = new Dictionary<string, object>(names.Length, StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < names.Length; i++)
            {
                // Preserve vanilla Array.FindIndex first-match semantics on case-insensitive collisions.
                if (!map.ContainsKey(names[i]))
                    map.Add(names[i], values.GetValue(i));
            }
            _enumNameCache[enumType] = map;
            return map;
        }

        internal static bool HandleReadEnumPrefix(
            SerializationType srzType,
            ref object o,
            SerializationReader reader,
            ref bool result)
        {
            if (!PerfFixes.IsOn(PerfFixes.BitLoadBoost2)
                || srzType == null || srzType.Type == null || !srzType.Type.IsEnum
                || reader == null || reader.ReadStream == null)
                return true;

            o = null;
            ReadStream rs = reader.ReadStream;
            if (!rs.OpenSection(withIDs: true))
            {
                result = false;
                return false;
            }
            rs.ReadKey(SerializationID.EnumNameKey);
            string name;
            bool flag = rs.Read(out name);
            if (flag && name != null)
            {
                Dictionary<string, object> map = GetEnumNameMap(srzType.Type);
                object boxed;
                if (map.TryGetValue(name, out boxed))
                    o = boxed;
            }
            if (o == null)
            {
                rs.ReadKey(SerializationID.EnumValueKey);
                int iv;
                flag = rs.Read(out iv);
                if (flag)
                    o = iv;
            }
            result = flag & rs.CloseSection();
            _srzEnumHits++;
            return false;
        }

        // --- 10b) BinReadStream unboxed primitive fast-paths
        internal static readonly MethodInfo BinReadBoolMethod = AccessTools.Method(
            typeof(BinReadStream), nameof(BinReadStream.Read), new[] { typeof(bool).MakeByRefType() });

        internal static readonly MethodInfo BinReadByteMethod = AccessTools.Method(
            typeof(BinReadStream), nameof(BinReadStream.Read), new[] { typeof(byte).MakeByRefType() });

        internal static readonly MethodInfo BinReadIntMethod = AccessTools.Method(
            typeof(BinReadStream), nameof(BinReadStream.Read), new[] { typeof(int).MakeByRefType() });

        internal static readonly MethodInfo BinReadFloatMethod = AccessTools.Method(
            typeof(BinReadStream), nameof(BinReadStream.Read), new[] { typeof(float).MakeByRefType() });

        internal static readonly MethodInfo BinReadLongMethod = AccessTools.Method(
            typeof(BinReadStream), nameof(BinReadStream.Read), new[] { typeof(long).MakeByRefType() });

        internal static readonly MethodInfo BinReadDoubleMethod = AccessTools.Method(
            typeof(BinReadStream), nameof(BinReadStream.Read), new[] { typeof(double).MakeByRefType() });

        internal static readonly MethodInfo BinReadEmptyMethod = AccessTools.Method(
            typeof(BinReadStream), nameof(BinReadStream.ReadEmpty), Type.EmptyTypes);

        private static readonly AccessTools.FieldRef<object, long> _secReadPosRef;
        private static readonly AccessTools.FieldRef<object, long> _secEndPosRef;
        private static readonly AccessTools.FieldRef<object, BinStream.ValueType> _secTypeRef;
        private static readonly bool _binSectionRefsVerified;

        static PerfLoadBoost()
        {
            if (_binSectionDataType == null)
                return;
            try
            {
                AccessTools.FieldRef<object, long> readPos =
                    AccessTools.FieldRefAccess<long>(_binSectionDataType, "ReadPos");
                AccessTools.FieldRef<object, long> endPos =
                    AccessTools.FieldRefAccess<long>(_binSectionDataType, "EndPos");
                AccessTools.FieldRef<object, BinStream.ValueType> valType =
                    AccessTools.FieldRefAccess<BinStream.ValueType>(_binSectionDataType, "_type");
                if (readPos != null && endPos != null && valType != null)
                {
                    // Runtime-verify private SectionData FieldRefs once at startup so any Mono access issue disables patches in Prepare().
                    object probe = System.Runtime.Serialization.FormatterServices.GetUninitializedObject(_binSectionDataType);
                    readPos(probe) = 0L;
                    long rp = readPos(probe);
                    long ep = endPos(probe);
                    BinStream.ValueType vt = valType(probe);
                    if (rp == 0L && ep == 0L && vt == default(BinStream.ValueType))
                    {
                        _secReadPosRef = readPos;
                        _secEndPosRef = endPos;
                        _secTypeRef = valType;
                        _binSectionRefsVerified = true;
                    }
                }
            }
            catch (Exception)
            {
                _binSectionRefsVerified = false;
            }
        }

        internal static bool BinReadFastReady =>
            _binReadReaderRef != null
            && _binSectionDataType != null
            && _binSectionRefsVerified;

        private static bool TryPrepareBinFastRead(
            BinReadStream binRead,
            byte expectedTag,
            int valSize,
            out BinaryReader br,
            out ReadStream.Section sec,
            out long pos)
        {
            br = null;
            sec = null;
            pos = -1L;
            if (!PerfFixes.IsOn(PerfFixes.BitLoadBoost2) || binRead == null)
                return false;
            sec = binRead.CurrentSection;
            if (sec == null || sec.GetType() != _binSectionDataType)
                return false;
            pos = _secReadPosRef(sec);
            long endPos = _secEndPosRef(sec);
            if (pos < 0L || pos + 1L + valSize > endPos)
                return false;
            br = _binReadReaderRef(binRead);
            if (br == null)
                return false;
            try
            {
                Stream s = br.BaseStream;
                if (s == null || pos + 1L + valSize > s.Length)
                    return false;
                s.Position = pos;
                if (br.ReadByte() != expectedTag)
                    return false;
                return true;
            }
            catch (IOException)
            {
                return false;
            }
        }

        internal static bool HandleBinReadBoolPrefix(BinReadStream binRead, ref bool value, ref bool result)
        {
            BinaryReader br;
            ReadStream.Section sec;
            long pos;
            if (!TryPrepareBinFastRead(binRead, (byte)BinStream.ValueType.Bool, 1, out br, out sec, out pos))
                return true;
            try
            {
                value = br.ReadByte() != 0;
            }
            catch (IOException)
            {
                value = false;
                result = false;
                return false;
            }
            if (_secTypeRef(sec) != BinStream.ValueType.Object)
                _secReadPosRef(sec) = pos + 2L;
            result = true;
            _srzBinHits++;
            return false;
        }

        internal static bool HandleBinReadBytePrefix(BinReadStream binRead, ref byte value, ref bool result)
        {
            BinaryReader br;
            ReadStream.Section sec;
            long pos;
            if (!TryPrepareBinFastRead(binRead, (byte)BinStream.ValueType.Byte, 1, out br, out sec, out pos))
                return true;
            try
            {
                value = br.ReadByte();
            }
            catch (IOException)
            {
                value = 0;
                result = false;
                return false;
            }
            if (_secTypeRef(sec) != BinStream.ValueType.Object)
                _secReadPosRef(sec) = pos + 2L;
            result = true;
            _srzBinHits++;
            return false;
        }

        internal static bool HandleBinReadIntPrefix(BinReadStream binRead, ref int value, ref bool result)
        {
            BinaryReader br;
            ReadStream.Section sec;
            long pos;
            if (!TryPrepareBinFastRead(binRead, (byte)BinStream.ValueType.Int, 4, out br, out sec, out pos))
                return true;
            try
            {
                value = br.ReadInt32();
            }
            catch (IOException)
            {
                value = 0;
                result = false;
                return false;
            }
            if (_secTypeRef(sec) != BinStream.ValueType.Object)
                _secReadPosRef(sec) = pos + 5L;
            result = true;
            _srzBinHits++;
            return false;
        }

        internal static bool HandleBinReadFloatPrefix(BinReadStream binRead, ref float value, ref bool result)
        {
            BinaryReader br;
            ReadStream.Section sec;
            long pos;
            if (!TryPrepareBinFastRead(binRead, (byte)BinStream.ValueType.Float, 4, out br, out sec, out pos))
                return true;
            try
            {
                value = br.ReadSingle();
            }
            catch (IOException)
            {
                value = 0f;
                result = false;
                return false;
            }
            if (_secTypeRef(sec) != BinStream.ValueType.Object)
                _secReadPosRef(sec) = pos + 5L;
            result = true;
            _srzBinHits++;
            return false;
        }

        internal static bool HandleBinReadLongPrefix(BinReadStream binRead, ref long value, ref bool result)
        {
            BinaryReader br;
            ReadStream.Section sec;
            long pos;
            if (!TryPrepareBinFastRead(binRead, (byte)BinStream.ValueType.Long, 8, out br, out sec, out pos))
                return true;
            try
            {
                value = br.ReadInt64();
            }
            catch (IOException)
            {
                value = 0L;
                result = false;
                return false;
            }
            if (_secTypeRef(sec) != BinStream.ValueType.Object)
                _secReadPosRef(sec) = pos + 9L;
            result = true;
            _srzBinHits++;
            return false;
        }

        internal static bool HandleBinReadDoublePrefix(BinReadStream binRead, ref double value, ref bool result)
        {
            BinaryReader br;
            ReadStream.Section sec;
            long pos;
            if (!TryPrepareBinFastRead(binRead, (byte)BinStream.ValueType.Double, 8, out br, out sec, out pos))
                return true;
            try
            {
                value = br.ReadDouble();
            }
            catch (IOException)
            {
                value = 0.0;
                result = false;
                return false;
            }
            if (_secTypeRef(sec) != BinStream.ValueType.Object)
                _secReadPosRef(sec) = pos + 9L;
            result = true;
            _srzBinHits++;
            return false;
        }

        internal static bool HandleBinReadEmptyPrefix(BinReadStream binRead, ref bool result)
        {
            BinaryReader br;
            ReadStream.Section sec;
            long pos;
            // Fast-path ONLY exact Empty tags; any foreign tag, malformed header, or IOException falls back to vanilla.
            if (!TryPrepareBinFastRead(binRead, (byte)BinStream.ValueType.Empty, 0, out br, out sec, out pos))
                return true;
            if (_secTypeRef(sec) != BinStream.ValueType.Object)
                _secReadPosRef(sec) = pos + 1L;
            result = true;
            _srzBinHits++;
            return false;
        }

        // --- 10c) SerializationType.ReadCollection compiled Add delegate (public non-struct only)
        private sealed class CompiledAddMethod
        {
            public Action<object, object> Add;
            public Type ElemType;
            public bool ElemIsNonNullableStruct;
        }

        internal static readonly MethodInfo SrzReadCollectionMethod = AccessTools.Method(
            typeof(SerializationType),
            "ReadCollection",
            new[] { typeof(SerializationType), typeof(object).MakeByRefType(), typeof(SerializationReader) });

        private static readonly ConcurrentDictionary<MethodInfo, CompiledAddMethod> _collAddCache =
            new ConcurrentDictionary<MethodInfo, CompiledAddMethod>();

        internal static bool ReadCollectionReady =>
            SrzReadCollectionMethod != null && _readTypeAndCreateFn != null;

        private static CompiledAddMethod GetCompiledAddMethod(MethodInfo addMethod)
        {
            CompiledAddMethod cached;
            if (_collAddCache.TryGetValue(addMethod, out cached))
                return cached;

            CompiledAddMethod entry = new CompiledAddMethod();
            try
            {
                ParameterInfo[] ps = addMethod.GetParameters();
                if (!addMethod.IsStatic
                    && addMethod.IsPublic
                    && addMethod.DeclaringType != null
                    && !addMethod.DeclaringType.IsValueType
                    && IsPublicAccessibleType(addMethod.DeclaringType)
                    && ps.Length == 1
                    && IsPublicAccessibleType(ps[0].ParameterType))
                {
                    Type elemType = ps[0].ParameterType;
                    ParameterExpression pColl = Expression.Parameter(typeof(object), "c");
                    ParameterExpression pElem = Expression.Parameter(typeof(object), "e");
                    Expression call = Expression.Call(
                        Expression.Convert(pColl, addMethod.DeclaringType),
                        addMethod,
                        Expression.Convert(pElem, elemType));
                    entry.Add = Expression.Lambda<Action<object, object>>(
                        Expression.Block(typeof(void), call),
                        pColl,
                        pElem).Compile();
                    entry.ElemType = elemType;
                    entry.ElemIsNonNullableStruct =
                        elemType.IsValueType && Nullable.GetUnderlyingType(elemType) == null;
                }
            }
            catch (Exception)
            {
                entry.Add = null;
            }

            _collAddCache[addMethod] = entry;
            return entry;
        }

        internal static bool HandleReadCollectionPrefix(
            SerializationType srzType,
            ref object o,
            SerializationReader reader,
            ref bool result)
        {
            if (!PerfFixes.IsOn(PerfFixes.BitLoadBoost2) || !ReadCollectionReady
                || srzType == null || reader == null || reader.ReadStream == null)
                return true;

            ReadStream rs = reader.ReadStream;
            if (rs.ReadEmpty())
            {
                o = null;
                result = true;
                return false;
            }
            if (!rs.OpenSection(withIDs: true))
            {
                result = false;
                return false;
            }

            SerializationType objSrzType;
            bool flag = _readTypeAndCreateFn(ref o, out objSrzType, reader, srzType.Type);
            if (flag && o != null)
            {
                SerializationType elementType = objSrzType.ElementType;
                MethodInfo addMethod = objSrzType.CollectionAddMethod;
                CompiledAddMethod compiled = addMethod != null ? GetCompiledAddMethod(addMethod) : null;
                Action<object, object> addFn = compiled != null ? compiled.Add : null;
                object[] fallbackArgs = null;

                rs.ReadKey(SerializationID.CollectionValuesKey);
                flag = rs.OpenSection(withIDs: false);
                if (flag)
                {
                    while (true)
                    {
                        object o2 = null;
                        if (!elementType.Read(ref o2, reader))
                            break;

                        if (addFn != null)
                        {
                            if (o2 == null)
                            {
                                if (compiled.ElemIsNonNullableStruct)
                                {
                                    if (fallbackArgs == null) fallbackArgs = new object[1];
                                    fallbackArgs[0] = null;
                                    addMethod.Invoke(o, fallbackArgs);
                                }
                                else
                                {
                                    addFn(o, null);
                                    _srzCollHits++;
                                }
                            }
                            else if (compiled.ElemType.IsInstanceOfType(o2))
                            {
                                addFn(o, o2);
                                _srzCollHits++;
                            }
                            else
                            {
                                // Preserve exact vanilla reflection binder behavior (e.g. raw int enum fallback).
                                if (fallbackArgs == null) fallbackArgs = new object[1];
                                fallbackArgs[0] = o2;
                                addMethod.Invoke(o, fallbackArgs);
                            }
                        }
                        else
                        {
                            if (fallbackArgs == null) fallbackArgs = new object[1];
                            fallbackArgs[0] = o2;
                            addMethod.Invoke(o, fallbackArgs);
                        }
                    }
                    flag &= rs.CloseSection();
                }
            }

            result = flag & rs.CloseSection();
            return false;
        }

        // --- 10d) SerializationMember.GetValue / SetValue safe compiled delegates
        //     Strictly verified public non-struct members only (private / struct / IsInitOnly fall back to vanilla).
        private sealed class CompiledMemberAccess
        {
            public Func<object, object> Getter;
            public bool IsStaticGet;
            public Type GetOwnerType;

            public Action<object, object> Setter;
            public bool IsStaticSet;
            public Type SetOwnerType;
            public Type SetValueType;
            public bool SetValueIsNonNullableStruct;
        }

        internal static readonly MethodInfo SrzMemberGetValueMethod = AccessTools.Method(
            typeof(SerializationMember),
            nameof(SerializationMember.GetValue),
            new[] { typeof(object) });

        internal static readonly MethodInfo SrzMemberSetValueMethod = AccessTools.Method(
            typeof(SerializationMember),
            nameof(SerializationMember.SetValue),
            new[] { typeof(object), typeof(object) });

        private static ConditionalWeakTable<SerializationMember, CompiledMemberAccess> _memberAccessCache =
            new ConditionalWeakTable<SerializationMember, CompiledMemberAccess>();

        private static readonly ConditionalWeakTable<SerializationMember, CompiledMemberAccess>.CreateValueCallback
            _compileMemberAccessCb = CompileMemberAccess;

        private static CompiledMemberAccess CompileMemberAccess(SerializationMember member)
        {
            var acc = new CompiledMemberAccess();
            if (member == null)
                return acc;

            // Getter (verified public non-struct members only)
            try
            {
                FieldInfo fi = member.FieldInfo;
                PropertyInfo pi = member.PropertyInfo;
                MethodInfo gm = member.GetValueMethod;
                ParameterExpression pObj = Expression.Parameter(typeof(object), "o");

                if (fi != null)
                {
                    if (fi.IsPublic
                        && fi.DeclaringType != null
                        && (fi.IsStatic || !fi.DeclaringType.IsValueType)
                        && IsPublicAccessibleType(fi.DeclaringType)
                        && IsPublicAccessibleType(fi.FieldType))
                    {
                        acc.IsStaticGet = fi.IsStatic;
                        acc.GetOwnerType = fi.DeclaringType;
                        Expression target = fi.IsStatic ? null : Expression.Convert(pObj, fi.DeclaringType);
                        acc.Getter = Expression.Lambda<Func<object, object>>(
                            Expression.Convert(Expression.Field(target, fi), typeof(object)),
                            pObj).Compile();
                    }
                }
                else if (pi != null)
                {
                    MethodInfo propGet = pi.GetGetMethod(nonPublic: false);
                    if (propGet != null
                        && propGet.IsPublic
                        && propGet.DeclaringType != null
                        && (propGet.IsStatic || !propGet.DeclaringType.IsValueType)
                        && propGet.GetParameters().Length == 0
                        && IsPublicAccessibleType(propGet.DeclaringType)
                        && IsPublicAccessibleType(propGet.ReturnType))
                    {
                        acc.IsStaticGet = propGet.IsStatic;
                        acc.GetOwnerType = propGet.DeclaringType;
                        Expression target = propGet.IsStatic ? null : Expression.Convert(pObj, propGet.DeclaringType);
                        acc.Getter = Expression.Lambda<Func<object, object>>(
                            Expression.Convert(Expression.Call(target, propGet), typeof(object)),
                            pObj).Compile();
                    }
                }
                else if (gm != null && gm.IsPublic && IsPublicAccessibleType(gm.DeclaringType) && IsPublicAccessibleType(gm.ReturnType))
                {
                    ParameterInfo[] ps = gm.GetParameters();
                    if (gm.IsStatic
                        && ps.Length == 1
                        && !ps[0].ParameterType.IsValueType
                        && IsPublicAccessibleType(ps[0].ParameterType))
                    {
                        acc.IsStaticGet = false;
                        acc.GetOwnerType = ps[0].ParameterType;
                        acc.Getter = Expression.Lambda<Func<object, object>>(
                            Expression.Convert(Expression.Call(gm, Expression.Convert(pObj, ps[0].ParameterType)), typeof(object)),
                            pObj).Compile();
                    }
                    else if (!gm.IsStatic
                        && ps.Length == 0
                        && gm.DeclaringType != null
                        && !gm.DeclaringType.IsValueType)
                    {
                        acc.IsStaticGet = false;
                        acc.GetOwnerType = gm.DeclaringType;
                        acc.Getter = Expression.Lambda<Func<object, object>>(
                            Expression.Convert(Expression.Call(Expression.Convert(pObj, gm.DeclaringType), gm), typeof(object)),
                            pObj).Compile();
                    }
                }
            }
            catch (Exception)
            {
                acc.Getter = null;
            }

            // Setter (verified public non-struct, non-initonly members only)
            try
            {
                FieldInfo fi = member.FieldInfo;
                PropertyInfo pi = member.PropertyInfo;
                MethodInfo sm = member.SetValueMethod;
                ParameterExpression pObj = Expression.Parameter(typeof(object), "o");
                ParameterExpression pVal = Expression.Parameter(typeof(object), "v");

                if (fi != null)
                {
                    if (fi.IsPublic
                        && !fi.IsInitOnly
                        && !fi.IsLiteral
                        && fi.DeclaringType != null
                        && (fi.IsStatic || !fi.DeclaringType.IsValueType)
                        && IsPublicAccessibleType(fi.DeclaringType)
                        && IsPublicAccessibleType(fi.FieldType))
                    {
                        Type vt = fi.FieldType;
                        Expression target = fi.IsStatic ? null : Expression.Convert(pObj, fi.DeclaringType);
                        Expression assign = Expression.Assign(Expression.Field(target, fi), Expression.Convert(pVal, vt));
                        acc.Setter = Expression.Lambda<Action<object, object>>(
                            Expression.Block(typeof(void), assign), pObj, pVal).Compile();
                        acc.IsStaticSet = fi.IsStatic;
                        acc.SetOwnerType = fi.DeclaringType;
                        acc.SetValueType = vt;
                    }
                }
                else if (pi != null)
                {
                    MethodInfo propSet = pi.GetSetMethod(nonPublic: false);
                    if (propSet != null
                        && propSet.IsPublic
                        && propSet.DeclaringType != null
                        && (propSet.IsStatic || !propSet.DeclaringType.IsValueType)
                        && IsPublicAccessibleType(propSet.DeclaringType))
                    {
                        ParameterInfo[] ps = propSet.GetParameters();
                        if (ps.Length == 1 && IsPublicAccessibleType(ps[0].ParameterType))
                        {
                            Type vt = ps[0].ParameterType;
                            Expression target = propSet.IsStatic ? null : Expression.Convert(pObj, propSet.DeclaringType);
                            Expression call = Expression.Call(target, propSet, Expression.Convert(pVal, vt));
                            acc.Setter = Expression.Lambda<Action<object, object>>(
                                Expression.Block(typeof(void), call), pObj, pVal).Compile();
                            acc.IsStaticSet = propSet.IsStatic;
                            acc.SetOwnerType = propSet.DeclaringType;
                            acc.SetValueType = vt;
                        }
                    }
                }
                else if (sm != null && sm.IsPublic && IsPublicAccessibleType(sm.DeclaringType))
                {
                    ParameterInfo[] ps = sm.GetParameters();
                    if (sm.IsStatic
                        && ps.Length == 2
                        && !ps[0].ParameterType.IsValueType
                        && IsPublicAccessibleType(ps[0].ParameterType)
                        && IsPublicAccessibleType(ps[1].ParameterType))
                    {
                        Type vt = ps[1].ParameterType;
                        Expression call = Expression.Call(
                            sm,
                            Expression.Convert(pObj, ps[0].ParameterType),
                            Expression.Convert(pVal, vt));
                        acc.Setter = Expression.Lambda<Action<object, object>>(
                            Expression.Block(typeof(void), call), pObj, pVal).Compile();
                        acc.IsStaticSet = false;
                        acc.SetOwnerType = ps[0].ParameterType;
                        acc.SetValueType = vt;
                    }
                    else if (!sm.IsStatic
                        && ps.Length == 1
                        && sm.DeclaringType != null
                        && !sm.DeclaringType.IsValueType
                        && IsPublicAccessibleType(ps[0].ParameterType))
                    {
                        Type vt = ps[0].ParameterType;
                        Expression call = Expression.Call(
                            Expression.Convert(pObj, sm.DeclaringType),
                            sm,
                            Expression.Convert(pVal, vt));
                        acc.Setter = Expression.Lambda<Action<object, object>>(
                            Expression.Block(typeof(void), call), pObj, pVal).Compile();
                        acc.IsStaticSet = false;
                        acc.SetOwnerType = sm.DeclaringType;
                        acc.SetValueType = vt;
                    }
                }

                if (acc.Setter != null && acc.SetValueType != null)
                {
                    acc.SetValueIsNonNullableStruct =
                        acc.SetValueType.IsValueType && Nullable.GetUnderlyingType(acc.SetValueType) == null;
                }
            }
            catch (Exception)
            {
                acc.Setter = null;
            }

            return acc;
        }

        internal static bool HandleMemberGetValuePrefix(SerializationMember member, object o, ref object result)
        {
            if (!PerfFixes.IsOn(PerfFixes.BitLoadBoost2) || member == null)
                return true;

            CompiledMemberAccess acc = _memberAccessCache.GetValue(member, _compileMemberAccessCb);
            if (acc.Getter == null)
                return true;
            if (!acc.IsStaticGet && (o == null || (acc.GetOwnerType != null && !acc.GetOwnerType.IsInstanceOfType(o))))
                return true;

            result = acc.Getter(o);
            _srzMemHits++;
            return false;
        }

        internal static bool HandleMemberSetValuePrefix(SerializationMember member, object o, object val)
        {
            if (!PerfFixes.IsOn(PerfFixes.BitLoadBoost2) || member == null || member.SerializationType == null)
                return true;

            CompiledMemberAccess acc = _memberAccessCache.GetValue(member, _compileMemberAccessCb);
            if (acc.Setter == null)
                return true;
            if (!acc.IsStaticSet && (o == null || (acc.SetOwnerType != null && !acc.SetOwnerType.IsInstanceOfType(o))))
                return true;

            if (val == null)
            {
                if (acc.SetValueIsNonNullableStruct)
                    return true;
            }
            else if (!acc.SetValueType.IsInstanceOfType(val))
            {
                // Preserve exact vanilla reflection binder behavior (e.g. raw int enum fallback).
                return true;
            }

            // Preserve exact vanilla diagnostic check on original val before mutating.
            Type stType = member.SerializationType.Type;
            if (val != null
                && !stType.IsInstanceOfType(val)
                && !stType.IsClass
                && !stType.IsInterface
                && (!(val is int) || !stType.IsEnum))
            {
                Debug.LogError($"SerializationMember.SetValue() error: {o}.{member.MemberInfo.Name} = {val}");
            }

            acc.Setter(o, val);
            _srzMemHits++;
            return false;
        }

        // =====================================================================
        // 11) Batch 2: Low-risk surgical loading/cleanup wins
        //     a) CommonDecorationsActivator.OnLevelStateChanged EXIT skip
        //     b) MistRendererSystem.HeightMapData cache & Texture2D leak fix
        // =====================================================================

        internal static readonly MethodInfo CommonDecOnLevelStateChangedMethod = AccessTools.Method(
            typeof(CommonDecorationsActivator),
            nameof(CommonDecorationsActivator.OnLevelStateChanged),
            new[] { typeof(Level), typeof(Level.State), typeof(Level.State) });

        internal static bool HandleCommonDecStateChangedPrefix(Level.State prevState, Level.State newState)
        {
            if (!PerfFixes.IsOn(PerfFixes.BitLoadBoost2))
                return true;
            if (newState == Level.State.Loaded && prevState != Level.State.Loading)
            {
                _decExitSkips++;
                return false;
            }
            return true;
        }

        internal static readonly MethodInfo MistHeightMapDataGetterMethod = AccessTools.PropertyGetter(
            typeof(MistRendererSystem),
            nameof(MistRendererSystem.HeightMapData));

        private static readonly AccessTools.FieldRef<MistRendererSystem, Color[]> _mistHeightMapDataRef =
            CreateFieldRef<MistRendererSystem, Color[]>("_heightMapData");

        private static Texture2D _cachedHeightMapTex;
        private static Color[] _cachedHeightMapPixels;

        internal static bool MistHeightMapReady =>
            MistHeightMapDataGetterMethod != null && _mistHeightMapDataRef != null;

        internal static bool HandleMistHeightMapDataPrefix(MistRendererSystem mist, ref Color[] result)
        {
            if (!PerfFixes.IsOn(PerfFixes.BitLoadBoost2) || !MistHeightMapReady || mist == null)
                return true;

            Color[] existing = _mistHeightMapDataRef(mist);
            if (existing != null)
            {
                result = existing;
                return false;
            }

            if (mist.Def == null || mist.Def.HeightMap == null)
                return true;

            Texture2D heightMap = mist.Def.HeightMap;
            if (_cachedHeightMapPixels != null && _cachedHeightMapTex != null && ReferenceEquals(_cachedHeightMapTex, heightMap))
            {
                _mistHeightMapDataRef(mist) = _cachedHeightMapPixels;
                result = _cachedHeightMapPixels;
                _hmapHits++;
                return false;
            }

            RenderTexture temporary = RenderTexture.GetTemporary(heightMap.width, heightMap.height, 0);
            RenderTexture active = RenderTexture.active;
            Texture2D texture2D = null;
            try
            {
                Graphics.Blit(heightMap, temporary);
                texture2D = new Texture2D(heightMap.width, heightMap.height, TextureFormat.ARGB32, mipChain: false)
                {
                    filterMode = FilterMode.Point
                };
                RenderTexture.active = temporary;
                texture2D.ReadPixels(new Rect(0f, 0f, heightMap.width, heightMap.height), 0, 0, recalculateMipMaps: false);
                texture2D.Apply();
                Color[] pixels = texture2D.GetPixels();

                _cachedHeightMapTex = heightMap;
                _cachedHeightMapPixels = pixels;
                _mistHeightMapDataRef(mist) = pixels;
                result = pixels;
                _hmapMisses++;
                return false;
            }
            finally
            {
                RenderTexture.active = active;
                RenderTexture.ReleaseTemporary(temporary);
                if (texture2D != null)
                    UnityEngine.Object.Destroy(texture2D);
            }
        }

        // =====================================================================
        // Reset & Stats
        // =====================================================================
        internal static void OnSceneChange()
        {
            if (!PerfFixes.IsOn(PerfFixes.BitLoadBoost))
            {
                ReleaseRetainedGeoLoader();
                _suppressGeoRetain = false;
                _verifiedStockValidator = null;
            }
            if (!PerfFixes.IsOn(PerfFixes.BitLoadBoost2))
            {
                ClearLoadBoost2Persistent();
            }

            // Keep _retainedGeoLoader/_suppressGeoRetain (BitLoadBoost) and _cachedHeightMapPixels (BitLoadBoost2)
            // alive across direct Geo -> Tac -> Geo transitions while their respective bits remain enabled.
            ResetTransient();
        }

        internal static void Reset()
        {
            ReleaseRetainedGeoLoader();
            _suppressGeoRetain = false;
            _verifiedStockValidator = null;
            ClearLoadBoost2Persistent();
            ResetTransient();
        }

        private static void ClearLoadBoost2Persistent()
        {
            _cachedHeightMapTex = null;
            _cachedHeightMapPixels = null;
            _isSerializableCache.Clear();
            _isLeafNoRefCache.Clear();
            _assetTypeCache.Clear();
            _enumNameCache.Clear();
            _collAddCache.Clear();
            _memberAccessCache = new ConditionalWeakTable<SerializationMember, CompiledMemberAccess>();
        }

        private static void ResetTransient()
        {
            RestoreBackgroundPriority();
            ClearGzipCache();
            _defCaches = new ConditionalWeakTable<DefRepository, DefRepoCache>();
            _cachedNavLinksParent = null;
            _cachedNavLinksParentPath = null;
        }

        internal static void AppendStats(StringBuilder sb)
        {
            sb.Append(" navExit=").Append(_navExitSkips)
              .Append(" navLink=").Append(_navLinkFastCreates)
              .Append(" geoRet=").Append(_geoRetains).Append('/').Append(_geoRetainReuses).Append('(').Append(_geoRetainedRoots).Append(')')
              .Append(" bgPri=").Append(_bgPriorityBoosts)
              .Append(" gzLru=").Append(_gzipHits).Append('/').Append(_gzipMisses)
              .Append(" bArr=").Append(_byteArrWrites).Append('w').Append('/').Append(_byteArrReads).Append('r').Append('(').Append(_byteArrBytes >> 10).Append("KB)")
              .Append(" defIdx=").Append(_defAllHits).Append('/').Append(_defRuntimeHits)
              .Append(" assetWalk=").Append(_assetWalkRoots).Append('/').Append(_assetWalkPruned)
              .Append(" geoNav=").Append(_geoNavSites).Append('/').Append(_geoNavEdges)
              .Append(" vox=").Append(_voxCastsRun)
              .Append(" srz=").Append(_srzEnumHits).Append('/').Append(_srzBinHits).Append('/').Append(_srzCollHits).Append('/').Append(_srzMemHits)
              .Append(" decExit=").Append(_decExitSkips)
              .Append(" hmap=").Append(_hmapHits).Append('/').Append(_hmapMisses);
        }

        // =====================================================================
        // Reflection helpers
        // =====================================================================
        private static AccessTools.FieldRef<T, F> CreateFieldRef<T, F>(string fieldName)
        {
            try { return AccessTools.FieldRefAccess<T, F>(fieldName); }
            catch (Exception) { return null; }
        }

        private static TDelegate CreateMethodDelegate<TDelegate>(MethodInfo mi) where TDelegate : Delegate
        {
            if (mi == null) return null;
            try { return AccessTools.MethodDelegate<TDelegate>(mi); }
            catch (Exception) { return null; }
        }

        private static MethodInfo GetIteratorMoveNext(MethodInfo iteratorMethod)
        {
            if (iteratorMethod == null) return null;
            IteratorStateMachineAttribute attr = iteratorMethod.GetCustomAttribute<IteratorStateMachineAttribute>();
            if (attr == null || attr.StateMachineType == null) return null;
            return AccessTools.Method(attr.StateMachineType, "MoveNext");
        }
    }

    // =========================================================================
    // Harmony Patches — 1) TacticalNavLinkCreator
    // =========================================================================

    [HarmonyPatch]
    internal static class TacticalNavLinkCreator_OnLevelStateChanged_Patch
    {
        static bool Prepare() => PerfLoadBoost.NavLinkOnLevelStateChangedMethod != null;
        static MethodBase TargetMethod() => PerfLoadBoost.NavLinkOnLevelStateChangedMethod;

        static bool Prefix(Level.State prevState, Level.State state)
        {
            return PerfLoadBoost.HandleNavLinkStateChanged(prevState, state);
        }
    }

    [HarmonyPatch]
    internal static class TacticalNavLinkCreator_CreateNavLinks_Patch
    {
        static bool Prepare() =>
            PerfLoadBoost.NavLinkCreateNavLinksMethod != null
            && PerfLoadBoost.UnityUtilFindOrCreateMethod != null
            && PerfLoadBoost.FastFindOrCreateNavLinkMethod != null;

        static MethodBase TargetMethod() => PerfLoadBoost.NavLinkCreateNavLinksMethod;

        static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
        {
            List<CodeInstruction> list = new List<CodeInstruction>(instructions);
            int replaced = 0;
            for (int i = 0; i < list.Count; i++)
            {
                if (list[i].Calls(PerfLoadBoost.UnityUtilFindOrCreateMethod))
                {
                    list[i].opcode = OpCodes.Call;
                    list[i].operand = PerfLoadBoost.FastFindOrCreateNavLinkMethod;
                    replaced++;
                }
            }
            return replaced == 1 ? list : instructions;
        }
    }

    // =========================================================================
    // Harmony Patches — 2) GeoLevelController Illustrations Retention
    // =========================================================================

    [HarmonyPatch]
    internal static class GeoLevelController_OnDestroy_Patch
    {
        static bool Prepare() => PerfLoadBoost.GeoRetainReady && PerfLoadBoost.GeoOnDestroyMethod != null;
        static MethodBase TargetMethod() => PerfLoadBoost.GeoOnDestroyMethod;

        static void Prefix(GeoLevelController __instance)
        {
            PerfLoadBoost.HandleGeoOnDestroy(__instance);
        }
    }

    [HarmonyPatch]
    internal static class GeoLevelController_OnLevelLoaded_Patch
    {
        static bool Prepare() => PerfLoadBoost.GeoRetainReady && PerfLoadBoost.GeoOnLevelLoadedMethod != null;
        static MethodBase TargetMethod() => PerfLoadBoost.GeoOnLevelLoadedMethod;

        static void Postfix()
        {
            PerfLoadBoost.HandleGeoOnLevelLoaded();
        }
    }

    [HarmonyPatch]
    internal static class PhoenixSaveManager_OnReturnToMainMenu_Patch
    {
        static bool Prepare() => PerfLoadBoost.SaveMgrOnReturnToMainMenuMethod != null;
        static MethodBase TargetMethod() => PerfLoadBoost.SaveMgrOnReturnToMainMenuMethod;

        static void Postfix()
        {
            PerfLoadBoost.SuppressAndReleaseGeoRetain();
        }
    }

    [HarmonyPatch]
    internal static class PhoenixSaveManager_OnGoingToMainMenu_Patch
    {
        static bool Prepare() => PerfLoadBoost.SaveMgrOnGoingToMainMenuMethod != null;
        static MethodBase TargetMethod() => PerfLoadBoost.SaveMgrOnGoingToMainMenuMethod;

        static void Prefix()
        {
            PerfLoadBoost.SuppressAndReleaseGeoRetain();
        }
    }

    // =========================================================================
    // Harmony Patches — 3) backgroundLoadingPriority
    // =========================================================================

    [HarmonyPatch]
    internal static class Level_SetState_LoadBoost_Patch
    {
        static bool Prepare() => PerfLoadBoost.LevelSetStateMethod != null;
        static MethodBase TargetMethod() => PerfLoadBoost.LevelSetStateMethod;

        static void Prefix(Level __instance, Level.State state)
        {
            PerfLoadBoost.HandleLevelSetStatePrefix(__instance, state);
        }

        static Exception Finalizer(Exception __exception)
        {
            PerfLoadBoost.HandleLevelSetStateFinalizer(__exception);
            return __exception;
        }
    }

    [HarmonyPatch]
    internal static class Level_LoadCrt_LoadBoost_Patch
    {
        static bool Prepare() => PerfLoadBoost.LevelLoadCrtMethod != null;
        static MethodBase TargetMethod() => PerfLoadBoost.LevelLoadCrtMethod;

        static void Postfix(Level __instance, ref IEnumerator<NextUpdate> __result)
        {
            PerfLoadBoost.HandleLevelLoadCrtPostfix(__instance, ref __result);
        }
    }

    // =========================================================================
    // Harmony Patches — 4) 2-entry GZip Decompression LRU Cache
    // =========================================================================

    [HarmonyPatch]
    internal static class Serializer_Read_GzipLru_Patch
    {
        static bool Prepare() => PerfLoadBoost.SerializerReadMethod != null;
        static MethodBase TargetMethod() => PerfLoadBoost.SerializerReadMethod;

        static void Prefix(ref string formatExtension, ref Stream stream, ref bool disposeStream)
        {
            PerfLoadBoost.HandleSerializerReadPrefix(ref formatExtension, ref stream, ref disposeStream);
        }
    }

    [HarmonyPatch]
    internal static class Serializer_Write_GzipLruEvict_Patch
    {
        static bool Prepare() => PerfLoadBoost.SerializerWriteSectionsMethod != null;
        static MethodBase TargetMethod() => PerfLoadBoost.SerializerWriteSectionsMethod;

        static void Prefix(Stream stream)
        {
            FileStream fs = stream as FileStream;
            if (fs != null)
                PerfLoadBoost.EvictGzipByName(fs.Name);
            else if (stream != null)
                PerfLoadBoost.EvictAllGzipFiles();
        }
    }

    [HarmonyPatch]
    internal static class PlatformData_WithRecord_GzipLruEvict_Patch
    {
        static bool Prepare() => PerfLoadBoost.PlatformDataWithRecordMethod != null;
        static MethodBase TargetMethod() => PerfLoadBoost.PlatformDataWithRecordMethod;

        static void Prefix(string recordName, PlatformData.OpenMode mode)
        {
            if ((mode & PlatformData.OpenMode.Write) != 0)
                PerfLoadBoost.EvictGzipByName(recordName);
        }
    }

    [HarmonyPatch]
    internal static class PlatformData_DeleteRecord_GzipLruEvict_Patch
    {
        static bool Prepare() => PerfLoadBoost.PlatformDataDeleteRecordMethod != null;
        static MethodBase TargetMethod() => PerfLoadBoost.PlatformDataDeleteRecordMethod;

        static void Prefix(string name)
        {
            PerfLoadBoost.EvictGzipByName(name);
        }
    }

    [HarmonyPatch]
    internal static class PlatformData_MoveRecord_GzipLruEvict_Patch
    {
        static bool Prepare() => PerfLoadBoost.PlatformDataMoveRecordMethod != null;
        static MethodBase TargetMethod() => PerfLoadBoost.PlatformDataMoveRecordMethod;

        static void Prefix(string srcName, string dstName)
        {
            PerfLoadBoost.EvictGzipByName(srcName);
            PerfLoadBoost.EvictGzipByName(dstName);
        }
    }

    [HarmonyPatch]
    internal static class PhoenixSaveManager_DeleteCurrentGeoscapeRecord_Patch
    {
        static bool Prepare() => PerfLoadBoost.SaveMgrDeleteCurrentGeoMethod != null;
        static MethodBase TargetMethod() => PerfLoadBoost.SaveMgrDeleteCurrentGeoMethod;

        static void Postfix()
        {
            PerfLoadBoost.EvictAllGzipMemory();
        }
    }

    // =========================================================================
    // Harmony Patches — 5) Bulk byte[] Binary Serialization Fast-Path
    // =========================================================================

    [HarmonyPatch]
    internal static class SerializationType_WriteCollection_ByteArray_Patch
    {
        static bool Prepare() => PerfLoadBoost.ByteArrayWriteReady;
        static MethodBase TargetMethod() => PerfLoadBoost.WriteCollectionMethod;

        static bool Prefix(SerializationType __0, object __1, SerializationWriter __2, bool __3)
        {
            return PerfLoadBoost.HandleWriteCollectionPrefix(__0, __1, __2, __3);
        }
    }

    [HarmonyPatch]
    internal static class SerializationType_ReadArray_ByteArray_Patch
    {
        static bool Prepare() => PerfLoadBoost.ByteArrayReadReady;
        static MethodBase TargetMethod() => PerfLoadBoost.ReadArrayMethod;

        static bool Prefix(SerializationType __0, ref object __1, SerializationReader __2, ref bool __result)
        {
            return PerfLoadBoost.HandleReadArrayPrefix(__0, ref __1, __2, ref __result);
        }
    }

    // =========================================================================
    // Harmony Patches — 6) DefRepository Cache & HashSet IsRuntimeDef
    // =========================================================================

    [HarmonyPatch]
    internal static class DefRepository_AssureGuid2Def_Patch
    {
        static bool Prepare() => PerfLoadBoost.DefRepoReady && PerfLoadBoost.DefAssureGuid2DefMethod != null;
        static MethodBase TargetMethod() => PerfLoadBoost.DefAssureGuid2DefMethod;

        static bool Prefix(DefRepository __instance)
        {
            return PerfLoadBoost.HandleAssureGuid2DefPrefix(__instance);
        }
    }

    [HarmonyPatch]
    internal static class DefRepository_GetAllDefsByType_Patch
    {
        static bool Prepare() => PerfLoadBoost.DefRepoReady && PerfLoadBoost.DefGetAllDefsByTypeMethod != null;
        static MethodBase TargetMethod() => PerfLoadBoost.DefGetAllDefsByTypeMethod;

        static bool Prefix(DefRepository __instance, Type type, bool inherited, ref IEnumerable<BaseDef> __result)
        {
            return PerfLoadBoost.HandleGetAllDefsByTypePrefix(__instance, type, inherited, ref __result);
        }
    }

    [HarmonyPatch]
    internal static class DefRepository_IsRuntimeDef_Patch
    {
        static bool Prepare() => PerfLoadBoost.DefRepoReady && PerfLoadBoost.DefIsRuntimeDefMethod != null;
        static MethodBase TargetMethod() => PerfLoadBoost.DefIsRuntimeDefMethod;

        static bool Prefix(DefRepository __instance, BaseDef def, ref bool __result)
        {
            return PerfLoadBoost.HandleIsRuntimeDefPrefix(__instance, def, ref __result);
        }
    }

    [HarmonyPatch]
    internal static class DefRepository_CreateRuntimeDef_Patch
    {
        static bool Prepare() => PerfLoadBoost.DefCreateRuntimeDefMethod != null;
        static MethodBase TargetMethod() => PerfLoadBoost.DefCreateRuntimeDefMethod;

        static void Postfix(DefRepository __instance, BaseDef __result)
        {
            PerfLoadBoost.OnDefRuntimeAdded(__instance, __result);
        }
    }

    [HarmonyPatch]
    internal static class DefRepository_CreateDef_Patch
    {
        static bool Prepare() => PerfLoadBoost.DefCreateDefMethod != null;
        static MethodBase TargetMethod() => PerfLoadBoost.DefCreateDefMethod;

        static void Postfix(DefRepository __instance)
        {
            PerfLoadBoost.InvalidateDefBuckets(__instance);
        }
    }

    [HarmonyPatch]
    internal static class DefRepository_DestroyRuntimeDef_Patch
    {
        static bool Prepare() => PerfLoadBoost.DefDestroyRuntimeDefMethod != null;
        static MethodBase TargetMethod() => PerfLoadBoost.DefDestroyRuntimeDefMethod;

        static void Postfix(DefRepository __instance, BaseDef instance)
        {
            PerfLoadBoost.OnDefRuntimeRemoved(__instance, instance);
        }
    }

    [HarmonyPatch]
    internal static class DefRepository_DestroyDef_Patch
    {
        static bool Prepare() => PerfLoadBoost.DefDestroyDefMethod != null;
        static MethodBase TargetMethod() => PerfLoadBoost.DefDestroyDefMethod;

        static void Postfix(DefRepository __instance, BaseDef instance)
        {
            PerfLoadBoost.OnDefRuntimeRemoved(__instance, instance);
        }
    }

    [HarmonyPatch]
    internal static class DefRepository_ClearRuntimeDefs_Patch
    {
        static bool Prepare() => PerfLoadBoost.DefClearRuntimeDefsMethod != null;
        static MethodBase TargetMethod() => PerfLoadBoost.DefClearRuntimeDefsMethod;

        static void Postfix(DefRepository __instance)
        {
            PerfLoadBoost.OnDefRuntimeCleared(__instance, all: false);
        }
    }

    [HarmonyPatch]
    internal static class DefRepository_ClearAllRuntimeDefs_Patch
    {
        static bool Prepare() => PerfLoadBoost.DefClearAllRuntimeDefsMethod != null;
        static MethodBase TargetMethod() => PerfLoadBoost.DefClearAllRuntimeDefsMethod;

        static void Postfix(DefRepository __instance)
        {
            PerfLoadBoost.OnDefRuntimeCleared(__instance, all: true);
        }
    }

    // Hot non-generic loading-path callers of open-generic DefRepository.GetAllDefs<T>()
    // (routed via transpiler to PerfLoadBoost.GetAllDefsCached<T> to avoid Mono gshared generic detours).

    [HarmonyPatch]
    internal static class GeoLevelController_OnLevelStart_DefCache_Patch
    {
        static bool Prepare() =>
            PerfLoadBoost.DefRepoReady
            && PerfLoadBoost.GeoOnLevelStartMethod != null
            && PerfLoadBoost.DefGetAllDefsGenericMethod != null
            && PerfLoadBoost.GetAllDefsCachedGenericMethod != null;

        static MethodBase TargetMethod() => PerfLoadBoost.GeoOnLevelStartMethod;

        static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
        {
            return PerfLoadBoost.TranspileGetAllDefsCalls(instructions);
        }
    }

    [HarmonyPatch]
    internal static class GeoLevelController_WarmStuffHere_DefCache_Patch
    {
        static bool Prepare() =>
            PerfLoadBoost.DefRepoReady
            && PerfLoadBoost.GeoWarmStuffHereMethod != null
            && PerfLoadBoost.DefGetAllDefsGenericMethod != null
            && PerfLoadBoost.GetAllDefsCachedGenericMethod != null;

        static MethodBase TargetMethod() => PerfLoadBoost.GeoWarmStuffHereMethod;

        static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
        {
            return PerfLoadBoost.TranspileGetAllDefsCalls(instructions);
        }
    }

    [HarmonyPatch]
    internal static class GeoLevelController_PreloadAssets_DefCache_Patch
    {
        static bool Prepare() =>
            PerfLoadBoost.DefRepoReady
            && PerfLoadBoost.GeoPreloadMoveNextMethod != null
            && PerfLoadBoost.DefGetAllDefsGenericMethod != null
            && PerfLoadBoost.GetAllDefsCachedGenericMethod != null;

        static MethodBase TargetMethod() => PerfLoadBoost.GeoPreloadMoveNextMethod;

        static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
        {
            return PerfLoadBoost.TranspileGetAllDefsCalls(instructions);
        }
    }

    [HarmonyPatch]
    internal static class GeoscapeEventSystem_OnLevelStart_DefCache_Patch
    {
        static bool Prepare() =>
            PerfLoadBoost.DefRepoReady
            && PerfLoadBoost.GeoEventSystemOnLevelStartMethod != null
            && PerfLoadBoost.DefGetAllDefsGenericMethod != null
            && PerfLoadBoost.GetAllDefsCachedGenericMethod != null;

        static MethodBase TargetMethod() => PerfLoadBoost.GeoEventSystemOnLevelStartMethod;

        static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
        {
            return PerfLoadBoost.TranspileGetAllDefsCalls(instructions);
        }
    }

    // =========================================================================
    // Harmony Patches — Batch 2 (gated on PerfFixes.BitLoadBoost2)
    // =========================================================================

    [HarmonyPatch]
    internal static class AssetsManager_GetAssetReferencesFromObject_Patch
    {
        static bool Prepare() => PerfLoadBoost.AssetWalkReady;
        static MethodBase TargetMethod() => PerfLoadBoost.AssetRefs4ArgMethod;

        static bool Prefix(object __0, object __1, HashSet<object> __2, Type[] __3)
        {
            return PerfLoadBoost.HandleGetAssetReferencesPrefix(__0, __1, __2, __3);
        }
    }

    [HarmonyPatch]
    internal static class GeoLandNavigationData_Ctor_Patch
    {
        static bool Prepare() => PerfLoadBoost.GeoNavReady;
        static MethodBase TargetMethod() => PerfLoadBoost.GeoLandNavCtor;

        static bool Prefix(GeoLandNavigationData __instance, GeoSitesMapper sitesMapper, IList<GeoSite> sites)
        {
            return PerfLoadBoost.HandleGeoLandNavCtorPrefix(__instance, sitesMapper, sites);
        }
    }

    [HarmonyPatch]
    internal static class TacticalVoxelMatrix_GenerateVoxelMatrix_Patch
    {
        static bool Prepare() => PerfLoadBoost.VoxelGenReady;
        static MethodBase TargetMethod() => PerfLoadBoost.VoxelGenerateMethod;

        static bool Prefix(TacticalVoxelMatrix __instance, Bounds bounds)
        {
            return PerfLoadBoost.HandleGenerateVoxelMatrixPrefix(__instance, bounds);
        }
    }

    [HarmonyPatch]
    internal static class SerializationType_ReadEnum_Patch
    {
        static bool Prepare() => PerfLoadBoost.SrzReadEnumMethod != null;
        static MethodBase TargetMethod() => PerfLoadBoost.SrzReadEnumMethod;

        static bool Prefix(SerializationType __0, ref object __1, SerializationReader __2, ref bool __result)
        {
            return PerfLoadBoost.HandleReadEnumPrefix(__0, ref __1, __2, ref __result);
        }
    }

    [HarmonyPatch]
    internal static class BinReadStream_ReadBool_Patch
    {
        static bool Prepare() => PerfLoadBoost.BinReadFastReady && PerfLoadBoost.BinReadBoolMethod != null;
        static MethodBase TargetMethod() => PerfLoadBoost.BinReadBoolMethod;

        static bool Prefix(BinReadStream __instance, ref bool __0, ref bool __result)
        {
            return PerfLoadBoost.HandleBinReadBoolPrefix(__instance, ref __0, ref __result);
        }
    }

    [HarmonyPatch]
    internal static class BinReadStream_ReadByte_Patch
    {
        static bool Prepare() => PerfLoadBoost.BinReadFastReady && PerfLoadBoost.BinReadByteMethod != null;
        static MethodBase TargetMethod() => PerfLoadBoost.BinReadByteMethod;

        static bool Prefix(BinReadStream __instance, ref byte __0, ref bool __result)
        {
            return PerfLoadBoost.HandleBinReadBytePrefix(__instance, ref __0, ref __result);
        }
    }

    [HarmonyPatch]
    internal static class BinReadStream_ReadInt_Patch
    {
        static bool Prepare() => PerfLoadBoost.BinReadFastReady && PerfLoadBoost.BinReadIntMethod != null;
        static MethodBase TargetMethod() => PerfLoadBoost.BinReadIntMethod;

        static bool Prefix(BinReadStream __instance, ref int __0, ref bool __result)
        {
            return PerfLoadBoost.HandleBinReadIntPrefix(__instance, ref __0, ref __result);
        }
    }

    [HarmonyPatch]
    internal static class BinReadStream_ReadFloat_Patch
    {
        static bool Prepare() => PerfLoadBoost.BinReadFastReady && PerfLoadBoost.BinReadFloatMethod != null;
        static MethodBase TargetMethod() => PerfLoadBoost.BinReadFloatMethod;

        static bool Prefix(BinReadStream __instance, ref float __0, ref bool __result)
        {
            return PerfLoadBoost.HandleBinReadFloatPrefix(__instance, ref __0, ref __result);
        }
    }

    [HarmonyPatch]
    internal static class BinReadStream_ReadLong_Patch
    {
        static bool Prepare() => PerfLoadBoost.BinReadFastReady && PerfLoadBoost.BinReadLongMethod != null;
        static MethodBase TargetMethod() => PerfLoadBoost.BinReadLongMethod;

        static bool Prefix(BinReadStream __instance, ref long __0, ref bool __result)
        {
            return PerfLoadBoost.HandleBinReadLongPrefix(__instance, ref __0, ref __result);
        }
    }

    [HarmonyPatch]
    internal static class BinReadStream_ReadDouble_Patch
    {
        static bool Prepare() => PerfLoadBoost.BinReadFastReady && PerfLoadBoost.BinReadDoubleMethod != null;
        static MethodBase TargetMethod() => PerfLoadBoost.BinReadDoubleMethod;

        static bool Prefix(BinReadStream __instance, ref double __0, ref bool __result)
        {
            return PerfLoadBoost.HandleBinReadDoublePrefix(__instance, ref __0, ref __result);
        }
    }

    [HarmonyPatch]
    internal static class BinReadStream_ReadEmpty_Patch
    {
        static bool Prepare() => PerfLoadBoost.BinReadFastReady && PerfLoadBoost.BinReadEmptyMethod != null;
        static MethodBase TargetMethod() => PerfLoadBoost.BinReadEmptyMethod;

        static bool Prefix(BinReadStream __instance, ref bool __result)
        {
            return PerfLoadBoost.HandleBinReadEmptyPrefix(__instance, ref __result);
        }
    }

    [HarmonyPatch]
    internal static class SerializationType_ReadCollection_Patch
    {
        static bool Prepare() => PerfLoadBoost.ReadCollectionReady;
        static MethodBase TargetMethod() => PerfLoadBoost.SrzReadCollectionMethod;

        static bool Prefix(SerializationType __0, ref object __1, SerializationReader __2, ref bool __result)
        {
            return PerfLoadBoost.HandleReadCollectionPrefix(__0, ref __1, __2, ref __result);
        }
    }

    [HarmonyPatch]
    internal static class SerializationMember_GetValue_Patch
    {
        static bool Prepare() => PerfLoadBoost.SrzMemberGetValueMethod != null;
        static MethodBase TargetMethod() => PerfLoadBoost.SrzMemberGetValueMethod;

        static bool Prefix(SerializationMember __instance, object o, ref object __result)
        {
            return PerfLoadBoost.HandleMemberGetValuePrefix(__instance, o, ref __result);
        }
    }

    [HarmonyPatch]
    internal static class SerializationMember_SetValue_Patch
    {
        static bool Prepare() => PerfLoadBoost.SrzMemberSetValueMethod != null;
        static MethodBase TargetMethod() => PerfLoadBoost.SrzMemberSetValueMethod;

        static bool Prefix(SerializationMember __instance, object o, object val)
        {
            return PerfLoadBoost.HandleMemberSetValuePrefix(__instance, o, val);
        }
    }

    [HarmonyPatch]
    internal static class CommonDecorationsActivator_OnLevelStateChanged_Patch
    {
        static bool Prepare() => PerfLoadBoost.CommonDecOnLevelStateChangedMethod != null;
        static MethodBase TargetMethod() => PerfLoadBoost.CommonDecOnLevelStateChangedMethod;

        static bool Prefix(Level.State prevState, Level.State newState)
        {
            return PerfLoadBoost.HandleCommonDecStateChangedPrefix(prevState, newState);
        }
    }

    [HarmonyPatch]
    internal static class MistRendererSystem_HeightMapData_Patch
    {
        static bool Prepare() => PerfLoadBoost.MistHeightMapReady;
        static MethodBase TargetMethod() => PerfLoadBoost.MistHeightMapDataGetterMethod;

        static bool Prefix(MistRendererSystem __instance, ref Color[] __result)
        {
            return PerfLoadBoost.HandleMistHeightMapDataPrefix(__instance, ref __result);
        }
    }
}
