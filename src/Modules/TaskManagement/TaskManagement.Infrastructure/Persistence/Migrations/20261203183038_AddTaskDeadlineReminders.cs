using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace TaskManagement.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddTaskDeadlineReminders : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "task_deadline_reminders",
                schema: "tasks",
                columns: table => new
                {
                    TaskId = table.Column<Guid>(type: "uuid", nullable: false),
                    ReminderDate = table.Column<DateOnly>(type: "date", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_task_deadline_reminders", x => new { x.TaskId, x.ReminderDate });
                });

            migrationBuilder.CreateIndex(
                name: "IX_tasks_DueDate",
                schema: "tasks",
                table: "tasks",
                column: "DueDate");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "task_deadline_reminders",
                schema: "tasks");

            migrationBuilder.DropIndex(
                name: "IX_tasks_DueDate",
                schema: "tasks",
                table: "tasks");
        }
    }
}
