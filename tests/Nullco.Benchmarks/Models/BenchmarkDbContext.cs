using Microsoft.EntityFrameworkCore;

namespace Nullco.Benchmarks.Models;

public sealed class BenchmarkDbContext : DbContext
{
    public BenchmarkDbContext(DbContextOptions<BenchmarkDbContext> options)
        : base(options) { }

    public DbSet<EfUser> Users => Set<EfUser>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<EfUser>(b =>
        {
            b.ToTable("users");
            b.HasKey(e => e.Id);
            b.Property(e => e.Id).HasColumnName("id");
            b.Property(e => e.Name).HasColumnName("name").IsRequired();
            b.Property(e => e.Email).HasColumnName("email");
        });
    }
}
