using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Javbuddy.Migrations.Sqlite;

/// <inheritdoc />
public partial class _20261221174952_AddScheduledTaskOutcomeAndBaselines : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<string>(
            name: "Outcome",
            table: "ScheduledTaskRuns",
            type: "TEXT",
            maxLength: 20,
            nullable: true);

        // Every finished run gets the outcome its success flag and error message stand for (the messages
        // ScheduledTaskRunner recorded an interrupted and a cancelled run with). Queued/running rows stay NULL.
        migrationBuilder.Sql("""
            UPDATE "ScheduledTaskRuns" SET "Outcome" = CASE
                WHEN "Success" = 1 THEN 'Succeeded'
                WHEN "ErrorMessage" = 'Interrupted by application restart/shutdown' THEN 'Interrupted'
                WHEN "ErrorMessage" = 'Task was cancelled.' THEN 'Cancelled'
                ELSE 'Failed'
            END
            WHERE "EndedAt" IS NOT NULL
            """);

        migrationBuilder.CreateTable(
            name: "ScheduledTaskBaselines",
            columns: table => new
            {
                Id = table.Column<int>(type: "INTEGER", nullable: false)
                    .Annotation("Sqlite:Autoincrement", true),
                TaskName = table.Column<string>(type: "TEXT", maxLength: 100, nullable: false),
                FirstSeenAt = table.Column<DateTime>(type: "TEXT", nullable: false)
            },
            constraints: table => table.PrimaryKey("PK_ScheduledTaskBaselines", x => x.Id));

        migrationBuilder.CreateIndex(
            name: "IX_ScheduledTaskBaselines_TaskName",
            table: "ScheduledTaskBaselines",
            column: "TaskName",
            unique: true);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "ScheduledTaskBaselines");

        migrationBuilder.DropColumn(
            name: "Outcome",
            table: "ScheduledTaskRuns");
    }
}
