using System.Reflection;
using NUnit.Framework;
using UnityEngine;

namespace FasterGameLoading.Tests.StaticAtlasOptimizations
{
    [TestFixture]
    public class StaticTextureAtlas_CalcRectsForAtlasNew_PatchTests
    {
        [TestCase(194, 1)]
        [TestCase(306, 2)]
        public void TrimmedHeight_GpuCompressionDispatchCoversEveryRow(int usedRows, int mipCount)
        {
            int height = StaticTextureAtlas_CalcRectsForAtlasNew_Patch.TrimmedHeight(usedRows, mipCount);
            for (int mip = 0; mip < mipCount; mip++)
            {
                int mipHeight = height >> mip;
                // 原版 FastCompressDXT 以整數除以 8 派送，尾端不足一組的列完全不會寫入。
                int compressedRows = mipHeight / 8 * 8;
                Assert.That(compressedRows, Is.EqualTo(mipHeight), $"mip {mip} must be fully covered by GPU compression");
            }
        }

        // 16384 寬的圖集有 6 層 mipmap：每層保留一列空白是原尺寸 32 列，高度以 256 列為單位。
        [TestCase(4300, 6, 4352)]
        [TestCase(100, 1, 104)]
        [TestCase(123, 1, 128)]
        [TestCase(124, 1, 128)]
        [TestCase(0, 3, 32)]
        [TestCase(100, 0, 104)]
        public void TrimmedHeight_KeepsOneEmptyRowPerMipLevelInWholeGpuCompressionGroups(int usedRows, int mipCount, int expected)
        {
            Assert.That(StaticTextureAtlas_CalcRectsForAtlasNew_Patch.TrimmedHeight(usedRows, mipCount), Is.EqualTo(expected));
        }

        [Test]
        public void TrimmedHeight_EveryMipLevelIsAMultipleOfEight(
            [Values(1, 2, 3, 4, 5, 6, 7)] int mipCount,
            [Values(1, 57, 1000, 4301, 8191)] int usedRows)
        {
            int height = StaticTextureAtlas_CalcRectsForAtlasNew_Patch.TrimmedHeight(usedRows, mipCount);
            int lastMip = mipCount - 1;

            Assert.That((height >> lastMip) % 8, Is.EqualTo(0), "the smallest mip level must be fully covered by GPU compression");
            Assert.That(height - usedRows, Is.GreaterThanOrEqualTo(1 << lastMip), "one empty row per mip level stays above the top texture");
            Assert.That(height - usedRows - (1 << lastMip), Is.LessThan(8 << lastMip), "no more than one dispatch group of rounding");
        }

        [Test]
        public void RescaleRows_KeepsEveryTextureOnTheSamePixelRows()
        {
            var rect = new Rect(0.25f, 1000f / 8192f, 0.125f, 64f / 8192f);

            var rescaled = StaticTextureAtlas_CalcRectsForAtlasNew_Patch.RescaleRows(rect, 8192, 4352);

            Assert.That(rescaled.x, Is.EqualTo(rect.x));
            Assert.That(rescaled.width, Is.EqualTo(rect.width));
            Assert.That(rescaled.y * 4352f, Is.EqualTo(1000f).Within(0.001f));
            Assert.That(rescaled.height * 4352f, Is.EqualTo(64f).Within(0.001f));
        }

        [Test]
        public void Finalizer_WhenPrefixDidNotRunOrDepthIsZero_NeverGoesNegative()
        {
            var depthField = typeof(StaticTextureAtlas_CalcRectsForAtlasNew_Patch)
                .GetField("depth", BindingFlags.NonPublic | BindingFlags.Static);
            Assert.That(depthField, Is.Not.Null);

            int previousDepth = (int)depthField.GetValue(null);
            try
            {
                depthField.SetValue(null, 0);
                StaticTextureAtlas_CalcRectsForAtlasNew_Patch.Finalizer(__state: false);
                Assert.That((int)depthField.GetValue(null), Is.EqualTo(0));

                depthField.SetValue(null, 1);
                StaticTextureAtlas_CalcRectsForAtlasNew_Patch.Finalizer(__state: false);
                Assert.That((int)depthField.GetValue(null), Is.EqualTo(1));

                StaticTextureAtlas_CalcRectsForAtlasNew_Patch.Finalizer(__state: true);
                Assert.That((int)depthField.GetValue(null), Is.EqualTo(0));
            }
            finally
            {
                depthField.SetValue(null, previousDepth);
            }
        }

        [Test]
        public void PrefixAndFinalizer_TrackNestedRecursionDepth()
        {
            var depthField = typeof(StaticTextureAtlas_CalcRectsForAtlasNew_Patch)
                .GetField("depth", BindingFlags.NonPublic | BindingFlags.Static);
            Assert.That(depthField, Is.Not.Null);

            int previousDepth = (int)depthField.GetValue(null);
            try
            {
                depthField.SetValue(null, 0);
                StaticTextureAtlas_CalcRectsForAtlasNew_Patch.Prefix(out bool outerEntered);
                Assert.That(outerEntered, Is.True);
                Assert.That((int)depthField.GetValue(null), Is.EqualTo(1));

                StaticTextureAtlas_CalcRectsForAtlasNew_Patch.Prefix(out bool innerEntered);
                Assert.That(innerEntered, Is.True);
                Assert.That((int)depthField.GetValue(null), Is.EqualTo(2));

                StaticTextureAtlas_CalcRectsForAtlasNew_Patch.Finalizer(innerEntered);
                Assert.That((int)depthField.GetValue(null), Is.EqualTo(1));

                StaticTextureAtlas_CalcRectsForAtlasNew_Patch.Finalizer(outerEntered);
                Assert.That((int)depthField.GetValue(null), Is.EqualTo(0));
            }
            finally
            {
                depthField.SetValue(null, previousDepth);
            }
        }
    }
}
