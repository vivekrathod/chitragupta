using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Chitragupta.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AutoTrackedCards : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "OpenedOnEstimated",
                table: "Cards",
                type: "INTEGER",
                nullable: false,
                defaultValue: false);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "OpenedOnEstimated",
                table: "Cards");
        }
    }
}
