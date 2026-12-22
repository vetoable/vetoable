// Compiled into Vetoable.Cli and into Vetoable.EntityFrameworkCore (a linked file): the one place this name is written.
namespace Vetoable;

internal static class UpgradeVariable
{
    /// <summary>Set to a file name by <c>vetoable upgrade --script</c>: the app writes the SQL of the pending upgrade there and stops.</summary>
    public const string Name = "VETOABLE_UPGRADE_SCRIPT";
}
