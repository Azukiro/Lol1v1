using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Api.Data.Migrations
{
    /// <inheritdoc />
    public partial class OutageApology : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "apology_offer",
                table: "capsule_wallet",
                type: "jsonb",
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "apology_pending",
                table: "capsule_wallet",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            // Le geste d'excuse lui-même n'est pas versé ici : il l'est une seule fois sur le VPS (Services/OutageApology),
            // jamais sur l'ancienne base Neon. Cette table garde la trace des versements uniques de ce genre.
            migrationBuilder.Sql("CREATE TABLE IF NOT EXISTS app_flags (key text PRIMARY KEY, done_at timestamptz NOT NULL DEFAULT now());");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("DROP TABLE IF EXISTS app_flags;");

            migrationBuilder.DropColumn(
                name: "apology_offer",
                table: "capsule_wallet");

            migrationBuilder.DropColumn(
                name: "apology_pending",
                table: "capsule_wallet");
        }
    }
}
