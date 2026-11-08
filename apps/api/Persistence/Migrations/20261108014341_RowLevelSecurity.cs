using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace CspCommerce.Api.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class RowLevelSecurity : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // PostgreSQL Row-Level Security as a second isolation barrier (Diagnóstico BE-03, ADR 0004). The policies and
            // the session settings they read are defined in Persistence/RowLevelSecurity.cs. PostgreSQL only.
            if (!ActiveProvider.Contains("Npgsql", StringComparison.Ordinal))
            {
                return;
            }
            foreach (var sql in CspCommerce.Api.Persistence.RowLevelSecurity.EnableStatements())
            {
                migrationBuilder.Sql(sql);
            }
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            if (!ActiveProvider.Contains("Npgsql", StringComparison.Ordinal))
            {
                return;
            }
            foreach (var sql in CspCommerce.Api.Persistence.RowLevelSecurity.DisableStatements())
            {
                migrationBuilder.Sql(sql);
            }
        }
    }
}
