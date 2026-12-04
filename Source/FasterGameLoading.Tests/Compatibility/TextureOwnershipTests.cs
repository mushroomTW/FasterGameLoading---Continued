using NUnit.Framework;

namespace FasterGameLoading.Tests.Compatibility;
/// <summary>
/// TextureOwnership 的快取覆寫與退路測試。
/// </summary>
[TestFixture]
public class TextureOwnershipTests
{
    [SetUp]
    public void SetUp()
    {
        TextureOwnership.OverrideForTests(null);
    }

    [TearDown]
    public void TearDown()
    {
        TextureOwnership.OverrideForTests(null);
    }

    [Test]
    public void OverrideForTests_True_SetsFglOwnsTextureLoadingTrue()
    {
        TextureOwnership.OverrideForTests(true);
        Assert.That(TextureOwnership.FglOwnsTextureLoading, Is.True);
    }

    [Test]
    public void OverrideForTests_False_SetsFglOwnsTextureLoadingFalse()
    {
        TextureOwnership.OverrideForTests(false);
        Assert.That(TextureOwnership.FglOwnsTextureLoading, Is.False);
    }

    [Test]
    public void OverrideForTests_Null_RevertsToAutoDetection()
    {
        TextureOwnership.OverrideForTests(false);
        TextureOwnership.OverrideForTests(null);
        // 實際 ModLister 是否偵測到 Graphics Settings+ 取決於測試環境，僅確認解除覆寫後不會拋例外。
        Assert.DoesNotThrow(() => _ = TextureOwnership.FglOwnsTextureLoading);
    }

    [Test]
    public void OverrideForTests_CanSwitchBackAndForth()
    {
        TextureOwnership.OverrideForTests(false);
        Assert.That(TextureOwnership.FglOwnsTextureLoading, Is.False);

        TextureOwnership.OverrideForTests(true);
        Assert.That(TextureOwnership.FglOwnsTextureLoading, Is.True);
    }
}
