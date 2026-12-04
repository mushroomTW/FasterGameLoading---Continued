using System;
using System.Collections.Generic;
using System.Reflection;
using System.Threading;
using NUnit.Framework;

namespace FasterGameLoading.Tests.EarlyModContentLoading;

[TestFixture]
public class CoreSoundPrewarmerTests
{
    [Test]
    public void Cancel_WhenIdle_DoesNotThrow()
    {
        Assert.DoesNotThrow(CoreSoundPrewarmer.Cancel);
    }

    [Test]
    public void Run_WhenCancelled_StopsGracefullyAndDisposesTokenSource()
    {
        var runMethod = typeof(CoreSoundPrewarmer).GetMethod("Run", BindingFlags.NonPublic | BindingFlags.Static);
        Assert.That(runMethod, Is.Not.Null);

        var activeCtsField = typeof(CoreSoundPrewarmer).GetField("activeCts", BindingFlags.NonPublic | BindingFlags.Static);
        Assert.That(activeCtsField, Is.Not.Null);

        var cts = new CancellationTokenSource();
        cts.Cancel();
        Func<string, Type, UnityEngine.Object> dummyLoad = (_, _) => null;

        var previousCts = activeCtsField.GetValue(null);
        try
        {
            activeCtsField.SetValue(null, cts);
            Assert.DoesNotThrow(() => runMethod.Invoke(null, new object[] { dummyLoad, cts }));
            Assert.That(activeCtsField.GetValue(null), Is.Null);
            Assert.Throws<ObjectDisposedException>(() => _ = cts.Token.WaitHandle);
        }
        finally
        {
            activeCtsField.SetValue(null, previousCts);
        }
    }

    [Test]
    public void PrewarmPaths_WhenCancelledMidExecution_ThrowsOperationCanceledAndSkipsRemaining()
    {
        var paths = new List<string>(1000);
        for (int i = 0; i < 1000; i++)
        {
            paths.Add($"Sounds/Test_{i}.wav");
        }

        using var cts = new CancellationTokenSource();
        int calls = 0;
        Assert.Throws<OperationCanceledException>(() => CoreSoundPrewarmer.PrewarmPaths(paths, (_, _) =>
        {
            if (Interlocked.Increment(ref calls) is 1)
            {
                cts.Cancel();
            }
            else
            {
                Thread.Sleep(1);
            }

            return null;
        }, cts.Token));
        Assert.That(calls, Is.LessThan(1000));
    }

    [Test]
    public void PrewarmPaths_WhenLoadThrows_CountsFailuresAndContinues()
    {
        var paths = new List<string> { "Sounds/A.wav", "Sounds/B.wav", "Sounds/C.wav", "Sounds/D.wav" };
        int calls = 0;
        int failures = CoreSoundPrewarmer.PrewarmPaths(paths, (path, _) =>
        {
            Interlocked.Increment(ref calls);
            if (string.Equals(path, "Sounds/B.wav", StringComparison.Ordinal) || string.Equals(path, "Sounds/D.wav", StringComparison.Ordinal))
            {
                throw new InvalidOperationException("Simulated load failure");
            }

            return null;
        }, CancellationToken.None);

        Assert.That(failures, Is.EqualTo(2));
        Assert.That(calls, Is.EqualTo(4));
    }
}
