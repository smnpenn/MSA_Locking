using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace dotnet_api.Migrations
{
    /// <inheritdoc />
    public partial class AddOverlapConstraints : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // Extension für EXCLUDE
            migrationBuilder.Sql("CREATE EXTENSION IF NOT EXISTS btree_gist;");

            // PESSIMISTIC:
            // EXCLUDE für roomlocks (verhindert überlappende Locks pro Raum)
            migrationBuilder.Sql(@"
                ALTER TABLE roomlocks
                ADD CONSTRAINT roomlocks_no_overlap
                EXCLUDE USING GIST (
                    roomid WITH =,
                    tsrange(start, finish) WITH &&
                );
            ");

            // OPTIMISTIC:
            // Partial EXCLUDE auf bookings: greift nur für Confirmed
            migrationBuilder.Sql(@"
                ALTER TABLE bookings
                ADD CONSTRAINT booking_no_overlap_on_times_confirmed
                EXCLUDE USING GIST (
                    roomid WITH =,
                    tsrange(start, finish) WITH &&
                )
                WHERE (status = 'Confirmed');
            ");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {

        }
    }
}
