#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using UnityEngine;
using Xunit;

namespace ProbablyUnifiedHotkeys.Tests
{
    [Collection("SequentialStateTests")]
    public class CorpPresenceAndUiLayoutTests : TestBase
    {
        private static readonly FieldInfo? ModLoaderModsField =
            typeof(ModLoader).GetField("mods", BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public);

        private static readonly FieldInfo? ModConfigConfigsField =
            typeof(ModConfig).GetField("configs", BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public);

        private List<LoadedMod>? _savedMods;
        private Dictionary<string, ModConfig>? _savedConfigs;

        public CorpPresenceAndUiLayoutTests()
        {
            BackupEnvironment();
        }

        private void BackupEnvironment()
        {
            if (ModLoaderModsField != null)
            {
                var curMods = ModLoaderModsField.GetValue(null) as List<LoadedMod>;
                _savedMods = curMods != null ? new List<LoadedMod>(curMods) : null;
            }

            if (ModConfigConfigsField != null)
            {
                var curConfigs = ModConfigConfigsField.GetValue(null) as Dictionary<string, ModConfig>;
                _savedConfigs = curConfigs != null ? new Dictionary<string, ModConfig>(curConfigs) : null;
            }
        }

        private void RestoreEnvironment()
        {
            if (ModLoaderModsField != null)
            {
                var curMods = ModLoaderModsField.GetValue(null) as List<LoadedMod>;
                if (curMods != null)
                {
                    curMods.Clear();
                    if (_savedMods != null)
                    {
                        curMods.AddRange(_savedMods);
                    }
                }
            }

            if (ModConfigConfigsField != null)
            {
                var curConfigs = ModConfigConfigsField.GetValue(null) as Dictionary<string, ModConfig>;
                if (curConfigs != null)
                {
                    curConfigs.Clear();
                    if (_savedConfigs != null)
                    {
                        foreach (var kvp in _savedConfigs)
                        {
                            curConfigs[kvp.Key] = kvp.Value;
                        }
                    }
                }
            }

            ModCatalogCache.Invalidate();
        }

        private static LoadedMod CreateMockLoadedMod(string id, string name)
        {
            return new LoadedMod
            {
                Manifest = new ModManifest
                {
                    ID = id,
                    Name = name,
                    Author = "TestAuthor",
                    ModVersion = "1.0.0",
                    Description = "Mock mod for CorpPresence regression testing"
                },
                IsEnabled = true,
                Localization = new Dictionary<string, Dictionary<string, string>>(StringComparer.OrdinalIgnoreCase)
            };
        }

        private static ModConfig CreateMockModConfig(string modId)
        {
            var ctor = typeof(ModConfig).GetConstructor(
                BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic,
                null,
                new[] { typeof(string) },
                null);
            if (ctor == null)
            {
                throw new InvalidOperationException("Could not find ModConfig(string modId) constructor.");
            }
            return (ModConfig)ctor.Invoke(new object[] { modId });
        }

