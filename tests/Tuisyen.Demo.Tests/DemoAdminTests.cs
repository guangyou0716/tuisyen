using System.Text.Json;
using Tuisyen.Core;
using Tuisyen.Demo.Centre;

namespace Tuisyen.Demo.Tests;

/// <summary>
/// The browser demo's admin screens apply the same rules as the server's CatalogAdmin / StaffAdmin. The clock is
/// injected: every rule takes <c>today</c>, so the tests move it across the "still meets" boundary.
/// </summary>
public sealed class DemoAdminTests
{
    private static readonly DateOnly Today = new(2027, 1, 20); // a Wednesday

    private readonly CentreState s = Seed.Build(Today);

    private TeacherRow Teacher(string name) => s.Teachers.Single(t => t.Name == name);

    private RoomRow Room(string name) => s.Rooms.Single(r => r.Name == name);

    private AccountRow Account(string userName) => s.Accounts.Single(a => a.UserName == userName);

    private string Snapshot() => JsonSerializer.Serialize(s, CentreJson.Default.CentreState);

    // ---------- teachers ----------

    [Fact]
    public void Retiring_a_teacher_is_refused_while_their_classes_still_meet_and_names_them()
    {
        var ezra = Teacher("Teacher Ezra (demo)");
        var before = Snapshot();

        var o = DemoAdmin.SetTeacherActive(s, Today, ezra.Id, active: false);

        Assert.False(o.Ok);
        Assert.Equal("Teacher Ezra (demo) still teaches 2 classes. Give them another teacher or end them first.", o.Refusal);
        Assert.Equal(["Form 1 Bahasa Melayu", "Form 5 Sejarah"], o.Blocking.Select(c => c.Name));
        Assert.Equal(before, Snapshot());
    }

    [Theory]
    [InlineData(0, false)] // last session today: still meets, refused
    [InlineData(-1, true)] // last session yesterday: done, allowed
    public void Retiring_counts_todays_session_as_still_meeting(int lastSessionFromToday, bool allowed)
    {
        var ezra = Teacher("Teacher Ezra (demo)");
        foreach (var c in s.Classes.Where(c => c.TeacherId == ezra.Id))
        {
            c.LastSession = Today.AddDays(lastSessionFromToday);
        }

        var o = DemoAdmin.SetTeacherActive(s, Today, ezra.Id, active: false);

        Assert.Equal(allowed, o.Ok);
        Assert.Equal(!allowed, ezra.IsActive);
    }

    [Fact]
    public void The_same_classes_stop_blocking_once_the_clock_passes_their_last_session()
    {
        var ezra = Teacher("Teacher Ezra (demo)");
        foreach (var c in s.Classes.Where(c => c.TeacherId == ezra.Id))
        {
            c.LastSession = Today.AddDays(7);
        }

        Assert.False(DemoAdmin.SetTeacherActive(s, Today.AddDays(7), ezra.Id, false).Ok);
        Assert.True(DemoAdmin.SetTeacherActive(s, Today.AddDays(8), ezra.Id, false).Ok);
    }

    [Fact]
    public void A_new_teacher_can_be_retired_and_brought_back_and_the_list_shows_it()
    {
        var added = DemoAdmin.AddTeacher(s, "  Teacher Farah (demo) ");
        Assert.True(added.Ok);
        var farah = Teacher("Teacher Farah (demo)");
        Assert.Equal(farah.Id, added.Id);

        Assert.True(DemoAdmin.SetTeacherActive(s, Today, farah.Id, false).Ok);
        var rows = DemoAdmin.Teachers(s, Today);
        Assert.Equal(farah.Id, rows[^1].Teacher.Id); // retired ones last
        Assert.False(rows[^1].Teacher.IsActive);
        Assert.Equal(0, rows[^1].ComingClasses);
        Assert.Null(rows[^1].AccountUserName);

        Assert.True(DemoAdmin.SetTeacherActive(s, Today, farah.Id, true).Ok);
        Assert.True(farah.IsActive);
    }

