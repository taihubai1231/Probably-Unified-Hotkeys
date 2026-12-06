#nullable enable
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Reflection;
using System.Text;
using HarmonyLib;
using UnityEngine;

namespace ProbablyUnifiedHotkeys
{
    /// <summary>
    /// 全覆盖模组设置与快捷键扫描聚合器
    /// </summary>
    public static class ModOptionScanner
    {
        private static readonly HashSet<string> ExactHotkeyTokens = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "Key", "Hotkey", "Hotkeys", "Shortcut", "Shortcuts", "Keybind", "Keybinds", "Keybinding",
            "Bind", "ToggleKey", "OpenKey", "TriggerKey", "KeyCode", "InputKey", "QuickKey", "FastKey",
            "Btn", "ButtonKey", "Mapping", "KeyMapping", "Accelerator", "ActivationKey", "MenuKey",
            "PanelKey", "UiKey", "ActionKey", "InteractKey", "ConfirmKey", "CancelKey", "ResetKey",
            "SortKey", "HoldKey", "PressKey"
        };

        private static readonly HashSet<string> ExcludedNonHotkeyIntTokens = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "Count", "Max", "Min", "Size", "Width", "Height", "Delay", "Interval", "Cooldown",
            "Duration", "Speed", "Scale", "Alpha", "Opacity", "Port", "Index", "Page", "Slot",
            "Limit", "Amount", "Price", "Rate", "Percent", "Percentage", "Level", "Day", "Days", "Step",
            "Radius", "Distance", "Font", "FontSize", "IconSize", "Threshold", "Volume", "Weight",
            "Multiplier", "Factor", "Offset", "Padding", "Margin", "Spacing", "Rows", "Cols", "Columns",
            "PerPage", "PageSize", "Seconds", "Minutes", "Hours", "Ms", "Retry", "Retries", "Timeout",
            "SlotCount", "Capacity", "Quality", "MaxItems",
            "Period", "Periods", "Week", "Weeks", "Cycle", "Cycles", "Gap", "Gaps",
            "Cap", "Caps", "Markup", "Budget", "Credits", "Ratio", "Chance", "Probability"
        };

        private static readonly string[] ChineseHotkeyKeywords =
        {
            "按键", "快捷键", "热键", "键位"
        };

        private static readonly string[] ExcludedNonHotkeyKeywords =
        {
            "keyword", "keycard", "key_card", "关键词", "关键字", "门禁卡", "房卡"
        };

        private static readonly FieldInfo? ModConfigConfigsField = AccessTools.Field(typeof(ModConfig), "configs");
        private static readonly MethodInfo? ApplyBoxedMethod = AccessTools.Method(typeof(ConfigEntry), "ApplyBoxed", new Type[] { typeof(object) });
        private static readonly Func<ConfigEntry, object, bool>? ApplyBoxedDelegate =
            ApplyBoxedMethod != null ? CreateOpenDelegate<Func<ConfigEntry, object, bool>>(ApplyBoxedMethod) : null;

        private static T? CreateOpenDelegate<T>(MethodInfo? method) where T : Delegate
        {
            if (method == null) return null;
            try
            {
                return (T)Delegate.CreateDelegate(typeof(T), method);
            }
            catch (Exception ex)
            {
                ModLogger.Debug($"CreateOpenDelegate failed: {ex.Message}");
                return null;
            }
        }

        private static readonly Assembly VanillaAssembly = typeof(GameOptionRegistry).Assembly;
        private static readonly Assembly SelfAssembly = typeof(ModOptionScanner).Assembly;
        private static readonly Dictionary<Assembly, bool> SystemOrEngineAsmCache = new Dictionary<Assembly, bool>();

        // 会话级首次启动快照，确保所有无显式默认值的模组条目都能拥有稳定的“恢复”目标
        private static readonly Dictionary<string, KeyCode> InitialKeySnapshots = new Dictionary<string, KeyCode>(StringComparer.Ordinal);
        private static readonly Dictionary<string, KeyModifierMask> InitialModifierSnapshots = new Dictionary<string, KeyModifierMask>(StringComparer.Ordinal);
        private static readonly Dictionary<string, bool> InitialBoolSnapshots = new Dictionary<string, bool>(StringComparer.Ordinal);
        private static readonly Dictionary<string, float> InitialFloatSnapshots = new Dictionary<string, float>(StringComparer.Ordinal);
        private static readonly Dictionary<string, int> InitialIndexSnapshots = new Dictionary<string, int>(StringComparer.Ordinal);
        private static readonly Dictionary<string, string> InitialStringSnapshots = new Dictionary<string, string>(StringComparer.Ordinal);

        private static readonly HashSet<string> LoggedDegradedMods = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        internal static void MarkDegradedEntry(string? modId, string? entryKey, string context, Exception ex)
        {
            ModCatalogCache.HasDegradedEntries = true;
            string safeModId = !string.IsNullOrEmpty(modId) ? modId! : "unknown_mod";
            string logKey = safeModId + ":" + context;
            lock (LoggedDegradedMods)
            {
                if (LoggedDegradedMods.Add(logKey))
                {
                    ModLogger.Warn($"Degraded entry in mod '{safeModId}' (entry: '{entryKey}', context: '{context}'): {ex.Message}");
                }
                else
                {
                    ModLogger.Debug($"Degraded entry in mod '{safeModId}' (entry: '{entryKey}', context: '{context}'): {ex.Message}");
                }
            }
        }

        public static string SafeInvokeString(Func<string>? getter, string fallback, string? modId = null, string? entryKey = null, string context = "StringGetter")
        {
            if (getter == null) return fallback;
            try
            {
                string? result = getter();
                return result ?? fallback;
            }
            catch (Exception ex)
            {
                MarkDegradedEntry(modId, entryKey, context, ex);
                return fallback;
            }
        }

        public static object? SafeGetBoxedValue(ConfigEntry? entry, string? modId = null)
        {
            if (entry == null) return null;
            try
            {
                return entry.BoxedValue;
            }
            catch (Exception ex)
            {
                MarkDegradedEntry(modId, entry.Key, "BoxedValue", ex);
                return null;
            }
        }

        public static object? SafeGetBoxedDefault(ConfigEntry? entry, string? modId = null)
        {
            if (entry == null) return null;
            try
            {
                return entry.BoxedDefault;
            }
            catch (Exception ex)
            {
                MarkDegradedEntry(modId, entry.Key, "BoxedDefault", ex);
                return null;
            }
        }

        public static string[]? SafeGetChoices(ConfigEntry? entry, string? modId = null)
        {
            if (entry == null) return null;
            try
            {
                return entry.Choices;
            }
            catch (Exception ex)
            {
                MarkDegradedEntry(modId, entry.Key, "Choices", ex);
                return null;
            }
        }

        private static bool IsLegacySelfModId(string? modId)
        {
            return string.Equals(modId, "allow_unbind_key", StringComparison.OrdinalIgnoreCase);
        }

        private static bool IsSelfModId(string? modId)
        {
            return string.Equals(modId, BilingualText.ModId, StringComparison.OrdinalIgnoreCase) ||
                   IsLegacySelfModId(modId);
        }

        private static bool IsSystemOrEngineAssembly(Assembly asm)
        {
            if (SystemOrEngineAsmCache.TryGetValue(asm, out bool cached))
            {
                return cached;
            }

            string name = asm.GetName().Name ?? string.Empty;
            bool result = name.StartsWith("System", StringComparison.OrdinalIgnoreCase) ||
                          name.StartsWith("mscorlib", StringComparison.OrdinalIgnoreCase) ||
                          name.StartsWith("netstandard", StringComparison.OrdinalIgnoreCase) ||
                          name.StartsWith("Unity", StringComparison.OrdinalIgnoreCase) ||
                          name.StartsWith("Mono.", StringComparison.OrdinalIgnoreCase);
            SystemOrEngineAsmCache[asm] = result;
            return result;
        }

        private static Assembly? CheckDelegateExternalAssembly(Delegate? d)
        {
            if (d == null) return null;
            var asm = d.Method?.DeclaringType?.Assembly;
            if (asm != null && asm != VanillaAssembly && !IsSystemOrEngineAssembly(asm))
            {
                return asm;
            }
            if (d.Target != null)
            {
                var targetAsm = d.Target.GetType().Assembly;
                if (targetAsm != null && targetAsm != VanillaAssembly && !IsSystemOrEngineAssembly(targetAsm))
                {
                    return targetAsm;
                }
            }
            return null;
        }

        /// <summary>
        /// 检测 GameOptionRegistry 条目委托是否归属于第三方外部程序集（防止无 source 注册的模组逃逸到原版设置页）
        /// </summary>
        public static Assembly? GetEntryExternalAssembly(GameOptionRegistry.Entry? entry)
        {
            if (entry == null) return null;

            return CheckDelegateExternalAssembly(entry.getKey)
                ?? CheckDelegateExternalAssembly(entry.setKey)
                ?? CheckDelegateExternalAssembly(entry.getBool)
                ?? CheckDelegateExternalAssembly(entry.setBool)
                ?? CheckDelegateExternalAssembly(entry.getFloat)
                ?? CheckDelegateExternalAssembly(entry.setFloat)
                ?? CheckDelegateExternalAssembly(entry.getIndex)
                ?? CheckDelegateExternalAssembly(entry.setIndex)
                ?? CheckDelegateExternalAssembly(entry.label)
                ?? CheckDelegateExternalAssembly(entry.tooltip)
                ?? CheckDelegateExternalAssembly(entry.options)
                ?? CheckDelegateExternalAssembly(entry.valueText)
                ?? CheckDelegateExternalAssembly(entry.interactable)
                ?? CheckDelegateExternalAssembly(entry.overrideOptions);
        }

        private static readonly HashSet<string> VanillaKeybindWhitelist = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "rotate_cw", "rotate_ccw", "flip_item", "reset_orientation", "trash_item",
            "quick_move_inventory", "quick_move_showcase", "quick_move_storage",
            "open_options", "control_hints", "advance_dialogue", "pin_mode",
            "sort_menu", "call_next_customer", "menu_back", "secondary_click",
            "flip_item_alt"
        };

        /// <summary>
        /// 判断一个 GameOptionRegistry 条目是否为纯粹的官方原版设置项
        /// </summary>
        public static bool IsPureVanillaEntry(GameOptionRegistry.Section? section, GameOptionRegistry.Entry? entry)
        {
            if (section == null || entry == null) return false;
            if (!GameOptionRegistry.IsVanillaSection(section.id)) return false;

            if (!string.IsNullOrEmpty(section.source) &&
                !string.Equals(section.source, "vanilla", StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            if (!string.IsNullOrEmpty(entry.source) &&
                !string.Equals(entry.source, "vanilla", StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            if (GetEntryExternalAssembly(entry) != null)
            {
                return false;
            }

            // 原版按键白名单校验：防第三方模组通过 KeyBindHelper.Define 伪装成原版闭包注入
            if (entry.kind == GameOptionRegistry.Kind.KeyBind ||
                string.Equals(section.id, GameOptionRegistry.SECTION_KEYBIND, StringComparison.OrdinalIgnoreCase))
            {
                string keyId = entry.id ?? string.Empty;
                if (keyId.StartsWith("key_", StringComparison.OrdinalIgnoreCase))
                {
                    keyId = keyId.Substring(4);
                }
                bool isVanillaKey = VanillaKeybindWhitelist.Contains(keyId) ||
                                    keyId.StartsWith("toolbox_slot_", StringComparison.OrdinalIgnoreCase);
                if (!isVanillaKey)
                {
                    return false;
                }
            }

            return true;
        }

        internal static bool IsPureVanillaEntryPublic(GameOptionRegistry.Section sec, GameOptionRegistry.Entry entry)
            => IsPureVanillaEntry(sec, entry);

        public static void SetEntryBoxed(ConfigEntry entry, object value)
        {
            try
            {
                if (ApplyBoxedDelegate != null) ApplyBoxedDelegate(entry, value);
                else ApplyBoxedMethod?.Invoke(entry, new object[] { value });
                if (!PrefsStorage.UseInMemoryPrefsForTests)
                {
                    entry.Config?.Save();
                }
            }
            catch (Exception ex)
            {
                ModLogger.Warn($"Error setting config entry {entry.Key}: {ex.Message}");
            }
        }

        public static void ResetEntryToDefault(ConfigEntry entry)
        {
            try
            {
                if (entry.BoxedDefault != null)
                {
                    if (ApplyBoxedDelegate != null) ApplyBoxedDelegate(entry, entry.BoxedDefault);
                    else ApplyBoxedMethod?.Invoke(entry, new object[] { entry.BoxedDefault });
                    if (!PrefsStorage.UseInMemoryPrefsForTests)
                {
                    entry.Config?.Save();
                }
                }
            }
            catch (Exception ex)
            {
                ModLogger.Warn($"Error resetting config entry {entry.Key}: {ex.Message}");
            }
        }

        /// <summary>
        /// 获取当前内存中已注册的 ModConfig 数量（供轻量环境指纹感知“野 ID”或懒加载配置变动）
        /// </summary>
        internal static int GetRegisteredModConfigCount()
        {
            var dict = TryGetAllModConfigs();
            return dict != null ? dict.Count : 0;
        }

        private static Dictionary<string, ModConfig>? TryGetAllModConfigs()
        {
            try
            {
                return ModConfigConfigsField?.GetValue(null) as Dictionary<string, ModConfig>;
            }
            catch (Exception ex)
            {
                ModLogger.Debug($"TryGetAllModConfigs exception: {ex.Message}");
                return null;
            }
        }

        internal static string GetCanonicalConfigId(string fallbackModId, ConfigEntry entry)
        {
            string? cfgModId = entry?.Config?.ModId;
            string modPrefix = !string.IsNullOrEmpty(cfgModId) ? cfgModId! : fallbackModId;
            return $"{modPrefix}.{entry?.Key}";
        }

        /// <summary>
        /// 扫描全量已启用模组，构建设置树
        /// </summary>
        public static List<ModOptionGroup> ScanAll(out List<ModHotkeyEntry> allHotkeysForConflict)
        {
            return ScanAll(out allHotkeysForConflict, out _);
        }

        /// <summary>
        /// 扫描全量已启用模组，构建设置树并输出详尽的扫描诊断报告（0 安全警告）
        /// </summary>
        public static List<ModOptionGroup> ScanAll(out List<ModHotkeyEntry> allHotkeysForConflict, out ModScanReport scanReport)
        {
            ModCatalogCache.HasDegradedEntries = false;
            lock (LoggedDegradedMods)
            {
                LoggedDegradedMods.Clear();
            }

            ComboKeyStore.EnsureLoaded();
            using var _bypass = ComboKeyStore.EnterBypass();
            var groups = new List<ModOptionGroup>();
            scanReport = new ModScanReport();

            var managedStringIds = new List<string>(32);
            var managedIntIds = new List<string>(16);
            var matchedConfigsByGroupId = new Dictionary<string, List<ModConfig>>(StringComparer.OrdinalIgnoreCase);
            var candidatesByGroupId = new Dictionary<string, List<DiagnosticCandidateEntry>>(StringComparer.OrdinalIgnoreCase);
            var registryMatchedModIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var adapterMatchedModIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var consumedConfigIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var unmatchedWildConfigs = new List<ModConfig>();

            // 1. 优先扫描已加载模组的标准 ModConfig（含完整 BoxedDefault 默认值与取值范围）
            BilingualText.EnsureRegistered();
            ModFeatureConfig.EnsureRegistered();
            ComboKeyStore.ClearInputKeyRemaps();
            KnownModAdapters.EnsureLazyModConfigsInitialized();
            List<LoadedMod>? loadedMods = null;
            try
            {
                loadedMods = ModLoader.Mods;
            }
            catch (Exception ex)
            {
                ModLogger.Debug($"ModLoader.Mods access failed: {ex.Message}");
                loadedMods = null;
            }

            var enabledLoadedMods = new List<LoadedMod>();
            var enabledModById = new Dictionary<string, LoadedMod>(StringComparer.OrdinalIgnoreCase);

            if (loadedMods != null)
            {
                foreach (var mod in loadedMods)
                {
                    if (mod == null || mod.Manifest == null) continue;
                    try
                    {
                        string modId = mod.Manifest.ID;
                        if (IsLegacySelfModId(modId)) continue;

                        bool isEnabled = IsLoadedModActive(mod, modId);
                        if (isEnabled)
                        {
                            enabledLoadedMods.Add(mod);
                            if (!string.IsNullOrEmpty(modId) && !enabledModById.ContainsKey(modId))
                            {
                                enabledModById[modId] = mod;
                            }
                        }

                        ModConfig? config = ModConfig.Find(modId);
                        if (config == null || !config.HasEntries) continue;

                        consumedConfigIds.Add(modId);
                        string displayName = string.IsNullOrEmpty(mod.Manifest.Name) ? modId : mod.Manifest.Name;
                        var group = GetOrCreateGroup(groups, modId, displayName);
                        ScanModConfigIntoGroup(
                            group,
                            config,
                            matchedConfigsByGroupId,
                            candidatesByGroupId,
                            managedStringIds,
                            managedIntIds,
                            mod
                        );
                    }
                    catch (Exception ex)
                    {
                        MarkDegradedEntry(mod.Manifest?.ID, null, "ScanAll.LoadedMod", ex);
                    }
                }
            }

            // 1B. 打捞所有未按 Manifest.ID 命名注册的“野 ID” ModConfig（如 AI 随手写成 ModConfig.For("my_mod_cfg")）
            var allConfigs = TryGetAllModConfigs();
            if (allConfigs != null)
            {
                foreach (var kvp in allConfigs)
                {
                    try
                    {
                        string cfgId = kvp.Key;
                        ModConfig config = kvp.Value;
                        if (string.IsNullOrEmpty(cfgId) || config == null || !config.HasEntries) continue;
                        if (IsLegacySelfModId(cfgId) || consumedConfigIds.Contains(cfgId)) continue;

                        consumedConfigIds.Add(cfgId);

                        LoadedMod? ownerMod = TryMatchWildConfigToLoadedMod(cfgId, enabledLoadedMods, matchedConfigsByGroupId);
                        if (ownerMod != null && ownerMod.Manifest != null)
                        {
                            string ownerId = ownerMod.Manifest.ID;
                            string displayName = string.IsNullOrEmpty(ownerMod.Manifest.Name) ? ownerId : ownerMod.Manifest.Name;
                            var group = GetOrCreateGroup(groups, ownerId, displayName);
                            if (!string.Equals(group.ModId, cfgId, StringComparison.OrdinalIgnoreCase) &&
                                !group.ExtraNotifyModIds.Any(id => string.Equals(id, cfgId, StringComparison.OrdinalIgnoreCase)))
                            {
                                group.ExtraNotifyModIds.Add(cfgId);
                            }
                            ScanModConfigIntoGroup(
                                group,
                                config,
                                matchedConfigsByGroupId,
                                candidatesByGroupId,
                                managedStringIds,
                                managedIntIds,
                                ownerMod
                            );
                        }
                        else
                        {
                            bool isSelfCfg = string.Equals(cfgId, BilingualText.ModId, StringComparison.OrdinalIgnoreCase);
                            string fallbackName = isSelfCfg ? BilingualText.OwnDisplayName : cfgId;
                            var group = GetOrCreateGroup(groups, cfgId, fallbackName);
                            if (!isSelfCfg)
                            {
                                unmatchedWildConfigs.Add(config);
                            }
                            ScanModConfigIntoGroup(
                                group,
                                config,
                                matchedConfigsByGroupId,
                                candidatesByGroupId,
                                managedStringIds,
                                managedIntIds,
                                null
                            );
                        }
                    }
                    catch (Exception ex)
                    {
                        MarkDegradedEntry(kvp.Key, null, "ScanAll.WildConfig", ex);
                    }
                }
            }

            // 2. 全面扫描 GameOptionRegistry 中的所有第三方模组配置与快捷键（含未指定 source 的外部程序集条目）
            ScanGameOptionRegistryModEntries(groups, registryMatchedModIds);

            // 3. 记录已被覆盖的模组（针对未走 GameOptionRegistry / ModConfig 的旧版独立适配器做兜底补充）
            var handledAdapterIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var g in groups)
            {
                if (g.Hotkeys.Count > 0)
                {
                    handledAdapterIds.Add(g.ModId);
                }
            }

            var extraAdapterGroups = new List<ModOptionGroup>();
            try
            {
                KnownModAdapters.TryAdaptKnownMods(extraAdapterGroups, handledAdapterIds);
            }
            catch (Exception ex)
            {
                ModLogger.Warn($"KnownModAdapters.TryAdaptKnownMods failed: {ex.Message}");
            }

            foreach (var extra in extraAdapterGroups)
            {
                adapterMatchedModIds.Add(extra.ModId);
                var existing = groups.FirstOrDefault(g => string.Equals(g.ModId, extra.ModId, StringComparison.OrdinalIgnoreCase));
                if (existing == null)
                {
                    groups.Add(extra);
                }
                else
                {
                    foreach (var hk in extra.Hotkeys)
                    {
                        if (!ContainsHotkey(existing, hk.Id, hk.DisplayName, hk.Section))
                        {
                            existing.Hotkeys.Add(hk);
                        }
                    }
                    foreach (var gen in extra.GeneralSettings)
                    {
                        if (!ContainsGeneral(existing, gen.Id, gen.DisplayName, gen.Section))
                        {
                            existing.GeneralSettings.Add(gen);
                        }
                    }
                }
            }

            // 3B. 对已走 ModConfig 但存在额外硬编码快捷键或运行时状态同步需求的模组执行补充适配
            try
            {
                var enabledModIdSet = new HashSet<string>(enabledModById.Keys, StringComparer.OrdinalIgnoreCase);
                KnownModAdapters.ApplySupplementalModAdaptations(groups, enabledModIdSet, adapterMatchedModIds);
            }
            catch (Exception ex)
            {
                ModLogger.Warn($"KnownModAdapters.ApplySupplementalModAdaptations failed: {ex.Message}");
            }

            // 3C. 自动探测（DseCecil 静态 IL + ModData / 模组文件配置）补充无官方接口模组热键并接入运行时改键接管
            var probedByModId = ProbeReadOnlyHotkeysIntoGroups(enabledLoadedMods, groups);

            // 注册运行时需要拦截组合键防误触的 string / int ConfigEntry 标识
            ComboKeyStore.RegisterManagedConfigKeyIds(managedStringIds, managedIntIds);

            // 移出无有效配置项的空组
            groups.RemoveAll(g => g.TotalItemCount == 0);

            // 4. 为所有卡片记录启动快照并绑定全覆盖“恢复”操作（确保每张模组卡片都有恢复按钮）
            foreach (var group in groups)
            {
                try
                {
                    foreach (var hk in group.Hotkeys)
                    {
                        try
                        {
                            if (!InitialKeySnapshots.TryGetValue(hk.Id, out KeyCode initKey))
                            {
                                using (ComboKeyStore.EnterBypass())
                                {
                                    initKey = hk.GetKey != null ? hk.GetKey() : KeyCode.None;
                                }
                                InitialKeySnapshots[hk.Id] = initKey;
                            }
                            if (!InitialModifierSnapshots.TryGetValue(hk.Id, out KeyModifierMask initMods))
                            {
                                initMods = hk.GetExternalModifiers != null
                                    ? hk.GetExternalModifiers()
                                    : ComboKeyStore.GetSavedModifiers(hk.Id, initKey);
                                InitialModifierSnapshots[hk.Id] = initMods;
                            }
                            hk.SnapshotKey = initKey;
                            hk.SnapshotModifiers = initMods;
                        }
                        catch (Exception ex)
                        {
                            MarkDegradedEntry(group.ModId, hk.Id, "Snapshot.Hotkey", ex);
                        }
                    }

                    foreach (var gen in group.GeneralSettings)
                    {
                        try
                        {
                            if (gen.Kind == OptionKind.Toggle)
                            {
                                if (!InitialBoolSnapshots.TryGetValue(gen.Id, out bool initBool))
                                {
                                    initBool = gen.GetBool != null && gen.GetBool();
                                    InitialBoolSnapshots[gen.Id] = initBool;
                                }
                                gen.SnapshotBool = initBool;
                            }
                            else if (gen.Kind == OptionKind.Slider)
                            {
                                if (!InitialFloatSnapshots.TryGetValue(gen.Id, out float initFloat))
                                {
                                    initFloat = gen.GetFloat != null ? gen.GetFloat() : gen.Min;
                                    InitialFloatSnapshots[gen.Id] = initFloat;
                                }
                                gen.SnapshotFloat = initFloat;
                            }
                            else if (gen.Kind == OptionKind.Dropdown)
                            {
                                if (!InitialIndexSnapshots.TryGetValue(gen.Id, out int initIndex))
                                {
                                    initIndex = gen.GetIndex != null ? gen.GetIndex() : 0;
                                    InitialIndexSnapshots[gen.Id] = initIndex;
                                }
                                gen.SnapshotIndex = initIndex;
                            }
                            else if (gen.Kind == OptionKind.Input && !gen.IsReadOnlyInfo)
                            {
                                if (!InitialStringSnapshots.TryGetValue(gen.Id, out string? initStr))
                                {
                                    initStr = gen.GetString != null ? (gen.GetString() ?? string.Empty) : string.Empty;
                                    InitialStringSnapshots[gen.Id] = initStr;
                                }
                                gen.SnapshotString = initStr;
                            }
                        }
                        catch (Exception ex)
                        {
                            MarkDegradedEntry(group.ModId, gen.Id, "Snapshot.General", ex);
                        }
                    }

                    List<ModConfig>? groupConfigs = null;
                    if (matchedConfigsByGroupId.TryGetValue(group.ModId, out var foundCfgs) && foundCfgs.Count > 0)
                    {
                        groupConfigs = foundCfgs;
                    }
                    else
                    {
                        ModConfig? fallbackCfg = ModConfig.Find(group.ModId);
                        if (fallbackCfg != null && fallbackCfg.HasEntries)
                        {
                            groupConfigs = new List<ModConfig>(1) { fallbackCfg };
                        }
                    }

                    var capturedGroup = group;
                    capturedGroup.ResetToDefaultsAction = () =>
                    {
                        try
                        {
                            if (groupConfigs != null)
                            {
                                foreach (var cfg in groupConfigs)
                                {
                                    if (cfg != null && cfg.HasEntries)
                                    {
                                        cfg.ResetToDefaults();
                                        cfg.Save();
                                    }
                                }
                            }

                            foreach (var hk in capturedGroup.Hotkeys)
                            {
                                hk.HasPendingChange = false;
                                hk.PendingModifiers = hk.ResetTargetModifiers;
                                hk.PendingKey = hk.ResetTargetKey;
                                ComboKeyStore.SetExplicitlyUnbound(hk.Id, hk.ResetTargetKey == KeyCode.None);
                                if (hk.SetCombo != null)
                                {
                                    hk.SetCombo(hk.ResetTargetModifiers, hk.ResetTargetKey);
                                    ComboKeyStore.SetSavedCombo(hk.Id, KeyModifierMask.None, KeyCode.None);
                                }
                                else
                                {
                                    hk.SetKey?.Invoke(hk.ResetTargetKey);
                                    ComboKeyStore.SetSavedCombo(hk.Id, hk.ResetTargetModifiers, hk.ResetTargetKey);
                                }
                            }
                            ComboKeyStore.Save();

                            bool hasAnyConfig = groupConfigs != null && groupConfigs.Count > 0;
                            foreach (var gen in capturedGroup.GeneralSettings)
                            {
                                gen.PendingBool = null;
                                gen.PendingFloat = null;
                                gen.PendingIndex = null;
                                gen.PendingString = null;
                                if (!hasAnyConfig || gen.ResetToDefault == null)
                                {
                                    gen.ResetToSnapshot();
                                }
                            }
                        }
                        catch (Exception ex)
                        {
                            ModLogger.Warn($"ResetToDefaultsAction exception for group '{capturedGroup.ModId}': {ex.Message}");
                        }
                    };
                }
                catch (Exception ex)
                {
                    ModLogger.Warn($"Snapshot processing error for group '{group.ModId}': {ex.Message}");
                }
            }

            // 5B. 计算各模组的加载序号与最近启用序号（零权限合规维护）
            var enabledModIdList = enabledLoadedMods.Select(m => m.Manifest?.ID ?? string.Empty).Where(id => !string.IsNullOrEmpty(id));
            var recentRanks = ComboKeyStore.UpdateAndGetRecentEnabledRanks(enabledModIdList);
            for (int i = 0; i < groups.Count; i++)
            {
                var g = groups[i];
                if (recentRanks.TryGetValue(g.ModId, out int r))
                {
                    g.RecentEnabledRank = r;
                }
                if (loadedMods != null)
                {
                    int lmIdx = loadedMods.FindIndex(m => m?.Manifest != null && string.Equals(m.Manifest.ID, g.ModId, StringComparison.OrdinalIgnoreCase));
                    g.LoadOrderIndex = lmIdx >= 0 ? lmIdx : (1000 + i);
                }
                else
                {
                    g.LoadOrderIndex = i;
                }
            }

            // 6. 执行模组卡片排序（支持多维模式与拖拽自由排序，并严格支持置顶本模组卡片协同）
            ComboKeyStore.SortModOptionGroups(groups, ModFeatureConfig.CardSortMode);

            // 7. 汇总全量快捷键用于全局冲突检测与组合键运行时路由表（原版 + 所有可改模组 + 探测接管热键）
            allHotkeysForConflict = new List<ModHotkeyEntry>();
            allHotkeysForConflict.AddRange(GetVanillaKeybinds());
            foreach (var g in groups)
            {
                allHotkeysForConflict.AddRange(g.Hotkeys);
            }
            ComboKeyStore.RebuildRuntimeLookup(allHotkeysForConflict);
            ComboKeyStore.RebuildConflictingOwnership(allHotkeysForConflict);
            foreach (var g in groups)
            {
                if (g.ReadOnlyProbedHotkeys.Count > 0)
                {
                    allHotkeysForConflict.AddRange(g.ReadOnlyProbedHotkeys);
                }
            }

            // 8. 构建全量模组扫描与疑难项诊断报告
            scanReport = BuildModScanReport(
                groups,
                enabledLoadedMods,
                matchedConfigsByGroupId,
                candidatesByGroupId,
                registryMatchedModIds,
                adapterMatchedModIds,
                unmatchedWildConfigs,
                probedByModId
            );

            return groups;
        }

        private static Dictionary<string, List<ModHotkeyEntry>> ProbeReadOnlyHotkeysIntoGroups(
            List<LoadedMod> enabledLoadedMods,
            List<ModOptionGroup> groups)
        {
            var result = new Dictionary<string, List<ModHotkeyEntry>>(StringComparer.OrdinalIgnoreCase);
            if (!ModFeatureConfig.EnableDllProbe)
            {
                return result;
            }

            var groupById = new Dictionary<string, ModOptionGroup>(groups.Count, StringComparer.OrdinalIgnoreCase);
            foreach (var g in groups)
            {
                if (!string.IsNullOrEmpty(g.ModId) && !groupById.ContainsKey(g.ModId))
                {
                    groupById[g.ModId] = g;
                }
            }

            foreach (var mod in enabledLoadedMods)
            {
                if (mod?.Manifest == null || string.IsNullOrEmpty(mod.Manifest.ID)) continue;
                string modId = mod.Manifest.ID;
                if (IsSelfModId(modId)) continue;

                List<ProbedKeyRecord> rawRecords;
                try
                {
                    rawRecords = DllKeyProbe.ProbeMod(mod);
                }
                catch (Exception ex)
                {
                    ModLogger.Warn($"ProbeMod failed for '{modId}': {ex.Message}");
                    continue;
                }

                if (rawRecords.Count == 0) continue;

                groupById.TryGetValue(modId, out var existingGroup);
                var filteredEntries = new List<ModHotkeyEntry>();
                foreach (var rec in rawRecords)
                {
                    if (ShouldSuppressProbedRecord(modId, rec, existingGroup))
                    {
                        continue;
                    }
                    filteredEntries.Add(DllKeyProbe.ToReadOnlyHotkeyEntry(mod, rec));
                }

                if (filteredEntries.Count == 0) continue;

                result[modId] = filteredEntries;

                if (existingGroup == null)
                {
                    string disp = string.IsNullOrEmpty(mod.Manifest.Name) ? modId : mod.Manifest.Name;
                    existingGroup = GetOrCreateGroup(groups, modId, disp);
                    groupById[modId] = existingGroup;
                }

                // 将探测到的按键直接并入主设置面板的可改键列表（通过底层 Input 拦截实时接管改键）
                foreach (var probedHk in filteredEntries)
                {
                    if (!ContainsHotkey(existingGroup, probedHk.Id, probedHk.DisplayName, probedHk.Section))
                    {
                        existingGroup.Hotkeys.Add(probedHk);
                    }
                }
            }

            return result;
        }

        private static bool ShouldSuppressProbedRecord(string modId, ProbedKeyRecord rec, ModOptionGroup? existingGroup)
        {
            if (existingGroup != null)
            {
                var probedCombo = new KeyCombo(rec.Modifiers, rec.Key);
                foreach (var hk in existingGroup.Hotkeys)
                {
                    if (hk.EffectiveCombo.Equals(probedCombo) ||
                        (hk.DefaultKey == rec.Key && hk.DefaultModifiers == rec.Modifiers))
                    {
                        return true;
                    }
                    if (!string.IsNullOrEmpty(hk.RawOptionId) &&
                        rec.SourceDetail.IndexOf(hk.RawOptionId, StringComparison.OrdinalIgnoreCase) >= 0)
                    {
                        return true;
                    }
                }
            }

            // 已知已由专属适配器或官方渠道接管的私有宿主热键字段不再重复展示
            if (string.Equals(modId, "conflict_scanner", StringComparison.OrdinalIgnoreCase) &&
                string.Equals(rec.PlayerPrefsKey, "conflict_scanner.report_key", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
            if (string.Equals(modId, "probablystolen.trainer", StringComparison.OrdinalIgnoreCase) &&
                rec.SourceDetail.IndexOf("_toggleKey", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                return true;
            }
            if (string.Equals(modId, "hollow.clientdemandhighlight", StringComparison.OrdinalIgnoreCase) &&
                string.Equals(rec.PlayerPrefsKey, "ClientDemandHighlight.hotkey", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
            if (string.Equals(modId, "nicokobo.speed-up", StringComparison.OrdinalIgnoreCase) &&
                rec.SourceDetail.IndexOf("KeyCombination.IsPressed", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                return true;
            }
            if (string.Equals(modId, "user.realtimeclock", StringComparison.OrdinalIgnoreCase) &&
                (rec.SourceDetail.IndexOf("alarm.txt", StringComparison.OrdinalIgnoreCase) >= 0 ||
                 rec.SourceDetail.IndexOf("OpenKey", StringComparison.OrdinalIgnoreCase) >= 0))
            {
                return true;
            }
            if (string.Equals(modId, "smart_inventory_arrange", StringComparison.OrdinalIgnoreCase) &&
                (rec.SourceDetail.IndexOf("FixedPlacementDrop", StringComparison.OrdinalIgnoreCase) >= 0 ||
                 rec.SourceDetail.IndexOf("UnifiedSettingsGui", StringComparison.OrdinalIgnoreCase) >= 0))
            {
                return true;
            }
            if (string.Equals(modId, "chiqingsan.BetterPerformance", StringComparison.OrdinalIgnoreCase) &&
                rec.SourceDetail.IndexOf("HoverPeek", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                return true;
            }
            if (string.Equals(modId, "precise_group_drag", StringComparison.OrdinalIgnoreCase) &&
                rec.SourceDetail.IndexOf("PreciseGroupDragGate", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                return true;
            }
            if (string.Equals(modId, "item_details", StringComparison.OrdinalIgnoreCase) &&
                rec.SourceDetail.IndexOf("WaterColumns", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                return true;
            }

            return false;
        }

        private static bool IsLoadedModActive(LoadedMod mod, string modId)
        {
            if (mod.IsEnabled) return true;
            try
            {
                return !string.IsNullOrEmpty(modId) && ModLoader.IsModEnabled(modId);
            }
            catch (Exception ex)
            {
                ModLogger.Debug($"IsLoadedModActive check failed for '{modId}': {ex.Message}");
                return mod.IsEnabled;
            }
        }

        private static void ScanModConfigIntoGroup(
            ModOptionGroup group,
            ModConfig config,
            Dictionary<string, List<ModConfig>> matchedConfigsByGroupId,
            Dictionary<string, List<DiagnosticCandidateEntry>> candidatesByGroupId,
            List<string> managedStringIds,
            List<string> managedIntIds,
            LoadedMod? ownerMod = null)
        {
            if (!matchedConfigsByGroupId.TryGetValue(group.ModId, out var cfgList))
            {
                cfgList = new List<ModConfig>(1);
                matchedConfigsByGroupId[group.ModId] = cfgList;
            }
            if (!cfgList.Contains(config))
            {
                cfgList.Add(config);
            }

            if (!candidatesByGroupId.TryGetValue(group.ModId, out var candList))
            {
                candList = new List<DiagnosticCandidateEntry>();
                candidatesByGroupId[group.ModId] = candList;
            }

            foreach (var entry in config.Entries)
            {
                if (entry == null) continue;
                try
                {
                    string entryKey = entry.Key ?? string.Empty;
                    if (string.IsNullOrEmpty(entryKey)) continue;

                    // 若为本模组自身配置且为未启用的 ConflictScanner 缓存项，则直接跳过不生成
                    if (string.Equals(group.ModId, BilingualText.ModId, StringComparison.OrdinalIgnoreCase) &&
                        string.Equals(entryKey, ModFeatureConfig.KeyEnableConflictScannerCache, StringComparison.Ordinal) &&
                        !ModFeatureConfig.IsConflictScannerModEnabled())
                    {
                        continue;
                    }

                    string? invokedLabel = null;
                    bool labelThrew = false;
                    try
                    {
                        invokedLabel = entry.Label?.Invoke();
                    }
                    catch (Exception ex)
                    {
                        labelThrew = true;
                        MarkDegradedEntry(group.ModId, entryKey, "Entry.Label", ex);
                    }

                    string label;
                    if (labelThrew || string.IsNullOrEmpty(invokedLabel) || string.Equals(invokedLabel, entryKey, StringComparison.Ordinal))
                    {
                        if (SectionLocalizer.TryResolveConfigLabelFromModLocalization(ownerMod, entryKey, out var locLabel) && !string.IsNullOrWhiteSpace(locLabel))
                        {
                            label = locLabel;
                        }
                        else
                        {
                            label = !string.IsNullOrEmpty(invokedLabel) ? invokedLabel! : entryKey;
                        }
                    }
                    else
                    {
                        label = invokedLabel!;
                    }

                    string? invokedTip = null;
                    try
                    {
                        invokedTip = entry.Tooltip?.Invoke();
                    }
                    catch (Exception ex)
                    {
                        MarkDegradedEntry(group.ModId, entryKey, "Entry.Tooltip", ex);
                    }

                    string tooltip;
                    if (string.IsNullOrEmpty(invokedTip))
                    {
                        if (SectionLocalizer.TryResolveConfigTooltipFromModLocalization(ownerMod, entryKey, out var locTip) && !string.IsNullOrWhiteSpace(locTip))
                        {
                            tooltip = locTip;
                        }
                        else
                        {
                            tooltip = string.Empty;
                        }
                    }
                    else
                    {
                        tooltip = invokedTip!;
                    }

                    string rawSection = string.Empty;
                    try
                    {
                        rawSection = entry.Section ?? string.Empty;
                    }
                    catch (Exception ex)
                    {
                        MarkDegradedEntry(group.ModId, entryKey, "Entry.Section", ex);
                    }

                    string sectionLabel = FormatModSectionLabel(rawSection, ownerMod, group.ModId);
                    string canonicalId = GetCanonicalConfigId(group.ModId, entry);
                    bool isForced = ComboKeyStore.IsForcedHotkey(canonicalId);

                    if (!isForced && IsInternalHiddenConfigEntry(group.ModId, entryKey))
                    {
                        continue;
                    }

                    bool isHotkey = false;
                    bool isGeneral = false;
                    bool dropped = false;

                    if (IsHotkeyEntry(entry, canonicalId))
                    {
                        var hotkey = CreateHotkeyFromConfigEntry(group, entry, canonicalId, label, tooltip, rawSection, sectionLabel);
                        if (hotkey != null)
                        {
                            if (!ContainsHotkey(group, hotkey.Id, hotkey.DisplayName, hotkey.Section))
                            {
                                group.Hotkeys.Add(hotkey);
                            }
                            isHotkey = true;
                            if (entry.ValueType == typeof(string))
                            {
                                managedStringIds.Add(canonicalId);
                            }
                            else if (entry.ValueType == typeof(int))
                            {
                                managedIntIds.Add(canonicalId);
                            }
                        }
                    }
                    else
                    {
                        if (!isForced && ComboKeyStore.IsExplicitlyUnbound(canonicalId))
                        {
                            ComboKeyStore.SetExplicitlyUnbound(canonicalId, false);
                        }

                        var general = CreateGeneralFromConfigEntry(group, entry, label, tooltip, rawSection, sectionLabel);
                        if (general != null)
                        {
                            if (!ContainsGeneral(group, general.Id, general.DisplayName, general.Section))
                            {
                                group.GeneralSettings.Add(general);
                            }
                            isGeneral = true;
                        }
                        else
                        {
                            dropped = true;
                        }
                    }

                    // 收集潜在可转为按键的候选/被丢弃/已强转条目（用于诊断面板人工纠偏）
                    bool isOwnLanguageEntry = string.Equals(group.ModId, BilingualText.ModId, StringComparison.OrdinalIgnoreCase) &&
                                              string.Equals(entryKey, BilingualText.LanguageConfigKey, StringComparison.Ordinal);
                    bool isReadOnlyTip = IsReadOnlyInfoConfigEntry(group.ModId, entryKey);
                    bool isDefinitelyTextSetting = !isForced && IsDefinitelyTextInputSetting(entryKey, label, entry);

                    object? boxedVal = SafeGetBoxedValue(entry, group.ModId);
                    object? boxedDef = SafeGetBoxedDefault(entry, group.ModId);
                    string[]? choices = SafeGetChoices(entry, group.ModId);

                    bool isPromotableType = !isOwnLanguageEntry &&
                                            !isReadOnlyTip &&
                                            !isDefinitelyTextSetting &&
                                            (entry.ValueType == typeof(string) ||
                                             (entry.ValueType == typeof(int) && !entry.HasRange && (choices == null || choices.Length == 0)));

                    if (isForced || dropped || (isPromotableType && isGeneral))
                    {
                        bool isIgnored = !isForced && ComboKeyStore.IsIgnoredCandidate(canonicalId);
                        bool suspicious = isForced || dropped;
                        if (!suspicious && entry.ValueType == typeof(int))
                        {
                            suspicious = (IsLikelyKeyCodeInt(boxedVal) || IsLikelyKeyCodeInt(boxedDef)) &&
                                         !HasNonHotkeyIntToken(entryKey, label);
                        }

                        candList.Add(new DiagnosticCandidateEntry
                        {
                            CanonicalId = canonicalId,
                            ConfigModId = config.ModId ?? group.ModId,
                            OwnerModId = group.ModId,
                            ModDisplayName = group.DisplayName,
                            EntryKey = entryKey,
                            Label = label,
                            Tooltip = tooltip,
                            ValueTypeName = entry.ValueType?.Name ?? "Unknown",
                            CurrentValuePreview = FormatValuePreview(boxedVal),
                            DefaultValuePreview = FormatValuePreview(boxedDef),
                            IsForcedHotkey = isForced,
                            IsCurrentlyHotkey = isHotkey,
                            IsCurrentlyGeneral = isGeneral,
                            WasDroppedFromMainUI = dropped,
                            CanPromoteToHotkey = isPromotableType || entry.ValueType == typeof(KeyCode),
                            IsSuspiciousCandidate = suspicious,
                            IsIgnoredCandidate = isIgnored
                        });
                    }
                }
                catch (Exception ex)
                {
                    MarkDegradedEntry(group.ModId, entry?.Key, "ScanModConfigIntoGroup.Entry", ex);
                }
            }
        }

        private static LoadedMod? TryMatchWildConfigToLoadedMod(
            string cfgId,
            List<LoadedMod> enabledMods,
            Dictionary<string, List<ModConfig>> matchedConfigsByGroupId)
        {
            string normCfg = NormalizeModToken(StripCommonConfigAffixes(cfgId));
            string normCfgRaw = NormalizeModToken(cfgId);
            if (string.IsNullOrEmpty(normCfg) && string.IsNullOrEmpty(normCfgRaw)) return null;

            LoadedMod? matched = null;
            int matchCount = 0;

            foreach (var mod in enabledMods)
            {
                if (mod?.Manifest == null) continue;
                string id = mod.Manifest.ID ?? string.Empty;
                if (matchedConfigsByGroupId.ContainsKey(id)) continue; // 已有正式 ModConfig 的模组不抢占野 ID

                string name = mod.Manifest.Name ?? string.Empty;
                string idTail = StripAuthorPrefix(id);

                bool hit = string.Equals(NormalizeModToken(id), normCfgRaw, StringComparison.Ordinal) ||
                           string.Equals(NormalizeModToken(idTail), normCfgRaw, StringComparison.Ordinal) ||
                           (!string.IsNullOrEmpty(normCfg) &&
                            (string.Equals(NormalizeModToken(id), normCfg, StringComparison.Ordinal) ||
                             string.Equals(NormalizeModToken(idTail), normCfg, StringComparison.Ordinal) ||
                             string.Equals(NormalizeModToken(name), normCfg, StringComparison.Ordinal)));

                if (hit)
                {
                    matched = mod;
                    matchCount++;
                }
            }

            return matchCount == 1 ? matched : null;
        }

        private static string StripAuthorPrefix(string id)
        {
            int dot = id.IndexOf('.');
            return (dot >= 0 && dot + 1 < id.Length) ? id.Substring(dot + 1) : id;
        }

        private static string StripCommonConfigAffixes(string raw)
        {
            string s = StripAuthorPrefix(raw.Trim());
            string[] suffixes = { "_config", "-config", "config", "_cfg", "-cfg", "cfg", "_settings", "-settings", "settings", "_setting", "setting", "_options", "options" };
            foreach (string suf in suffixes)
            {
                if (s.Length > suf.Length && s.EndsWith(suf, StringComparison.OrdinalIgnoreCase))
                {
                    s = s.Substring(0, s.Length - suf.Length);
                    break;
                }
            }
            return s;
        }

        private static string NormalizeModToken(string? raw)
        {
            if (string.IsNullOrEmpty(raw)) return string.Empty;
            var sb = new StringBuilder(raw!.Length);
            for (int i = 0; i < raw.Length; i++)
            {
                char c = raw[i];
                if ((c >= 'a' && c <= 'z') || (c >= '0' && c <= '9'))
                {
                    sb.Append(c);
                }
                else if (c >= 'A' && c <= 'Z')
                {
                    sb.Append((char)(c - 'A' + 'a'));
                }
            }
            return sb.ToString();
        }

        private static bool IsLikelyKeyCodeInt(object? boxed)
        {
            if (boxed is not int intVal) return false;
            // 优先匹配专属功能/小键盘/方向/鼠标侧键码位，尽量避开常见百分比/秒数/像素整十数(50/60/100/120)误判
            if (intVal == (int)KeyCode.Tab || intVal == (int)KeyCode.BackQuote)
            {
                return true;
            }
            if ((intVal >= (int)KeyCode.Keypad0 && intVal <= (int)KeyCode.KeypadEquals) ||
                (intVal >= (int)KeyCode.UpArrow && intVal <= (int)KeyCode.PageDown) ||
                (intVal >= (int)KeyCode.F1 && intVal <= (int)KeyCode.F15) ||
                (intVal >= (int)KeyCode.RightShift && intVal <= (int)KeyCode.LeftAlt) ||
                (intVal >= (int)KeyCode.Mouse2 && intVal <= (int)KeyCode.Mouse6))
            {
                return true;
            }
            if (intVal >= (int)KeyCode.A && intVal <= (int)KeyCode.Z &&
                intVal != 100 && intVal != 110 && intVal != 120)
            {
                return true;
            }
            return false;
        }

        private static string FormatValuePreview(object? val)
        {
            if (val == null) return "null";
            string s = val.ToString() ?? string.Empty;
            if (s.Length == 0) return BilingualText.Get("<空>", "<empty>");
            return s.Length > 28 ? s.Substring(0, 28) + "..." : s;
        }

        private static readonly HashSet<string> KnownPassiveNoConfigModIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "lanbaihui_background_mute",
            "MentorNoteAutoFile",
            "reputation_pop",
            "hydro.overflow",
            "bottle.yeast.stay",
            "huxiaohei_perk_slots_99",
            "early_mortgage_payoff",
            "stash_matching_tab",
            "hxl.merchant.stockpager",
            "dream_dust_automation",
            "lemocuber_probablymultiplayer",
            "yu_module_sort",
            "modding-knowledge-base",
            "scalper-report",
            "smart_storage_tabs",
            "local.better-box-selection",
            "perf.shop-optimizer",
            "better-cashier",
            "radio_14_tapes_mod",
            "restart",
            "local.late-game-performance",
            "dda_vce_automation_compat",
            "blender_auto_blend"
        };

        private static ModScanReport BuildModScanReport(
            List<ModOptionGroup> groups,
            List<LoadedMod> enabledLoadedMods,
            Dictionary<string, List<ModConfig>> matchedConfigsByGroupId,
            Dictionary<string, List<DiagnosticCandidateEntry>> candidatesByGroupId,
            HashSet<string> registryMatchedModIds,
            HashSet<string> adapterMatchedModIds,
            List<ModConfig> unmatchedWildConfigs,
            Dictionary<string, List<ModHotkeyEntry>> probedByModId)
        {
            var report = new ModScanReport();
            var groupById = new Dictionary<string, ModOptionGroup>(groups.Count, StringComparer.OrdinalIgnoreCase);
            foreach (var g in groups)
            {
                if (!string.IsNullOrEmpty(g.ModId) && !groupById.ContainsKey(g.ModId))
                {
                    groupById[g.ModId] = g;
                }
                report.TotalHotkeysCount += g.Hotkeys.Count;
                report.TotalGeneralsCount += g.GeneralSettings.Count;
            }

            foreach (var mod in enabledLoadedMods)
            {
                if (mod?.Manifest == null) continue;
                string modId = mod.Manifest.ID ?? string.Empty;
                string disp = string.IsNullOrEmpty(mod.Manifest.Name) ? modId : mod.Manifest.Name;
                bool hasAsm = mod.Assembly != null || (mod.Manifest.Assemblies != null && mod.Manifest.Assemblies.Count > 0);

                groupById.TryGetValue(modId, out var grp);
                int hkCount = grp?.Hotkeys.Count ?? 0;
                int genCount = grp?.GeneralSettings.Count ?? 0;
                int managedTotal = hkCount + genCount;

                var item = new ModDiagnosticItem
                {
                    ModId = modId,
                    DisplayName = disp,
                    Author = mod.Manifest.Author ?? string.Empty,
                    Version = mod.Manifest.ModVersion ?? string.Empty,
                    Description = mod.Manifest.Description ?? string.Empty,
                    WorkshopId = mod.WorkshopId,
                    HasAssembly = hasAsm,
                    ManagedHotkeyCount = hkCount,
                    ManagedGeneralCount = genCount,
                    UsedGameOptionRegistry = registryMatchedModIds.Contains(modId),
                    UsedKnownAdapter = adapterMatchedModIds.Contains(modId)
                };

                if (probedByModId.TryGetValue(modId, out var probedList))
                {
                    item.ProbedHotkeys.AddRange(probedList);
                    report.ProbedHotkeysCount += probedList.Count;
                }

                if (matchedConfigsByGroupId.TryGetValue(modId, out var cfgs))
                {
                    foreach (var c in cfgs)
                    {
                        if (c != null && !string.IsNullOrEmpty(c.ModId))
                        {
                            item.MatchedConfigIds.Add(c.ModId);
                        }
                    }
                }

                bool hasActionableCandidate = false;
                if (candidatesByGroupId.TryGetValue(modId, out var cands))
                {
                    foreach (var c in cands)
                    {
                        item.CandidateEntries.Add(c);
                        report.AllCandidates.Add(c);
                        if (c.IsIgnoredCandidate)
                        {
                            item.IgnoredCandidateCount++;
                        }
                        if ((c.IsSuspiciousCandidate && !c.IsIgnoredCandidate) || c.IsForcedHotkey)
                        {
                            hasActionableCandidate = true;
                        }
                    }
                }

                bool isConfirmedNoConfigMod = !hasAsm ||
                                              KnownPassiveNoConfigModIds.Contains(modId) ||
                                              ModFeatureConfig.EnableDllProbe;

                if (isConfirmedNoConfigMod && managedTotal == 0 && item.CandidateEntries.Count == 0 && item.ProbedHotkeys.Count == 0)
                {
                    item.Status = ModDiagnosticStatus.AssetOnlyMod;
                    report.AssetOnlyModCount++;
                }
                else if (hasActionableCandidate)
                {
                    item.Status = ModDiagnosticStatus.HasCandidates;
                    report.HasCandidatesModCount++;
                    if (managedTotal > 0) report.ManagedModCount++;
                }
                else if (managedTotal == 0)
                {
                    item.Status = ModDiagnosticStatus.UnmanagedCodeMod;
                    report.UnmanagedCodeModCount++;
                }
                else
                {
                    item.Status = ModDiagnosticStatus.Managed;
                    report.ManagedModCount++;
                }

                report.EnabledModCount++;
                report.Mods.Add(item);
            }

            // 额外附上无法反向绑定回 Manifest 的独立野 ModConfig
            foreach (var wildCfg in unmatchedWildConfigs)
            {
                if (wildCfg == null || string.IsNullOrEmpty(wildCfg.ModId)) continue;
                report.OrphanConfigCount++;
                groupById.TryGetValue(wildCfg.ModId, out var grp);

                var item = new ModDiagnosticItem
                {
                    ModId = wildCfg.ModId,
                    DisplayName = wildCfg.ModId,
                    HasAssembly = true,
                    IsWildOrphanConfig = true,
                    ManagedHotkeyCount = grp?.Hotkeys.Count ?? 0,
                    ManagedGeneralCount = grp?.GeneralSettings.Count ?? 0
                };
                item.MatchedConfigIds.Add(wildCfg.ModId);

                bool hasActionable = false;
                if (candidatesByGroupId.TryGetValue(wildCfg.ModId, out var cands))
                {
                    foreach (var c in cands)
                    {
                        item.CandidateEntries.Add(c);
                        report.AllCandidates.Add(c);
                        if (c.IsIgnoredCandidate)
                        {
                            item.IgnoredCandidateCount++;
                        }
                        if ((c.IsSuspiciousCandidate && !c.IsIgnoredCandidate) || c.IsForcedHotkey)
                        {
                            hasActionable = true;
                        }
                    }
                }

                item.Status = hasActionable ? ModDiagnosticStatus.HasCandidates : ModDiagnosticStatus.Managed;
                if (hasActionable) report.HasCandidatesModCount++;
                report.Mods.Add(item);
            }

            report.AttentionModCount = report.HasCandidatesModCount + report.UnmanagedCodeModCount;

            report.Mods.Sort((a, b) =>
            {
                int cmp = ((int)GetSortPriority(a.Status)).CompareTo((int)GetSortPriority(b.Status));
                if (cmp != 0) return cmp;
                return string.Compare(a.DisplayName, b.DisplayName, StringComparison.OrdinalIgnoreCase);
            });

            return report;

            static int GetSortPriority(ModDiagnosticStatus s)
            {
                switch (s)
                {
                    case ModDiagnosticStatus.HasCandidates: return 0;
                    case ModDiagnosticStatus.UnmanagedCodeMod: return 1;
                    case ModDiagnosticStatus.Managed: return 2;
                    default: return 3;
                }
            }
        }

        private static ModOptionGroup GetOrCreateGroup(List<ModOptionGroup> groups, string modId, string displayName)
        {
            var existing = groups.FirstOrDefault(g => string.Equals(g.ModId, modId, StringComparison.OrdinalIgnoreCase));
            if (existing != null)
            {
                if (!string.IsNullOrEmpty(displayName) && existing.DisplayName == existing.ModId && displayName != modId)
                {
                    existing.DisplayName = displayName;
                    existing.PinyinSortKey = PinyinEngine.ToInitials(displayName);
                }
                return existing;
            }

            var created = new ModOptionGroup
            {
                ModId = modId,
                DisplayName = string.IsNullOrEmpty(displayName) ? modId : displayName,
                PinyinSortKey = PinyinEngine.ToInitials(string.IsNullOrEmpty(displayName) ? modId : displayName)
            };
            groups.Add(created);
            return created;
        }

        private static bool IsDuplicateGroupEntry(
            string existingId,
            string existingDisplayName,
            string existingSection,
            string entryId,
            string displayName,
            string section,
            string modId)
        {
            if (string.Equals(existingId, entryId, StringComparison.OrdinalIgnoreCase) ||
                existingId.EndsWith("." + entryId, StringComparison.OrdinalIgnoreCase) ||
                entryId.EndsWith("." + existingId, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }

            if (string.IsNullOrEmpty(displayName) ||
                !string.Equals(existingDisplayName.Trim(), displayName.Trim(), StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            string normExistingSec = (existingSection ?? string.Empty).Trim();
            string normNewSec = (section ?? string.Empty).Trim();
            if (!string.IsNullOrEmpty(normExistingSec) &&
                !string.IsNullOrEmpty(normNewSec) &&
                !string.Equals(normExistingSec, normNewSec, StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            // 同模组下两个明确不同的 ModConfig 键（均带 "<modId>." 前缀）绝不因 DisplayName 相同而互相吞并
            if (!string.IsNullOrEmpty(modId))
            {
                string prefix = modId + ".";
                if (existingId.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) &&
                    entryId.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                {
                    return false;
                }
            }

            return true;
        }

        private static bool ContainsHotkey(ModOptionGroup group, string entryId, string displayName, string section = "")
        {
            foreach (var h in group.Hotkeys)
            {
                if (IsDuplicateGroupEntry(h.Id, h.DisplayName, h.Section, entryId, displayName, section, group.ModId))
                {
                    return true;
                }
            }
            return false;
        }

        private static bool ContainsGeneral(ModOptionGroup group, string entryId, string displayName, string section = "")
        {
            foreach (var g in group.GeneralSettings)
            {
                if (IsDuplicateGroupEntry(g.Id, g.DisplayName, g.Section, entryId, displayName, section, group.ModId))
                {
                    return true;
                }
            }
            return false;
        }

        /// <summary>
        /// 提取纯粹的原版按键绑定（严格剔除任何混入原版分区的第三方模组快捷键）
        /// </summary>
        public static List<ModHotkeyEntry> GetVanillaKeybinds()
        {
            var list = new List<ModHotkeyEntry>();
            try
            {
                var section = GameOptionRegistry.FindSection(GameOptionRegistry.SECTION_KEYBIND);
                if (section != null && section.entries != null)
                {
                    foreach (var entry in section.entries)
                    {
                        if (entry == null || entry.kind != GameOptionRegistry.Kind.KeyBind) continue;
                        try
                        {
                            if (!IsPureVanillaEntry(section, entry)) continue;

                            string label = SafeInvokeString(entry.label, entry.id, "vanilla", entry.id, "VanillaKeybind.Label");
                            string tooltip = SafeInvokeString(entry.tooltip, string.Empty, "vanilla", entry.id, "VanillaKeybind.Tooltip");
                            string canonicalHkId = "vanilla." + entry.id;
                            string rawOptId = entry.id;
                            var rawGetKey = entry.getKey ?? (() => KeyCode.None);
                            var rawSetKey = entry.setKey;

                            string bindingId = rawOptId.StartsWith("key_", StringComparison.OrdinalIgnoreCase) ? rawOptId.Substring(4) : rawOptId;
                            KeyCode defKey = KeyCode.None;
                            try
                            {
                                if (KeyBindHelper.Find(bindingId) != null)
                                {
                                    defKey = KeyBindHelper.GetDefault(bindingId);
                                }
                            }
                            catch { }

                            KeyCode currentRawKey;
                            using (ComboKeyStore.EnterBypass())
                            {
                                try
                                {
                                    currentRawKey = rawGetKey();
                                }
                                catch
                                {
                                    currentRawKey = KeyCode.None;
                                }
                            }
                            KeyModifierMask currentSavedMods = (currentRawKey == KeyCode.None)
                                ? KeyModifierMask.None
                                : ComboKeyStore.GetSavedModifiers(canonicalHkId, currentRawKey);

                            list.Add(new ModHotkeyEntry
                            {
                                Id = canonicalHkId,
                                RawOptionId = rawOptId,
                                ModId = "vanilla",
                                ModDisplayName = BilingualText.Get("原版官方", "Vanilla"),
                                DisplayName = label,
                                Tooltip = tooltip,
                                DefaultKey = defKey != KeyCode.None ? defKey : currentRawKey,
                                DefaultModifiers = KeyModifierMask.None,
                                HasExplicitDefault = defKey != KeyCode.None,
                                SnapshotKey = currentRawKey,
                                SnapshotModifiers = currentSavedMods,
                                GetKey = () =>
                                {
                                    try
                                    {
                                        if (ComboKeyStore.IsExplicitlyUnbound(canonicalHkId) || ComboKeyStore.IsExplicitlyUnbound(rawOptId))
                                        {
                                            return KeyCode.None;
                                        }
                                        using (ComboKeyStore.EnterBypass())
                                        {
                                            return rawGetKey();
                                        }
                                    }
                                    catch (Exception ex)
                                    {
                                        ModLogger.Warn($"Error in vanilla keybind GetKey ({rawOptId}): {ex.Message}");
                                        return KeyCode.None;
                                    }
                                },
                                SetKey = (k) =>
                                {
                                    try
                                    {
                                        if (k == KeyCode.None)
                                        {
                                            ComboKeyStore.SetExplicitlyUnbound(canonicalHkId, true);
                                            ComboKeyStore.SetExplicitlyUnbound(rawOptId, true);
                                        }
                                        else
                                        {
                                            ComboKeyStore.SetExplicitlyUnbound(canonicalHkId, false);
                                            ComboKeyStore.SetExplicitlyUnbound(rawOptId, false);
                                        }
                                        using (ComboKeyStore.EnterBypass())
                                        {
                                            rawSetKey?.Invoke(k);
                                        }
                                    }
                                    catch (Exception ex)
                                    {
                                        ModLogger.Warn($"Error in vanilla keybind SetKey ({rawOptId}): {ex.Message}");
                                    }
                                }
                            });
                        }
                        catch (Exception ex)
                        {
                            ModLogger.Warn($"Error parsing vanilla keybind entry '{entry.id}': {ex.Message}");
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                ModLogger.Warn($"Error getting vanilla keybinds: {ex.Message}");
            }
            return list;
        }

        private static bool ContainsNonHotkeyExclusion(string key, string label)
        {
            for (int i = 0; i < ExcludedNonHotkeyKeywords.Length; i++ )
            {
                string ex = ExcludedNonHotkeyKeywords[i];
                if (key.IndexOf(ex, StringComparison.OrdinalIgnoreCase) >= 0 ||
                    label.IndexOf(ex, StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    return true;
                }
            }
            return false;
        }

        private static bool HasHotkeyIdentifier(string key, string label)
        {
            // 中文标签关键词检查
            for (int i = 0; i < ChineseHotkeyKeywords.Length; i++)
            {
                string kw = ChineseHotkeyKeywords[i];
                if (key.IndexOf(kw, StringComparison.OrdinalIgnoreCase) >= 0 ||
                    label.IndexOf(kw, StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    return true;
                }
            }

            return ContainsAnyExactToken(key, ExactHotkeyTokens) || ContainsAnyExactToken(label, ExactHotkeyTokens);
        }

        private static bool HasNonHotkeyIntToken(string key, string label)
        {
            return ContainsAnyExactToken(key, ExcludedNonHotkeyIntTokens) || ContainsAnyExactToken(label, ExcludedNonHotkeyIntTokens);
        }

        private static bool ContainsAnyExactToken(string? text, HashSet<string> tokenSet)
        {
            if (string.IsNullOrEmpty(text)) return false;

            int start = -1;
            for (int i = 0; i <= text!.Length; i++)
            {
                bool isEnd = i == text.Length;
                char c = isEnd ? '\0' : text[i];
                bool isWordChar = !isEnd && ((c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z') || (c >= '0' && c <= '9'));

                if (start >= 0)
                {
                    bool camelBoundary = !isEnd && char.IsUpper(c) && i > start && char.IsLower(text[i - 1]);
                    if (!isWordChar || camelBoundary)
                    {
                        string token = text.Substring(start, i - start);
                        if (tokenSet.Contains(token))
                        {
                            return true;
                        }
                        start = isWordChar ? i : -1;
                    }
                }
                else if (isWordChar)
                {
                    start = i;
                }
            }

            return false;
        }

        internal static bool TryParseComboString(object? boxed, out KeyModifierMask mods, out KeyCode key)
        {
            mods = KeyModifierMask.None;
            key = KeyCode.None;
            if (boxed == null) return false;

            if (boxed is KeyCode kc)
            {
                key = kc;
                return true;
            }
            if (boxed is int intVal)
            {
                if (Enum.IsDefined(typeof(KeyCode), intVal))
                {
                    key = (KeyCode)intVal;
                    return true;
                }
                return false;
            }
            if (boxed is string raw)
            {
                string trimmed = raw.Trim();
                if (trimmed.Length == 0 ||
                    string.Equals(trimmed, "None", StringComparison.OrdinalIgnoreCase) ||
                    trimmed == "0")
                {
                    key = KeyCode.None;
                    return true;
                }

                if (trimmed.IndexOf('+') < 0)
                {
                    if (char.IsDigit(trimmed[0])) return false;
                    if (Enum.TryParse<KeyCode>(trimmed, true, out var singleKey) &&
                        Enum.IsDefined(typeof(KeyCode), singleKey))
                    {
                        key = singleKey;
                        return true;
                    }
                    return false;
                }

                string[] parts = trimmed.Split('+');
                bool sawKey = false;
                for (int i = 0; i < parts.Length; i++)
                {
                    string tok = parts[i].Trim();
                    if (tok.Length == 0) return false;

                    if (i < parts.Length - 1 &&
                        (string.Equals(tok, "Ctrl", StringComparison.OrdinalIgnoreCase) ||
                         string.Equals(tok, "Control", StringComparison.OrdinalIgnoreCase) ||
                         string.Equals(tok, "LCtrl", StringComparison.OrdinalIgnoreCase) ||
                         string.Equals(tok, "RCtrl", StringComparison.OrdinalIgnoreCase) ||
                         string.Equals(tok, "LeftControl", StringComparison.OrdinalIgnoreCase) ||
                         string.Equals(tok, "RightControl", StringComparison.OrdinalIgnoreCase)))
                    {
                        mods |= KeyModifierMask.Ctrl;
                    }
                    else if (i < parts.Length - 1 &&
                             (string.Equals(tok, "Shift", StringComparison.OrdinalIgnoreCase) ||
                              string.Equals(tok, "LShift", StringComparison.OrdinalIgnoreCase) ||
                              string.Equals(tok, "RShift", StringComparison.OrdinalIgnoreCase) ||
                              string.Equals(tok, "LeftShift", StringComparison.OrdinalIgnoreCase) ||
                              string.Equals(tok, "RightShift", StringComparison.OrdinalIgnoreCase)))
                    {
                        mods |= KeyModifierMask.Shift;
                    }
                    else if (i < parts.Length - 1 &&
                             (string.Equals(tok, "Alt", StringComparison.OrdinalIgnoreCase) ||
                              string.Equals(tok, "LAlt", StringComparison.OrdinalIgnoreCase) ||
                              string.Equals(tok, "RAlt", StringComparison.OrdinalIgnoreCase) ||
                              string.Equals(tok, "LeftAlt", StringComparison.OrdinalIgnoreCase) ||
                              string.Equals(tok, "RightAlt", StringComparison.OrdinalIgnoreCase)))
                    {
                        mods |= KeyModifierMask.Alt;
                    }
                    else if (i == parts.Length - 1 &&
                             !char.IsDigit(tok[0]) &&
                             Enum.TryParse<KeyCode>(tok, true, out var parsedKey) &&
                             Enum.IsDefined(typeof(KeyCode), parsedKey))
                    {
                        key = parsedKey;
                        sawKey = true;
                    }
                    else
                    {
                        return false;
                    }
                }

                if (!sawKey || key == KeyCode.None) return false;
                mods &= ~ComboKeyStore.GetModifierBit(key);
                return true;
            }
            return false;
        }

        internal static string FormatComboString(KeyModifierMask mods, KeyCode key)
        {
            if (key == KeyCode.None) return "None";
            mods &= ~ComboKeyStore.GetModifierBit(key);
            if (mods == KeyModifierMask.None) return key.ToString();

            var sb = new StringBuilder(24);
            if ((mods & KeyModifierMask.Ctrl) != 0) sb.Append("Ctrl+");
            if ((mods & KeyModifierMask.Shift) != 0) sb.Append("Shift+");
            if ((mods & KeyModifierMask.Alt) != 0) sb.Append("Alt+");
            sb.Append(key.ToString());
            return sb.ToString();
        }

        internal static bool IsHotkeyEntry(ConfigEntry entry)
        {
            return IsHotkeyEntry(entry, null);
        }

        internal static bool IsHotkeyEntry(ConfigEntry entry, string? canonicalId)
        {
            if (entry.ValueType == typeof(KeyCode)) return true;

            // 用户在“模组排查”视图中主动标记为快捷键的 string / int 配置项无条件接入
            if (!string.IsNullOrEmpty(canonicalId) &&
                (entry.ValueType == typeof(string) || entry.ValueType == typeof(int)) &&
                ComboKeyStore.IsForcedHotkey(canonicalId))
            {
                return true;
            }

            // 布尔开关、浮点滑块或有范围限制的数值条绝不是按键绑定
            if (entry.ValueType == typeof(bool) ||
                entry.ValueType == typeof(float) ||
                entry.ValueType == typeof(double) ||
                entry.HasRange)
            {
                return false;
            }

            if (entry.ValueType != typeof(string) && entry.ValueType != typeof(int))
            {
                return false;
            }

            string key = entry.Key ?? string.Empty;
            string label = SafeInvokeString(entry.Label, string.Empty, null, key, "IsHotkeyEntry.Label");

            if (ContainsNonHotkeyExclusion(key, label))
            {
                return false;
            }

            string[]? entryChoices = SafeGetChoices(entry, null);
            if (entry.ValueType == typeof(string) && entryChoices != null && entryChoices.Length > 0)
            {
                foreach (var c in entryChoices)
                {
                    if (!string.IsNullOrWhiteSpace(c) &&
                        double.TryParse(c.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out _))
                    {
                        return false;
                    }
                }

                if (entryChoices.Length > 5)
                {
                    int validKeyEntries = 0;
                    bool hasComboOrUnambiguousKey = false;
                    foreach (var c in entryChoices)
                    {
                        if (string.IsNullOrWhiteSpace(c) || c.Trim() == "0")
                        {
                            continue;
                        }
                        if (TryParseComboString(c, out var cMods, out var cKey) && cKey != KeyCode.None)
                        {
                            validKeyEntries++;
                            if (cMods != KeyModifierMask.None || IsUnambiguousKeyCodeStringTarget(cKey))
                            {
                                hasComboOrUnambiguousKey = true;
                            }
                        }
                    }
                    if (validKeyEntries >= entryChoices.Length / 2 &&
                        (HasHotkeyIdentifier(key, label) || hasComboOrUnambiguousKey))
                    {
                        return true;
                    }
                }
                else if (HasHotkeyIdentifier(key, label))
                {
                    bool allValid = true;
                    bool hasComboOrKey = false;
                    foreach (var c in entryChoices)
                    {
                        if (string.IsNullOrWhiteSpace(c) || c.Trim() == "0")
                        {
                            allValid = false;
                            break;
                        }
                        if (!TryParseComboString(c, out var cMods, out var cKey))
                        {
                            allValid = false;
                            break;
                        }
                        if (cMods != KeyModifierMask.None || IsUnambiguousKeyCodeStringTarget(cKey))
                        {
                            hasComboOrKey = true;
                        }
                    }
                    if (allValid && hasComboOrKey) return true;
                }
                return false;
            }

            if (entry.ValueType == typeof(int) && entry.Choices != null && entry.Choices.Length > 0)
            {
                return false;
            }

            if (entry.ValueType == typeof(string))
            {
                string? sDef = entry.BoxedDefault as string;
                string? sVal = entry.BoxedValue as string;

                if ((sDef != null && (sDef.IndexOf(',') >= 0 || sDef.IndexOf(';') >= 0)) ||
                    (sVal != null && (sVal.IndexOf(',') >= 0 || sVal.IndexOf(';') >= 0)))
                {
                    return false;
                }

                bool hasNonEmptyDef = !string.IsNullOrWhiteSpace(sDef);
                bool hasNonEmptyVal = !string.IsNullOrWhiteSpace(sVal);
                KeyModifierMask defMods = KeyModifierMask.None;
                KeyModifierMask valMods = KeyModifierMask.None;
                KeyCode defKey = KeyCode.None;
                KeyCode valKey = KeyCode.None;
                bool defParses = hasNonEmptyDef && TryParseComboString(sDef, out defMods, out defKey);
                bool valParses = hasNonEmptyVal && TryParseComboString(sVal, out valMods, out valKey);

                if (hasNonEmptyVal && !valParses) return false;
                if (hasNonEmptyDef && !defParses) return false;

                if ((defParses && (defMods != KeyModifierMask.None || IsUnambiguousKeyCodeStringTarget(defKey))) ||
                    (valParses && (valMods != KeyModifierMask.None || IsUnambiguousKeyCodeStringTarget(valKey))))
                {
                    return true;
                }

                return HasHotkeyIdentifier(key, label);
            }

            if (HasNonHotkeyIntToken(key, label))
            {
                return false;
            }

            return HasHotkeyIdentifier(key, label);
        }

        private static bool IsUnambiguousKeyCodeStringTarget(KeyCode kc)
        {
            if (kc == KeyCode.None) return false;
            return (kc >= KeyCode.F1 && kc <= KeyCode.F15) ||
                   (kc >= KeyCode.Mouse0 && kc <= KeyCode.Mouse6) ||
                   (kc >= KeyCode.Keypad0 && kc <= KeyCode.KeypadEquals) ||
                   (kc >= KeyCode.RightShift && kc <= KeyCode.LeftAlt) ||
                   (kc >= KeyCode.UpArrow && kc <= KeyCode.LeftArrow) ||
                   kc == KeyCode.BackQuote ||
                   kc == KeyCode.CapsLock ||
                   kc == KeyCode.PageUp ||
                   kc == KeyCode.PageDown;
        }

        internal static string FormatModSectionLabel(string? rawSection, LoadedMod? mod = null, string? modId = null) =>
            SectionLocalizer.FormatModSectionLabel(rawSection, mod, modId);

        private static bool IsInternalHiddenConfigEntry(string modId, string entryKey)
        {
            if (string.Equals(modId, "smart_inventory_arrange", StringComparison.OrdinalIgnoreCase))
            {
                if (string.Equals(entryKey, "PreserveFixedRules", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(entryKey, "KeepContainers", StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }
            return false;
        }

        private static bool IsReadOnlyInfoConfigEntry(string modId, string entryKey)
        {
            if (string.Equals(modId, "faucet_filter", StringComparison.OrdinalIgnoreCase) &&
                string.Equals(entryKey, "appearance_tip", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
            return false;
        }

        private static bool IsDefinitelyTextInputSetting(string entryKey, string label, ConfigEntry entry)
        {
            if (entry.ValueType != typeof(string)) return false;
            if (ContainsNonHotkeyExclusion(entryKey, label)) return true;

            string? sDef = entry.BoxedDefault as string;
            string? sVal = entry.BoxedValue as string;
            if ((sDef != null && (sDef.IndexOf(',') >= 0 || sDef.IndexOf(';') >= 0)) ||
                (sVal != null && (sVal.IndexOf(',') >= 0 || sVal.IndexOf(';') >= 0)))
            {
                return true;
            }

            if (entryKey.IndexOf("IgnoredIds", StringComparison.OrdinalIgnoreCase) >= 0 ||
                entryKey.IndexOf("color", StringComparison.OrdinalIgnoreCase) >= 0 ||
                entryKey.IndexOf("_pins", StringComparison.OrdinalIgnoreCase) >= 0 ||
                label.IndexOf("颜色", StringComparison.OrdinalIgnoreCase) >= 0 ||
                label.IndexOf("忽略", StringComparison.OrdinalIgnoreCase) >= 0 ||
                label.IndexOf("置顶", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                return true;
            }

            return false;
        }

        private static ModHotkeyEntry? CreateHotkeyFromConfigEntry(
            ModOptionGroup group,
            ConfigEntry entry,
            string canonicalId,
            string label,
            string tooltip,
            string rawSection = "",
            string sectionLabel = "")
        {
            bool usesComboString = entry.ValueType == typeof(string) &&
                (string.Equals(group.ModId, "nicokobo.speed-up", StringComparison.OrdinalIgnoreCase) ||
                 string.Equals(group.ModId, "smart_inventory_arrange", StringComparison.OrdinalIgnoreCase) ||
                 (entry.BoxedDefault is string defS && defS.IndexOf('+') >= 0) ||
                 (entry.BoxedValue is string valS && valS.IndexOf('+') >= 0));

            KeyCode ParseKey(object? boxed)
            {
                try
                {
                    return TryParseComboString(boxed, out _, out var parsed) ? parsed : KeyCode.None;
                }
                catch
                {
                    return KeyCode.None;
                }
            }

            KeyModifierMask ParseModifiers(object? boxed)
            {
                try
                {
                    return TryParseComboString(boxed, out var mods, out _) ? mods : KeyModifierMask.None;
                }
                catch
                {
                    return KeyModifierMask.None;
                }
            }

            KeyCode defaultKey = KeyCode.None;
            try
            {
                defaultKey = ParseKey(SafeGetBoxedDefault(entry, group.ModId));
            }
            catch { }

            KeyModifierMask defaultMods = KeyModifierMask.None;
            if (usesComboString)
            {
                try
                {
                    defaultMods = ParseModifiers(SafeGetBoxedDefault(entry, group.ModId));
                }
                catch { }
            }

            var hk = new ModHotkeyEntry
            {
                Id = canonicalId,
                ModId = group.ModId,
                ModDisplayName = group.DisplayName,
                Section = rawSection,
                SectionLabel = sectionLabel,
                DisplayName = label,
                Tooltip = tooltip,
                DefaultKey = defaultKey,
                DefaultModifiers = defaultMods,
                HasExplicitDefault = entry.BoxedDefault != null,
                GetKey = () =>
                {
                    try
                    {
                        if (ComboKeyStore.IsExplicitlyUnbound(canonicalId))
                        {
                            return KeyCode.None;
                        }
                        using (ComboKeyStore.EnterBypass())
                        {
                            return ParseKey(SafeGetBoxedValue(entry, group.ModId));
                        }
                    }
                    catch (Exception ex)
                    {
                        MarkDegradedEntry(group.ModId, entry.Key, "Hotkey.GetKey", ex);
                        return KeyCode.None;
                    }
                },
                SetKey = (newKey) =>
                {
                    try
                    {
                        if (newKey == KeyCode.None)
                        {
                            ComboKeyStore.SetExplicitlyUnbound(canonicalId, true);
                        }
                        else
                        {
                            ComboKeyStore.SetExplicitlyUnbound(canonicalId, false);
                        }

                        if (entry.ValueType == typeof(KeyCode))
                        {
                            SetEntryBoxed(entry, newKey);
                        }
                        else if (entry.ValueType == typeof(int))
                        {
                            SetEntryBoxed(entry, (int)newKey);
                        }
                        else
                        {
                            SetEntryBoxed(entry, newKey.ToString());
                        }
                    }
                    catch (Exception ex)
                    {
                        ModLogger.Warn($"Error in config entry SetKey ({canonicalId}): {ex.Message}");
                    }
                }
            };

            if (usesComboString)
            {
                hk.GetExternalModifiers = () =>
                {
                    try
                    {
                        if (ComboKeyStore.IsExplicitlyUnbound(canonicalId))
                        {
                            return KeyModifierMask.None;
                        }
                        return ParseModifiers(SafeGetBoxedValue(entry, group.ModId));
                    }
                    catch (Exception ex)
                    {
                        MarkDegradedEntry(group.ModId, entry.Key, "Hotkey.GetExternalModifiers", ex);
                        return KeyModifierMask.None;
                    }
                };
                hk.SetCombo = (newMods, newKey) =>
                {
                    try
                    {
                        if (newKey == KeyCode.None)
                        {
                            ComboKeyStore.SetExplicitlyUnbound(canonicalId, true);
                        }
                        else
                        {
                            ComboKeyStore.SetExplicitlyUnbound(canonicalId, false);
                        }
                        SetEntryBoxed(entry, FormatComboString(newMods, newKey));
                    }
                    catch (Exception ex)
                    {
                        ModLogger.Warn($"Error in config entry SetCombo ({canonicalId}): {ex.Message}");
                    }
                };
            }

            return hk;
        }

        private static string FormatEntryBoxedToString(ConfigEntry entry, object? boxed)
        {
            if (boxed == null) return string.Empty;
            try
            {
                string formatted = ConfigEntry.Format(boxed);
                if (formatted != null) return formatted;
            }
            catch (Exception ex)
            {
                ModLogger.Debug($"ConfigEntry.Format exception: {ex.Message}");
            }
            return boxed.ToString() ?? string.Empty;
        }

        private static bool TryParseEntryStringValue(ConfigEntry entry, string? rawText, out object? parsedValue)
        {
            parsedValue = null;
            string text = rawText ?? string.Empty;
            Type? vt = entry.ValueType;
            if (vt == null || vt == typeof(string))
            {
                parsedValue = text;
                return true;
            }
            if (vt.IsEnum)
            {
                try
                {
                    parsedValue = Enum.Parse(vt, text.Trim(), ignoreCase: true);
                    return true;
                }
                catch (Exception ex)
                {
                    ModLogger.Debug($"Enum.Parse exception for type '{vt.Name}': {ex.Message}");
                    return false;
                }
            }
            if (vt == typeof(int) &&
                int.TryParse(text.Trim(), System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out int iv))
            {
                parsedValue = iv;
                return true;
            }
            if (vt == typeof(float) &&
                float.TryParse(text.Trim(), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out float fv))
            {
                parsedValue = fv;
                return true;
            }
            if (vt == typeof(double) &&
                double.TryParse(text.Trim(), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double dv))
            {
                parsedValue = dv;
                return true;
            }
            return false;
        }

        private static void SetEntryFromInputString(ConfigEntry entry, string? rawText)
        {
            try
            {
                if (TryParseEntryStringValue(entry, rawText, out object? parsed) && parsed != null)
                {
                    SetEntryBoxed(entry, parsed);
                }
            }
            catch (Exception ex)
            {
                ModLogger.Warn($"Error setting input config entry '{entry.Key}': {ex.Message}");
            }
        }

        private static ModGeneralEntry? CreateGeneralFromConfigEntry(
            ModOptionGroup group,
            ConfigEntry entry,
            string label,
            string tooltip,
            string rawSection = "",
            string sectionLabel = "")
        {
            var item = new ModGeneralEntry
            {
                Id = $"{group.ModId}.{entry.Key}",
                ModId = group.ModId,
                Section = rawSection,
                SectionLabel = sectionLabel,
                DisplayName = label,
                Tooltip = tooltip,
                ResetToDefault = () =>
                {
                    try
                    {
                        ResetEntryToDefault(entry);
                    }
                    catch (Exception ex)
                    {
                        MarkDegradedEntry(group.ModId, entry.Key, "General.ResetToDefault", ex);
                    }
                }
            };

            string[]? choices = SafeGetChoices(entry, group.ModId);

            if (entry.ValueType == typeof(bool))
            {
                item.Kind = OptionKind.Toggle;
                item.GetBool = () =>
                {
                    try
                    {
                        object? val = SafeGetBoxedValue(entry, group.ModId);
                        return (bool)(val ?? false);
                    }
                    catch (Exception ex)
                    {
                        MarkDegradedEntry(group.ModId, entry.Key, "General.GetBool", ex);
                        return false;
                    }
                };
                item.SetBool = (val) => SetEntryBoxed(entry, val);
            }
            else if (choices != null && choices.Length > 0)
            {
                item.Kind = OptionKind.Dropdown;
                if (string.Equals(group.ModId, BilingualText.ModId, StringComparison.OrdinalIgnoreCase) &&
                    string.Equals(entry.Key, BilingualText.LanguageConfigKey, StringComparison.Ordinal))
                {
                    item.GetChoices = () => BilingualText.GetLanguageChoices();
                    item.GetIndex = () => I18n.LanguageToIndex(SafeGetBoxedValue(entry, group.ModId));
                    item.SetIndex = (idx) => SetEntryBoxed(entry, I18n.IndexToChoiceValue(idx));
                }
                else if (string.Equals(group.ModId, BilingualText.ModId, StringComparison.OrdinalIgnoreCase) &&
                         string.Equals(entry.Key, ModFeatureConfig.KeyOptionDisplayLocation, StringComparison.Ordinal))
                {
                    item.GetChoices = () => ModFeatureConfig.GetDisplayLocationChoices();
                    item.GetIndex = () => ModFeatureConfig.DisplayLocationToIndex(SafeGetBoxedValue(entry, group.ModId));
                    item.SetIndex = (idx) => SetEntryBoxed(entry, ModFeatureConfig.IndexToDisplayLocationValue(idx));
                }
                else
                {
                    item.GetChoices = () =>
                    {
                        try
                        {
                            string[]? c = SafeGetChoices(entry, group.ModId);
                            return c != null ? c.ToList() : new List<string>(0);
                        }
                        catch (Exception ex)
                        {
                            MarkDegradedEntry(group.ModId, entry.Key, "General.GetChoices", ex);
                            return new List<string>(0);
                        }
                    };
                    item.GetIndex = () =>
                    {
                        try
                        {
                            string[]? c = SafeGetChoices(entry, group.ModId);
                            if (c == null || c.Length == 0) return 0;
                            string cur = SafeGetBoxedValue(entry, group.ModId)?.ToString() ?? string.Empty;
                            int idx = Array.IndexOf(c, cur);
                            if (idx < 0)
                            {
                                for (int i = 0; i < c.Length; i++)
                                {
                                    if (string.Equals(c[i], cur, StringComparison.OrdinalIgnoreCase))
                                    {
                                        idx = i;
                                        break;
                                    }
                                }
                            }
                            return idx >= 0 ? idx : 0;
                        }
                        catch (Exception ex)
                        {
                            MarkDegradedEntry(group.ModId, entry.Key, "General.GetIndex", ex);
                            return 0;
                        }
                    };
                    item.SetIndex = (idx) =>
                    {
                        string[]? c = SafeGetChoices(entry, group.ModId);
                        if (c != null && idx >= 0 && idx < c.Length)
                        {
                            string choiceStr = c[idx];
                            if (entry.ValueType != null && entry.ValueType.IsEnum)
                            {
                                try
                                {
                                    object enumVal = Enum.Parse(entry.ValueType, choiceStr, ignoreCase: true);
                                    SetEntryBoxed(entry, enumVal);
                                    return;
                                }
                                catch (Exception ex)
                                {
                                    ModLogger.Debug($"Enum.Parse exception for choice '{choiceStr}': {ex.Message}");
                                }
                            }
                            if (entry.ValueType != typeof(string) && TryParseEntryStringValue(entry, choiceStr, out object? parsedChoice) && parsedChoice != null)
                            {
                                SetEntryBoxed(entry, parsedChoice);
                                return;
                            }
                            SetEntryBoxed(entry, choiceStr);
                        }
                    };
                }
            }
            else if (entry.HasRange && (entry.ValueType == typeof(float) || entry.ValueType == typeof(int) || entry.ValueType == typeof(double)))
            {
                item.Kind = OptionKind.Slider;
                item.Min = entry.Min;
                item.Max = entry.Max > entry.Min ? entry.Max : (entry.Min + 100f);
                item.WholeNumbers = entry.ValueType == typeof(int);
                item.GetFloat = () =>
                {
                    try
                    {
                        object? val = SafeGetBoxedValue(entry, group.ModId);
                        return Convert.ToSingle(val ?? 0f);
                    }
                    catch (Exception ex)
                    {
                        MarkDegradedEntry(group.ModId, entry.Key, "General.GetFloat", ex);
                        return item.Min;
                    }
                };
                item.SetFloat = (val) =>
                {
                    if (entry.ValueType == typeof(int))
                    {
                        SetEntryBoxed(entry, Mathf.RoundToInt(val));
                    }
                    else
                    {
                        SetEntryBoxed(entry, val);
                    }
                };
            }
            else if (entry.ValueType == typeof(string) ||
                     entry.ValueType == typeof(int) ||
                     entry.ValueType == typeof(float) ||
                     entry.ValueType == typeof(double))
            {
                item.Kind = OptionKind.Input;
                if (IsReadOnlyInfoConfigEntry(group.ModId, entry.Key))
                {
                    item.IsReadOnlyInfo = true;
                    item.GetString = () => string.Empty;
                    item.SetString = null;
                }
                else
                {
                    item.GetString = () =>
                    {
                        try
                        {
                            object? val = SafeGetBoxedValue(entry, group.ModId);
                            return FormatEntryBoxedToString(entry, val);
                        }
                        catch (Exception ex)
                        {
                            MarkDegradedEntry(group.ModId, entry.Key, "General.GetString", ex);
                            return string.Empty;
                        }
                    };
                    if (string.Equals(group.ModId, BilingualText.ModId, StringComparison.OrdinalIgnoreCase) &&
                        string.Equals(entry.Key, ModFeatureConfig.KeySearchDebounceMs, StringComparison.Ordinal))
                    {
                        item.SetString = (val) =>
                        {
                            int clamped = ModFeatureConfig.ParseAndClampDebounceMs(val);
                            SetEntryBoxed(entry, clamped.ToString(System.Globalization.CultureInfo.InvariantCulture));
                        };
                    }
                    else
                    {
                        item.SetString = (val) => SetEntryFromInputString(entry, val);
                    }
                }
            }
            else
            {
                return null;
            }

            return item;
        }

        /// <summary>
        /// 扫描官方 GameOptionRegistry 中由第三方模组注册的所有配置与快捷键（含直接注入原版区且未填 source 的条项）
        /// </summary>
        private static void ScanGameOptionRegistryModEntries(List<ModOptionGroup> groups, HashSet<string>? registryMatchedModIds = null)
        {
            try
            {
                var sections = GameOptionRegistry.Sections;
                if (sections == null) return;

                List<LoadedMod>? loadedMods = null;
                try
                {
                    loadedMods = ModLoader.Mods;
                }
                catch (Exception ex)
                {
                    ModLogger.Debug($"ModLoader.Mods exception: {ex.Message}");
                }
                Dictionary<string, LoadedMod>? modById = null;
                Dictionary<Assembly, LoadedMod>? modByAsm = null;
                if (loadedMods != null)
                {
                    modById = new Dictionary<string, LoadedMod>(loadedMods.Count, StringComparer.OrdinalIgnoreCase);
                    modByAsm = new Dictionary<Assembly, LoadedMod>(loadedMods.Count);
                    for (int i = 0; i < loadedMods.Count; i++)
                    {
                        var lm = loadedMods[i];
                        if (lm?.Manifest == null) continue;
                        if (!string.IsNullOrEmpty(lm.Manifest.ID) && !modById.ContainsKey(lm.Manifest.ID))
                        {
                            modById[lm.Manifest.ID] = lm;
                        }
                        if (lm.Assembly != null && !modByAsm.ContainsKey(lm.Assembly))
                        {
                            modByAsm[lm.Assembly] = lm;
                        }
                    }
                }

                foreach (var sec in sections)
                {
                    if (sec == null || sec.entries == null) continue;
                    try
                    {
                        bool isVanillaSec = GameOptionRegistry.IsVanillaSection(sec.id);
                        string rawSecId = !isVanillaSec ? (sec.id ?? string.Empty) : string.Empty;
                        string rawSecTitle = !isVanillaSec ? SafeInvokeString(sec.label, string.Empty, sec.source, sec.id, "Registry.SectionLabel") : string.Empty;

                        foreach (var entry in sec.entries)
                        {
                            if (entry == null) continue;
                            try
                            {
                                if (IsPureVanillaEntry(sec, entry)) continue;

                                string rawSource = !string.IsNullOrEmpty(entry.source)
                                    ? entry.source
                                    : (!isVanillaSec && !string.IsNullOrEmpty(sec.source) ? sec.source : string.Empty);

                                string source = rawSource;
                                string disp = string.Empty;

                                if (!string.IsNullOrEmpty(source))
                                {
                                    if (IsSelfModId(source)) continue;
                                    if (modById != null && modById.TryGetValue(source, out var m) && m?.Manifest != null)
                                    {
                                        if (!string.IsNullOrEmpty(m.Manifest.Name)) disp = m.Manifest.Name!;
                                    }
                                    else if (modByAsm != null)
                                    {
                                        // 若 source 写错或与 Manifest.ID 不一致，通过入口委托归属程序集找回真实模组
                                        Assembly? extAsm = GetEntryExternalAssembly(entry);
                                        if (extAsm == SelfAssembly) continue;
                                        if (extAsm != null && modByAsm.TryGetValue(extAsm, out var asmMod) && asmMod?.Manifest != null)
                                        {
                                            source = asmMod.Manifest.ID ?? source;
                                            if (!string.IsNullOrEmpty(asmMod.Manifest.Name)) disp = asmMod.Manifest.Name!;
                                        }
                                    }
                                }
                                else
                                {
                                    Assembly? extAsm = GetEntryExternalAssembly(entry);
                                    if (extAsm == SelfAssembly) continue;

                                    if (extAsm != null && modByAsm != null && modByAsm.TryGetValue(extAsm, out var m) && m?.Manifest != null)
                                    {
                                        source = m.Manifest.ID ?? string.Empty;
                                        disp = m.Manifest.Name ?? string.Empty;
                                    }

                                    if (string.IsNullOrEmpty(source) && extAsm != null)
                                    {
                                        source = extAsm.GetName().Name ?? "external_mod";
                                    }
                                    if (string.IsNullOrEmpty(source))
                                    {
                                        source = (!isVanillaSec ? sec.id : null) ?? "external_mod";
                                    }
                                }

                                if (IsSelfModId(source)) continue;

                                if (string.IsNullOrEmpty(disp))
                                {
                                    string? secTitle = !isVanillaSec ? SafeInvokeString(sec.label, string.Empty, source, sec.id, "Registry.SectionTitle") : null;
                                    disp = !string.IsNullOrEmpty(secTitle) ? secTitle! : source;
                                }

                                source ??= "external_mod";
                                disp ??= source;

                                var group = GetOrCreateGroup(groups, source, disp);
                                if (!string.IsNullOrEmpty(rawSource) &&
                                    !string.Equals(rawSource, group.ModId, StringComparison.OrdinalIgnoreCase) &&
                                    !group.ExtraNotifyModIds.Any(id => string.Equals(id, rawSource, StringComparison.OrdinalIgnoreCase)))
                                {
                                    group.ExtraNotifyModIds.Add(rawSource);
                                }
                                registryMatchedModIds?.Add(group.ModId);
                                string label = SafeInvokeString(entry.label, entry.id, source, entry.id, "Registry.EntryLabel");
                                string tooltip = SafeInvokeString(entry.tooltip, string.Empty, source, entry.id, "Registry.EntryTooltip");
                                LoadedMod? regOwnerMod = null;
                                if (modById != null && !string.IsNullOrEmpty(group.ModId))
                                {
                                    modById.TryGetValue(group.ModId, out regOwnerMod);
                                }
                                string secLabel = FormatModSectionLabel(!string.IsNullOrEmpty(rawSecTitle) ? rawSecTitle : rawSecId, regOwnerMod, group.ModId);

                                if (entry.kind == GameOptionRegistry.Kind.KeyBind)
                                {
                                    if (ContainsHotkey(group, entry.id, label, rawSecId)) continue;
                                    var rawGetKey = entry.getKey ?? (() => KeyCode.None);
                                    var rawSetKey = entry.setKey;
                                    string hkId = entry.id;
                                    group.Hotkeys.Add(new ModHotkeyEntry
                                    {
                                        Id = hkId,
                                        RawOptionId = entry.id,
                                        ModId = group.ModId,
                                        ModDisplayName = group.DisplayName,
                                        Section = rawSecId,
                                        SectionLabel = secLabel,
                                        DisplayName = label,
                                        Tooltip = tooltip,
                                        GetKey = () =>
                                        {
                                            try
                                            {
                                                if (ComboKeyStore.IsExplicitlyUnbound(hkId))
                                                {
                                                    return KeyCode.None;
                                                }
                                                using (ComboKeyStore.EnterBypass())
                                                {
                                                    return rawGetKey();
                                                }
                                            }
                                            catch (Exception ex)
                                            {
                                                ModLogger.Warn($"Error in GameOptionRegistry GetKey ({hkId}): {ex.Message}");
                                                return KeyCode.None;
                                            }
                                        },
                                        SetKey = (k) =>
                                        {
                                            try
                                            {
                                                if (k == KeyCode.None)
                                                {
                                                    ComboKeyStore.SetExplicitlyUnbound(hkId, true);
                                                }
                                                else
                                                {
                                                    ComboKeyStore.SetExplicitlyUnbound(hkId, false);
                                                }
                                                using (ComboKeyStore.EnterBypass())
                                                {
                                                    rawSetKey?.Invoke(k);
                                                }
                                            }
                                            catch (Exception ex)
                                            {
                                                ModLogger.Warn($"Error in GameOptionRegistry SetKey ({hkId}): {ex.Message}");
                                            }
                                        }
                                    });
                                }
                                else if (entry.kind == GameOptionRegistry.Kind.Toggle ||
                                         entry.kind == GameOptionRegistry.Kind.Slider ||
                                         entry.kind == GameOptionRegistry.Kind.Dropdown)
                                {
                                    if (ContainsGeneral(group, entry.id, label, rawSecId)) continue;
                                    var gen = new ModGeneralEntry
                                    {
                                        Id = entry.id,
                                        ModId = group.ModId,
                                        Section = rawSecId,
                                        SectionLabel = secLabel,
                                        DisplayName = label,
                                        Tooltip = tooltip
                                    };

                                    if (entry.kind == GameOptionRegistry.Kind.Toggle)
                                    {
                                        gen.Kind = OptionKind.Toggle;
                                        var rawGetBool = entry.getBool;
                                        gen.GetBool = () =>
                                        {
                                            try
                                            {
                                                return rawGetBool != null && rawGetBool();
                                            }
                                            catch (Exception ex)
                                            {
                                                MarkDegradedEntry(group.ModId, entry.id, "Registry.GetBool", ex);
                                                return false;
                                            }
                                        };
                                        var rawSetBool = entry.setBool;
                                        gen.SetBool = (val) =>
                                        {
                                            try { rawSetBool?.Invoke(val); }
                                            catch (Exception ex) { ModLogger.Warn($"Error in registry SetBool ({entry.id}): {ex.Message}"); }
                                        };
                                    }
                                    else if (entry.kind == GameOptionRegistry.Kind.Slider)
                                    {
                                        gen.Kind = OptionKind.Slider;
                                        var rawGetFloat = entry.getFloat;
                                        gen.GetFloat = () =>
                                        {
                                            try
                                            {
                                                return rawGetFloat != null ? rawGetFloat() : entry.min;
                                            }
                                            catch (Exception ex)
                                            {
                                                MarkDegradedEntry(group.ModId, entry.id, "Registry.GetFloat", ex);
                                                return entry.min;
                                            }
                                        };
                                        var rawSetFloat = entry.setFloat;
                                        gen.SetFloat = (val) =>
                                        {
                                            try { rawSetFloat?.Invoke(val); }
                                            catch (Exception ex) { ModLogger.Warn($"Error in registry SetFloat ({entry.id}): {ex.Message}"); }
                                        };
                                        gen.Min = entry.min;
                                        gen.Max = entry.max;
                                        gen.WholeNumbers = entry.wholeNumbers;
                                        gen.ValueFormatter = entry.valueText;
                                    }
                                    else if (entry.kind == GameOptionRegistry.Kind.Dropdown)
                                    {
                                        gen.Kind = OptionKind.Dropdown;
                                        var rawGetIndex = entry.getIndex;
                                        gen.GetIndex = () =>
                                        {
                                            try
                                            {
                                                return rawGetIndex != null ? rawGetIndex() : 0;
                                            }
                                            catch (Exception ex)
                                            {
                                                MarkDegradedEntry(group.ModId, entry.id, "Registry.GetIndex", ex);
                                                return 0;
                                            }
                                        };
                                        var rawSetIndex = entry.setIndex;
                                        gen.SetIndex = (idx) =>
                                        {
                                            try { rawSetIndex?.Invoke(idx); }
                                            catch (Exception ex) { ModLogger.Warn($"Error in registry SetIndex ({entry.id}): {ex.Message}"); }
                                        };
                                        var rawOptions = entry.options;
                                        gen.GetChoices = () =>
                                        {
                                            try
                                            {
                                                return rawOptions != null ? rawOptions() : new List<string>(0);
                                            }
                                            catch (Exception ex)
                                            {
                                                MarkDegradedEntry(group.ModId, entry.id, "Registry.GetChoices", ex);
                                                return new List<string>(0);
                                            }
                                        };
                                    }

                                    group.GeneralSettings.Add(gen);
                                }
                            }
                            catch (Exception ex)
                            {
                                ModLogger.Warn($"Error scanning GameOptionRegistry entry in section '{sec.id}': {ex.Message}");
                            }
                        }
                    }
                    catch (Exception ex)
                    {
                        ModLogger.Warn($"Error scanning GameOptionRegistry section '{sec?.id}': {ex.Message}");
                    }
                }
            }
            catch (Exception ex)
            {
                ModLogger.Warn($"Error scanning GameOptionRegistry mod entries: {ex.Message}");
            }
        }
    }
}
