using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace TaskManagement.Infrastructure.Persistence.Migrations;

[DbContext(typeof(TaskManagementDbContext))]
[Migration("20261220170000_ProtectTaskAuditEntries")]
public sealed class ProtectTaskAuditEntries : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) =>
        migrationBuilder.Sql("""
            CREATE FUNCTION tasks.reject_audit_mutation() RETURNS trigger
            LANGUAGE plpgsql AS $$
            BEGIN
                RAISE EXCEPTION 'Task audit entries are append-only.' USING ERRCODE = '55000';
            END;
            $$;

            CREATE TRIGGER task_audit_entries_append_only
            BEFORE UPDATE OR DELETE OR TRUNCATE ON tasks.task_audit_entries
            FOR EACH STATEMENT EXECUTE FUNCTION tasks.reject_audit_mutation();
            """);

    protected override void Down(MigrationBuilder migrationBuilder) =>
        migrationBuilder.Sql("""
            DROP TRIGGER task_audit_entries_append_only ON tasks.task_audit_entries;
            DROP FUNCTION tasks.reject_audit_mutation();
            """);
}
