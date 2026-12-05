using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Chitragupta.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class ReviewDismissalBatches : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "DismissalBatches",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "TEXT", nullable: false),
                    At = table.Column<long>(type: "INTEGER", nullable: false),
                    TransactionIds = table.Column<string>(type: "TEXT", nullable: false),
                    Keywords = table.Column<string>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_DismissalBatches", x => x.Id);
                });

            migrationBuilder.CreateIndex(
                name: "IX_DismissalBatches_At",
                table: "DismissalBatches",
                column: "At");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "DismissalBatches");
        }
    }
}
