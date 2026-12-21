using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace TaskManagement.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddTaskHierarchy : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "ParentTaskId",
                schema: "tasks",
                table: "tasks",
                type: "uuid",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_tasks_ParentTaskId",
                schema: "tasks",
                table: "tasks",
                column: "ParentTaskId");

            migrationBuilder.AddForeignKey(
                name: "FK_tasks_tasks_ParentTaskId",
                schema: "tasks",
                table: "tasks",
                column: "ParentTaskId",
                principalSchema: "tasks",
                principalTable: "tasks",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_tasks_tasks_ParentTaskId",
                schema: "tasks",
                table: "tasks");

            migrationBuilder.DropIndex(
                name: "IX_tasks_ParentTaskId",
                schema: "tasks",
                table: "tasks");

            migrationBuilder.DropColumn(
                name: "ParentTaskId",
                schema: "tasks",
                table: "tasks");
        }
    }
}
