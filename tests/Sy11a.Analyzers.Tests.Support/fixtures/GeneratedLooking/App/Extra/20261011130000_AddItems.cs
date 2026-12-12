using Microsoft.EntityFrameworkCore.Migrations;

namespace Orders.Migrations;

[Migration("20261011130000_AddItems")]
public partial class AddItems : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("CREATE TABLE Items (Id int)");
    }
}

internal static class ItemHelpers
{
    public static int Twice(int value) => value * 2;
}
