using Microsoft.EntityFrameworkCore.Migrations;

namespace Orders.Migrations;

public partial class Phase5bModelEvaluationRecord : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("CREATE TABLE Records (Id int)");
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("DROP TABLE Records");
    }
}
