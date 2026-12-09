using System.IO;
using System.Runtime.CompilerServices;
using Xunit;

// The tests share one data folder and the installed-engine slot, so they run one after another.
[assembly: CollectionBehavior(DisableTestParallelization = true)]

namespace Modexa.Core.Tests;

internal static class TestSetup
{
    /// <summary>Keeps every test away from the real %LocalAppData%\Modexa (installed mods, backups…).</summary>
    [ModuleInitializer]
    internal static void Init()
        => AppPaths.UseDataDirForTests(Path.Combine(Path.GetTempPath(), "modexa_tests_" + Guid.NewGuid().ToString("N")));
}
