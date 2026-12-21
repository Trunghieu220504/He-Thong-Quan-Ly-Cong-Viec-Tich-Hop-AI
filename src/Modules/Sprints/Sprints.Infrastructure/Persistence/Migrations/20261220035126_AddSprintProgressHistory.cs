using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Sprints.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddSprintProgressHistory : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "sprint_progress",
                schema: "sprints",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    SprintId = table.Column<Guid>(type: "uuid", nullable: false),
                    ObservedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    Total = table.Column<int>(type: "integer", nullable: false),
                    Completed = table.Column<int>(type: "integer", nullable: false),
                    Reason = table.Column<int>(type: "integer", nullable: false),
                    TaskId = table.Column<Guid>(type: "uuid", nullable: true),
                    EventId = table.Column<Guid>(type: "uuid", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_sprint_progress", x => x.Id);
                    table.ForeignKey(
                        name: "FK_sprint_progress_sprints_SprintId",
                        column: x => x.SprintId,
                        principalSchema: "sprints",
                        principalTable: "sprints",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_sprint_progress_SprintId_EventId",
                schema: "sprints",
                table: "sprint_progress",
                columns: new[] { "SprintId", "EventId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_sprint_progress_SprintId_ObservedAtUtc",
                schema: "sprints",
                table: "sprint_progress",
                columns: new[] { "SprintId", "ObservedAtUtc" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "sprint_progress",
                schema: "sprints");
        }
    }
}
