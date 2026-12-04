using Microsoft.EntityFrameworkCore;

namespace ComunicadorInterno.Server.Data;

public class AppDbContext(DbContextOptions<AppDbContext> options) : DbContext(options)
{
    public DbSet<Sector> Sectors => Set<Sector>();
    public DbSet<Person> People => Set<Person>();
    public DbSet<MessageTemplate> MessageTemplates => Set<MessageTemplate>();
    public DbSet<Call> Calls => Set<Call>();
    public DbSet<AppRelease> AppReleases => Set<AppRelease>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<Sector>(e =>
        {
            e.HasIndex(x => x.NormalizedName).IsUnique();
        });

        modelBuilder.Entity<Person>(e =>
        {
            e.HasIndex(x => x.MachineId).IsUnique();
            e.HasIndex(x => x.MacAddress);
            e.HasIndex(x => x.MachineGuid);
            e.HasOne(x => x.Sector).WithMany(x => x.People).HasForeignKey(x => x.SectorId);
        });

        modelBuilder.Entity<MessageTemplate>(e =>
        {
            e.HasIndex(x => x.Code).IsUnique();
        });

        modelBuilder.Entity<Call>(e =>
        {
            e.HasOne(x => x.FromPerson).WithMany().HasForeignKey(x => x.FromPersonId).OnDelete(DeleteBehavior.Restrict);
            e.HasOne(x => x.ToPerson).WithMany().HasForeignKey(x => x.ToPersonId).OnDelete(DeleteBehavior.Restrict);
            e.HasOne(x => x.ParentCall).WithMany().HasForeignKey(x => x.ParentCallId).OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<AppRelease>(e =>
        {
            e.HasIndex(x => x.App).IsUnique();
        });
    }
}
