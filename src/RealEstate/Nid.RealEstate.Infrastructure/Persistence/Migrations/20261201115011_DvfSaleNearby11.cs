using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Nid.RealEstate.Infrastructure.Persistence.Migrations;

/// <inheritdoc />
public partial class DvfSaleNearby11 : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateIndex(
            name: "ix_dvf_sale_dwelling_latitude_longitude",
            schema: "realestate",
            table: "dvf_sale",
            columns: new[] { "dwelling", "latitude", "longitude" });
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropIndex(
            name: "ix_dvf_sale_dwelling_latitude_longitude",
            schema: "realestate",
            table: "dvf_sale");
    }
}
