#nullable enable
using System;
using System.Collections.Generic;
using System.Reflection;
using UnityEngine;
using Xunit;

namespace ProbablyUnifiedHotkeys.Tests
{
    [Collection("SequentialStateTests")]
    public class WorkshopAdaptationTests : TestBase
    {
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
        public void TryParseComboString_SupportsFullLeftRightModifierTokens_ForDebugConsole()
        {
            Assert.True(ModOptionScanner.TryParseComboString("LeftControl+LeftShift+I", out var mods1, out var key1));
            Assert.Equal(KeyModifierMask.Ctrl | KeyModifierMask.Shift, mods1);
            Assert.Equal(KeyCode.I, key1);

            Assert.True(ModOptionScanner.TryParseComboString("LeftAlt+D", out var mods2, out var key2));
            Assert.Equal(KeyModifierMask.Alt, mods2);
            Assert.Equal(KeyCode.D, key2);

            Assert.True(ModOptionScanner.TryParseComboString("RightControl+RightShift+X", out var mods3, out var key3));
            Assert.Equal(KeyModifierMask.Ctrl | KeyModifierMask.Shift, mods3);
            Assert.Equal(KeyCode.X, key3);

            Assert.True(ModOptionScanner.TryParseComboString("RightAlt+F5", out var mods4, out var key4));
            Assert.Equal(KeyModifierMask.Alt, mods4);
            Assert.Equal(KeyCode.F5, key4);

            // Standalone modifier without '+' still parses as primary KeyCode
            Assert.True(ModOptionScanner.TryParseComboString("LeftControl", out var mods5, out var key5));
            Assert.Equal(KeyModifierMask.None, mods5);
            Assert.Equal(KeyCode.LeftControl, key5);
        }

        [Fact]
        public void IsHotkeyEntry_RecognizesComboChoices_AndRejectsRegularDropdowns()
        {
            var cfg = CreateMockModConfig("debug_console");

            // Small combo preset dropdown with hotkey identifier -> recognized as hotkey
            var comboChoicesEntry = cfg.Define(
                "console_hotkey_v1",
                "LeftControl+LeftShift+I",
                "快捷键",
                () => "呼出控制台",
                new[] { "LeftControl+LeftShift+I", "LeftAlt+D", "F9", "None" },
                () => string.Empty,
                false
            );
            Assert.True(ModOptionScanner.IsHotkeyEntry(comboChoicesEntry, "debug_console.console_hotkey_v1"));

            // Large combo preset dropdown (>5 choices) -> recognized as hotkey
            var largeComboEntry = cfg.Define(
                "custom_bind",
                "F3",
                "快捷键",
                () => "开关面板",
                new[] { "F1", "F2", "F3", "F4", "Ctrl+F5", "Alt+F6" },
                () => string.Empty,
                false
            );
            Assert.True(ModOptionScanner.IsHotkeyEntry(largeComboEntry, "debug_console.custom_bind"));

            // Normal non-hotkey dropdowns -> must NOT be misclassified as hotkeys
            var themeEntry = cfg.Define(
                "theme_v1",
                "dark",
                "外观",
                () => "界面主题",
                new[] { "dark", "light" },
                () => string.Empty,
                false
            );
            Assert.False(ModOptionScanner.IsHotkeyEntry(themeEntry, "debug_console.theme_v1"));

            var numericStringChoices = cfg.Define(
                "mode_choice",
                "0",
                "General",
                () => "Mode",
                new[] { "0", "1" },
                () => string.Empty,
                false
            );
            Assert.False(ModOptionScanner.IsHotkeyEntry(numericStringChoices, "debug_console.mode_choice"));
        }

        [Fact]
        public void SectionLocalizer_TranslatesNewWorkshopSections_BehaviorAndMaintenance()
        {
            BilingualText.ModeOverrideForTest = UiLanguageMode.SimplifiedChinese;
            Assert.Equal("行为设置", SectionLocalizer.FormatModSectionLabel("behavior"));
            Assert.Equal("维护与重置", SectionLocalizer.FormatModSectionLabel("maintenance"));

            BilingualText.ModeOverrideForTest = UiLanguageMode.English;
            Assert.Equal("Behavior", SectionLocalizer.FormatModSectionLabel("behavior"));
            Assert.Equal("Maintenance", SectionLocalizer.FormatModSectionLabel("maintenance"));
        }
    }
}
