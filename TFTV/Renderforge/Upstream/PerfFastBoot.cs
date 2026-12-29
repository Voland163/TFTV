// Renderforge 1.7.1.0 (9c8802f 2026-12-28) (c) 2026 Morgott, https://github.com/UberMorgott/PhoenixPoint-Mod-Renderforge
// CC BY-NC 4.0, see Renderforge/LICENSE. Changed for TFTV: namespace. Imported by script; don't edit here.
using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Text;
using Base.Core;
using Base.Defs;
using Base.Levels;
using Base.Platforms;
using Base.Serialization;
using Base.UI.VideoPlayback;
using Base.Utils;
using HarmonyLib;
using PhoenixPoint.Common.Core;
using PhoenixPoint.Common.Game;
using PhoenixPoint.Home.View;
using PhoenixPoint.Home.View.ViewStates;
using PhoenixPoint.Modding;
using UnityEngine;

namespace TFTV.Renderforge
{
    /// <summary>Pure-Workshop FastBoot optimizations and subsequent GetSavegames metadata cache:
    /// A. Scoped IntroMovie skip (PhoenixGame.RunGameLevel for exact IntroLevelSceneDef.Binding; defers to TFTV).
    /// B. Scoped HomeScreen startup cinematic skip (UIStateHomeScreenCutscene.EnterState via native SkipCutscenesIntro
    ///    cancel path with Finalizer restore; preserves unlock/cleanup, PlayedGameIntro, UIStateInitial.DecideState,
    ///    ContentTool next-frame readiness, and manual Cinematics replay).
    /// C. Versioned, environment-fingerprinted, checksum- and content-sample-validated SSD cache for clean, compatible
    ///    ManualSave .zsav metadata (accelerates subsequent GetSavegames scans in Load/Save menus and post-menu reloads;
    ///    does not accelerate initial Workshop startup because InitSaves runs before InitMods).
    /// D. Monotonic Stopwatch telemetry measured from OnModEnabled (after native init and PatchAll).</summary>
    internal static class PerfFastBoot
    {
        private sealed class EmptyNextUpdateEnumerator : IEnumerator<NextUpdate>
        {
            public NextUpdate Current => default(NextUpdate);
            object IEnumerator.Current => default(NextUpdate);
            public bool MoveNext() => false;
            public void Reset() { }
            public void Dispose() { }
        }

        internal struct ReadMetaState
        {
            public bool TrackMiss;
            public string FilePath;
            public string FullPath;
            public string Key;
            public long FileLength;
            public long LastWriteUtcTicks;
            public int SavegameVersion;
            public ulong ContentHash;
        }

        private static readonly IEnumerator<NextUpdate> EmptyNextUpdate = new EmptyNextUpdateEnumerator();

        // Cached reflection accessors (resolved once, zero per-call reflection lookup).
        private static readonly Func<HomeScreenViewState, HomeScreenViewContext> GetHomeViewContext = CreateHomeViewContextGetter();
        private static readonly AccessTools.FieldRef<UIStateHomeScreenCutscene, VideoPlaybackSourceDef> CutsceneSourceField =
            CreateFieldRef<UIStateHomeScreenCutscene, VideoPlaybackSourceDef>("_sourcePlaybackDef");
        private static readonly AccessTools.FieldRef<UIStateHomeScreenCutscene, Action> CutsceneCallbackField =
            CreateFieldRef<UIStateHomeScreenCutscene, Action>("_endOfCutsceneCallback");
        private static readonly FieldInfo PpGameIdGuidField = AccessTools.Field(typeof(PPGameId), "_guidString");
        private static readonly MethodInfo PpGameIdSetIndexMethod = AccessTools.PropertySetter(typeof(PPGameId), "GameStartedIndex");

        // Monotonic Stopwatch started on first PerfFastBoot.Reset() from OnModEnabled (after native init and PatchAll).
        private static readonly Stopwatch _modEnableSw = new Stopwatch();
        private static bool _bootInitialized;
        private static long _modToMenuMs = -1;
        private static int _menuEnterFrame = -1;
        private static long _modToReadyMs = -1;

        // Cumulative counters reported as fastBoot=introSkip/cutSkip/savHit/savMiss/savWrite.
        private static long _introSkipped;
        private static long _cutsceneSkipped;
        private static long _saveHits;
        private static long _saveMisses;
        private static long _saveWrites;

        // SSD subsequent-scan savegame metadata cache state (ManualSave .zsav only).
        private static readonly SaveMetaCacheStore _saveCache = new SaveMetaCacheStore();
        private static bool _saveCacheLoaded;
        private static ulong _loadedEnvFingerprint;
        private static string _saveCachePath;