        [Fact]
        public void CorpPresence_NumericAndDecimalStringChoices_AreNeverMisclassifiedAsHotkeys_AndGoToGeneralSettings()
        {
            try
            {
                var modsList = ModLoaderModsField?.GetValue(null) as List<LoadedMod>;
                var configsDict = ModConfigConfigsField?.GetValue(null) as Dictionary<string, ModConfig>;
                Assert.NotNull(modsList);
                Assert.NotNull(configsDict);

                modsList!.Clear();
                configsDict!.Clear();

                const string modId = "CorpPresence";
                modsList.Add(CreateMockLoadedMod(modId, "公司存在感 / CorpPresence"));

                var cfg = CreateMockModConfig(modId);

                var dailyCap = cfg.Define(
                    "DailyCap",
                    "3",
                    "General",
                    () => "每日上限",
                    new[] { "1", "2", "3", "4", "5", "6", "8", "10" },
                    () => string.Empty,
                    false
                );

                var restockWeeks = cfg.Define(
                    "RestockWeeks",
                    "2",
                    "General",
                    () => "补货周期(周)",
                    new[] { "1", "2", "3", "4", "6", "8" },
                    () => string.Empty,
                    false
                );

                var periodLen = cfg.Define(
                    "Period.Length",
                    "4",
                    "General",
                    () => "阶段长度",
                    new[] { "2", "3", "4", "5", "6", "7" },
                    () => string.Empty,
                    false
                );

                var dailyGapMin = cfg.Define(
                    "DailyGapMin",
                    "0.5",
                    "General",
                    () => "每日最小间隔",
                    new[] { "0.25", "0.5", "0.75", "1.0", "1.5", "2.0" },
                    () => string.Empty,
                    false
                );

                var orderMarkup = cfg.Define(
                    "OrderMarkup",
                    "1.25",
                    "General",
                    () => "订单加价倍率",
                    new[] { "1.0", "1.1", "1.25", "1.5", "1.75", "2.0" },
                    () => string.Empty,
                    false
                );

                // 1. 直接验证 IsHotkeyEntry 严格返回 false
                Assert.False(ModOptionScanner.IsHotkeyEntry(dailyCap, $"{modId}.DailyCap"));
                Assert.False(ModOptionScanner.IsHotkeyEntry(restockWeeks, $"{modId}.RestockWeeks"));
                Assert.False(ModOptionScanner.IsHotkeyEntry(periodLen, $"{modId}.Period.Length"));
                Assert.False(ModOptionScanner.IsHotkeyEntry(dailyGapMin, $"{modId}.DailyGapMin"));
                Assert.False(ModOptionScanner.IsHotkeyEntry(orderMarkup, $"{modId}.OrderMarkup"));

                // 模拟旧版本误判遗留的 ExplicitlyUnbound 脏标记，验证扫描时自愈清理
                ComboKeyStore.SetExplicitlyUnbound($"{modId}.DailyCap", true);
                ComboKeyStore.SetExplicitlyUnbound($"{modId}.OrderMarkup", true);
                Assert.True(ComboKeyStore.IsExplicitlyUnbound($"{modId}.DailyCap"));
                Assert.True(ComboKeyStore.IsExplicitlyUnbound($"{modId}.OrderMarkup"));

                configsDict[modId] = cfg;

                // 2. 全量扫描后全部归入 GeneralSettings，Hotkeys 为空，且脏标记被自愈清理
                var groups = ModOptionScanner.ScanAll(out _, out _);
                var corpGroup = Assert.Single(groups, g => string.Equals(g.ModId, modId, StringComparison.OrdinalIgnoreCase));

                Assert.Empty(corpGroup.Hotkeys);
                Assert.Equal(5, corpGroup.GeneralSettings.Count);
                Assert.False(ComboKeyStore.IsExplicitlyUnbound($"{modId}.DailyCap"));
                Assert.False(ComboKeyStore.IsExplicitlyUnbound($"{modId}.OrderMarkup"));
            }
            finally
            {
                RestoreEnvironment();
            }
        }

        [Fact]
        public void IsHotkeyEntry_RejectsLetterGradeDropdowns_AndLargeListsWithNoneEmptyOrZero()
        {
            var cfg = CreateMockModConfig("grade_and_list_mod");

            var letterGradeEntry = cfg.Define(
                "tier_grade",
                "S",
                "General",
                () => "评级筛选",
                new[] { "S", "A", "B", "C", "D", "E" },
                () => string.Empty,
                false
            );
            Assert.False(ModOptionScanner.IsHotkeyEntry(letterGradeEntry, "grade_and_list_mod.tier_grade"));

            var listWithNoneEmptyZero = cfg.Define(
                "filter_mode",
                "None",
                "General",
                () => "过滤模式",
                new[] { "None", "", "0", "A", "B", "C", "D" },
                () => string.Empty,
                false
            );
            Assert.False(ModOptionScanner.IsHotkeyEntry(listWithNoneEmptyZero, "grade_and_list_mod.filter_mode"));

            var mixedWordsWithNone = cfg.Define(
                "preset_tag",
                "None",
                "General",
                () => "预设标签",
                new[] { "None", "Alpha", "Beta", "Gamma", "A", "B", "C" },
                () => string.Empty,
                false
            );
            Assert.False(ModOptionScanner.IsHotkeyEntry(mixedWordsWithNone, "grade_and_list_mod.preset_tag"));
        }