    [Fact]
    public void Teacher_list_counts_coming_classes_and_shows_the_sign_in()
    {
        var aina = DemoAdmin.Teachers(s, Today).Single(t => t.Teacher.Name == "Teacher Aina (demo)");
        Assert.Equal(s.Classes.Count(c => c.TeacherId == aina.Teacher.Id), aina.ComingClasses);
        Assert.Equal("aina", aina.AccountUserName);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData(null)]
    public void A_teacher_needs_a_name_and_nothing_is_added_without_one(string? name)
    {
        var count = s.Teachers.Count;
        var o = DemoAdmin.AddTeacher(s, name);
        Assert.Equal(["Give a name of 1 to 80 characters."], o.Problems["name"]);
        Assert.Equal(count, s.Teachers.Count);
        Assert.Equal(["Give a name of 1 to 80 characters."], DemoAdmin.RenameTeacher(s, s.Teachers[0].Id, new string('x', 81)).Problems["name"]);
    }

    [Fact]
    public void Teacher_names_stay_unique_on_add_and_rename()
    {
        var count = s.Teachers.Count;
        Assert.Equal("There is already a teacher called Teacher Boon (demo).", DemoAdmin.AddTeacher(s, "Teacher Boon (demo)").Refusal);
        Assert.Equal(count, s.Teachers.Count);

        var aina = Teacher("Teacher Aina (demo)");
        Assert.Equal("There is already a teacher called Teacher Boon (demo).", DemoAdmin.RenameTeacher(s, aina.Id, "Teacher Boon (demo)").Refusal);
        Assert.Equal("Teacher Aina (demo)", aina.Name);

        Assert.True(DemoAdmin.RenameTeacher(s, aina.Id, " Teacher Aina binti Demo ").Ok);
        Assert.Equal("Teacher Aina binti Demo", aina.Name);
        Assert.True(DemoAdmin.RenameTeacher(s, aina.Id, "Teacher Aina binti Demo").Ok); // same name again is fine
    }

    [Fact]
    public void Changing_something_that_is_not_there_is_refused()
    {
        Assert.NotNull(DemoAdmin.RenameTeacher(s, 9999, "X").Refusal);
        Assert.NotNull(DemoAdmin.SetTeacherActive(s, Today, 9999, false).Refusal);
        Assert.NotNull(DemoAdmin.UpdateRoom(s, Today, 9999, "X", 5).Refusal);
        Assert.NotNull(DemoAdmin.SetRoomActive(s, Today, 9999, false).Refusal);
        Assert.NotNull(DemoAdmin.ResetPassword(s, 9999, "long enough password").Refusal);
        Assert.NotNull(DemoAdmin.SetAccountActive(s, Account("admin").Id, 9999, false).Refusal);
    }

    // ---------- rooms ----------

    [Fact]
    public void Room_seats_cannot_drop_below_a_class_that_still_meets_there_and_the_rename_is_not_applied()
    {
        var roomC = Room("Room C"); // Form 1 Bahasa Melayu meets here with 8 seats

        var o = DemoAdmin.UpdateRoom(s, Today, roomC.Id, "Room C (small)", 7);

        Assert.Equal(["Form 1 Bahasa Melayu still meets here with 8 seats; keep at least 8 or lower that class first."], o.Problems["seats"]);
        Assert.Equal(("Room C", 8), (roomC.Name, roomC.Seats));

        Assert.True(DemoAdmin.UpdateRoom(s, Today, roomC.Id, "Room C (small)", 8).Ok);
        Assert.Equal(("Room C (small)", 8), (roomC.Name, roomC.Seats));
        Assert.Equal(8, DemoAdmin.Rooms(s, Today).Single(r => r.Room.Id == roomC.Id).LargestComingClass);
    }

    [Fact]
    public void An_ended_class_does_not_hold_the_seat_floor()
    {
        var roomC = Room("Room C");
        s.Classes.Single(c => c.Name == "Form 1 Bahasa Melayu").LastSession = Today.AddDays(-1);

        Assert.True(DemoAdmin.UpdateRoom(s, Today, roomC.Id, "Room C", 4).Ok);
        Assert.Equal(0, DemoAdmin.Rooms(s, Today).Single(r => r.Room.Id == roomC.Id).LargestComingClass);
    }

    [Fact]
    public void Room_name_and_seat_problems_come_back_together_and_nothing_changes()
    {
        var before = Snapshot();

        var edit = DemoAdmin.UpdateRoom(s, Today, Room("Room A").Id, " ", 0);
        var add = DemoAdmin.AddRoom(s, new string('r', 41), 501);

        Assert.Equal(["name", "seats"], edit.Problems.Keys.Order(StringComparer.Ordinal));
        Assert.Equal(["A room has 1 to 500 seats."], add.Problems["seats"]);
        Assert.Equal(["Give the room a name of 1 to 40 characters."], add.Problems["name"]);
        Assert.Equal(before, Snapshot());
    }

