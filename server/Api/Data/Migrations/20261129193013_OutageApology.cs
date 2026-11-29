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

            // Geste d'excuse après la panne : 5 reliques prestige et un champion Exalté au choix pour chaque joueur déjà inscrit au mode.
            migrationBuilder.Sql(
                "UPDATE capsule_wallet SET premium_stored = premium_stored + 5, apology_pending = TRUE, version = version + 1;");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "apology_offer",
                table: "capsule_wallet");

            migrationBuilder.DropColumn(
                name: "apology_pending",
                table: "capsule_wallet");
        }
    }
}
