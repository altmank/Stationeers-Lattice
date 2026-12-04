using System;
using Xunit;

namespace Lattice.Tests.Saving;

/// <summary>A fact that runs only on Windows, where FileShare.None blocks a folder move; elsewhere it is skipped.</summary>
public sealed class WindowsFactAttribute : FactAttribute
{
    private const string SkipReason =
        "needs Windows file locks (FileShare.None blocks a folder move only on Windows); the Windows gate runs it";

    public WindowsFactAttribute()
    {
        if (!OperatingSystem.IsWindows()) Skip = SkipReason;
    }
}