    [Fact]
    public void Room_names_stay_unique()
    {
        Assert.Equal("There is already a room called Room B.", DemoAdmin.AddRoom(s, "Room B", 10).Refusal);
        Assert.Equal("There is already a room called Room B.", DemoAdmin.UpdateRoom(s, Today, Room("Room A").Id, "Room B", 16).Refusal);
        Assert.Equal(4, s.Rooms.Count);
    }

    [Fact]
    public void Retiring_a_room_is_refused_while_classes_meet_there_but_a_new_room_can_be_retired_and_brought_back()
    {
        var lab = Room("Science Lab");
        var refused = DemoAdmin.SetRoomActive(s, Today, lab.Id, false);
        Assert.Equal($"{s.Classes.Count(c => c.RoomId == lab.Id)} classes still meet in Science Lab. Move them to another room or end them first.", refused.Refusal);
        Assert.True(lab.IsActive);
        Assert.Equal(refused.Blocking.OrderBy(c => c.Day).ThenBy(c => c.Start).Select(c => c.Id), refused.Blocking.Select(c => c.Id));

        var added = DemoAdmin.AddRoom(s, "Room D", 10);
        Assert.True(added.Ok);
        Assert.True(DemoAdmin.SetRoomActive(s, Today, added.Id!.Value, false).Ok);
        Assert.False(s.Rooms.Single(r => r.Id == added.Id).IsActive);
        Assert.True(DemoAdmin.SetRoomActive(s, Today, added.Id!.Value, true).Ok);
        Assert.True(s.Rooms.Single(r => r.Id == added.Id).IsActive);
    }

    [Fact]
    public void One_class_left_in_a_room_reads_in_the_singular()
    {
        var roomC = Room("Room C");
        Assert.Equal("1 class still meets in Room C. Move them to another room or end them first.", DemoAdmin.SetRoomActive(s, Today, roomC.Id, false).Refusal);
    }

    // ---------- staff accounts ----------

    [Fact]
    public void A_new_sign_in_is_checked_in_full_before_anything_is_written()
    {
        var before = Snapshot();

        var o = DemoAdmin.CreateTeacherAccount(s, "a b", "", "short", 9999);

        Assert.Equal(["displayName", "password", "teacherId", "userName"], o.Problems.Keys.Order(StringComparer.Ordinal));
        Assert.Equal(before, Snapshot());
    }

    [Fact]
    public void A_sign_in_for_a_teacher_without_one_is_added_turned_on_and_listed()
    {
        var chandra = Teacher("Teacher Chandra (demo)");

        var o = DemoAdmin.CreateTeacherAccount(s, "  Chandra ", "Teacher Chandra (demo)", "a long enough password", chandra.Id);

        Assert.True(o.Ok);
        var account = Account("chandra");
        Assert.Equal((o.Id, DemoRole.Teacher, (int?)chandra.Id, true), ((int?)account.Id, account.Role, account.TeacherId, account.IsActive));
        Assert.DoesNotContain("a long enough password", Snapshot(), StringComparison.Ordinal); // typed passwords are not kept
        Assert.Equal("chandra", DemoAdmin.Teachers(s, Today).Single(t => t.Teacher.Id == chandra.Id).AccountUserName);
    }

    [Fact]
    public void One_sign_in_per_teacher_unique_user_names_and_no_sign_in_for_a_retired_teacher()
    {
        var count = s.Accounts.Count;
        var aina = Teacher("Teacher Aina (demo)");
        Assert.Equal("Teacher Aina (demo) already signs in as aina; reset that password instead.",
            DemoAdmin.CreateTeacherAccount(s, "aina2", "Aina", "a long enough password", aina.Id).Refusal);
        Assert.Equal("The user name boon is taken.",
            DemoAdmin.CreateTeacherAccount(s, "BOON", "Dewi", "a long enough password", Teacher("Teacher Dewi (demo)").Id).Refusal);

        var farah = DemoAdmin.AddTeacher(s, "Teacher Farah (demo)").Id!.Value;
        Assert.True(DemoAdmin.SetTeacherActive(s, Today, farah, false).Ok);
        Assert.Equal(["Teacher Farah (demo) is retired; bring them back first."],
            DemoAdmin.CreateTeacherAccount(s, "farah", "Farah", "a long enough password", farah).Problems["teacherId"]);
        Assert.Equal(count, s.Accounts.Count);
    }