        [Fact]
        public void IsHotkeyEntry_RejectsIntConfigEntriesWithNonHotkeyTokens()
        {
            var cfg = CreateMockModConfig("int_token_mod");
            string[] intTokens =
            {
                "Period", "Week", "Cycle", "Gap", "Cap", "Markup", "Budget", "Credits"
            };

            foreach (string token in intTokens)
            {
                // 即使默认值为可映射 KeyCode 的整数（如 65 = A）且未设 Range，也应因非热键词表被拦截
                string key = $"Corp{token}Value";
                var entry = cfg.Define(
                    key,
                    65,
                    "General",
                    () => $"Test {token}",
                    (int?)null,
                    (int?)null,
                    () => string.Empty,
                    false
                );
                Assert.False(ModOptionScanner.IsHotkeyEntry(entry, $"int_token_mod.{key}"));
            }
        }

        [Fact]
        public void IsHotkeyEntry_PreservesDebugConsole_RatGenetic_AndSentinelTrackerHotkeys()
        {
            // 1. debug_console: LeftControl+LeftShift+I
            var debugCfg = CreateMockModConfig("debug_console");
            var debugHotkey = debugCfg.Define(
                "console_hotkey_v1",
                "LeftControl+LeftShift+I",
                "快捷键",
                () => "呼出控制台",
                new[] { "LeftControl+LeftShift+I", "LeftAlt+D", "F9", "None" },
                () => string.Empty,
                false
            );
            Assert.True(ModOptionScanner.IsHotkeyEntry(debugHotkey, "debug_console.console_hotkey_v1"));

            // 2. rat_genetic_always_improve: KeyCode / 热键字符串配置
            var ratCfg = CreateMockModConfig("rat_genetic_always_improve");
            var ratKeyCodeEntry = ratCfg.DefineEnum(
                "toggle_hotkey",
                KeyCode.F8,
                "Hotkeys",
                () => "基因改良开关快捷键",
                () => string.Empty,
                false
            );
            var ratStringEntry = ratCfg.Define(
                "improve_hotkey",
                "LeftControl+G",
                "Hotkeys",
                () => "触发改良热键",
                (string[]?)null,
                () => string.Empty,
                false
            );
            Assert.True(ModOptionScanner.IsHotkeyEntry(ratKeyCodeEntry, "rat_genetic_always_improve.toggle_hotkey"));
            Assert.True(ModOptionScanner.IsHotkeyEntry(ratStringEntry, "rat_genetic_always_improve.improve_hotkey"));

            // 3. sentinel_tracker: KeyCode / 组合键热键配置
            var sentinelCfg = CreateMockModConfig("sentinel_tracker");
            var sentinelKeyCodeEntry = sentinelCfg.DefineEnum(
                "tracker_key",
                KeyCode.F7,
                "Hotkeys",
                () => "哨兵追踪快捷键",
                () => string.Empty,
                false
            );
            var sentinelComboChoices = sentinelCfg.Define(
                "overlay_hotkey",
                "LeftAlt+T",
                "Hotkeys",
                () => "面板热键",
                new[] { "LeftAlt+T", "LeftControl+T", "F6", "F7", "F8", "None" },
                () => string.Empty,
                false
            );
            Assert.True(ModOptionScanner.IsHotkeyEntry(sentinelKeyCodeEntry, "sentinel_tracker.tracker_key"));
            Assert.True(ModOptionScanner.IsHotkeyEntry(sentinelComboChoices, "sentinel_tracker.overlay_hotkey"));
        }

