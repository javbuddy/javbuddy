using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace Javbuddy.Migrations.Postgres;

/// <inheritdoc />
public partial class _20261221175017_AddScheduledTaskOutcomeAndBaselines : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<string>(
            name: "Outcome",
            table: "ScheduledTaskRuns",
            type: "text",
            nullable: true);

        // Every finished run gets the outcome its success flag and error message stand for (the messages
        // ScheduledTaskRunner recorded an interrupted and a cancelled run with). Queued/running rows stay NULL.
        migrationBuilder.Sql("""
            UPDATE "ScheduledTaskRuns" SET "Outcome" = CASE
                WHEN "Success" = TRUE THEN 'Succeeded'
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
                Id = table.Column<int>(type: "integer", nullable: false)
                    .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                TaskName = table.Column<string>(type: "text", nullable: false),
                FirstSeenAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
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
