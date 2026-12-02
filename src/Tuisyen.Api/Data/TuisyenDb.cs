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
    public DbSet<Guardian> Guardians => Set<Guardian>();
    public DbSet<Student> Students => Set<Student>();
    public DbSet<Enrolment> Enrolments => Set<Enrolment>();

    /// <summary>Partial unique index: a student has at most one live (waiting, offered or enrolled) place per class.</summary>
    public const string OneLivePlaceIndex = "ux_enrolments_one_live_place";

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

        modelBuilder.Entity<Guardian>(e =>
        {
            e.Property(x => x.Name).HasMaxLength(80);
            e.Property(x => x.Phone).HasMaxLength(20);
        });

        modelBuilder.Entity<Student>(e =>
        {
            e.Property(x => x.Name).HasMaxLength(80);
            e.Property(x => x.SchoolLevel).HasMaxLength(40);
            e.HasOne(x => x.Guardian).WithMany().OnDelete(DeleteBehavior.Restrict);
            e.HasIndex(x => new { x.GuardianId, x.Name }).IsUnique();
        });

        modelBuilder.Entity<Enrolment>(e =>
        {
            e.ToTable("enrolments", t =>
            {
                t.HasCheckConstraint("ck_enrolments_status", "status IN ('Waiting', 'Offered', 'Enrolled', 'Withdrawn', 'Declined', 'Expired')");
                t.HasCheckConstraint("ck_enrolments_offer_expiry", "(status = 'Offered') = (offer_expires_at IS NOT NULL)");
                t.HasCheckConstraint("ck_enrolments_ended", "(status IN ('Withdrawn', 'Declined', 'Expired')) = (ended_at IS NOT NULL)");
            });
            e.Property(x => x.Status).HasConversion<string>().HasMaxLength(12);
            e.HasOne(x => x.Class).WithMany().OnDelete(DeleteBehavior.Restrict);
            e.HasOne(x => x.Student).WithMany().OnDelete(DeleteBehavior.Restrict);
            e.HasIndex(x => new { x.ClassId, x.StudentId })
                .IsUnique()
                .HasFilter("status IN ('Waiting', 'Offered', 'Enrolled')")
                .HasDatabaseName(OneLivePlaceIndex);
            e.HasIndex(x => new { x.ClassId, x.Status });
            e.HasIndex(x => x.OfferExpiresAt).HasFilter("status = 'Offered'");
        });
    }
}