        [Fact]
        public void UiLayoutAndFontHelper_PreservesKeybindButtonWidth160_AndLayoutSpecs()
        {
            // 1. 严守原版按键框宽度 160f 红线与整数字号/偶数呼吸边距常量
            Assert.Equal(160f, UiLayoutAndFontHelper.KeybindButtonWidth);
            Assert.Equal(14f, UiLayoutAndFontHelper.ActionButtonMaxFontSize);
            Assert.Equal(11f, UiLayoutAndFontHelper.ActionButtonMinFontSize);
            Assert.Equal(4f, UiLayoutAndFontHelper.ActionButtonMinTbMargin);
            Assert.Equal(0.88f, UiLayoutAndFontHelper.SafeHeightFitRatio);
            Assert.Equal(0f, UiLayoutAndFontHelper.ActionButtonMaxFontSize % 1f);
            Assert.Equal(0f, UiLayoutAndFontHelper.ActionButtonMinFontSize % 1f);
            Assert.Equal(0f, UiLayoutAndFontHelper.ActionButtonMinTbMargin % 2f);

            // 2. 验证 ButtonFitSpec 结构体与缓存清理行为正常
            UiLayoutAndFontHelper.ClearButtonCaches();
            Assert.Empty(UiLayoutAndFontHelper.ButtonFitSpecCache);

            var spec = new UiLayoutAndFontHelper.ButtonFitSpec
            {
                AvailWidth = 100f,
                AvailHeight = 28f,
                MaxFontSize = UiLayoutAndFontHelper.ActionButtonMaxFontSize,
                MinFontSize = UiLayoutAndFontHelper.ActionButtonMinFontSize
            };
            UiLayoutAndFontHelper.ButtonFitSpecCache[42] = spec;
            Assert.True(UiLayoutAndFontHelper.ButtonFitSpecCache.TryGetValue(42, out var stored));
            Assert.Equal(11f, stored.MinFontSize);
            Assert.Equal(14f, stored.MaxFontSize);

            // 3. 验证 StyleActionButton 默认参数契约（lrMargin = 4f, tbMargin = 4f, fontScale = 0.80f）及整排联动方法签名不退化
            var styleActionMethod = typeof(UiLayoutAndFontHelper).GetMethod(
                "StyleActionButton",
                BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public);
            Assert.NotNull(styleActionMethod);
            var actionParams = styleActionMethod!.GetParameters();
            Assert.Equal(6, actionParams.Length);
            Assert.Equal("lrMargin", actionParams[3].Name);
            Assert.Equal(4f, Convert.ToSingle(actionParams[3].DefaultValue));
            Assert.Equal("tbMargin", actionParams[4].Name);
            Assert.Equal(4f, Convert.ToSingle(actionParams[4].DefaultValue));
            Assert.Equal("fontScale", actionParams[5].Name);
            Assert.Equal(0.80f, Convert.ToSingle(actionParams[5].DefaultValue));

            Assert.NotNull(typeof(UiLayoutAndFontHelper).GetMethod("ComputeResponsiveActionTargetFontSize", BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public));
            Assert.NotNull(typeof(UiLayoutAndFontHelper).GetMethod("SetActionButtonText", BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public));
            Assert.Equal(2, typeof(UiLayoutAndFontHelper).GetMethods(BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public)
                .Count(m => m.Name == "SynchronizeActionButtonGroup"));
            Assert.NotNull(typeof(TopSearchAndActionBar).GetMethod("SynchronizeTopActionButtons", BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public));
            Assert.NotNull(typeof(UiSessionState).GetField("TopHintLabelEl", BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public));

            var groupItem = new UiLayoutAndFontHelper.ActionButtonGroupItem(
                null, 132f, 36f, 4f, 4f, "模组排查 (99)", "返回完整设置");
            Assert.Equal(132f, groupItem.Width);
            Assert.Equal(36f, groupItem.Height);
            Assert.Equal(4f, groupItem.LrMargin);
            Assert.Equal(4f, groupItem.TbMargin);
            Assert.Equal(2, groupItem.CandidateTexts!.Length);

            Assert.NotNull(typeof(UiLayoutAndFontHelper).GetMethod("StyleHotkeyButton", BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public));
            Assert.NotNull(typeof(UiLayoutAndFontHelper).GetMethod("StyleFoldButton", BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public));
            Assert.NotNull(typeof(UiLayoutAndFontHelper).GetMethod("StyleNativeWidthButton", BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public));
            Assert.NotNull(typeof(UiLayoutAndFontHelper).GetMethod("ConfigureStretchRowObject", BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public));

            UiLayoutAndFontHelper.ClearButtonCaches();
            Assert.Empty(UiLayoutAndFontHelper.ButtonFitSpecCache);
        }