        private static Func<HomeScreenViewState, HomeScreenViewContext> CreateHomeViewContextGetter()
        {
            try
            {
                MethodInfo getter = AccessTools.PropertyGetter(typeof(HomeScreenViewState), "Context");
                return getter != null
                    ? (Func<HomeScreenViewState, HomeScreenViewContext>)Delegate.CreateDelegate(
                        typeof(Func<HomeScreenViewState, HomeScreenViewContext>), getter)
                    : null;
            }
            catch (Exception) { return null; }
        }

        private static AccessTools.FieldRef<T, F> CreateFieldRef<T, F>(string fieldName)
        {
            try { return AccessTools.FieldRefAccess<T, F>(fieldName); }
            catch (Exception) { return null; }
        }

        internal static void Reset()
        {
            if (!_bootInitialized)
            {
                _bootInitialized = true;
                _modEnableSw.Start();
            }
            if (!PerfFixes.IsOn(PerfFixes.BitFastBoot))
            {
                FlushSaveCache();
            }
        }

        internal static void AppendStats(StringBuilder sb)
        {
            sb.Append(" | fastBoot=").Append(_introSkipped)
              .Append('/').Append(_cutsceneSkipped)
              .Append('/').Append(_saveHits)
              .Append('/').Append(_saveMisses)
              .Append('/').Append(_saveWrites);
            if (_modToMenuMs >= 0) sb.Append(" modToMenuMs=").Append(_modToMenuMs);
            if (_modToReadyMs >= 0) sb.Append(" modToReadyMs=").Append(_modToReadyMs);
        }

        private static bool WantSkipIntroMovies()
        {
            if (!PerfFixes.IsOn(PerfFixes.BitFastBoot)) return false;
            var cfg = RenderforgeMod.Instance?.Cfg;
            return cfg != null && cfg.SkipIntroMovies;
        }

        /// <summary>Detect whether TFTV (or another explicit movie-skip mod) is loaded and owns movie skipping.
        /// Evaluated lazily when RunGameLevel / UIStateHomeScreenCutscene executes (after all mods enabled).</summary>
        private static bool IsExternalMovieSkipActive(MethodBase targetMethod)
        {
            try
            {
                ModManager mm = ModManager.GetInstance();
                if (mm != null)
                {
                    foreach (ModEntry mod in mm.Mods)
                    {
                        if (mod == null || !mod.Enabled) continue;
                        string mainType = mod.Instance?.Main?.GetType().FullName;
                        if (string.Equals(mainType, "TFTV.TFTVMain", StringComparison.Ordinal))
                            return true;
                    }
                }
            }
            catch (Exception) { }

            try
            {
                if (targetMethod == null) return false;
                string ourId = ((Harmony)RenderforgeMod.Instance?.HarmonyInstance)?.Id;
                Patches info = Harmony.GetPatchInfo(targetMethod);
                if (info == null) return false;
                if (HasOtherSkipPatch(info.Prefixes, ourId) || HasOtherSkipPatch(info.Postfixes, ourId))
                    return true;
            }
            catch (Exception) { }

            return false;
        }

        private static bool HasOtherSkipPatch(System.Collections.ObjectModel.ReadOnlyCollection<Patch> patches, string ourId)
        {
            if (patches == null) return false;
            for (int i = 0; i < patches.Count; i++)
            {
                Patch p = patches[i];
                if (p == null) continue;
                if (!string.IsNullOrEmpty(ourId) && string.Equals(p.owner, ourId, StringComparison.Ordinal))
                    continue;
                string typeName = p.PatchMethod?.DeclaringType?.FullName;
                if (string.IsNullOrEmpty(typeName)) continue;
                if (typeName.IndexOf("SkipLogos", StringComparison.OrdinalIgnoreCase) >= 0
                    || typeName.IndexOf("SkipIntro", StringComparison.OrdinalIgnoreCase) >= 0
                    || typeName.IndexOf("SkipMovies", StringComparison.OrdinalIgnoreCase) >= 0
                    || typeName.IndexOf("CutscenesAndSplashscreens", StringComparison.OrdinalIgnoreCase) >= 0)
                    return true;
            }
            return false;
        }

        // =========================================================================
        // A. Scoped IntroMovie Skip
        // =========================================================================

        internal static bool HandleRunGameLevelPrefix(
            PhoenixGame game,
            LevelSceneBinding levelSceneBinding,
            MethodBase originalMethod,
            ref IEnumerator<NextUpdate> result)
        {
            if (!WantSkipIntroMovies()) return true;
            if (game == null || levelSceneBinding == null) return true;

            LevelSceneBinding introBinding = game.Def?.IntroLevelSceneDef?.Binding;
            if (introBinding == null || !ReferenceEquals(levelSceneBinding, introBinding))
                return true;

            if (IsExternalMovieSkipActive(originalMethod))
                return true;

            _introSkipped++;
            result = EmptyNextUpdate;
            RenderforgeMod.Instance?.Logger.LogInfo("FastBoot: skipped IntroMovie level");
            return false;
        }

