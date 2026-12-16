using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Actynote.Data.Migrations
{
    /// <inheritdoc />
    public partial class RemoveOutputReservation : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "ReserveOutput",
                table: "AiModels");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "ReserveOutput",
                table: "AiModels",
                type: "integer",
                nullable: false,
                defaultValue: 2048);
        }
    }
}
