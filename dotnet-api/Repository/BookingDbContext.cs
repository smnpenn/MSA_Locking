using Microsoft.EntityFrameworkCore;
using Entities;

namespace Repository
{
    public class BookingDbContext : DbContext
    {
        public BookingDbContext(DbContextOptions<BookingDbContext> options)
            : base(options) { }

        public DbSet<Booking> Booking { get; set; }
        public DbSet<BookingConfirmation> Confirmation { get; set; }
        public DbSet<RoomLock> PessimisticLock { get; set; }

        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            modelBuilder.Entity<Booking>().Property(b => b.Start).HasColumnType("timestamp");
            modelBuilder.Entity<Booking>().Property(b => b.Finish).HasColumnType("timestamp");
            modelBuilder.Entity<Booking>().Property(b => b.Status).HasDefaultValue("Reserved");

            modelBuilder.Entity<RoomLock>().Property(b => b.Start).HasColumnType("timestamp");
            modelBuilder.Entity<RoomLock>().Property(b => b.Finish).HasColumnType("timestamp");
            modelBuilder.Entity<RoomLock>().Property(b => b.CreatedAt).HasColumnType("timestamp");

            modelBuilder.Entity<BookingConfirmation>().HasIndex(bc => bc.BookingId).IsUnique();
            base.OnModelCreating(modelBuilder);
        }
    }
}