using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Actynote.Data.Migrations
{
    /// <inheritdoc />
    public partial class RequireOwners : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // Remove ownerless legacy records; dependent rows follow the configured foreign keys.
            migrationBuilder.Sql("DELETE FROM \"NotePushes\" WHERE \"OwnerId\" IS NULL");
            migrationBuilder.Sql("DELETE FROM \"Integrations\" WHERE \"OwnerId\" IS NULL");
            migrationBuilder.Sql("DELETE FROM \"AiModels\" WHERE \"OwnerId\" IS NULL");
            migrationBuilder.Sql("DELETE FROM \"AiProviders\" WHERE \"OwnerId\" IS NULL");
            migrationBuilder.Sql("DELETE FROM \"Workspaces\" WHERE \"OwnerId\" IS NULL");

            migrationBuilder.AlterColumn<Guid>(
                name: "OwnerId",
                table: "Workspaces",
                type: "uuid",
                nullable: false,
                oldClrType: typeof(Guid),
                oldType: "uuid",
                oldNullable: true);

            migrationBuilder.AlterColumn<Guid>(
                name: "OwnerId",
                table: "NotePushes",
                type: "uuid",
                nullable: false,
                oldClrType: typeof(Guid),
                oldType: "uuid",
                oldNullable: true);

            migrationBuilder.AlterColumn<Guid>(
                name: "OwnerId",
                table: "Integrations",
                type: "uuid",
                nullable: false,
                oldClrType: typeof(Guid),
                oldType: "uuid",
                oldNullable: true);

            migrationBuilder.AlterColumn<Guid>(
                name: "OwnerId",
                table: "AiProviders",
                type: "uuid",
                nullable: false,
                oldClrType: typeof(Guid),
                oldType: "uuid",
                oldNullable: true);

            migrationBuilder.AlterColumn<Guid>(
                name: "OwnerId",
                table: "AiModels",
                type: "uuid",
                nullable: false,
                oldClrType: typeof(Guid),
                oldType: "uuid",
                oldNullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AlterColumn<Guid>(
                name: "OwnerId",
                table: "Workspaces",
                type: "uuid",
                nullable: true,
                oldClrType: typeof(Guid),
                oldType: "uuid");

            migrationBuilder.AlterColumn<Guid>(
                name: "OwnerId",
                table: "NotePushes",
                type: "uuid",
                nullable: true,
                oldClrType: typeof(Guid),
                oldType: "uuid");

            migrationBuilder.AlterColumn<Guid>(
                name: "OwnerId",
                table: "Integrations",
                type: "uuid",
                nullable: true,
                oldClrType: typeof(Guid),
                oldType: "uuid");

            migrationBuilder.AlterColumn<Guid>(
                name: "OwnerId",
                table: "AiProviders",
                type: "uuid",
                nullable: true,
                oldClrType: typeof(Guid),
                oldType: "uuid");

            migrationBuilder.AlterColumn<Guid>(
                name: "OwnerId",
                table: "AiModels",
                type: "uuid",
                nullable: true,
                oldClrType: typeof(Guid),
                oldType: "uuid");
        }
    }
}
