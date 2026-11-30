using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace LabTrack.API.Migrations
{
    /// <inheritdoc />
    public partial class AddOfflineSessionConfirmation : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "OfflineConfirmationId",
                table: "SessionConfirmations",
                type: "uniqueidentifier",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "OfflineMasterRoomCode",
                table: "SessionConfirmations",
                type: "nvarchar(20)",
                maxLength: 20,
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_SessionConfirmations_OfflineConfirmationId",
                table: "SessionConfirmations",
                column: "OfflineConfirmationId",
                unique: true,
                filter: "[OfflineConfirmationId] IS NOT NULL");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex("IX_SessionConfirmations_OfflineConfirmationId", "SessionConfirmations");
            migrationBuilder.DropColumn("OfflineConfirmationId", "SessionConfirmations");
            migrationBuilder.DropColumn("OfflineMasterRoomCode", "SessionConfirmations");
        }
    }
}
