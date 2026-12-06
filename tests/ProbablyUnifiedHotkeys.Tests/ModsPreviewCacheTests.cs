#nullable enable
using System;
using System.Reflection;
using Xunit;

namespace ProbablyUnifiedHotkeys.Tests
{
    [Collection("SequentialStateTests")]
    public class ModsPreviewCacheTests : TestBase
    {
        [Fact]
        public void ModsPreviewCacheToggled_AndOverrideForTests_WorkAndResetCleanly()
        {
            ModUIManagerPerfHelper.ClearPreviewCaches();
            Assert.True(ModFeatureConfig.EnableModsPreviewCache);

            bool? observedToggle = null;
            Action<bool> handler = enabled =>
            {
                observedToggle = enabled;
                if (!enabled)
                {
                    ModUIManagerPerfHelper.ClearPreviewCaches();
                }
            };

            ModFeatureConfig.ModsPreviewCacheToggled += handler;
            try
            {
                ModUIManagerPerfHelper.MarkKnownNoLocalPreviewForTest("workshop_no_local_1");
                Assert.Equal(1, ModUIManagerPerfHelper.KnownNoLocalPreviewCount);

                ModFeatureConfig.OverrideEnableModsPreviewCacheForTests = false;
                Assert.False(ModFeatureConfig.EnableModsPreviewCache);

                // 通过事件委托模拟配置项变更回调触发关闭清理
                var evtField = typeof(ModFeatureConfig).GetField(
                    "ModsPreviewCacheToggled",
                    BindingFlags.Static | BindingFlags.NonPublic);
                var evtDelegate = evtField?.GetValue(null) as Action<bool>;
                Assert.NotNull(evtDelegate);
                evtDelegate!(false);
                Assert.Equal(false, observedToggle);
                Assert.Equal(0, ModUIManagerPerfHelper.KnownNoLocalPreviewCount);
                Assert.Equal(0, ModUIManagerPerfHelper.PersistentPreviewCacheCount);

                ModFeatureConfig.ResetAllTestOverrides();
                Assert.True(ModFeatureConfig.EnableModsPreviewCache);
            }
            finally
            {
                ModFeatureConfig.ModsPreviewCacheToggled -= handler;
                ModUIManagerPerfHelper.ClearPreviewCaches();
            }
        }

        [Fact]
        public void OnModsPreviewCacheSettingChanged_SignatureExists_AndClearPreviewCaches_ClearsPersistentAndNegativeCaches()
        {
            var method = typeof(PerformancePatches).GetMethod(
                "OnModsPreviewCacheSettingChanged",
                BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public);
            Assert.NotNull(method);
            var parameters = method!.GetParameters();
            Assert.Single(parameters);
            Assert.Equal(typeof(bool), parameters[0].ParameterType);

            ModUIManagerPerfHelper.ClearPreviewCaches();
            ModUIManagerPerfHelper.MarkKnownNoLocalPreviewForTest("mod_a");
            ModUIManagerPerfHelper.MarkKnownNoLocalPreviewForTest("mod_b");
            Assert.Equal(2, ModUIManagerPerfHelper.KnownNoLocalPreviewCount);
            Assert.True(ModUIManagerPerfHelper.HasKnownNoLocalPreview("mod_a"));
            Assert.True(ModUIManagerPerfHelper.HasKnownNoLocalPreview("mod_b"));

            ModUIManagerPerfHelper.ClearPreviewCaches();

            Assert.Equal(0, ModUIManagerPerfHelper.KnownNoLocalPreviewCount);
            Assert.Equal(0, ModUIManagerPerfHelper.PersistentPreviewCacheCount);
            Assert.False(ModUIManagerPerfHelper.HasKnownNoLocalPreview("mod_a"));
        }

        [Fact]
        public void KnownNoLocalPreview_MarksDeduplicatesAndClearsProperly()
        {
            ModUIManagerPerfHelper.ClearPreviewCaches();

            ModUIManagerPerfHelper.MarkKnownNoLocalPreviewForTest("workshop_mod_x");
            ModUIManagerPerfHelper.MarkKnownNoLocalPreviewForTest("workshop_mod_x");
            ModUIManagerPerfHelper.MarkKnownNoLocalPreviewForTest(string.Empty);

            Assert.Equal(1, ModUIManagerPerfHelper.KnownNoLocalPreviewCount);
            Assert.True(ModUIManagerPerfHelper.HasKnownNoLocalPreview("workshop_mod_x"));
            Assert.False(ModUIManagerPerfHelper.HasKnownNoLocalPreview("workshop_mod_y"));

            ModUIManagerPerfHelper.ClearPreviewCaches();
            Assert.Equal(0, ModUIManagerPerfHelper.KnownNoLocalPreviewCount);
            Assert.False(ModUIManagerPerfHelper.HasKnownNoLocalPreview("workshop_mod_x"));
        }

        [Fact]
        public void ResetCaches_RespectsEnableModsPreviewCacheFlag()
        {
            ModUIManagerPerfHelper.ClearPreviewCaches();
            ModUIManagerPerfHelper.MarkKnownNoLocalPreviewForTest("mod_keep_when_enabled");

            // 开启状态：ResetCaches 仅调用 PruneDestroyedPreviewCaches，保留负缓存标记
            ModFeatureConfig.OverrideEnableModsPreviewCacheForTests = true;
            ModUIManagerPerfHelper.ResetCaches();
            Assert.Equal(1, ModUIManagerPerfHelper.KnownNoLocalPreviewCount);
            Assert.True(ModUIManagerPerfHelper.HasKnownNoLocalPreview("mod_keep_when_enabled"));

            // 关闭状态：ResetCaches 调用 ClearPreviewCaches，全量清空
            ModFeatureConfig.OverrideEnableModsPreviewCacheForTests = false;
            ModUIManagerPerfHelper.ResetCaches();
            Assert.Equal(0, ModUIManagerPerfHelper.KnownNoLocalPreviewCount);
            Assert.Equal(0, ModUIManagerPerfHelper.PersistentPreviewCacheCount);
        }

        [Fact]
        public void PreviewWarmupAndCachedSpriteHelpers_AreNullSafeAndHandleBoundaryInputs()
        {
            ModUIManagerPerfHelper.ClearPreviewCaches();

            // 边界输入：0 个模组时预热应直接判定完成
            Assert.True(ModUIManagerPerfHelper.IsAllPreviewWarmupComplete(0));

            // Null 安全检查
            Assert.False(ModUIManagerPerfHelper.HasCachedPreviewSprite(null, null));

            var modWithNullManifest = new LoadedMod { Manifest = null };
            Assert.False(ModUIManagerPerfHelper.HasCachedPreviewSprite(null, modWithNullManifest));

            var modWithEmptyId = new LoadedMod
            {
                Manifest = new ModManifest { ID = string.Empty }
            };
            Assert.False(ModUIManagerPerfHelper.HasCachedPreviewSprite(null, modWithEmptyId));

            var validModWithoutCache = new LoadedMod
            {
                Manifest = new ModManifest { ID = "uncached_workshop_mod" }
            };
            Assert.False(ModUIManagerPerfHelper.HasCachedPreviewSprite(null, validModWithoutCache));
        }
    }
}
