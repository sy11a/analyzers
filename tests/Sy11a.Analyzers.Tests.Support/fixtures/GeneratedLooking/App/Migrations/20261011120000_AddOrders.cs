using Microsoft.EntityFrameworkCore.Migrations;

namespace Orders.Migrations;

public partial class AddOrders : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("CREATE TABLE Orders (Id int)");
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("DROP TABLE Orders");
    }
}
