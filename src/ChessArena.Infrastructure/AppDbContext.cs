namespace ChessArena.Infrastructure;

using Microsoft.EntityFrameworkCore;

public sealed class AppDbContext(DbContextOptions<AppDbContext> options) : DbContext(options)
{
    public DbSet<PlayerEntity> Players => Set<PlayerEntity>();
    public DbSet<PlayerRatingEntity> PlayerRatings => Set<PlayerRatingEntity>();
    public DbSet<MatchEntity> Matches => Set<MatchEntity>();
    public DbSet<MoveEntity> Moves => Set<MoveEntity>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder
            .Entity<PlayerRatingEntity>()
            .HasIndex(r => new { r.PlayerId, r.Category })
            .IsUnique();

        modelBuilder.Entity<MoveEntity>().HasIndex(m => new { m.MatchId, m.Ply }).IsUnique();

        modelBuilder.Entity<PlayerEntity>().HasIndex(p => p.Name).IsUnique();

        modelBuilder
            .Entity<MatchEntity>()
            .HasMany(m => m.Moves)
            .WithOne(m => m.Match)
            .HasForeignKey(m => m.MatchId)
            .OnDelete(DeleteBehavior.Cascade);
    }
}
