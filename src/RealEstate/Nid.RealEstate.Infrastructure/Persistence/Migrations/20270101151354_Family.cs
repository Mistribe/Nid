using System;
using Microsoft.EntityFrameworkCore.Migrations;
using NodaTime;

#nullable disable

namespace Nid.RealEstate.Infrastructure.Persistence.Migrations;

/// <inheritdoc />
public partial class Family : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "partner_family",
            schema: "realestate",
            columns: table => new
            {
                partner_id = table.Column<Guid>(type: "uuid", nullable: false),
                company_item_id = table.Column<Guid>(type: "uuid", nullable: false),
                family_union = table.Column<string>(type: "text", nullable: false),
                regime = table.Column<string>(type: "text", nullable: true),
                shares_of_couple = table.Column<bool>(type: "boolean", nullable: false),
                partner_shares_of_couple = table.Column<bool>(type: "boolean", nullable: false),
                gift_between_spouses = table.Column<bool>(type: "boolean", nullable: false),
                other_assets = table.Column<decimal>(type: "numeric(19,4)", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_partner_family", x => x.partner_id);
                table.CheckConstraint("ck_partner_family_other_assets", "other_assets >= 0");
                table.CheckConstraint("ck_partner_family_regime", "(family_union = 'married') = (regime is not null) and regime in ('community','separation','other')");
                table.CheckConstraint("ck_partner_family_union", "family_union in ('none','pacs','married')");
                table.ForeignKey(
                    name: "fk_partner_family_company_partner_partner_id",
                    column: x => x.partner_id,
                    principalSchema: "realestate",
                    principalTable: "company_partner",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateTable(
            name: "partner_relative",
            schema: "realestate",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                partner_id = table.Column<Guid>(type: "uuid", nullable: false),
                company_item_id = table.Column<Guid>(type: "uuid", nullable: false),
                seq = table.Column<int>(type: "integer", nullable: false),
                link = table.Column<string>(type: "text", nullable: false),
                person_id = table.Column<Guid>(type: "uuid", nullable: true),
                linked_partner_id = table.Column<Guid>(type: "uuid", nullable: true),
                name = table.Column<string>(type: "text", nullable: true),
                birth_date = table.Column<LocalDate>(type: "date", nullable: true),
                of_couple = table.Column<bool>(type: "boolean", nullable: false),
                will_percent = table.Column<decimal>(type: "numeric(5,2)", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_partner_relative", x => x.id);
                table.CheckConstraint("ck_partner_relative_identity", "num_nonnulls(person_id, linked_partner_id, name) = 1");
                table.CheckConstraint("ck_partner_relative_link", "link in ('partner','child','parent','sibling','nephew_niece','relative','other')");
                table.CheckConstraint("ck_partner_relative_will", "will_percent > 0 and will_percent <= 100");
                table.ForeignKey(
                    name: "fk_partner_relative_company_partner_linked_partner_id",
                    column: x => x.linked_partner_id,
                    principalSchema: "realestate",
                    principalTable: "company_partner",
                    principalColumn: "id");
                table.ForeignKey(
                    name: "fk_partner_relative_partner_family_partner_id",
                    column: x => x.partner_id,
                    principalSchema: "realestate",
                    principalTable: "partner_family",
                    principalColumn: "partner_id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateTable(
            name: "partner_gift",
            schema: "realestate",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                relative_id = table.Column<Guid>(type: "uuid", nullable: false),
                company_item_id = table.Column<Guid>(type: "uuid", nullable: false),
                seq = table.Column<int>(type: "integer", nullable: false),
                given_on = table.Column<LocalDate>(type: "date", nullable: false),
                amount = table.Column<decimal>(type: "numeric(19,4)", nullable: false),
                exempt = table.Column<bool>(type: "boolean", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_partner_gift", x => x.id);
                table.CheckConstraint("ck_partner_gift_amount", "amount > 0");
                table.ForeignKey(
                    name: "fk_partner_gift_partner_relative_relative_id",
                    column: x => x.relative_id,
                    principalSchema: "realestate",
                    principalTable: "partner_relative",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateIndex(
            name: "ix_partner_family_company_item_id",
            schema: "realestate",
            table: "partner_family",
            column: "company_item_id");

        migrationBuilder.CreateIndex(
            name: "ix_partner_gift_company_item_id",
            schema: "realestate",
            table: "partner_gift",
            column: "company_item_id");

        migrationBuilder.CreateIndex(
            name: "ix_partner_gift_relative_id",
            schema: "realestate",
            table: "partner_gift",
            column: "relative_id");

        migrationBuilder.CreateIndex(
            name: "ix_partner_relative_company_item_id",
            schema: "realestate",
            table: "partner_relative",
            column: "company_item_id");

        migrationBuilder.CreateIndex(
            name: "ix_partner_relative_linked_partner_id",
            schema: "realestate",
            table: "partner_relative",
            column: "linked_partner_id");

        migrationBuilder.CreateIndex(
            name: "ix_partner_relative_partner_id",
            schema: "realestate",
            table: "partner_relative",
            column: "partner_id");

        migrationBuilder.CreateIndex(
            name: "ix_partner_relative_person_id",
            schema: "realestate",
            table: "partner_relative",
            column: "person_id");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "partner_gift",
            schema: "realestate");

        migrationBuilder.DropTable(
            name: "partner_relative",
            schema: "realestate");

        migrationBuilder.DropTable(
            name: "partner_family",
            schema: "realestate");
    }
}
