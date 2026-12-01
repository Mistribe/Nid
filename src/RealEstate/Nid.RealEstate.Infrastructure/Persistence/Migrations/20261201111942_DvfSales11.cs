using System;
using Microsoft.EntityFrameworkCore.Migrations;
using NodaTime;

#nullable disable

namespace Nid.RealEstate.Infrastructure.Persistence.Migrations;

/// <inheritdoc />
public partial class DvfSales11 : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "dvf_load",
            schema: "realestate",
            columns: table => new
            {
                departement = table.Column<string>(type: "text", nullable: false),
                year = table.Column<int>(type: "integer", nullable: false),
                source_version = table.Column<Instant>(type: "timestamp with time zone", nullable: false),
                loaded_at = table.Column<Instant>(type: "timestamp with time zone", nullable: false),
                sales = table.Column<int>(type: "integer", nullable: false),
                newest_sale = table.Column<LocalDate>(type: "date", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_dvf_load", x => new { x.departement, x.year });
            });

        migrationBuilder.CreateTable(
            name: "dvf_run",
            schema: "realestate",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                started_at = table.Column<Instant>(type: "timestamp with time zone", nullable: false),
                finished_at = table.Column<Instant>(type: "timestamp with time zone", nullable: true),
                status = table.Column<string>(type: "text", nullable: false),
                located = table.Column<int>(type: "integer", nullable: false),
                files = table.Column<int>(type: "integer", nullable: false),
                sales = table.Column<int>(type: "integer", nullable: false),
                message = table.Column<string>(type: "text", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_dvf_run", x => x.id);
                table.CheckConstraint("ck_dvf_run_status", "status in ('running','succeeded','failed')");
            });

        migrationBuilder.CreateTable(
            name: "dvf_sale",
            schema: "realestate",
            columns: table => new
            {
                mutation_id = table.Column<string>(type: "text", nullable: false),
                departement = table.Column<string>(type: "text", nullable: false),
                year = table.Column<short>(type: "smallint", nullable: false),
                sold_on = table.Column<LocalDate>(type: "date", nullable: false),
                commune_code = table.Column<string>(type: "text", nullable: false),
                dwelling = table.Column<string>(type: "text", nullable: false),
                surface_m2 = table.Column<decimal>(type: "numeric(9,2)", nullable: false),
                rooms = table.Column<short>(type: "smallint", nullable: true),
                price = table.Column<decimal>(type: "numeric(14,2)", nullable: false),
                latitude = table.Column<decimal>(type: "numeric(9,6)", nullable: false),
                longitude = table.Column<decimal>(type: "numeric(9,6)", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_dvf_sale", x => new { x.mutation_id, x.departement, x.year });
                table.CheckConstraint("ck_dvf_sale_dwelling", "dwelling in ('flat','house')");
            });

        migrationBuilder.CreateIndex(
            name: "ix_dvf_run_started_at",
            schema: "realestate",
            table: "dvf_run",
            column: "started_at");

        migrationBuilder.CreateIndex(
            name: "ix_dvf_run_status",
            schema: "realestate",
            table: "dvf_run",
            column: "status",
            unique: true,
            filter: "status = 'running'");

        migrationBuilder.CreateIndex(
            name: "ix_dvf_sale_departement_year",
            schema: "realestate",
            table: "dvf_sale",
            columns: new[] { "departement", "year" });
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "dvf_load",
            schema: "realestate");

        migrationBuilder.DropTable(
            name: "dvf_run",
            schema: "realestate");

        migrationBuilder.DropTable(
            name: "dvf_sale",
            schema: "realestate");
    }
}
