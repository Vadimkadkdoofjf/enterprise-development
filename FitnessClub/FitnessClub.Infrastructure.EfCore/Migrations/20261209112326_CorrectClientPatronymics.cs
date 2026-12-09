using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace FitnessClub.Infrastructure.EfCore.Migrations;

/// <inheritdoc />
public partial class CorrectClientPatronymics : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder) =>
        UpdatePatronymics(migrationBuilder, "Александрович", "Александровна");

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder) =>
        UpdatePatronymics(migrationBuilder, "Александровна", "Александрович");

    private static void UpdatePatronymics(MigrationBuilder migrationBuilder, string previous, string current)
    {
        string[] names = ["Петрова Анна", "Кузнецова Мария", "Попова Елена", "Волкова Ольга", "Новикова Наталья"];
        for (var index = 0; index < names.Length; index++)
        {
            migrationBuilder.Sql($"""
                UPDATE "Clients" SET "FullName" = '{names[index]} {current}'
                WHERE "Id" = {(index + 1) * 2} AND "FullName" = '{names[index]} {previous}';
                """);
        }
    }
}