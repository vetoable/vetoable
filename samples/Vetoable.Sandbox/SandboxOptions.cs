namespace Vetoable.Sandbox;

/// <summary>"Sandbox" in configuration. The host refuses to start unless Enabled is true (an image reused by accident stays off).</summary>
public sealed class SandboxOptions
{
    public bool Enabled { get; set; }

    /// <summary>A cell nobody used for this long is destroyed (design: 60 minutes).</summary>
    public int IdleMinutes { get; set; } = 60;

    /// <summary>Cells per replica; the one used longest ago is evicted to make room (design: 300, ~2-4 MB each).</summary>
    public int MaxCells { get; set; } = 300;

    /// <summary>How often a cell's dispatcher looks for work when nobody nudged it (requests nudge it at once).</summary>
    public TimeSpan IdleDispatch { get; set; } = TimeSpan.FromSeconds(5);

    /// <summary>Comment line sent on a quiet stream so proxies and the ACA ingress keep it open.</summary>
    public TimeSpan KeepAlive { get; set; } = TimeSpan.FromSeconds(15);

    /// <summary>
    /// Behind the ACA ingress: take the client address from X-Forwarded-For (for the per-IP cell limit). Off by default and in
    /// the image; set Sandbox__TrustForwardedFor=true only where the ingress is the single way in (Azure Container Apps).
    /// </summary>
    public bool TrustForwardedFor { get; set; }

    public SandboxLimits Limits { get; set; } = new();
}

public sealed class SandboxLimits
{
    /// <summary>New cells (not sessions) per client address and minute; MaxCells caps the replica. An office or meetup behind one
    /// NAT must not get a blank page, so this is generous (review 1.2).</summary>
    public int CellsPerMinutePerIp { get; set; } = 30;
    public int WritesPerMinutePerCell { get; set; } = 60;
    public int ComplaintsPer10MinutesPerCell { get; set; } = 20;
    /// <summary>Open streams per cell; one more tab takes over and the oldest stream is told "superseded" (review 1.1).</summary>
    public int StreamsPerCell { get; set; } = 3;
    public int MaxComplaintLength { get; set; } = 500;
    public decimal MaxAmount { get; set; } = 1_000_000m;
}
