using System.Text.Json;
using System.Text.Json.Nodes;
using Tuisyen.Core;
using Tuisyen.Demo.Centre;

namespace Tuisyen.Demo.Tests;

/// <summary>
/// Parent one-time codes in the browser demo follow the server's ParentCodeService rules: shown once, only a hash kept,
/// one live code per student, single use, expiry, cancel, one answer for every failure, a limit on wrong tries, and the
/// same one-child summary. The clock is passed in, so the tests move it.
/// </summary>
public sealed class DemoParentsTests
{
    private static readonly DateOnly Today = new(2027, 1, 20); // a Wednesday
    private static readonly DateTimeOffset Now = new(2027, 1, 20, 10, 0, 0, Clock.Offset);

    private readonly CentreState s = Seed.Build(Today);
    private readonly ParentTries tries = new();

    private StudentRow Student(string name) => s.Students.Single(x => x.Name == name);

    private IssuedParentCode IssueFor(string name, DateTimeOffset? at = null) => DemoParents.Issue(s, Student(name).Id, at ?? Now)!;

    private ParentRedeem Redeem(string? typed, DateTimeOffset? at = null) => DemoParents.Redeem(s, tries, typed, at ?? Now);

    [Fact]
    public void A_code_is_shown_once_in_groups_of_four_and_only_its_hash_is_saved()
    {
        var issued = IssueFor("Owen (demo)");

        Assert.Matches("^[0-9A-HJKMNP-TV-Z]{4}(-[0-9A-HJKMNP-TV-Z]{4}){3}$", issued.Code);
        Assert.Equal("Owen (demo)", issued.StudentName);
        Assert.Equal(Now.AddHours(ParentCodes.DefaultHours), issued.ExpiresAt);
        var plain = issued.Code.Replace("-", "", StringComparison.Ordinal);
        var saved = JsonSerializer.Serialize(s, CentreJson.Default.CentreState);
        Assert.DoesNotContain(plain, saved, StringComparison.Ordinal);
        Assert.DoesNotContain(plain[ParentCodes.SelectorLength..], saved, StringComparison.Ordinal);
        var row = Assert.Single(s.ParentCodes);
        Assert.Equal(plain[..ParentCodes.SelectorLength], row.Selector);
        Assert.Equal(ParentCodes.HashVerifier(plain[ParentCodes.SelectorLength..]), row.VerifierHash);
    }