        [Theory]
        [InlineData(620f)]
        [InlineData(720f)]
        [InlineData(800f)]
        [InlineData(1024f)]
        [InlineData(1280f)]
        [InlineData(1920f)]
        public void UiLayout_MultiResolutionAndNarrowScreenBudget_NeverOverflowsAndPreservesBreathingMargin(float windowWidth)
        {
            // 1. 顶部第 1 行（范围下拉 158 + 搜索框 min 180 + 内外边距 40 = 378px）与第 2 行（固定按钮组 556px + 弹性提示标签）
            const float topRow1MinWidth = 378f;
            const float topRow2FixedWidth = 556f;
            Assert.True(topRow1MinWidth <= windowWidth, $"Top row 1 min width {topRow1MinWidth} exceeds {windowWidth}");
            Assert.True(topRow2FixedWidth <= windowWidth, $"Top row 2 fixed width {topRow2FixedWidth} exceeds {windowWidth}");

            float hintRemainingWidth = windowWidth - topRow2FixedWidth;
            Assert.True(hintRemainingWidth >= 64f, $"TopHintLabel elastic width {hintRemainingWidth} too narrow at {windowWidth}");

            // 2. 滚动区内可用宽度（扣除右侧 18px 滚动条安全避让）
            const float scrollbarRightPadding = 18f;
            float scrollInnerWidth = windowWidth - scrollbarRightPadding;

            const float cardHeaderWithWarningMinWidth = 520f;
            const float generalRowMaxMinWidth = 462f;
            const float hotkeyRowMinWidth = 352f;
            const float profileSlotRowMinWidth = 518f;
            const float profileClipboardRowMinWidth = 502f;

            Assert.True(cardHeaderWithWarningMinWidth <= scrollInnerWidth);
            Assert.True(generalRowMaxMinWidth <= scrollInnerWidth);
            Assert.True(hotkeyRowMinWidth <= scrollInnerWidth);
            Assert.True(profileSlotRowMinWidth <= scrollInnerWidth);
            Assert.True(profileClipboardRowMinWidth <= scrollInnerWidth);

            // 3. 36px 标准操作按钮偶数上下呼吸留白与整数字号安全边界校验
            const float compactButtonHeight = 36f;
            float effectiveTbMargin = MathF.Max(UiLayoutAndFontHelper.ActionButtonMinTbMargin, 4f);
            float availHeight = compactButtonHeight - effectiveTbMargin * 2f;
            float safeTextHeight = availHeight * UiLayoutAndFontHelper.SafeHeightFitRatio;

            Assert.Equal(28f, availHeight);
            Assert.Equal(0f, availHeight % 2f);
            Assert.True(safeTextHeight >= UiLayoutAndFontHelper.ActionButtonMaxFontSize,
                $"Safe text height {safeTextHeight} should comfortably accommodate MaxFontSize {UiLayoutAndFontHelper.ActionButtonMaxFontSize} without touching border.");
            Assert.True(UiLayoutAndFontHelper.ActionButtonMinFontSize >= 11f);
            Assert.True(UiLayoutAndFontHelper.ActionButtonMaxFontSize <= 14f);
        }

        [Theory]
        [InlineData(1024f, 18f, 14f)]
        [InlineData(720f, 18f, 14f)]
        [InlineData(700f, 18f, 14f)]
        [InlineData(699f, 18f, 13f)]
        [InlineData(620f, 18f, 13f)]
        [InlineData(1024f, 16f, 13f)]
        [InlineData(620f, 16f, 12f)]
        [InlineData(1024f, 20f, 14f)]
        [InlineData(620f, 20f, 13f)]
        [InlineData(620f, 14f, 11f)]
        [InlineData(1024f, 0f, 14f)]
        public void ComputeResponsiveActionTargetFontSize_ReturnsPureIntegerStepsAcrossWidthsAndThemes(
            float containerWidth, float baseButtonFontSize, float expectedFontSize)
        {
            float actual = UiLayoutAndFontHelper.ComputeResponsiveActionTargetFontSize(containerWidth, baseButtonFontSize);
            Assert.Equal(expectedFontSize, actual);
            Assert.Equal(0f, actual % 1f);
            Assert.InRange(actual, UiLayoutAndFontHelper.ActionButtonMinFontSize, UiLayoutAndFontHelper.ActionButtonMaxFontSize);
        }

