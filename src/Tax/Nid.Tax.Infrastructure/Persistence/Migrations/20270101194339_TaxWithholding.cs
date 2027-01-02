using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Nid.Tax.Infrastructure.Persistence.Migrations;

/// <inheritdoc />
public partial class TaxWithholding : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "tax_withholding",
            schema: "tax",
            columns: table => new
            {
                year = table.Column<int>(type: "integer", nullable: false),
                data = table.Column<string>(type: "jsonb", nullable: false),
                xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_tax_withholding", x => x.year);
                table.CheckConstraint("ck_tax_withholding_year", "year between 2000 and 2100");
            });
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "tax_withholding",
            schema: "tax");
    }
}