    [Theory]
    [InlineData("short", "Use at least 10 characters.")]
    [InlineData("  BOON  ", "Use at least 10 characters.")]
    [InlineData("boon.boon.", null)]
    public void A_password_reset_uses_the_server_rules_and_stores_nothing(string password, string? problem)
    {
        var before = Snapshot();
        var o = DemoAdmin.ResetPassword(s, Account("boon").Id, password);
        Assert.Equal(problem is null, o.Ok);
        if (problem is not null)
        {
            Assert.Equal([problem], o.Problems["password"]);
        }

        Assert.Equal(before, Snapshot());
    }

    [Fact]
    public void A_password_cannot_be_the_user_name()
    {
        s.Accounts.Add(new AccountRow { Id = s.NewId(), UserName = "longusername", DisplayName = "X", Role = DemoRole.Teacher });
        Assert.Equal(["The password cannot be the user name."], DemoAdmin.ResetPassword(s, s.Accounts[^1].Id, "LongUserName").Problems["password"]);
    }

    [Fact]
    public void An_admin_cannot_turn_off_their_own_account()
    {
        var admin = Account("admin");
        var o = DemoAdmin.SetAccountActive(s, admin.Id, admin.Id, false);
        Assert.Equal("You cannot turn off the account you are signed in with; ask another admin.", o.Refusal);
        Assert.True(admin.IsActive);
    }

    [Fact]
    public void The_last_active_admin_cannot_be_turned_off_but_one_of_two_can()
    {
        var admin = Account("admin");
        var actor = Account("boon").Id; // only a race reaches this on the server; the rule is the same Core call
        Assert.Equal("admin is the only active admin; turn on another admin first.", DemoAdmin.SetAccountActive(s, actor, admin.Id, false).Refusal);
        Assert.True(admin.IsActive);

        s.Accounts.Add(new AccountRow { Id = s.NewId(), UserName = "office", DisplayName = "Office (demo)", Role = DemoRole.Admin });
        Assert.True(DemoAdmin.SetAccountActive(s, s.Accounts[^1].Id, admin.Id, false).Ok);
        Assert.False(admin.IsActive);
        Assert.Equal(admin.Id, DemoAdmin.Accounts(s)[^1].Account.Id); // turned-off ones last
    }

    [Fact]
    public void A_teacher_account_can_be_turned_off_and_on_and_shows_a_retired_teacher()
    {
        var boon = Account("boon");
        Assert.True(DemoAdmin.SetAccountActive(s, Account("admin").Id, boon.Id, false).Ok);
        Assert.False(boon.IsActive);
        Assert.True(DemoAdmin.SetAccountActive(s, Account("admin").Id, boon.Id, true).Ok);
        Assert.True(boon.IsActive);

        var farah = DemoAdmin.AddTeacher(s, "Teacher Farah (demo)").Id!.Value;
        Assert.True(DemoAdmin.CreateTeacherAccount(s, "farah", "Farah", "a long enough password", farah).Ok);
        Assert.True(DemoAdmin.SetTeacherActive(s, Today, farah, false).Ok);
        var row = DemoAdmin.Accounts(s).Single(a => a.Account.UserName == "farah");
        Assert.True(row.TeacherRetired);
        Assert.Equal("Teacher Farah (demo)", row.TeacherName);
    }

    // ---------- saved shape ----------

    [Fact]
    public void Account_ids_and_turned_off_or_retired_flags_survive_the_saved_copy()
    {
        Assert.Equal(s.Accounts.Count, s.Accounts.Select(a => a.Id).Distinct().Count());
        Assert.All(s.Accounts, a => Assert.True(a.Id > 0));
        var roomD = DemoAdmin.AddRoom(s, "Room D", 10).Id!.Value;
        Assert.True(DemoAdmin.SetRoomActive(s, Today, roomD, false).Ok);
        Assert.True(DemoAdmin.SetAccountActive(s, Account("admin").Id, Account("boon").Id, false).Ok);

        var back = JsonSerializer.Deserialize(Snapshot(), CentreJson.Default.CentreState)!;

        Assert.Equal(CentreState.CurrentVersion, back.Version);
        Assert.False(back.Rooms.Single(r => r.Id == roomD).IsActive);
        Assert.False(back.Accounts.Single(a => a.UserName == "boon").IsActive);
        Assert.Equal(s.Accounts.Select(a => a.Id), back.Accounts.Select(a => a.Id));
    }
}
