#nullable enable
using System;
using System.Linq;
using System.Reflection;
using Xunit;

namespace ProbablyUnifiedHotkeys.Tests
{
    [Collection("SequentialStateTests")]
    public class ModsPreviewCacheTests : TestBase
    {
        [Fact]
        public void ModUIManagerPerfHelper_MethodsAreNullSafe_OutsideUnityRuntime()
        {
            ModUIManagerPerfHelper.ResetCaches();
            ModUIManagerPerfHelper.OnShowMod(null, null);
            ModUIManagerPerfHelper.LockDetailButtonSizes(null);
            ModUIManagerPerfHelper.RefreshOwnModCoverImmediate();
            PerformancePatches.OnModsPreviewCacheSettingChanged(false);

            Assert.True(ModFeatureConfig.HideOwnCoverInModsPanel);
            Assert.True(ModFeatureConfig.EnableIdleWarmup);
        }

        [Fact]
        public void Patch_ModUIManager_ShowMod_ObeysModScannerPatchableGuardContract()
        {
            Type patchType = typeof(Patch_ModUIManager_ShowMod);

            Assert.Equal(typeof(object), patchType.BaseType);
            Assert.NotNull(patchType.GetMethod("Postfix", BindingFlags.Static | BindingFlags.Public));
            Assert.Null(patchType.GetMethod("TargetMethod", BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public));
            Assert.Null(patchType.GetMethod("TargetMethods", BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public));
            Assert.Null(patchType.GetMethod("Transpiler", BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public));

            var patchAttrs = patchType.GetCustomAttributes(inherit: false)
                .Where(a => a.GetType().FullName == "HarmonyLib.HarmonyPatch")
                .ToArray();
            Assert.Single(patchAttrs);
        }
    }
}
