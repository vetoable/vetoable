// ADR 0034: these types moved to Vetoable.Evidence, in the same namespace. A binary compiled against Vetoable.Core
// 0.1.0-preview.1 names them in this assembly; the forwards send the runtime to their new home, so it keeps loading.
using System.Runtime.CompilerServices;

[assembly: TypeForwardedTo(typeof(Vetoable.AuditChain))]
[assembly: TypeForwardedTo(typeof(Vetoable.AuditElement))]
[assembly: TypeForwardedTo(typeof(Vetoable.AuditProblem))]
[assembly: TypeForwardedTo(typeof(Vetoable.DiffFingerprint))]
[assembly: TypeForwardedTo(typeof(Vetoable.VetoableException))]
