using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace CspCommerce.Api.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class TrigramSearchIndexes : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // Trigram GIN indexes serve ILIKE '%term%' searches (Diagnóstico BE-02). PostgreSQL only; on Azure the
            // extension must be allow-listed in the server's azure.extensions parameter (see infra/main.bicep).
            if (!ActiveProvider.Contains("Npgsql", StringComparison.Ordinal))
            {
                return;
            }
            migrationBuilder.Sql("CREATE EXTENSION IF NOT EXISTS pg_trgm;");
            foreach (var (table, column) in Indexes)
            {
                migrationBuilder.Sql($"CREATE INDEX IF NOT EXISTS \"IX_{table}_{column}_trgm\" ON {table} USING gin (\"{column}\" gin_trgm_ops);");
            }
        }

        private static readonly (string Table, string Column)[] Indexes =
        [
            ("catalog_items", "Name"),
            ("catalog_items", "Sku"),
            ("organizations", "Name"),
            ("price_list_entries", "SkuTitle"),
            ("price_list_entries", "ProductTitle"),
            ("partner_center_products", "Title"),
        ];

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            if (!ActiveProvider.Contains("Npgsql", StringComparison.Ordinal))
            {
                return;
            }
            foreach (var (table, column) in Indexes)
            {
                migrationBuilder.Sql($"DROP INDEX IF EXISTS \"IX_{table}_{column}_trgm\";");
            }
        }
    }
}
