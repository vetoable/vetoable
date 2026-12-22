using System.Runtime.CompilerServices;
using Vetoable.EntityFrameworkCore;

namespace Vetoable.Matrix.Tests;

/// <summary>The matrix refuses network access on purpose in many tests of one process; the ceiling of 4 is NetGuardTests' subject.</summary>
internal static class NetGuardCeiling
{
    [ModuleInitializer]
    internal static void Raise() => NetGuard.Ceiling = int.MaxValue;
}
