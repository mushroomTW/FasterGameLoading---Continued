using System;
using NUnit.Framework;

namespace FasterGameLoading.Tests.TextureDownscaler;

[TestFixture]
public class TextureResizeTests
{
    [Test]
    public void TextureType_EnumValuesExist()
    {
        Assert.That(Enum.IsDefined(TextureResize.TextureType.Building), Is.True);
        Assert.That(Enum.IsDefined(TextureResize.TextureType.Pawn), Is.True);
        Assert.That(Enum.IsDefined(TextureResize.TextureType.Weapon), Is.True);
    }

    [Test]
    public void TextureResizeCandidate_FieldsAccessible()
    {
        var candidate = new TextureResize.TextureResizeCandidate();
        // 驗證結構體欄位可存取（編譯層面）
        Assert.That(candidate, Is.Not.Null);
    }

    [Test]
    public void DrainRemainingReads_WaitsForPendingAndFaultedTasksWithoutThrowing()
    {
        var method = typeof(TextureResize).GetMethod("DrainRemainingReads", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static);
        Assert.That(method, Is.Not.Null);

        var tcs = new System.Threading.Tasks.TaskCompletionSource<byte[]>();
        var faulted = System.Threading.Tasks.Task.FromException<byte[]>(new InvalidOperationException("read failed"));
        var reads = new[] { tcs.Task, faulted, null };
        tcs.SetResult([1, 2, 3]);

        Assert.DoesNotThrow(() => method.Invoke(null, new object[] { reads }));
        Assert.That(reads[0], Is.Null);
        Assert.That(reads[1], Is.Null);
    }
}