    [Fact]
    public void A_code_works_once()
    {
        var issued = IssueFor("Owen (demo)");

        var first = Redeem(issued.Code);
        var second = Redeem(issued.Code);

        Assert.Equal("Owen (demo)", first.View?.StudentName);
        Assert.True(second.NotValid);
        Assert.Equal(Now, s.ParentCodes.Single().UsedAt);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Case_spaces_and_dashes_do_not_matter(bool lookAlikes)
    {
        var issued = DemoParents.Issue(s, Student("Owen (demo)").Id, Now, () => "01ABCDEFGH1JKMNP")!;
        var typed = lookAlikes ? " oi abcdefghl jkmnp " : "01ab-cdef gh1j-kmnp";

        Assert.NotNull(Redeem(typed).View);
        Assert.Equal("01AB-CDEF-GH1J-KMNP", issued.Code);
    }

    [Fact]
    public void A_wrong_verifier_is_refused_and_leaves_the_real_code_usable()
    {
        var issued = DemoParents.Issue(s, Student("Owen (demo)").Id, Now, () => "ABCDE00000000000")!;

        Assert.True(Redeem("ABCDE00000000001").NotValid); // right selector, wrong rest
        Assert.True(Redeem("ZZZZZ00000000000").NotValid); // unknown selector
        Assert.True(Redeem("ABCDE0000000000").NotValid); // 15 characters
        Assert.True(Redeem("ABCDE0000000000U").NotValid); // U is not in the alphabet
        Assert.True(Redeem(null).NotValid);
        Assert.Null(s.ParentCodes.Single().UsedAt);
        Assert.NotNull(Redeem(issued.Code).View);
    }

    [Fact]
    public void A_code_ends_when_it_expires()
    {
        var issued = IssueFor("Owen (demo)");

        Assert.True(Redeem(issued.Code, issued.ExpiresAt).NotValid);
        Assert.NotNull(Redeem(issued.Code, issued.ExpiresAt.AddSeconds(-1)).View);
    }

    [Fact]
    public void A_cancelled_code_is_refused_and_cancelling_a_used_code_changes_nothing()
    {
        var cancelled = IssueFor("Owen (demo)");
        Assert.True(DemoParents.Revoke(s, cancelled.Id, Now));
        Assert.True(Redeem(cancelled.Code).NotValid);
        Assert.False(DemoParents.Revoke(s, cancelled.Id, Now.AddMinutes(1))); // already cancelled
        Assert.Equal(Now, s.ParentCodes.Single().RevokedAt);

        var used = IssueFor("Marcus (demo)");
        Assert.NotNull(Redeem(used.Code).View);
        Assert.False(DemoParents.Revoke(s, used.Id, Now));
        Assert.Null(s.ParentCodes.Single(c => c.Id == used.Id).RevokedAt);
        Assert.False(DemoParents.Revoke(s, 999_999, Now));
    }

    [Fact]
    public void A_new_code_cancels_the_students_earlier_live_code_only()
    {
        var owenOld = IssueFor("Owen (demo)");
        var marcus = IssueFor("Marcus (demo)");
        var owenNew = IssueFor("Owen (demo)", Now.AddMinutes(5));

        Assert.True(Redeem(owenOld.Code).NotValid);
        Assert.Equal(Now.AddMinutes(5), s.ParentCodes.Single(c => c.Id == owenOld.Id).RevokedAt);
        Assert.NotNull(Redeem(owenNew.Code).View);
        Assert.NotNull(Redeem(marcus.Code).View);
    }

    [Fact]
    public void No_code_for_a_student_who_is_not_there()
    {
        Assert.Null(DemoParents.Issue(s, 999_999, Now));
        Assert.Empty(s.ParentCodes);
    }

    [Fact]
    public void A_taken_selector_is_drawn_again()
    {
        _ = DemoParents.Issue(s, Student("Owen (demo)").Id, Now, () => "ABCDE00000000000");
        var draws = new Queue<string>(["ABCDE11111111111", "FGHJK22222222222"]);

        var second = DemoParents.Issue(s, Student("Marcus (demo)").Id, Now, draws.Dequeue)!;

        Assert.Equal("FGHJ-K222-2222-2222", second.Code);
        Assert.Equal(s.ParentCodes.Count, s.ParentCodes.Select(c => c.Selector).Distinct().Count());
        Assert.Throws<InvalidOperationException>(() => DemoParents.Issue(s, Student("Alya (demo)").Id, Now, () => "ABCDE33333333333"));
    }

    [Fact]
    public void Ten_wrong_codes_lock_this_tab_for_fifteen_minutes_even_for_a_right_code()
    {
        var issued = IssueFor("Owen (demo)");
        for (var i = 0; i < ParentTries.Allowed; i++)
        {
            Assert.True(Redeem("WRONG-CODE-0000-000" + (i % 10), Now.AddSeconds(i)).NotValid);
        }

        var blocked = Redeem(issued.Code, Now.AddSeconds(20));

        Assert.Equal(Now + ParentTries.Window, blocked.ThrottledUntil);
        Assert.Null(blocked.View);
        Assert.False(blocked.NotValid);
        Assert.Null(s.ParentCodes.Single().UsedAt); // not spent while blocked
        Assert.NotNull(Redeem(issued.Code, Now + ParentTries.Window).View); // the oldest failure has aged out
    }

    [Fact]
    public void The_summary_shows_one_childs_classes_sessions_marks_and_booked_make_up()
    {
        var view = Redeem(IssueFor("Owen (demo)").Code).View!;
        var monday = new DateOnly(2027, 1, 18);

        Assert.Equal(("Owen (demo)", "Form 4", Today), (view.StudentName, view.SchoolLevel, view.Today));
        var c = Assert.Single(view.Classes);
        Assert.Equal(new ParentClassLine("Form 4 Add Maths", "Additional Mathematics", DayOfWeek.Monday, new(16, 0), new(17, 30), "Room B", "Teacher Aina (demo)"), c);
        Assert.Equal(
            [
                new ParentSessionLine(new(2027, 1, 23), new(10, 45), new(12, 15), "Form 4 Add Maths (weekend)", "Room B", IsMakeUp: true),
                new ParentSessionLine(new(2027, 1, 25), new(16, 0), new(17, 30), "Form 4 Add Maths", "Room B", IsMakeUp: false),
                new ParentSessionLine(new(2027, 2, 1), new(16, 0), new(17, 30), "Form 4 Add Maths", "Room B", IsMakeUp: false),
            ],
            view.Upcoming);
        Assert.Equal([new ParentMarkLine(monday, "Form 4 Add Maths", AttendanceMark.Absent, IsMakeUp: false)], view.RecentAttendance);
        Assert.Equal([new ParentCreditLine("Form 4 Add Maths", monday, monday.AddDays(Seed.CreditDays), "Form 4 Add Maths (weekend)", new(2027, 1, 23))], view.Credits);
        Assert.DoesNotContain("Marcus", JsonSerializer.Serialize(view), StringComparison.Ordinal);
    }

    [Fact]
    public void The_summary_shows_an_open_credit_and_leaves_out_ended_classes_and_old_credits()
    {
        var marcus = Student("Marcus (demo)");
        var credit = s.Credits.Single(c => c.StudentId == marcus.Id);

        var open = DemoParents.Summary(s, marcus.Id, Today);
        Assert.Equal([new ParentCreditLine("Form 4 Add Maths", credit.AbsentOn, credit.ExpiresOn, null, null)], open.Credits);

        s.Classes.Single(c => c.Name == "Form 4 Add Maths").LastSession = Today.AddDays(-1);
        var later = DemoParents.Summary(s, marcus.Id, credit.ExpiresOn.AddDays(1));
        Assert.Empty(later.Classes);
        Assert.Empty(later.Upcoming);
        Assert.Empty(later.Credits);
        Assert.Single(later.RecentAttendance); // history stays
    }

    [Fact]
    public void Recent_attendance_is_the_last_ten_marks_newest_first()
    {
        var alya = Student("Alya (demo)");
        var cls = s.Classes.Single(c => c.Name == "Form 4 Add Maths");
        var monday = new DateOnly(2027, 1, 18);
        for (var week = 1; week <= 12; week++)
        {
            s.Attendance.Add(new AttendanceRow { Id = s.NewId(), ClassId = cls.Id, StudentId = alya.Id, SessionDate = monday.AddDays(-7 * week), Mark = AttendanceMark.Present });
        }

        var marks = DemoParents.Summary(s, alya.Id, Today).RecentAttendance;

        Assert.Equal(DemoParents.RecentMarks, marks.Count);
        Assert.Equal(monday, marks[0].Date);
        Assert.Equal(monday.AddDays(-63), marks[^1].Date);
    }

    [Fact]
    public void A_copy_saved_before_parent_codes_existed_still_loads_with_none()
    {
        var node = JsonNode.Parse(JsonSerializer.Serialize(s, CentreJson.Default.CentreState))!.AsObject();
        Assert.True(node.Remove("ParentCodes"));

        var loaded = JsonSerializer.Deserialize(node.ToJsonString(), CentreJson.Default.CentreState)!;

        Assert.Equal(CentreState.CurrentVersion, loaded.Version);
        Assert.Empty(loaded.ParentCodes);
        Assert.Equal(s.Students.Count, loaded.Students.Count);
    }
}
