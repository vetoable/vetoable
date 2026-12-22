namespace Vetoable.EntityFrameworkCore.Tests;

/// <summary>The guard's two text rules match whole statements only (final review 4, Q10, Q11, T2c).</summary>
public class GuardTextTests
{
    [Theory]
    [InlineData("SELECT NEXT VALUE FOR [EntityFrameworkHiLoSequence]")]
    [InlineData("SELECT NEXT VALUE FOR [sales].[ticket-hilo];")]
    [InlineData("SELECT NEXT VALUE FOR [Ticket HiLo]")]
    [InlineData("SELECT nextval('\"EntityFrameworkHiLoSequence\"')")]
    [InlineData("SELECT nextval('\"sales\".\"Ticket HiLo\"')")]
    public void Sequence_reads_as_EF_writes_them_pass(string sql) => Assert.True(RunGuard.IsSequenceRead(sql));

    [Theory]
    [InlineData("UPDATE t SET x = 1 /* SELECT NEXT VALUE FOR [s] */")]
    [InlineData("SELECT NEXT VALUE FOR [s]; UPDATE t SET x = 1")]
    [InlineData("UPDATE t SET x = 1; SELECT NEXT VALUE FOR [s]")]
    [InlineData("SELECT nextval('s'); DELETE FROM t")]
    [InlineData("SELECT NEXT VALUE FOR [s] UNION SELECT 1")]
    [InlineData("SELECT nextval('X\\''::text::regclass) WHERE false; CREATE TABLE k (x int); --')")]
    [InlineData("SELECT nextval('s') FROM t")]
    [InlineData("SELECT nextval('a'), nextval('b')")]
    public void Anything_around_a_sequence_read_is_refused(string sql) => Assert.False(RunGuard.IsSequenceRead(sql));

    [Theory]
    [InlineData("SAVE TRANSACTION [__EFSavePoint];")]
    [InlineData("ROLLBACK TRANSACTION [__EFSavePoint];")]
    [InlineData("save tran sp1")]
    public void One_transaction_control_statement_passes(string sql) => Assert.True(RunGuard.IsTransactionControl(sql));

    [Theory]
    [InlineData("SAVE TRANSACTION f4; UPDATE t SET x = 1")]
    [InlineData("BEGIN UPDATE t SET x = 1 END")]
    [InlineData("BEGIN TRAN; UPDATE t SET x = 1; COMMIT")]
    [InlineData("COMMIT; DELETE FROM t")]
    [InlineData("UPDATE t SET x = 1; COMMIT")]
    [InlineData("COMMIT")]
    [InlineData("COMMIT TRANSACTION")]
    [InlineData("ROLLBACK")]
    [InlineData("SAVE TRANSACTION [a]; SAVE TRANSACTION [b]")]
    public void A_write_disguised_as_transaction_control_is_refused(string sql) => Assert.False(RunGuard.IsTransactionControl(sql));
}
