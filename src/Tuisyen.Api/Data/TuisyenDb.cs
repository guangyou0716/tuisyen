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
    public DbSet<Attendance> Attendance => Set<Attendance>();
    public DbSet<MakeUpCredit> MakeUpCredits => Set<MakeUpCredit>();
    public DbSet<StaffUser> StaffUsers => Set<StaffUser>();

    public DbSet<ParentCode> ParentCodes => Set<ParentCode>();

    /// <summary>Unique index: one mark per student per session of a class.</summary>
    public const string OneMarkIndex = "ux_attendance_one_mark";

    /// <summary>Partial unique index: a student is booked into one session at most once.</summary>
    public const string OneBookingPerSessionIndex = "ux_makeup_credits_one_booking_per_session";

    /// <summary>Partial unique index: a student has at most one live (waiting, offered or enrolled) place per class.</summary>
    public const string OneLivePlaceIndex = "ux_enrolments_one_live_place";

    /// <summary>A class is continued into the next term at most once.</summary>
    public const string OneRolloverIndex = "ux_classes_rolled_from";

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
            e.HasOne(x => x.RolledFrom).WithMany().HasForeignKey(x => x.RolledFromId).OnDelete(DeleteBehavior.Restrict);
            e.HasIndex(x => x.RolledFromId).IsUnique().HasDatabaseName(OneRolloverIndex);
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

        modelBuilder.Entity<Attendance>(e =>
        {
            e.ToTable("attendance", t => t.HasCheckConstraint("ck_attendance_mark", "mark IN ('Present', 'Absent', 'Late')"));
            e.Property(x => x.Mark).HasConversion<string>().HasMaxLength(8);
            e.HasOne(x => x.Class).WithMany().OnDelete(DeleteBehavior.Restrict);
            e.HasOne(x => x.Student).WithMany().OnDelete(DeleteBehavior.Restrict);
            e.HasIndex(x => new { x.ClassId, x.SessionDate, x.StudentId }).IsUnique().HasDatabaseName(OneMarkIndex);
            e.HasIndex(x => x.StudentId);
        });

        modelBuilder.Entity<MakeUpCredit>(e =>
        {
            e.ToTable("makeup_credits", t =>
            {
                t.HasCheckConstraint("ck_makeup_credits_status", "status IN ('Open', 'Booked', 'Void')");
                t.HasCheckConstraint("ck_makeup_credits_booked", "(status = 'Booked') = (booked_class_id IS NOT NULL)");
                t.HasCheckConstraint("ck_makeup_credits_booking_parts", "(booked_class_id IS NULL) = (booked_on IS NULL) AND (booked_on IS NULL) = (booked_at IS NULL)");
                t.HasCheckConstraint("ck_makeup_credits_expiry", "expires_on >= absent_on");
                t.HasCheckConstraint("ck_makeup_credits_booked_after_absence", "booked_on IS NULL OR booked_on >= absent_on");
            });
            e.Property(x => x.Status).HasConversion<string>().HasMaxLength(8);
            e.HasOne(x => x.Student).WithMany().OnDelete(DeleteBehavior.Restrict);
            e.HasOne(x => x.Attendance).WithOne().HasForeignKey<MakeUpCredit>(x => x.AttendanceId).OnDelete(DeleteBehavior.Restrict);
            e.HasOne(x => x.FromClass).WithMany().HasForeignKey(x => x.FromClassId).OnDelete(DeleteBehavior.Restrict);
            e.HasOne(x => x.BookedClass).WithMany().HasForeignKey(x => x.BookedClassId).OnDelete(DeleteBehavior.Restrict);
            e.HasIndex(x => x.AttendanceId).IsUnique();
            e.HasIndex(x => new { x.StudentId, x.Status });
            e.HasIndex(x => new { x.BookedClassId, x.BookedOn }).HasFilter("status = 'Booked'");
            e.HasIndex(x => new { x.StudentId, x.BookedClassId, x.BookedOn })
                .IsUnique()
                .HasFilter("status = 'Booked'")
                .HasDatabaseName(OneBookingPerSessionIndex);
        });

        modelBuilder.Entity<StaffUser>(e =>
        {
            e.ToTable("staff_users", t =>
            {
                t.HasCheckConstraint("ck_staff_users_role", "role IN ('Admin', 'Teacher')");
                t.HasCheckConstraint("ck_staff_users_teacher", "(role = 'Teacher') = (teacher_id IS NOT NULL)");
                t.HasCheckConstraint("ck_staff_users_user_name", "user_name = lower(btrim(user_name)) AND length(user_name) BETWEEN 3 AND 40");
                t.HasCheckConstraint("ck_staff_users_failed", "failed_sign_ins >= 0");
            });
            e.Property(x => x.UserName).HasMaxLength(40);
            e.Property(x => x.DisplayName).HasMaxLength(80);
            e.Property(x => x.PasswordHash).HasMaxLength(200);
            e.Property(x => x.SecurityStamp).HasMaxLength(64);
            e.Property(x => x.Role).HasConversion<string>().HasMaxLength(8);
            e.HasOne(x => x.Teacher).WithMany().OnDelete(DeleteBehavior.Restrict);
            e.HasIndex(x => x.UserName).IsUnique();
            e.HasIndex(x => x.TeacherId).IsUnique().HasFilter("teacher_id IS NOT NULL");
        });

        modelBuilder.Entity<ParentCode>(e =>
        {
            e.ToTable("parent_codes", t =>
            {
                t.HasCheckConstraint("ck_parent_codes_selector", "selector ~ '^[0-9A-HJKMNP-TV-Z]{5}$'");
                t.HasCheckConstraint("ck_parent_codes_hash", "octet_length(verifier_hash) = 32");
                t.HasCheckConstraint("ck_parent_codes_expiry", "expires_at > created_at");
            });
            e.Property(x => x.Selector).HasMaxLength(5);
            e.HasOne(x => x.Student).WithMany().OnDelete(DeleteBehavior.Restrict);
            e.HasOne(x => x.CreatedBy).WithMany().HasForeignKey(x => x.CreatedById).OnDelete(DeleteBehavior.Restrict);
            e.HasIndex(x => x.Selector).IsUnique();
            e.HasIndex(x => x.StudentId);
        });
    }
}
