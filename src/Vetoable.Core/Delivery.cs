namespace Vetoable;

/// <summary>How the background delivery of effects and events works (ADR 0005 §2); registered by the adapter's <c>AddVetoableBackground</c>.</summary>
public sealed class VetoableBackgroundOptions
{
    public int MaxAttempts { get; set; } = 8;
    public TimeSpan Lease { get; set; } = TimeSpan.FromMinutes(1);
    public TimeSpan Interval { get; set; } = TimeSpan.FromSeconds(2);
    public int Batch { get; set; } = 100;
}

/// <summary>ADR 0021 §3: effect handlers without background delivery - effects would wait in the outbox forever.</summary>
internal static class Delivery
{
    public const string OffText = "Effects will not be sent: background delivery is off.";

    public static bool Off(IServiceProvider sp) =>
        sp.GetService(typeof(IEnumerable<IVetoableEffectHandler>)) is IEnumerable<IVetoableEffectHandler> handlers && handlers.Any()
        && sp.GetService(typeof(VetoableBackgroundOptions)) is null;
}
