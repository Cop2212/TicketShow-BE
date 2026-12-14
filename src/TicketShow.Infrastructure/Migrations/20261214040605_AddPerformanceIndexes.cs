using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace TicketShow.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class AddPerformanceIndexes : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateIndex(
                name: "ix_seats_locked_by_session_id_status",
                table: "seats",
                columns: new[] { "locked_by_session_id", "status" },
                filter: "locked_by_session_id IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "ix_orders_payment_status_expires_at",
                table: "orders",
                columns: new[] { "payment_status", "expires_at" },
                filter: "payment_status = 1");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "ix_seats_locked_by_session_id_status",
                table: "seats");

            migrationBuilder.DropIndex(
                name: "ix_orders_payment_status_expires_at",
                table: "orders");
        }
    }
}
