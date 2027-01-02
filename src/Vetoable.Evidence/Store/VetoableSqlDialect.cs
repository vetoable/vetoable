namespace Vetoable;

/// <summary>The three databases whose SQL <see cref="EvidenceTableWriter"/> writes: the ones Vetoable creates its tables on (ADR 0025).</summary>
public enum VetoableSqlDialect { Sqlite, SqlServer, PostgreSql }