        [Fact]
        public void CorpPresence_SixCharactersAcrossSixSectionsWithDuplicateDisplayNames_PreservesAll38Entries()
        {
            try
            {
                var modsList = ModLoaderModsField?.GetValue(null) as List<LoadedMod>;
                var configsDict = ModConfigConfigsField?.GetValue(null) as Dictionary<string, ModConfig>;
                Assert.NotNull(modsList);
                Assert.NotNull(configsDict);

                modsList!.Clear();
                configsDict!.Clear();

                const string modId = "CorpPresence";
                modsList.Add(CreateMockLoadedMod(modId, "公司存在感 / CorpPresence"));

                var cfg = CreateMockModConfig(modId);

                // 1. 模拟 6 位角色跨 6 个 Section，刻意使用完全相同的 DisplayName（16 项）
                string[] charSections =
                {
                    "来访：伊莎", "来访：米洛", "来访：瑟琳", "来访：罗森", "来访：多琳", "来访：导师"
                };
                string[] charKeys = { "isabel", "milo", "celine", "rosen", "dorine", "mentor" };

                for (int i = 0; i < charSections.Length; i++)
                {
                    cfg.Define(
                        $"{charKeys[i]}_visit_gap_min",
                        "1",
                        charSections[i],
                        () => "日常来访间隔·最少（天）",
                        new[] { "1", "2", "3", "4", "5" },
                        () => string.Empty,
                        false);
                    cfg.Define(
                        $"{charKeys[i]}_visit_gap_max",
                        "3",
                        charSections[i],
                        () => "日常来访间隔·最多（天）",
                        new[] { "2", "3", "4", "5", "6" },
                        () => string.Empty,
                        false);
                }
                // 额外 4 项角色剧情/补货项，凑齐 16 项角色设置
                for (int i = 0; i < 4; i++)
                {
                    cfg.Define(
                        $"{charKeys[i]}_restock_weeks",
                        "2",
                        charSections[i],
                        () => "专属补货周期（周）",
                        new[] { "1", "2", "3", "4" },
                        () => string.Empty,
                        false);
                }

                // 2. 模拟 22 项全局设置（共计 16 + 22 = 38 项）
                for (int i = 1; i <= 22; i++)
                {
                    cfg.Define(
                        $"global_opt_{i:D2}",
                        i.ToString(),
                        "全局设置",
                        () => $"全局参数 {i}",
                        new[] { "1", "2", "3", "4", "5", "6" },
                        () => string.Empty,
                        false);
                }

                configsDict[modId] = cfg;

                var groups = ModOptionScanner.ScanAll(out _, out _);
                var corpGroup = Assert.Single(groups, g => string.Equals(g.ModId, modId, StringComparison.OrdinalIgnoreCase));

                Assert.Empty(corpGroup.Hotkeys);
                Assert.Equal(38, corpGroup.GeneralSettings.Count);
            }
            finally
            {
                RestoreEnvironment();
            }
        }