        // =========================================================================
        // B. Scoped HomeScreen Startup Cutscene Skip
        // =========================================================================

        internal static void HandleCutsceneEnterPrefix(
            UIStateHomeScreenCutscene state,
            MethodBase originalMethod,
            out bool setTempSkipFlag)
        {
            setTempSkipFlag = false;
            if (!WantSkipIntroMovies()) return;
            if (state == null || UIStateHomeScreenCutscene.SkipCutscenesIntro) return;
            if (GetHomeViewContext == null || CutsceneSourceField == null || CutsceneCallbackField == null) return;

            try
            {
                // Never skip callback-driven cutscenes (e.g. Cinematics library replay).
                if (CutsceneCallbackField(state) != null) return;

                VideoPlaybackSourceDef sourceDef = CutsceneSourceField(state);
                if (sourceDef == null) return;

                HomeScreenViewContext ctx = GetHomeViewContext(state);
                HomeScreenView view = ctx?.View;
                if (view == null || view.IntroCinematicDef == null || !ReferenceEquals(sourceDef, view.IntroCinematicDef))
                    return;

                // Only skip the automatic boot intro; once PlayedGameIntro is true, manual replays must play.
                OptionsComponent opts = GameUtl.GameComponent<OptionsComponent>();
                if (opts == null || opts.PlayedGameIntro) return;

                if (IsExternalMovieSkipActive(originalMethod)) return;

                // Pair with UIStateHomeScreenCutscene.ExitState()'s UnblockIdleTimeouts so Player.log stays error-free.
                try { GameUtl.GameComponent<PlatformComponent>()?.Platform?.BlockIdleTimeoutsFor("UIStateHomeScreenCutscene", 1f); }
                catch (Exception) { }

                UIStateHomeScreenCutscene.SkipCutscenesIntro = true;
                setTempSkipFlag = true;
                _cutsceneSkipped++;
                RenderforgeMod.Instance?.Logger.LogInfo("FastBoot: skipped HomeScreen intro cutscene");
            }
            catch (Exception)
            {
                if (setTempSkipFlag)
                {
                    UIStateHomeScreenCutscene.SkipCutscenesIntro = false;
                    setTempSkipFlag = false;
                }
            }
        }

        internal static void HandleCutsceneEnterFinalizer(bool setTempSkipFlag)
        {
            if (setTempSkipFlag)
                UIStateHomeScreenCutscene.SkipCutscenesIntro = false;
        }

        // =========================================================================
        // C. Subsequent GetSavegames Scan Metadata Cache (ManualSave .zsav only)
        // =========================================================================

        private static string GetSaveCachePath()
        {
            if (_saveCachePath != null) return _saveCachePath;
            try
            {
                string persistent = Application.persistentDataPath;
                if (string.IsNullOrEmpty(persistent)) return null;
                _saveCachePath = Path.Combine(persistent, "RenderforgeCache", "save-meta-v1.bin");
                return _saveCachePath;
            }
            catch (Exception) { return null; }
        }

        private static ulong ComputeEnvironmentFingerprint(SerializationComponent serializer)
        {
            ulong hash = SaveMetaCacheStore.Fnv1a64OffsetBasis;
            try { hash = SaveMetaCacheStore.MixFnv1a64String(hash, Application.version ?? string.Empty); }
            catch (Exception) { hash = SaveMetaCacheStore.MixFnv1a64String(hash, string.Empty); }

            hash = SaveMetaCacheStore.MixFnv1a64Int64(hash, serializer != null ? serializer.SavegameVersion : 0);
            int minTacticalRev = serializer is PhoenixSerializationComponent psc ? psc.InvalidateTacticalSavesBeforeRevision : 0;
            hash = SaveMetaCacheStore.MixFnv1a64Int64(hash, minTacticalRev);

            try
            {
                ModManager mm = ModManager.GetInstance();
                if (mm != null && mm.Mods != null)
                {
                    var active = new List<string>(16);
                    foreach (ModEntry mod in mm.Mods)
                    {
                        if (mod == null || !mod.Enabled) continue;
                        string id = mod.ID ?? string.Empty;
                        string ver = mod.MetaData != null && mod.MetaData.Version != null
                            ? mod.MetaData.Version.ToString()
                            : string.Empty;
                        active.Add(id + "\t" + ver);
                    }
                    active.Sort(StringComparer.Ordinal);
                    hash = SaveMetaCacheStore.MixFnv1a64Int64(hash, active.Count);
                    for (int i = 0; i < active.Count; i++)
                        hash = SaveMetaCacheStore.MixFnv1a64String(hash, active[i]);
                }
            }
            catch (Exception) { }

            return hash;
        }

