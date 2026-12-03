using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace LabTrack.API.Migrations
{
    /// <inheritdoc />
    public partial class AddLabReassignments : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "LabReassignments",
                columns: table => new
                {
                    ReassignmentId = table.Column<int>(type: "int", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    LabId = table.Column<int>(type: "int", nullable: false),
                    Date = table.Column<DateOnly>(type: "date", nullable: false),
                    StartTime = table.Column<TimeOnly>(type: "time", nullable: false),
                    EndTime = table.Column<TimeOnly>(type: "time", nullable: false),
                    Kind = table.Column<int>(type: "int", nullable: false),
                    SectionId = table.Column<int>(type: "int", nullable: true),
                    FacultyId = table.Column<string>(type: "nvarchar(450)", nullable: true),
                    ReleasedSectionId = table.Column<int>(type: "int", nullable: true),
                    MakeUpId = table.Column<int>(type: "int", nullable: true),
                    Reason = table.Column<string>(type: "nvarchar(300)", maxLength: 300, nullable: true),
                    CreatedBy = table.Column<string>(type: "nvarchar(450)", nullable: false),
                    CreatedAt = table.Column<DateTime>(type: "datetime2", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_LabReassignments", x => x.ReassignmentId);
                    table.ForeignKey(
                        name: "FK_LabReassignments_AspNetUsers_CreatedBy",
                        column: x => x.CreatedBy,
                        principalTable: "AspNetUsers",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_LabReassignments_AspNetUsers_FacultyId",
                        column: x => x.FacultyId,
                        principalTable: "AspNetUsers",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_LabReassignments_CourseSections_ReleasedSectionId",
                        column: x => x.ReleasedSectionId,
                        principalTable: "CourseSections",
                        principalColumn: "SectionId",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_LabReassignments_CourseSections_SectionId",
                        column: x => x.SectionId,
                        principalTable: "CourseSections",
                        principalColumn: "SectionId",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_LabReassignments_Laboratories_LabId",
                        column: x => x.LabId,
                        principalTable: "Laboratories",
                        principalColumn: "LabId",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_LabReassignments_MakeUpClasses_MakeUpId",
                        column: x => x.MakeUpId,
                        principalTable: "MakeUpClasses",
                        principalColumn: "MakeUpId",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_LabReassignments_CreatedBy",
                table: "LabReassignments",
                column: "CreatedBy");

            migrationBuilder.CreateIndex(
                name: "IX_LabReassignments_FacultyId",
                table: "LabReassignments",
                column: "FacultyId");

            migrationBuilder.CreateIndex(
                name: "IX_LabReassignments_LabId_Date",
                table: "LabReassignments",
                columns: new[] { "LabId", "Date" });

            migrationBuilder.CreateIndex(
                name: "IX_LabReassignments_MakeUpId",
                table: "LabReassignments",
                column: "MakeUpId");

            migrationBuilder.CreateIndex(
                name: "IX_LabReassignments_ReleasedSectionId_Date",
                table: "LabReassignments",
                columns: new[] { "ReleasedSectionId", "Date" });

            migrationBuilder.CreateIndex(
                name: "IX_LabReassignments_SectionId_Date",
                table: "LabReassignments",
                columns: new[] { "SectionId", "Date" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "LabReassignments");
        }
    }
}
