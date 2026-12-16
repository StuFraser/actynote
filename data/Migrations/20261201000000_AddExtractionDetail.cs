using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Actynote.Data;

#nullable disable

namespace Actynote.Data.Migrations
{
    [DbContext(typeof(ActynoteDbContext))]
    [Migration("20261201000000_AddExtractionDetail")]
    public partial class AddExtractionDetail : Migration
    {
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "Detail",
                table: "ExtractionRuns",
                type: "character varying(16)",
                maxLength: 16,
                nullable: true);
        }

        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "Detail",
                table: "ExtractionRuns");
        }
    }
}
