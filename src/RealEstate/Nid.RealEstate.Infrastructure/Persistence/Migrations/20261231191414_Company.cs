using System;
using Microsoft.EntityFrameworkCore.Migrations;
using NodaTime;

#nullable disable

namespace Nid.RealEstate.Infrastructure.Persistence.Migrations;

/// <inheritdoc />
public partial class Company : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "company",
            schema: "realestate",
            columns: table => new
            {
                item_id = table.Column<Guid>(type: "uuid", nullable: false),
                house_label = table.Column<string>(type: "text", nullable: false),
                note = table.Column<string>(type: "text", nullable: true),
                import_ref = table.Column<string>(type: "text", nullable: true),
                import_hash = table.Column<string>(type: "char(64)", nullable: true),
                imported_by = table.Column<Guid>(type: "uuid", nullable: true),
                xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_company", x => x.item_id);
                table.CheckConstraint("ck_company_import", "(import_ref is null) = (import_hash is null) and (import_ref is null) = (imported_by is null)");
            });

        migrationBuilder.CreateTable(
            name: "company_partner",
            schema: "realestate",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                company_item_id = table.Column<Guid>(type: "uuid", nullable: false),
                seq = table.Column<int>(type: "integer", nullable: false),
                person_id = table.Column<Guid>(type: "uuid", nullable: true),
                name = table.Column<string>(type: "text", nullable: true),
                shares = table.Column<int>(type: "integer", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_company_partner", x => x.id);
                table.CheckConstraint("ck_company_partner_identity", "num_nonnulls(person_id, name) = 1");
                table.CheckConstraint("ck_company_partner_shares", "shares >= 1");
                table.ForeignKey(
                    name: "fk_company_partner_company_company_item_id",
                    column: x => x.company_item_id,
                    principalSchema: "realestate",
                    principalTable: "company",
                    principalColumn: "item_id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateTable(
            name: "company_statement",
            schema: "realestate",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                company_item_id = table.Column<Guid>(type: "uuid", nullable: false),
                as_of = table.Column<LocalDate>(type: "date", nullable: false),
                house_value = table.Column<decimal>(type: "numeric(19,4)", nullable: false),
                loan_balance = table.Column<decimal>(type: "numeric(19,4)", nullable: false),
                note = table.Column<string>(type: "text", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_company_statement", x => x.id);
                table.CheckConstraint("ck_company_statement_amounts", "house_value > 0 and loan_balance >= 0");
                table.ForeignKey(
                    name: "fk_company_statement_company_company_item_id",
                    column: x => x.company_item_id,
                    principalSchema: "realestate",
                    principalTable: "company",
                    principalColumn: "item_id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateTable(
            name: "company_partner_account",
            schema: "realestate",
            columns: table => new
            {
                statement_id = table.Column<Guid>(type: "uuid", nullable: false),
                partner_id = table.Column<Guid>(type: "uuid", nullable: false),
                company_item_id = table.Column<Guid>(type: "uuid", nullable: false),
                amount = table.Column<decimal>(type: "numeric(19,4)", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_company_partner_account", x => new { x.statement_id, x.partner_id });
                table.CheckConstraint("ck_company_partner_account_amount", "amount >= 0");
                table.ForeignKey(
                    name: "fk_company_partner_account_company_partner_partner_id",
                    column: x => x.partner_id,
                    principalSchema: "realestate",
                    principalTable: "company_partner",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
                table.ForeignKey(
                    name: "fk_company_partner_account_company_statement_statement_id",
                    column: x => x.statement_id,
                    principalSchema: "realestate",
                    principalTable: "company_statement",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateIndex(
            name: "ix_company_imported_by_import_ref",
            schema: "realestate",
            table: "company",
            columns: new[] { "imported_by", "import_ref" },
            unique: true,
            filter: "import_ref is not null");

        migrationBuilder.CreateIndex(
            name: "ix_company_partner_company_item_id",
            schema: "realestate",
            table: "company_partner",
            column: "company_item_id");

        migrationBuilder.CreateIndex(
            name: "ix_company_partner_account_company_item_id",
            schema: "realestate",
            table: "company_partner_account",
            column: "company_item_id");

        migrationBuilder.CreateIndex(
            name: "ix_company_partner_account_partner_id",
            schema: "realestate",
            table: "company_partner_account",
            column: "partner_id");

        migrationBuilder.CreateIndex(
            name: "ix_company_statement_company_item_id_as_of",
            schema: "realestate",
            table: "company_statement",
            columns: new[] { "company_item_id", "as_of" },
            unique: true);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "company_partner_account",
            schema: "realestate");

        migrationBuilder.DropTable(
            name: "company_partner",
            schema: "realestate");

        migrationBuilder.DropTable(
            name: "company_statement",
            schema: "realestate");

        migrationBuilder.DropTable(
            name: "company",
            schema: "realestate");
    }
}
