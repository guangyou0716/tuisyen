using Microsoft.EntityFrameworkCore;

namespace Tuisyen.Api.Data;

public sealed class TuisyenDb(DbContextOptions<TuisyenDb> options) : DbContext(options)
{
    /// <summary>Names of the PostgreSQL exclusion constraints that stop double-booking (see the InitialSchema migration).</summary>
    public const string TeacherClashConstraint = "ex_classes_teacher_double_booked";
    public const string RoomClashConstraint = "ex_classes_room_double_booked";

    public DbSet<Subject> Subjects => Set<Subject>();
    public DbSet<Teacher> Teachers => Set<Teacher>();
    public DbSet<Room> Rooms => Set<Room>();
    public DbSet<TuitionClass> Classes => Set<TuitionClass>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        ArgumentNullException.ThrowIfNull(modelBuilder);
        modelBuilder.HasPostgresExtension("btree_gist");

        modelBuilder.Entity<Subject>(e =>
        {
            e.Property(x => x.Name).HasMaxLength(80);
            e.HasIndex(x => x.Name).IsUnique();
        });

        modelBuilder.Entity<Teacher>(e =>
        {
            e.Property(x => x.Name).HasMaxLength(80);
            e.HasIndex(x => x.Name).IsUnique();
        });

        modelBuilder.Entity<Room>(e =>
        {
            e.Property(x => x.Name).HasMaxLength(40);
            e.HasIndex(x => x.Name).IsUnique();
            e.ToTable(t => t.HasCheckConstraint("ck_rooms_seats", "seats BETWEEN 1 AND 500"));
        });

        modelBuilder.Entity<TuitionClass>(e =>
        {
            e.ToTable("classes", t =>
            {
                t.HasCheckConstraint("ck_classes_times", "end_time > start_time");
                t.HasCheckConstraint("ck_classes_capacity", "capacity > 0");
                t.HasCheckConstraint("ck_classes_dates", "ends_on IS NULL OR ends_on >= starts_on");
                t.HasCheckConstraint("ck_classes_sessions", "last_session IS NULL OR last_session >= first_session");
            });
            e.Property(x => x.Name).HasMaxLength(120);
            e.Property(x => x.Level).HasMaxLength(60);
            e.Property(x => x.Version).IsRowVersion();
            e.HasOne(x => x.Subject).WithMany().OnDelete(DeleteBehavior.Restrict);
            e.HasOne(x => x.Teacher).WithMany().OnDelete(DeleteBehavior.Restrict);
            e.HasOne(x => x.Room).WithMany().OnDelete(DeleteBehavior.Restrict);
            e.HasIndex(x => new { x.Day, x.TeacherId });
            e.HasIndex(x => new { x.Day, x.RoomId });
        });
    }
}
