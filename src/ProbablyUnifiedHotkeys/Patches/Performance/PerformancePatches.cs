using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Reflection;
using System.Runtime.CompilerServices;
using HarmonyLib;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace ProbablyUnifiedHotkeys
{
    /// <summary>
    /// 全局性能与流畅度底层优化补丁：
    /// 1. 退出游戏（主菜单/暂停菜单/Alt+F4）：跳过无效 1s 分析等待，并在安全触发所有模组 OnDisable 后跳过数十次同步 Harmony wrapper 重编译。
    /// 2. 改造件面板（ModUIManager）：复用行池化对象、差分更新激活状态与文案、O(1) 依赖索引字典、空详情缓存及布局批量挂起。
    /// 3. 主菜单闲置渐进预热（零后台线程，严格遵守 ModScanner）：分帧静默预热拼音库、模组配置目录及改造件面板 UI 骨架。
    /// </summary>
    internal static class PerformancePatches
    {
        private static bool _fastQuitPrepared;

        internal static void ResetFastQuitState()
        {
            _fastQuitPrepared = false;
        }

        internal static void ResetSessionState()
        {
            _fastQuitPrepared = false;
            IdleWarmupRunner.Reset();
            ModUIManagerPerfHelper.ResetCaches();
            ConflictScannerPerfHelper.ResetSession();
        }

        internal static void OnModsPreviewCacheSettingChanged(bool enabled)
        {
        }

        /// <summary>
        /// 在游戏退出前幂等执行：安全刷新落盘配置并将各模组的 HarmonyInstance 置空，
        /// 从而使官方 ModLoader.OnApplicationQuit 自动跳过耗时数秒的数十次 UnpatchAll 重编译，
        /// 同时避免手动调用各模组 OnDisable 触发模组内部的 UnpatchAll，达成真正的极速秒退。
        /// </summary>
        internal static void PrepareFastQuit()
        {
            if (!ModFeatureConfig.EnableFastQuit)
            {
                return;
            }
            if (_fastQuitPrepared)
            {
                return;
            }
            _fastQuitPrepared = true;
            ModEntry.MarkApplicationQuitting();

            try
            {
                PrefsStorage.Save();
            }
            catch (Exception ex)
            {
                ModLogger.Warn($"[PerformancePatches] PlayerPrefs.Save failed: {ex.Message}");
            }

            try
            {
                List<LoadedMod>? mods = ModLoader.Mods;
                if (mods != null)
                {
                    for (int i = 0; i < mods.Count; i++)
                    {
                        LoadedMod mod = mods[i];
                        if (mod != null)
                        {
                            mod.HarmonyInstance = null;
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                ModLogger.Warn($"[PerformancePatches] FastQuit clear HarmonyInstance warning: {ex.Message}");
            }
        }
    }

    // =========================================================================
    // 1. 退出游戏秒退优化补丁
    // =========================================================================

    [HarmonyPatch(typeof(MainMenuUIController), nameof(MainMenuUIController.OnExitClick))]
    public static class Patch_MainMenuUIController_OnExitClick
    {
        public static bool Prefix()
        {
            if (!ModFeatureConfig.EnableFastQuit) return true;
            PerformancePatches.PrepareFastQuit();
            Application.Quit();
            return false;
        }
    }

    [HarmonyPatch(typeof(EscapeUIManager), nameof(EscapeUIManager.OnExit))]
    public static class Patch_EscapeUIManager_OnExit
    {
        private static readonly FieldInfo? IsPendingTransitionField =
            AccessTools.Field(typeof(EscapeUIManager), "isPendingTransition");

        public static bool Prefix(EscapeUIManager __instance)
        {
            if (!ModFeatureConfig.EnableFastQuit)
            {
                return true;
            }
            if (__instance == null)
            {
                return true;
            }

            if (IsPendingTransitionField != null && (bool)(IsPendingTransitionField.GetValue(__instance) ?? false))
            {
                return false;
            }

            PerformancePatches.PrepareFastQuit();

            IsPendingTransitionField?.SetValue(__instance, true);
            __instance.OnAnyClick();
            Application.Quit();
            return false;
        }
    }

    [HarmonyPatch(typeof(EscapeUIManager), nameof(EscapeUIManager.OnMainMenu))]
    public static class Patch_EscapeUIManager_OnMainMenu
    {
        private static readonly FieldInfo? IsPendingTransitionField =
            AccessTools.Field(typeof(EscapeUIManager), "isPendingTransition");

        public static bool Prefix(EscapeUIManager __instance)
        {
            if (!ModFeatureConfig.EnableFastMainMenu)
            {
                return true;
            }
            if (__instance == null)
            {
                return true;
            }

            if (IsPendingTransitionField != null && (bool)(IsPendingTransitionField.GetValue(__instance) ?? false))
            {
                return false;
            }
            IsPendingTransitionField?.SetValue(__instance, true);

            __instance.OnAnyClick();

            try
            {
                EmporiumAnalytics.TrackLeaveToMainMenu();
            }
            catch (Exception ex)
            {
                ModLogger.Debug($"[Patch_EscapeUIManager_OnMainMenu] TrackLeaveToMainMenu warning: {ex.Message}");
            }

            // 零等待执行原版重置与场景切换，消除原版 MainMenuWithAnalytics 中 1.0s 无效 WaitForSecondsRealtime 阻塞！
            try
            {
                if (NewGameData.Instance != null)
                {
                    NewGameData.Instance.isLoadFromMainMenu = true;
                }
                PlayerStore.Instance?.Reset();
                EmporiumEntry.ResetData();
                PlayerStore.ResetData();
                StoreStation.ResetData();
            }
            catch (Exception ex)
            {
                ModLogger.Warn($"[Patch_EscapeUIManager_OnMainMenu] Reset game state warning: {ex.Message}");
            }

            UnityEngine.SceneManagement.SceneManager.LoadScene("EmporiumMenu", UnityEngine.SceneManagement.LoadSceneMode.Single);
            return false;
        }
    }

    // =========================================================================
    // 2. 主菜单闲置单线程分帧预热（零 Thread / Task / 外部 StartCoroutine）
    // =========================================================================

    [HarmonyPatch(typeof(MainMenuUIController), "Start")]
    public static class Patch_MainMenuUIController_Start
    {
        public static void Postfix()
        {
            try
            {
                KnownModAdapters.SyncExternalNonConfigHotkeysOnBoot();
            }
            catch (Exception ex)
            {
                ModLogger.Warn($"[Patch_MainMenuUIController_Start] Failed to sync external hotkeys on boot: {ex.Message}");
            }

            if (!ModFeatureConfig.EnableIdleWarmup) return;
            IdleWarmupRunner.Schedule();
        }
    }

    internal sealed class IdleWarmupRunner : MonoBehaviour
    {
        private static IdleWarmupRunner? _instance;
        private int _framesWaited;
        private int _stage;

        internal static void Schedule()
        {
            if (_instance != null)
            {
                return;
            }

            var go = new GameObject("PUH_IdleWarmup");
            DontDestroyOnLoad(go);
            _instance = go.AddComponent<IdleWarmupRunner>();
        }

        internal static void Reset()
        {
            if (!ReferenceEquals(_instance, null) && _instance != null)
            {
                Destroy(_instance.gameObject);
                _instance = null;
            }
        }

        private void Update()
        {
            // 先让主菜单首帧及本地化协同彻底渲染落定
            if (_framesWaited < 3)
            {
                _framesWaited++;
                return;
            }

            try
            {
                switch (_stage)
                {
                    case 0:
                        // 第 1 步：预热拼音全拼与繁简查表 (~20,000 字符索引)
                        PinyinEngine.Prewarm();
                        _stage = 1;
                        return;

                    case 1:
                        // 第 2 步：预热模组设置目录缓存（含适配类型反射缓存）并同步非标准模组热键
                        KnownModAdapters.SyncExternalNonConfigHotkeysOnBoot();
                        ModCatalogCache.Prewarm();
                        _stage = 2;
                        _framesWaited = 0;
                        return;

                    case 2:
                        // 短暂让出主菜单数帧，再静默预建 ConflictScanner 冲突缓存（如果玩家未先点开改造件）
                        if (_framesWaited < 12)
                        {
                            _framesWaited++;
                            return;
                        }
                        ConflictScannerPerfHelper.PrewarmConflictEngine();
                        _stage = 3;
                        break;
                }
            }
            catch (Exception ex)
            {
                ModLogger.Warn($"[PerformancePatches] Idle warmup step {_stage} warning: {ex.Message}");
            }

            if (_instance == this)
            {
                _instance = null;
            }
            Destroy(gameObject);
        }
    }

    // =========================================================================
    // 3. 改造件面板（ModUIManager）合规公开节点表现优化（仅使用 Whitelist ShowMod 与 public content 节点）
    // =========================================================================

    internal static class ModUIManagerPerfHelper
    {
        private static string? _lastShownModId;
        private static GameObject? _cachedContentRoot;
        private static readonly Dictionary<string, GameObject?> CachedUiObjects = new Dictionary<string, GameObject?>(StringComparer.Ordinal);

        static ModUIManagerPerfHelper()
        {
            ModFeatureConfig.HideOwnCoverToggled += RefreshOwnModCoverImmediate;
        }

        internal static void ResetCaches()
        {
            _lastShownModId = null;
            _cachedContentRoot = null;
            CachedUiObjects.Clear();
        }

        internal static void OnShowMod(ModUIManager? manager, LoadedMod? mod)
        {
            _lastShownModId = mod?.Manifest?.ID;
            if (ReferenceEquals(manager, null))
            {
                return;
            }

            OnShowModUnity(manager, mod);
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void OnShowModUnity(ModUIManager manager, LoadedMod? mod)
        {
            if (manager == null)
            {
                return;
            }

            if (ModFeatureConfig.HideOwnCoverInModsPanel &&
                mod?.Manifest != null &&
                string.Equals(mod.Manifest.ID, ModFeatureConfig.ModId, StringComparison.Ordinal))
            {
                GameObject? previewPanelGo = FindUiObject(manager, "panel_preview_panel");
                if (previewPanelGo != null && previewPanelGo.activeSelf)
                {
                    previewPanelGo.SetActive(false);
                    if (previewPanelGo.transform.parent is RectTransform parentRt)
                    {
                        LayoutRebuilder.MarkLayoutForRebuild(parentRt);
                    }
                }
            }

            LockDetailButtonSizesUnity(manager);
        }

        internal static void RefreshOwnModCoverImmediate()
        {
            try
            {
                RefreshOwnModCoverImmediateUnity();
            }
            catch (System.Security.SecurityException)
            {
                // 无头 .NET 8 测试环境无 Unity 引擎宿主，忽略 ECall JIT 异常
            }
            catch (Exception ex)
            {
                ModLogger.Warn($"[ModUIManagerPerfHelper.RefreshOwnModCoverImmediate] error: {ex.Message}");
            }
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void RefreshOwnModCoverImmediateUnity()
        {
            ModUIManager? mgr = ModUIManager.Instance;
            if (mgr == null || mgr.content == null)
            {
                return;
            }

            if (!string.Equals(_lastShownModId, ModFeatureConfig.ModId, StringComparison.OrdinalIgnoreCase))
            {
                return;
            }

            GameObject? previewPanelGo = FindUiObject(mgr, "panel_preview_panel");
            GameObject? previewImgGo = FindUiObject(mgr, "image_preview");
            if (previewPanelGo == null)
            {
                return;
            }

            if (ModFeatureConfig.HideOwnCoverInModsPanel)
            {
                previewPanelGo.SetActive(false);
            }
            else
            {
                Image? previewImg = previewImgGo != null ? previewImgGo.GetComponent<Image>() : null;
                previewPanelGo.SetActive(previewImg != null && previewImg.sprite != null);
            }

            if (previewPanelGo.transform.parent is RectTransform parentRt)
            {
                LayoutRebuilder.ForceRebuildLayoutImmediate(parentRt);
            }

            LockDetailButtonSizesUnity(mgr);
        }

        internal static void LockDetailButtonSizes(ModUIManager? manager)
        {
            if (ReferenceEquals(manager, null))
            {
                return;
            }

            LockDetailButtonSizesUnity(manager);
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void LockDetailButtonSizesUnity(ModUIManager manager)
        {
            if (manager == null || manager.content == null)
            {
                return;
            }

            GameObject? activateGo = FindUiObject(manager, "button_activate");
            GameObject? optionsGo = FindUiObject(manager, "closebutton_settings") ?? FindUiObject(manager, "button_settings");
            GameObject? steamGo = FindUiObject(manager, "closebutton_workshop_page") ?? FindUiObject(manager, "button_workshop_page");
            GameObject? reviewGo = FindUiObject(manager, "button_review");
            GameObject? descGo = FindUiObject(manager, "label_detail_description");

            LockRectButtonSize(activateGo, null, 42f);
            LockRectButtonSize(optionsGo, 42f, 42f);
            LockRectButtonSize(steamGo, 42f, 42f);
            LockRectButtonSize(reviewGo, null, 42f);

            RectTransform? rowRt = (activateGo?.transform.parent ?? optionsGo?.transform.parent ?? steamGo?.transform.parent) as RectTransform;
            if (rowRt != null)
            {
                HorizontalLayoutGroup? hlg = rowRt.GetComponent<HorizontalLayoutGroup>();
                if (hlg != null)
                {
                    hlg.childControlHeight = true;
                    hlg.childForceExpandHeight = false;
                    hlg.childAlignment = TextAnchor.MiddleLeft;
                }

                Transform? metaColTf = rowRt.childCount > 0 ? rowRt.GetChild(0) : null;
                if (metaColTf is RectTransform metaRt)
                {
                    ContentSizeFitter? csf = metaRt.GetComponent<ContentSizeFitter>();
                    if (csf != null)
                    {
                        UnityEngine.Object.Destroy(csf);
                    }
                }

                LayoutElement? rowLe = rowRt.GetComponent<LayoutElement>();
                if (rowLe != null)
                {
                    rowLe.flexibleHeight = 0f;
                    rowLe.minHeight = -1f;
                    rowLe.preferredHeight = -1f;
                }

                LayoutRebuilder.MarkLayoutForRebuild(rowRt);
                if (rowRt.parent is RectTransform detailColRt)
                {
                    LayoutRebuilder.MarkLayoutForRebuild(detailColRt);
                }
            }

            if (descGo != null)
            {
                ScrollRect? scrollRect = descGo.GetComponentInParent<ScrollRect>();
                if (scrollRect != null)
                {
                    LayoutElement scrollLe = scrollRect.GetComponent<LayoutElement>() ?? scrollRect.gameObject.AddComponent<LayoutElement>();
                    scrollLe.flexibleHeight = 1f;
                    scrollLe.flexibleWidth = 1f;
                }
            }
        }

        private static void LockRectButtonSize(GameObject? go, float? fixedWidth, float fixedHeight)
        {
            if (go == null)
            {
                return;
            }
            if (go.transform is RectTransform rt)
            {
                rt.sizeDelta = new Vector2(fixedWidth ?? rt.sizeDelta.x, fixedHeight);
                LayoutElement le = rt.GetComponent<LayoutElement>() ?? rt.gameObject.AddComponent<LayoutElement>();
                if (fixedWidth.HasValue)
                {
                    le.minWidth = fixedWidth.Value;
                    le.preferredWidth = fixedWidth.Value;
                    le.flexibleWidth = 0f;
                }
                le.minHeight = fixedHeight;
                le.preferredHeight = fixedHeight;
                le.flexibleHeight = 0f;
            }
        }

        private static GameObject? FindUiObject(ModUIManager manager, string objectName)
        {
            GameObject? content = manager.content;
            if (content == null)
            {
                return null;
            }

            if (_cachedContentRoot != content)
            {
                _cachedContentRoot = content;
                CachedUiObjects.Clear();
            }

            if (CachedUiObjects.TryGetValue(objectName, out GameObject? cached) && cached != null)
            {
                return cached;
            }

            Transform? found = FindChildRecursive(content.transform, objectName);
            GameObject? foundGo = found != null ? found.gameObject : null;
            CachedUiObjects[objectName] = foundGo;
            return foundGo;
        }

        private static Transform? FindChildRecursive(Transform root, string name)
        {
            if (string.Equals(root.name, name, StringComparison.Ordinal))
            {
                return root;
            }

            int childCount = root.childCount;
            for (int i = 0; i < childCount; i++)
            {
                Transform? match = FindChildRecursive(root.GetChild(i), name);
                if (match != null)
                {
                    return match;
                }
            }

            return null;
        }
    }



    [HarmonyPatch(typeof(ModUIManager), "ShowMod")]
    public static class Patch_ModUIManager_ShowMod
    {
        public static void Postfix(ModUIManager __instance, LoadedMod? mod)
        {
            ModUIManagerPerfHelper.OnShowMod(__instance, mod);
        }
    }

    // =========================================================================
    // 4. CustomUIWindow 缺失元素日志防护（仅在增强版游戏设置 UI 规则刷新期间接管，零日志刷屏）
    // =========================================================================

    [HarmonyPatch(typeof(CustomUIWindow), nameof(CustomUIWindow.Get), new Type[] { typeof(string) })]
    public static class Patch_CustomUIWindow_Get
    {
        public static bool Prefix(CustomUIWindow __instance, string elementId, ref CustomUIElement? __result)
        {
            var bridge = OptionUiHost.Active;
            if (bridge != null && bridge.ShouldSilenceMissingElementWarning(__instance, elementId, out CustomUIElement? found))
            {
                __result = found;
                return false;
            }
            return true;
        }
    }

    // =========================================================================
    // 5. 改造件入口 (MainMenuUIController.OpenModPanel) × ConflictScanner 双重阻塞扫描去重与缓存
    // =========================================================================

    [HarmonyPatch(typeof(MainMenuUIController), nameof(MainMenuUIController.OpenModPanel))]
    public static class Patch_MainMenuUIController_OpenModPanel
    {
        public static void Prefix()
        {
            if (!ModFeatureConfig.EnableConflictScannerCache) return;
            ConflictScannerPerfHelper.BeginModOpenPanel();
        }

        public static void Postfix()
        {
            ModUIManagerPerfHelper.LockDetailButtonSizes(ModUIManager.Instance);
        }

        public static void Finalizer()
        {
            if (!ModFeatureConfig.EnableConflictScannerCache) return;
            ConflictScannerPerfHelper.EndModOpenPanel();
        }
    }

    internal static class ConflictScannerPerfHelper
    {
        private static int _modOpenPanelDepth = 0;
        private static bool _bound = false;
        private static bool _hasCompletedAtLeastOneBuild = false;
        private static bool _hasReportedForCurrentEnv = false;
        private static string? _lastBuiltModSignature = null;
        private static Action<bool>? _ensureBuiltFn;
        private static readonly System.Text.StringBuilder SigBuilder = new System.Text.StringBuilder(1024);

        internal static void ResetSession()
        {
            _modOpenPanelDepth = 0;
            _hasCompletedAtLeastOneBuild = false;
            _hasReportedForCurrentEnv = false;
            _lastBuiltModSignature = null;
        }

        internal static void BeginModOpenPanel()
        {
            _modOpenPanelDepth++;
        }

        internal static void EndModOpenPanel()
        {
            if (_modOpenPanelDepth > 0)
            {
                _modOpenPanelDepth--;
            }
        }

        internal static void Bind(Assembly conflictScannerAssembly, Harmony harmony, ModLog? log)
        {
            if (_bound || conflictScannerAssembly == null || harmony == null)
            {
                return;
            }
            _bound = true;

            try
            {
                Type? engineType = conflictScannerAssembly.GetType("ConflictScanner.ConflictEngine", throwOnError: false);
                if (engineType == null)
                {
                    return;
                }

                MethodInfo? ensureBuiltMethod = AccessTools.Method(engineType, "EnsureBuilt", new Type[] { typeof(bool) });
                MethodInfo? invalidateMethod = AccessTools.Method(engineType, "Invalidate");

                if (ensureBuiltMethod != null)
                {
                    try { _ensureBuiltFn = Delegate.CreateDelegate(typeof(Action<bool>), ensureBuiltMethod) as Action<bool>; }
                    catch (Exception ex) { ModLogger.Debug($"[ConflictScannerPerfHelper] Failed to bind _ensureBuiltFn: {ex.Message}"); _ensureBuiltFn = null; }
                }

                if (invalidateMethod != null)
                {
                    MethodInfo invPrefix = AccessTools.Method(typeof(ConflictScannerPerfHelper), nameof(ConflictEngine_Invalidate_Prefix));
                    harmony.Patch(invalidateMethod, prefix: new HarmonyMethod(invPrefix));
                }
                if (ensureBuiltMethod != null)
                {
                    MethodInfo ebPrefix = AccessTools.Method(typeof(ConflictScannerPerfHelper), nameof(ConflictEngine_EnsureBuilt_Prefix));
                    MethodInfo ebPostfix = AccessTools.Method(typeof(ConflictScannerPerfHelper), nameof(ConflictEngine_EnsureBuilt_Postfix));
                    harmony.Patch(ensureBuiltMethod, prefix: new HarmonyMethod(ebPrefix), postfix: new HarmonyMethod(ebPostfix));
                }

                Type? modType = conflictScannerAssembly.GetType("ConflictScanner.ConflictScannerMod", throwOnError: false);
                if (modType != null)
                {
                    MethodInfo? reportMethod = AccessTools.Method(modType, "Report");
                    if (reportMethod != null)
                    {
                        MethodInfo repPrefix = AccessTools.Method(typeof(ConflictScannerPerfHelper), nameof(ConflictScannerMod_Report_Prefix));
                        harmony.Patch(reportMethod, prefix: new HarmonyMethod(repPrefix));
                    }
                }

                log?.Log("Bound ConflictScanner.ConflictEngine dedup & memoization patches");
            }
            catch (Exception ex)
            {
                log?.Warning($"[ConflictScannerPerfHelper] Failed to bind ConflictEngine: {ex.Message}");
                ModLogger.Warn($"[ConflictScannerPerfHelper] Failed to bind ConflictEngine: {ex.Message}");
            }
        }

        internal static void PrewarmConflictEngine()
        {
            if (!_bound || _ensureBuiltFn == null)
            {
                return;
            }
            try
            {
                if (!_hasCompletedAtLeastOneBuild || !HasValidCachedBuildForCurrentEnv())
                {
                    _ensureBuiltFn(false);
                }
            }
            catch (Exception ex)
            {
                ModLogger.Debug($"[ConflictScannerPerfHelper] PrewarmConflictEngine warning: {ex.Message}");
            }
        }

        internal static string ComputeModScanSignature()
        {
            SigBuilder.Length = 0;
            List<LoadedMod>? mods = ModLoader.Mods;
            SigBuilder.Append(mods != null ? mods.Count : 0).Append('|');

            if (mods != null)
            {
                for (int i = 0; i < mods.Count; i++)
                {
                    LoadedMod m = mods[i];
                    if (m == null)
                    {
                        SigBuilder.Append("null;");
                        continue;
                    }
                    string id = m.Manifest?.ID ?? string.Empty;
                    string ver = m.Manifest?.ModVersion ?? string.Empty;
                    bool loadedEnabled = m.IsEnabled;
                    bool persistedEnabled = !string.IsNullOrEmpty(id) && ModLoader.IsModEnabled(id);
                    SigBuilder.Append(id)
                        .Append(':')
                        .Append(ver)
                        .Append(':')
                        .Append(loadedEnabled ? '1' : '0')
                        .Append(':')
                        .Append(persistedEnabled ? '1' : '0')
                        .Append(':')
                        .Append(m.Assembly != null ? '1' : '0')
                        .Append(':')
                        .Append(string.IsNullOrEmpty(m.LoadError) ? '0' : '1')
                        .Append(';');
                }
            }

            return SigBuilder.ToString();
        }

        private static bool HasValidCachedBuildForCurrentEnv()
        {
            if (!_hasCompletedAtLeastOneBuild || string.IsNullOrEmpty(_lastBuiltModSignature))
            {
                return false;
            }
            return string.Equals(ComputeModScanSignature(), _lastBuiltModSignature, StringComparison.Ordinal);
        }

        public static bool ConflictScannerMod_Report_Prefix()
        {
            if (!ModFeatureConfig.EnableConflictScannerCache || !ModFeatureConfig.IsConflictScannerModEnabled()) return true;
            if (_hasReportedForCurrentEnv && HasValidCachedBuildForCurrentEnv())
            {
                // 当前模组环境签名已上报且无变动，跳过重复打印 "Scan: 53 DLL(s) read"
                return false;
            }
            _hasReportedForCurrentEnv = true;
            return true;
        }

        public static bool ConflictEngine_Invalidate_Prefix()
        {
            if (!ModFeatureConfig.EnableConflictScannerCache || !ModFeatureConfig.IsConflictScannerModEnabled()) return true;
            if (HasValidCachedBuildForCurrentEnv())
            {
                // 当前模组环境签名未变（启用状态与版本未变），直接跳过清空已有冲突分析结果，杜绝重复扫描！
                return false;
            }
            _hasCompletedAtLeastOneBuild = false;
            _hasReportedForCurrentEnv = false;
            _lastBuiltModSignature = null;
            return true;
        }

        public static bool ConflictEngine_EnsureBuilt_Prefix()
        {
            if (!ModFeatureConfig.EnableConflictScannerCache || !ModFeatureConfig.IsConflictScannerModEnabled()) return true;
            if (HasValidCachedBuildForCurrentEnv())
            {
                // 当前模组环境签名未变，直接命中缓存跳过 53-DLL 耗时重扫！
                return false;
            }
            return true;
        }

        public static void ConflictEngine_EnsureBuilt_Postfix()
        {
            _hasCompletedAtLeastOneBuild = true;
            _lastBuiltModSignature = ComputeModScanSignature();
        }
    }
}
