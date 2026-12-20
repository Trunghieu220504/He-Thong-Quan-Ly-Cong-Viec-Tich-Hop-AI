using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace TaskManagement.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddProjectLabels : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "project_labels",
                schema: "tasks",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    ProjectId = table.Column<Guid>(type: "uuid", nullable: false),
                    Name = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    Revision = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_project_labels", x => x.Id);
                });

            migrationBuilder.CreateIndex(
                name: "IX_project_labels_ProjectId_Name",
                schema: "tasks",
                table: "project_labels",
                columns: new[] { "ProjectId", "Name" },
                unique: true);

            migrationBuilder.Sql("""
                INSERT INTO tasks.project_labels ("Id", "ProjectId", "Name", "Revision")
                SELECT gen_random_uuid(), old_labels."ProjectId", old_labels.name, 0
                FROM (
                    SELECT DISTINCT t."ProjectId", btrim(piece) AS name
                    FROM tasks.tasks AS t
                    CROSS JOIN LATERAL unnest(string_to_array(t."LabelsCsv", ',')) AS parts(piece)
                    WHERE length(btrim(piece)) BETWEEN 1 AND 100 AND NOT t."IsDeleted"
                ) AS old_labels;
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "project_labels",
                schema: "tasks");
        }
    }
}
