using Microsoft.EntityFrameworkCore.Migrations;
using NodaTime;

#nullable disable

namespace Nid.Assets.Infrastructure.Persistence.Migrations;

/// <inheritdoc />
public partial class VehicleDueDates : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropCheckConstraint(
            name: "ck_asset_vehicle",
            schema: "assets",
            table: "asset");

        migrationBuilder.AddColumn<LocalDate>(
            name: "next_inspection_on",
            schema: "assets",
            table: "asset",
            type: "date",
            nullable: true);

        migrationBuilder.AddColumn<LocalDate>(
            name: "next_service_on",
            schema: "assets",
            table: "asset",
            type: "date",
            nullable: true);

        migrationBuilder.AddCheckConstraint(
            name: "ck_asset_vehicle",
            schema: "assets",
            table: "asset",
            sql: "kind = 'vehicle' or (registered_on is null and mileage_km is null and mileage_on is null and fiscal_hp is null and energy is null and depreciation_rate is null and next_inspection_on is null and next_service_on is null)");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropCheckConstraint(
            name: "ck_asset_vehicle",
            schema: "assets",
            table: "asset");

        migrationBuilder.DropColumn(
            name: "next_inspection_on",
            schema: "assets",
            table: "asset");

        migrationBuilder.DropColumn(
            name: "next_service_on",
            schema: "assets",
            table: "asset");

        migrationBuilder.AddCheckConstraint(
            name: "ck_asset_vehicle",
            schema: "assets",
            table: "asset",
            sql: "kind = 'vehicle' or (registered_on is null and mileage_km is null and mileage_on is null and fiscal_hp is null and energy is null and depreciation_rate is null)");
    }
}