        private static bool TryComputeFileSampleHash(string fullPath, long expectedLength, out ulong contentHash)
        {
            contentHash = 0;
            try
            {
                using (var fs = new FileStream(fullPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                {
                    if (fs.Length != expectedLength) return false;
                    ulong h = SaveMetaCacheStore.MixFnv1a64Int64(SaveMetaCacheStore.Fnv1a64OffsetBasis, expectedLength);
                    byte[] buf = new byte[256];
                    int headRead = fs.Read(buf, 0, buf.Length);
                    if (headRead > 0)
                        h = SaveMetaCacheStore.MixFnv1a64Bytes(h, buf, 0, headRead);

                    if (expectedLength > buf.Length)
                    {
                        long tailPos = Math.Max((long)buf.Length, expectedLength - 64L);
                        fs.Seek(tailPos, SeekOrigin.Begin);
                        int tailRead = fs.Read(buf, 0, 64);
                        if (tailRead > 0)
                            h = SaveMetaCacheStore.MixFnv1a64Bytes(h, buf, 0, tailRead);
                    }

                    contentHash = h;
                    return true;
                }
            }
            catch (Exception)
            {
                return false;
            }
        }

        private static void EnsureSaveCacheLoaded(ulong envFingerprint)
        {
            if (_saveCacheLoaded && _loadedEnvFingerprint == envFingerprint) return;
            _saveCacheLoaded = true;
            _loadedEnvFingerprint = envFingerprint;
            _saveCache.Clear();
            string path = GetSaveCachePath();
            if (path != null)
                _saveCache.TryLoadFromFile(path, envFingerprint);
        }

        internal static void FlushSaveCache()
        {
            if (!_saveCacheLoaded || !_saveCache.IsDirty) return;
            string path = GetSaveCachePath();
            if (path != null && _saveCache.TrySaveToFile(path, _loadedEnvFingerprint, onlyIfDirty: true))
                _saveWrites++;
        }

        internal static void InvalidateSave(SerializationComponent serializer, string relPath)
        {
            if (serializer == null || string.IsNullOrEmpty(relPath)) return;
            try
            {
                string root = serializer.PlatformData?.GetFilePathRoot();
                if (string.IsNullOrEmpty(root)) return;
                EnsureSaveCacheLoaded(ComputeEnvironmentFingerprint(serializer));
                _saveCache.Remove(SaveMetaCacheStore.BuildKey(root, relPath));
            }
            catch (Exception) { }
        }

        internal static bool HandleReadMetaDataPrefix(
            SerializationComponent serializer,
            string filePath,
            ByRef<SavegameMetaData> metaData,
            ref IEnumerator<NextUpdate> result,
            out ReadMetaState state)
        {
            state = default(ReadMetaState);
            if (!PerfFixes.IsOn(PerfFixes.BitFastBoot) || serializer == null || metaData == null || string.IsNullOrEmpty(filePath))
                return true;
            if (!string.Equals(Path.GetExtension(filePath), ".zsav", StringComparison.OrdinalIgnoreCase))
                return true;
            if (PpGameIdGuidField == null || PpGameIdSetIndexMethod == null)
                return true;

            try
            {
                PlatformData platformData = serializer.PlatformData;
                string root = platformData?.GetFilePathRoot();
                if (string.IsNullOrEmpty(root)) return true;

                string fullPath = Path.Combine(root, filePath);
                var fi = new FileInfo(fullPath);
                if (!fi.Exists) return true;

                long fileLength = fi.Length;
                long lastWriteUtcTicks = fi.LastWriteTimeUtc.Ticks;
                ulong contentHash;
                if (!TryComputeFileSampleHash(fullPath, fileLength, out contentHash))
                    return true;

                int savegameVersion = serializer.SavegameVersion;
                string key = SaveMetaCacheStore.BuildKey(root, filePath);
                ulong envFingerprint = ComputeEnvironmentFingerprint(serializer);

                EnsureSaveCacheLoaded(envFingerprint);
                SaveMetaCacheEntry cached;
                if (_saveCache.TryGet(key, fileLength, lastWriteUtcTicks, savegameVersion, contentHash, out cached))
                {
                    PPSavegameMetaData rebuilt = TryReconstructMetaData(serializer, cached, filePath);
                    if (rebuilt != null)
                    {
                        metaData.Value = rebuilt;
                        result = EmptyNextUpdate;
                        _saveHits++;
                        return false;
                    }
                    // Referenced def missing, runtime def, or version/compatibility changed: drop stale entry.
                    _saveCache.Remove(key);
                }

                _saveMisses++;
                state = new ReadMetaState
                {
                    TrackMiss = true,
                    FilePath = filePath,
                    FullPath = fullPath,
                    Key = key,
                    FileLength = fileLength,
                    LastWriteUtcTicks = lastWriteUtcTicks,
                    SavegameVersion = savegameVersion,
                    ContentHash = contentHash,
                };
            }
            catch (Exception)
            {
                state = default(ReadMetaState);
            }
            return true;
        }

        internal static IEnumerator<NextUpdate> WrapReadMetaDataMiss(
            IEnumerator<NextUpdate> inner,
            SerializationComponent serializer,
            ByRef<SavegameMetaData> metaData,
            ReadMetaState state)
        {
            try
            {
                while (inner.MoveNext())
                    yield return inner.Current;
            }
            finally
            {
                (inner as IDisposable)?.Dispose();
            }

            try
            {
                if (!PerfFixes.IsOn(PerfFixes.BitFastBoot) || serializer == null || metaData == null)
                    yield break;
                PPSavegameMetaData pp = metaData.Value as PPSavegameMetaData;
                if (pp == null) yield break;

                // Re-stat and re-hash to ensure the file was not modified concurrently during vanilla read.
                var fi = new FileInfo(state.FullPath);
                if (!fi.Exists || fi.Length != state.FileLength || fi.LastWriteTimeUtc.Ticks != state.LastWriteUtcTicks)
                    yield break;
                ulong postHash;
                if (!TryComputeFileSampleHash(state.FullPath, state.FileLength, out postHash) || postHash != state.ContentHash)
                    yield break;

                SaveMetaCacheEntry entry = TryBuildCacheEntry(serializer, pp, state);
                if (entry != null)
                    _saveCache.Put(entry);
            }
            catch (Exception) { }
        }

        internal static IEnumerator<NextUpdate> WrapGetSavegamesFlush(IEnumerator<NextUpdate> inner)
        {
            try
            {
                while (inner.MoveNext())
                    yield return inner.Current;
            }
            finally
            {
                (inner as IDisposable)?.Dispose();
                FlushSaveCache();
            }
        }

        /// <summary>ONLY cache clean, valid, compatible ManualSave .zsav files.
        /// Explicitly excludes Ironman, Autosave, Quicksave, Old_CurrentRestart, and corrupt/incompatible saves
        /// so cached entries can never influence Ironman deletion or auto-cleanup decisions.</summary>
        private static SaveMetaCacheEntry TryBuildCacheEntry(
            SerializationComponent serializer,
            PPSavegameMetaData pp,
            ReadMetaState state)
        {
            if (pp.SaveType != SaveType.ManualSave)
                return null;
            if (!serializer.IsCompatible(pp) || pp.Version != state.SavegameVersion)
                return null;

            if (serializer is PhoenixSerializationComponent psc
                && pp.IsTacticalSave
                && pp.BuildRevisionNumber < psc.InvalidateTacticalSavesBeforeRevision)
                return null;

            if (!string.IsNullOrEmpty(pp.ScreenshotStringData))
                return null;
            if (!pp._obsolete_TacticalSaveDependency.IsEmpty)
                return null;

            DefRepository repo = serializer.Repo;
            if (repo == null) return null;

            if (pp.LevelScene == null || pp.LevelScene.LevelDef == null || string.IsNullOrEmpty(pp.LevelScene.LevelDef.Guid))
                return null;
            if (repo.IsRuntimeDef(pp.LevelScene.LevelDef))
                return null;

            string diffGuid = string.Empty;
            if (pp.DifficultyDef != null)
            {
                if (string.IsNullOrEmpty(pp.DifficultyDef.Guid) || repo.IsRuntimeDef(pp.DifficultyDef))
                    return null;
                diffGuid = pp.DifficultyDef.Guid;
            }

            string[] dlcGuids;
            if (pp.EnabledDlc == null || pp.EnabledDlc.Length == 0)
            {
                dlcGuids = Array.Empty<string>();
            }
            else
            {
                dlcGuids = new string[pp.EnabledDlc.Length];
                for (int i = 0; i < pp.EnabledDlc.Length; i++)
                {
                    EntitlementDef dlc = pp.EnabledDlc[i];
                    if (dlc == null || string.IsNullOrEmpty(dlc.Guid) || repo.IsRuntimeDef(dlc))
                        return null;
                    dlcGuids[i] = dlc.Guid;
                }
            }

            List<SceneReference> scenes = pp.LevelScene.LevelScenes;
            string[] scenePaths;
            if (scenes == null || scenes.Count == 0)
            {
                scenePaths = Array.Empty<string>();
            }
            else
            {
                scenePaths = new string[scenes.Count];
                for (int i = 0; i < scenes.Count; i++)
                    scenePaths[i] = scenes[i].ScenePath ?? string.Empty;
            }

            List<SaveModEntry> mods = pp.Mods;
            string[] modIds;
            string[] modVersions;
            if (mods == null || mods.Count == 0)
            {
                modIds = Array.Empty<string>();
                modVersions = Array.Empty<string>();
            }
            else
            {
                modIds = new string[mods.Count];
                modVersions = new string[mods.Count];
                for (int i = 0; i < mods.Count; i++)
                {
                    SaveModEntry m = mods[i];
                    modIds[i] = m != null ? (m.ID ?? string.Empty) : string.Empty;
                    modVersions[i] = m != null ? (m.Version ?? string.Empty) : string.Empty;
                }
            }

            DateTime saveCreated = pp.SaveCreated != null ? pp.SaveCreated.dateTime : default(DateTime);
            DateTime ingameTime = pp.IngameTime != null ? pp.IngameTime.dateTime : default(DateTime);

            return new SaveMetaCacheEntry
            {
                Key = state.Key,
                FileLength = state.FileLength,
                LastWriteUtcTicks = state.LastWriteUtcTicks,
                SavegameVersion = state.SavegameVersion,
                ContentHash = state.ContentHash,
                Name = pp.Name ?? string.Empty,
                SaveCreatedBinary = saveCreated.ToBinary(),
                BuildRevisionNumber = pp.BuildRevisionNumber,
                LevelDefGuid = pp.LevelScene.LevelDef.Guid,
                LevelScenePaths = scenePaths,
                GameIdGuid = pp.GameId.IsValid ? pp.GameId.ToString() : string.Empty,
                GameStartedIndex = pp.GameId.GameStartedIndex,
                IngameTimeBinary = ingameTime.ToBinary(),
                UserSetName = pp.UserSetName ?? string.Empty,
                SaveType = (int)pp.SaveType,
                DifficultyDefGuid = diffGuid,
                IsTacticalSave = pp.IsTacticalSave,
                EnabledDlcGuids = dlcGuids,
                PlayTimeTicks = pp.PlayTime.Ticks,
                ModIds = modIds,
                ModVersions = modVersions,
            };
        }

        private static PPSavegameMetaData TryReconstructMetaData(
            SerializationComponent serializer,
            SaveMetaCacheEntry entry,
            string filePath)
        {
            SaveType saveType = (SaveType)entry.SaveType;
            if (saveType != SaveType.ManualSave)
                return null;
            if (entry.SavegameVersion != serializer.SavegameVersion)
                return null;
            if (serializer is PhoenixSerializationComponent psc
                && entry.IsTacticalSave
                && entry.BuildRevisionNumber < psc.InvalidateTacticalSavesBeforeRevision)
                return null;

            int modIdCount = entry.ModIds != null ? entry.ModIds.Length : 0;
            int modVerCount = entry.ModVersions != null ? entry.ModVersions.Length : 0;
            if (modIdCount != modVerCount)
                return null;

            DefRepository repo = serializer.Repo;
            if (repo == null || string.IsNullOrEmpty(entry.LevelDefGuid))
                return null;

            LevelDef levelDef = repo.GetDef(entry.LevelDefGuid) as LevelDef;
            if (levelDef == null || repo.IsRuntimeDef(levelDef))
                return null;

            GameDifficultyLevelDef diffDef = null;
            if (!string.IsNullOrEmpty(entry.DifficultyDefGuid))
            {
                diffDef = repo.GetDef(entry.DifficultyDefGuid) as GameDifficultyLevelDef;
                if (diffDef == null || repo.IsRuntimeDef(diffDef))
                    return null;
            }

            EntitlementDef[] dlcs;
            if (entry.EnabledDlcGuids == null || entry.EnabledDlcGuids.Length == 0)
            {
                dlcs = Array.Empty<EntitlementDef>();
            }
            else
            {
                dlcs = new EntitlementDef[entry.EnabledDlcGuids.Length];
                for (int i = 0; i < entry.EnabledDlcGuids.Length; i++)
                {
                    EntitlementDef dlc = repo.GetDef(entry.EnabledDlcGuids[i]) as EntitlementDef;
                    if (dlc == null || repo.IsRuntimeDef(dlc))
                        return null;
                    dlcs[i] = dlc;
                }
            }

            DateTime saveCreated;
            DateTime ingameTime;
            if (!SaveMetaCacheStore.TryDateTimeFromBinary(entry.SaveCreatedBinary, out saveCreated)
                || !SaveMetaCacheStore.TryDateTimeFromBinary(entry.IngameTimeBinary, out ingameTime))
                return null;

            PPGameId gameId = BuildGameId(entry.GameIdGuid, entry.GameStartedIndex);

            var pp = new PPSavegameMetaData(
                entry.Name,
                entry.SavegameVersion,
                gameId,
                entry.UserSetName,
                ingameTime,
                null,
                saveType,
                entry.IsTacticalSave,
                diffDef,
                dlcs);
            pp.Path = filePath;
            pp.SaveCreated = new UnityDateTime { dateTime = saveCreated };
            pp.BuildRevisionNumber = entry.BuildRevisionNumber;
            pp.PlayTime = new TimeSpan(entry.PlayTimeTicks);

            int sceneCount = entry.LevelScenePaths != null ? entry.LevelScenePaths.Length : 0;
            var scenes = new List<SceneReference>(sceneCount);
            for (int i = 0; i < sceneCount; i++)
                scenes.Add(new SceneReference(entry.LevelScenePaths[i]));
            pp.LevelScene = new SavegameLevelSceneBinding(levelDef, scenes);

            var mods = new List<SaveModEntry>(modIdCount);
            for (int i = 0; i < modIdCount; i++)
                mods.Add(new SaveModEntry { ID = entry.ModIds[i], Version = entry.ModVersions[i] });
            pp.Mods = mods;

            if (!serializer.IsCompatible(pp))
                return null;

            return pp;
        }

        private static PPGameId BuildGameId(string guidString, int gameStartedIndex)
        {
            if (string.IsNullOrEmpty(guidString) && gameStartedIndex == 0)
                return PPGameId.Invalid;
            object boxed = default(PPGameId);
            PpGameIdGuidField.SetValue(boxed, guidString ?? string.Empty);
            PpGameIdSetIndexMethod.Invoke(boxed, new object[] { gameStartedIndex });
            return (PPGameId)boxed;
        }

        // =========================================================================
        // D. Monotonic Post-Mod-Enable Stopwatch Telemetry
        // =========================================================================

        internal static void OnMainMenuEnter()
        {
            if (!_bootInitialized) Reset();
            if (_modToMenuMs >= 0) return;
            _modToMenuMs = _modEnableSw.ElapsedMilliseconds;
            _menuEnterFrame = Time.frameCount;
            RenderforgeMod.Instance?.Logger.LogInfo(
                "FastBoot: MainMenu enter modToMenuMs=" + _modToMenuMs
                + " fastBoot=" + _introSkipped + "/" + _cutsceneSkipped + "/" + _saveHits + "/" + _saveMisses + "/" + _saveWrites);
        }

        internal static void OnMainMenuUpdate()
        {
            if (_modToMenuMs < 0 || _modToReadyMs >= 0) return;
            if (Time.frameCount <= _menuEnterFrame) return;

            LevelSwitchCurtainController curtain = null;
            try { curtain = GameUtl.GameComponent<LevelSwitchCurtainController>(); }
            catch (Exception) { }
            if (curtain != null && !curtain.IsCurtainLifted) return;

            _modToReadyMs = _modEnableSw.ElapsedMilliseconds;
            RenderforgeMod.Instance?.Logger.LogInfo(
                "FastBoot: MainMenu interactive modToReadyMs=" + _modToReadyMs
                + " fastBoot=" + _introSkipped + "/" + _cutsceneSkipped + "/" + _saveHits + "/" + _saveMisses + "/" + _saveWrites);
        }
    }

    // =========================================================================
    // Harmony Patches
    // =========================================================================

    [HarmonyPatch(typeof(PhoenixGame), "RunGameLevel", new[] { typeof(LevelSceneBinding) })]
    internal static class FastBootIntroMoviePatch
    {
        private static bool Prefix(
            PhoenixGame __instance,
            LevelSceneBinding levelSceneBinding,
            MethodBase __originalMethod,
            ref IEnumerator<NextUpdate> __result)
        {
            return PerfFastBoot.HandleRunGameLevelPrefix(__instance, levelSceneBinding, __originalMethod, ref __result);
        }
    }

    [HarmonyPatch(typeof(UIStateHomeScreenCutscene), "EnterState")]
    internal static class FastBootHomeCutscenePatch
    {
        private static void Prefix(
            UIStateHomeScreenCutscene __instance,
            MethodBase __originalMethod,
            out bool __state)
        {
            PerfFastBoot.HandleCutsceneEnterPrefix(__instance, __originalMethod, out __state);
        }

        private static void Finalizer(bool __state)
        {
            PerfFastBoot.HandleCutsceneEnterFinalizer(__state);
        }
    }

    [HarmonyPatch(typeof(SerializationComponent), "ReadMetaData", new[] { typeof(string), typeof(ByRef<SavegameMetaData>), typeof(TimeSlice) })]
    internal static class FastBootReadMetaDataPatch
    {
        private static bool Prefix(
            SerializationComponent __instance,
            string filePath,
            ByRef<SavegameMetaData> metaData,
            ref IEnumerator<NextUpdate> __result,
            out PerfFastBoot.ReadMetaState __state)
        {
            return PerfFastBoot.HandleReadMetaDataPrefix(__instance, filePath, metaData, ref __result, out __state);
        }

        private static void Postfix(
            SerializationComponent __instance,
            ByRef<SavegameMetaData> metaData,
            PerfFastBoot.ReadMetaState __state,
            ref IEnumerator<NextUpdate> __result)
        {
            if (__state.TrackMiss && __result != null)
                __result = PerfFastBoot.WrapReadMetaDataMiss(__result, __instance, metaData, __state);
        }
    }

    [HarmonyPatch(typeof(SerializationComponent), "GetSavegames", new[] { typeof(ByRef<List<SavegameMetaData>>), typeof(bool) })]
    internal static class FastBootGetSavegamesFlushPatch
    {
        private static void Postfix(ref IEnumerator<NextUpdate> __result)
        {
            if (__result != null && PerfFixes.IsOn(PerfFixes.BitFastBoot))
                __result = PerfFastBoot.WrapGetSavegamesFlush(__result);
        }
    }

    [HarmonyPatch(typeof(SerializationComponent), "WriteSavegame",
        new[] { typeof(SavegameMetaData), typeof(IEnumerable<SavegameContentSection>), typeof(string), typeof(IEnumerable<Stream>), typeof(ByRef<bool>) })]
    internal static class FastBootWriteSavegameInvalidatePatch
    {
        private static void Prefix(SerializationComponent __instance, SavegameMetaData metaData, string fileExtension)
        {
            if (metaData == null) return;
            string ext = fileExtension ?? SerializationComponent.DefaultExtension;
            PerfFastBoot.InvalidateSave(__instance, metaData.Name + ext);
            if (!string.IsNullOrEmpty(metaData.Path))
                PerfFastBoot.InvalidateSave(__instance, metaData.Path);
        }
    }

    [HarmonyPatch(typeof(SerializationComponent), "WriteSavegameBySections",
        new[] { typeof(SavegameMetaData), typeof(IEnumerable<SavegameContentSection>), typeof(string), typeof(ByRef<bool>) })]
    internal static class FastBootWriteSectionsInvalidatePatch
    {
        private static void Prefix(SerializationComponent __instance, SavegameMetaData metaData, string fileExtension)
        {
            if (metaData == null) return;
            string ext = fileExtension ?? SerializationComponent.DefaultExtension;
            PerfFastBoot.InvalidateSave(__instance, metaData.Name + ext);
            if (!string.IsNullOrEmpty(metaData.Path))
                PerfFastBoot.InvalidateSave(__instance, metaData.Path);
        }
    }

    [HarmonyPatch(typeof(SerializationComponent), "AppendSavegameSections",
        new[] { typeof(SavegameMetaData), typeof(IEnumerable<SavegameContentSection>), typeof(string), typeof(ByRef<bool>) })]
    internal static class FastBootAppendSectionsInvalidatePatch
    {
        private static void Prefix(SerializationComponent __instance, SavegameMetaData metaData)
        {
            if (metaData != null && !string.IsNullOrEmpty(metaData.Path))
                PerfFastBoot.InvalidateSave(__instance, metaData.Path);
        }
    }

    [HarmonyPatch(typeof(SerializationComponent), "DeleteSavegame", new[] { typeof(SavegameMetaData), typeof(ByRef<bool>) })]
    internal static class FastBootDeleteSavegameInvalidatePatch
    {
        private static void Prefix(SerializationComponent __instance, SavegameMetaData metaData)
        {
            if (metaData != null && !string.IsNullOrEmpty(metaData.Path))
            {
                PerfFastBoot.InvalidateSave(__instance, metaData.Path);
                PerfFastBoot.FlushSaveCache();
            }
        }
    }

    [HarmonyPatch(typeof(UIStateMainMenu), "EnterState")]
    internal static class FastBootMainMenuEnterTelemetryPatch
    {
        private static void Postfix()
        {
            PerfFastBoot.OnMainMenuEnter();
        }
    }

    [HarmonyPatch(typeof(UIStateMainMenu), "UpdateState")]
    internal static class FastBootMainMenuUpdateTelemetryPatch
    {
        private static void Postfix()
        {
            PerfFastBoot.OnMainMenuUpdate();
        }
    }
}
