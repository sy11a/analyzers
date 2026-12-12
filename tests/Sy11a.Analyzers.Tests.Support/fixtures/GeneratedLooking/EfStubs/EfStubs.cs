using System;

namespace Microsoft.EntityFrameworkCore
{
    public class DbContext
    {
    }

    public sealed class ModelBuilder
    {
    }
}

namespace Microsoft.EntityFrameworkCore.Migrations
{
    public sealed class MigrationBuilder
    {
        public void Sql(string sql)
        {
        }
    }

    public abstract class Migration
    {
        protected abstract void Up(MigrationBuilder migrationBuilder);

        protected virtual void Down(MigrationBuilder migrationBuilder)
        {
        }

        protected virtual void BuildTargetModel(ModelBuilder modelBuilder)
        {
        }
    }

    [AttributeUsage(AttributeTargets.Class)]
    public sealed class MigrationAttribute : Attribute
    {
        public MigrationAttribute(string id)
        {
        }
    }
}

namespace Microsoft.EntityFrameworkCore.Infrastructure
{
    public abstract class ModelSnapshot
    {
        protected abstract void BuildModel(ModelBuilder modelBuilder);
    }

    [AttributeUsage(AttributeTargets.Class)]
    public sealed class DbContextAttribute : Attribute
    {
        public DbContextAttribute(Type contextType)
        {
        }
    }
}

namespace Orders
{
    public class AppDbContext : Microsoft.EntityFrameworkCore.DbContext
    {
    }
}
