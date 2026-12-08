using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Nid.Banking.Infrastructure.Persistence.Migrations;

/// <summary>
/// An income source's payments are keyed by their day only (<c>payment:{yyyy-MM-dd}</c>), no longer by their phase: a link names its day,
/// a rule the family <c>payment</c>, which a raise (a new phase) keeps.
/// </summary>
public partial class _20261208200000_IncomePaymentKeys : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""
            UPDATE banking.link SET target_key = regexp_replace(target_key, '^payment:[0-9a-fA-F-]{36}:', 'payment:')
            WHERE target_module = 'income' AND target_key ~ '^payment:[0-9a-fA-F-]{36}:';
            UPDATE banking.rule SET target_charge = 'payment'
            WHERE target_module = 'income' AND target_charge ~ '^payment:[0-9a-fA-F-]{36}$';
            """);
    }

    /// <inheritdoc />
    /// <remarks>The phase a key named is not kept: the previous image reads the day-only keys as charges it no longer offers.</remarks>
    protected override void Down(MigrationBuilder migrationBuilder)
    {
    }
}
