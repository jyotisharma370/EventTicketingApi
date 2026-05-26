using Microsoft.EntityFrameworkCore;
using TicketingApi.Entities;

namespace TicketingApi.Data;

public class AppDbContext : DbContext
{
    public AppDbContext(DbContextOptions<AppDbContext> options) : base(options) { }

    public DbSet<Event> Events => Set<Event>();
    public DbSet<Ticket> Tickets => Set<Ticket>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<Event>(e =>
        {
            e.Property(x => x.Name).IsRequired().HasMaxLength(200);
            e.HasMany(x => x.Tickets)
                .WithOne(t => t.Event)
                .HasForeignKey(t => t.EventId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<Ticket>(t =>
        {
            t.Property(x => x.Status).HasConversion<int>();
            t.Property(x => x.HolderName).HasMaxLength(200);

            // Helps the conditional-UPDATE used during reservation:
            // it scans by (EventId, Status) to find an Available ticket.
            t.HasIndex(x => new { x.EventId, x.Status });
        });
    }
}
