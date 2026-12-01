using System;
using Microsoft.EntityFrameworkCore.Migrations;
using NodaTime;

#nullable disable

namespace Nid.RealEstate.Infrastructure.Persistence.Migrations;

/// <inheritdoc />
public partial class PropertyDvf11 : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<bool>(
            name: "dvf_opt_in",
            schema: "realestate",
            table: "property",
            type: "boolean",
            nullable: false,
            defaultValue: false);

        migrationBuilder.AddColumn<Guid>(
            name: "dvf_opted_in_by",
            schema: "realestate",
            table: "property",
            type: "uuid",
            nullable: true);

        migrationBuilder.AddColumn<string>(
            name: "dwelling",
            schema: "realestate",
            table: "property",
            type: "text",
            nullable: true);

        migrationBuilder.AddColumn<string>(
            name: "geocoded_address",
            schema: "realestate",
            table: "property",
            type: "text",
            nullable: true);

        migrationBuilder.AddColumn<Instant>(
            name: "geocoded_at",
            schema: "realestate",
            table: "property",
            type: "timestamp with time zone",
            nullable: true);

        migrationBuilder.AddColumn<string>(
            name: "geocoded_city_code",
            schema: "realestate",
            table: "property",
            type: "text",
            nullable: true);

        migrationBuilder.AddColumn<string>(
            name: "geocoded_label",
            schema: "realestate",
            table: "property",
            type: "text",
            nullable: true);

        migrationBuilder.AddColumn<decimal>(
            name: "geocoded_score",
            schema: "realestate",
            table: "property",
            type: "numeric(4,3)",
            nullable: true);

        migrationBuilder.AddColumn<decimal>(
            name: "latitude",
            schema: "realestate",
            table: "property",
            type: "numeric(9,6)",
            nullable: true);

        migrationBuilder.AddColumn<decimal>(
            name: "longitude",
            schema: "realestate",
            table: "property",
            type: "numeric(9,6)",
            nullable: true);

        migrationBuilder.AddCheckConstraint(
            name: "ck_property_dwelling",
            schema: "realestate",
            table: "property",
            sql: "dwelling is null or dwelling in ('flat','house')");

        migrationBuilder.AddCheckConstraint(
            name: "ck_property_geocoded",
            schema: "realestate",
            table: "property",
            sql: "(latitude is null and longitude is null and geocoded_label is null and geocoded_score is null and geocoded_city_code is null) or (latitude is not null and longitude is not null and geocoded_label is not null and geocoded_score is not null and geocoded_city_code is not null)");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropCheckConstraint(
            name: "ck_property_dwelling",
            schema: "realestate",
            table: "property");

        migrationBuilder.DropCheckConstraint(
            name: "ck_property_geocoded",
            schema: "realestate",
            table: "property");

        migrationBuilder.DropColumn(
            name: "dvf_opt_in",
            schema: "realestate",
            table: "property");

        migrationBuilder.DropColumn(
            name: "dvf_opted_in_by",
            schema: "realestate",
            table: "property");

        migrationBuilder.DropColumn(
            name: "dwelling",
            schema: "realestate",
            table: "property");

        migrationBuilder.DropColumn(
            name: "geocoded_address",
            schema: "realestate",
            table: "property");

        migrationBuilder.DropColumn(
            name: "geocoded_at",
            schema: "realestate",
            table: "property");

        migrationBuilder.DropColumn(
            name: "geocoded_city_code",
            schema: "realestate",
            table: "property");

        migrationBuilder.DropColumn(
            name: "geocoded_label",
            schema: "realestate",
            table: "property");

        migrationBuilder.DropColumn(
            name: "geocoded_score",
            schema: "realestate",
            table: "property");

        migrationBuilder.DropColumn(
            name: "latitude",
            schema: "realestate",
            table: "property");

        migrationBuilder.DropColumn(
            name: "longitude",
            schema: "realestate",
            table: "property");
    }
}