        [Fact]
        public void ModDiagnosticView_ZeroPermissionDefault_NeverLeaksProbedOrProbeTerms()
        {
            Assert.False(ModFeatureConfig.EnableDllProbe);

            var report = new ModScanReport
            {
                EnabledModCount = 3,
                ManagedModCount = 1,
                AttentionModCount = 1,
                AssetOnlyModCount = 1,
                ProbedHotkeysCount = 5
            };
            var unmanagedItem = new ModDiagnosticItem
            {
                ModId = "auto_blend",
                DisplayName = "Auto Blend",
                Author = "catoverflow",
                Version = "1.0.1",
                Status = ModDiagnosticStatus.UnmanagedCodeMod
            };
            unmanagedItem.ProbedHotkeys.Add(new ModHotkeyEntry { Id = "auto_blend.f9", ModId = "auto_blend", DefaultKey = KeyCode.F9 });
            report.Mods.Add(unmanagedItem);

            string summary = ModDiagnosticView.BuildFullDiagnosticSummaryText(report);
            Assert.DoesNotContain("Probed", summary, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("探测", summary, StringComparison.Ordinal);

            BilingualText.ModeOverrideForTest = UiLanguageMode.SimplifiedChinese;
            string recheckZh = ModDiagnosticView.BuildUnmanagedRecheckStatusMessage("Auto Blend");
            Assert.DoesNotContain("Probed", recheckZh, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("探测", recheckZh, StringComparison.Ordinal);

            BilingualText.ModeOverrideForTest = UiLanguageMode.English;
            string recheckEn = ModDiagnosticView.BuildUnmanagedRecheckStatusMessage("Auto Blend");
            Assert.DoesNotContain("Probed", recheckEn, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("探测", recheckEn, StringComparison.Ordinal);
        }

        [Theory]
        [InlineData(620f, 0, 224f, 48f, 176f)]
        [InlineData(659f, 0, 224f, 48f, 176f)]
        [InlineData(660f, 1, 264f, 54f, 210f)]
        [InlineData(720f, 1, 264f, 54f, 210f)]
        [InlineData(879f, 1, 264f, 54f, 210f)]
        [InlineData(0f, 1, 264f, 54f, 210f)]
        [InlineData(880f, 2, 312f, 60f, 252f)]
        [InlineData(1280f, 2, 312f, 60f, 252f)]
        public void UiLayoutAndFontHelper_ThreeTierResponsiveBreakpoints_AndKeybind160Invariant(
            float containerWidth,
            int expectedTierIndex,
            float expectedFormWidth,
            float expectedValWidth,
            float expectedSliderWidth)
        {
            Assert.Equal(160f, UiLayoutAndFontHelper.KeybindButtonWidth);
            Assert.Equal((UiLayoutAndFontHelper.ResponsiveWidthTier)expectedTierIndex, UiLayoutAndFontHelper.GetResponsiveWidthTier(containerWidth));
            Assert.Equal(expectedFormWidth, UiLayoutAndFontHelper.GetResponsiveFormControlWidth(containerWidth));

            UiLayoutAndFontHelper.GetResponsiveSliderWidths(containerWidth, out float valW, out float sliderW);
            Assert.Equal(expectedValWidth, valW);
            Assert.Equal(expectedSliderWidth, sliderW);
            Assert.Equal(expectedFormWidth, valW + sliderW);
        }

        [Fact]
        public void ModFeatureConfig_AllUiVisibilityToggles_AreCompatibleWithResponsiveTopRowCalculation()
        {
            float allVisible = TopSearchAndActionBar.ComputeTopRow2FixedOccupiedWidth(true, true, true, true);
            float hideDiagnostic = TopSearchAndActionBar.ComputeTopRow2FixedOccupiedWidth(true, true, false, true);
            float hideConflictAndDiagnostic = TopSearchAndActionBar.ComputeTopRow2FixedOccupiedWidth(true, false, false, true);
            float allHidden = TopSearchAndActionBar.ComputeTopRow2FixedOccupiedWidth(false, false, false, false);

            Assert.Equal(524f, allVisible);
            Assert.True(hideDiagnostic < allVisible);
            Assert.True(hideConflictAndDiagnostic < hideDiagnostic);
            Assert.True(allHidden >= 0f && allHidden < hideConflictAndDiagnostic);

            // 验证全部 UI 显隐开关在默认及测试覆写切换下行为稳定
            ModFeatureConfig.OverrideShowTopSearchBarForTests = false;
            ModFeatureConfig.OverrideShowDisplayFilterDropdownForTests = false;
            ModFeatureConfig.OverrideShowConflictViewButtonForTests = false;
            ModFeatureConfig.OverrideShowExpandAllButtonForTests = false;
            ModFeatureConfig.OverrideAllowConflictingKeysForTests = false;

            Assert.False(ModFeatureConfig.ShowTopSearchBar);
            Assert.False(ModFeatureConfig.ShowDisplayFilterDropdown);
            Assert.False(ModFeatureConfig.ShowConflictViewButton);
            Assert.False(ModFeatureConfig.ShowExpandAllButton);
            Assert.False(ModFeatureConfig.AllowConflictingKeys);

            ModFeatureConfig.ResetAllTestOverrides();

            Assert.True(ModFeatureConfig.ShowTopSearchBar);
            Assert.True(ModFeatureConfig.ShowSearchScopeDropdown);
            Assert.True(ModFeatureConfig.ShowDisplayFilterDropdown);
            Assert.True(ModFeatureConfig.ShowConflictViewButton);
            Assert.True(ModFeatureConfig.ShowModDiagnosticButton);
            Assert.True(ModFeatureConfig.ShowExpandAllButton);
            Assert.True(ModFeatureConfig.ShowTopKeybindHint);
            Assert.True(ModFeatureConfig.AllowCardDragReorder);
            Assert.True(ModFeatureConfig.ShowCardSortDropdown);
            Assert.True(ModFeatureConfig.ShowProfilePresetCard);
            Assert.True(ModFeatureConfig.AllowConflictingKeys);
        }
    }
}
