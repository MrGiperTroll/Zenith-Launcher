using System;
using ZenithLauncher.UI.Animations;

namespace ZenithLauncher.Tests;

/// <summary>
/// Headless motion expectations must not inherit the native desktop's accessibility
/// setting (or one left behind by another test that showed a real launcher window).
/// Exercise the desired effective setting and restore the previous one afterwards.
/// </summary>
internal sealed class TestSystemMotionScope : IDisposable
{
    private readonly bool _previous = ZenithMotion.IsSystemMotionAllowed;

    public TestSystemMotionScope(bool allowed) => ZenithMotion.SetSystemMotionAllowed(allowed);

    public void Dispose() => ZenithMotion.SetSystemMotionAllowed(_previous);
}
