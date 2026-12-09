using System.Text.Json;
using System.Text.Json.Nodes;
using Tuisyen.Core;
using Tuisyen.Demo.Centre;

namespace Tuisyen.Demo.Tests;

/// <summary>
/// Correct a student, mark as left, bring back in the browser demo follow the server's StudentAdmin: field rules and
/// the (guardian, name) duplicate; leaving ends every live place, settles each class, cancels live parent codes and is
/// refused while a make-up booking is still to come; a student who left cannot get a parent code, redeem one, or be
/// carried into the next term. "Today" and "now" are passed in (Wednesday 20 Jan 2027).
/// </summary>
public sealed class DemoStudentsTests
{
    private static readonly DateOnly Today = new(2027, 1, 20);
    private static readonly DateTimeOffset Now = new(2027, 1, 20, 10, 0, 0, Clock.Offset);

    private readonly CentreState s = Seed.Build(Today);

    private StudentRow Student(string name) => s.Students.Single(x => x.Name == name);

    private ClassRow C(string name) => s.Classes.Single(c => c.Name == name);

    [Fact]
    public void Edit_changes_name_school_year_and_guardian_with_the_server_rules()
    {
        var aiman = Student("Aiman (demo)");
        var other = s.Guardians.First(g => g.Id != aiman.GuardianId);

        var done = DemoStudents.Edit(s, aiman.Id, "  Aiman Hakim (demo) ", "Form 2", other.Id);
        Assert.True(done.Ok);
        Assert.Equal(("Aiman Hakim (demo)", "Form 2", other.Id), (aiman.Name, aiman.SchoolLevel, aiman.GuardianId));

        Assert.Contains("1 to 80", DemoStudents.Edit(s, aiman.Id, " ", "Form 2", other.Id).Error, StringComparison.Ordinal);
        Assert.Contains("1 to 20", DemoStudents.Edit(s, aiman.Id, "A (demo)", new string('x', 21), other.Id).Error, StringComparison.Ordinal);
        Assert.NotNull(DemoStudents.Edit(s, aiman.Id, "A (demo)", "Form 2", 987654).Error);
        Assert.NotNull(DemoStudents.Edit(s, 987654, "A (demo)", "Form 2", other.Id).Error);

        // Another student of the same guardian already has that name.
        var sibling = s.Students.First(x => x.Id != aiman.Id && x.GuardianId == other.Id);
        var dup = DemoStudents.Edit(s, aiman.Id, sibling.Name, "Form 2", other.Id);
        Assert.Contains($"already has a student called {sibling.Name}", dup.Error, StringComparison.Ordinal);
        Assert.Equal("Aiman Hakim (demo)", aiman.Name); // unchanged by the refused edits
    }

    [Fact]
    public void Leaving_ends_every_place_settles_each_class_and_cancels_live_parent_codes()
    {
        var aiman = Student("Aiman (demo)"); // enrolled in Form 1 Bahasa Melayu (full, with a queue)
        var bm = C("Form 1 Bahasa Melayu");
        var english = C("Form 3 English");
        s.Enrolments.Add(new EnrolmentRow { Id = s.NewId(), ClassId = english.Id, StudentId = aiman.Id, Status = EnrolmentStatus.Waiting, JoinedAt = Now });
        var code = DemoParents.Issue(s, aiman.Id, Now)!;
        var settled = new List<int>();

        var left = DemoStudents.Deactivate(s, aiman.Id, Today, Now, settled.Add);

        Assert.True(left.Ok);
        Assert.False(aiman.IsActive);
        Assert.Equal([(bm.Id, EnrolmentStatus.Enrolled), (english.Id, EnrolmentStatus.Waiting)], left.Ended.Select(e => (e.ClassId, e.Was)).Order().ToList());
        Assert.Equal([bm.Id, english.Id], settled.Order().ToList());
        Assert.All(s.Enrolments.Where(e => e.StudentId == aiman.Id), e => Assert.Equal((EnrolmentStatus.Withdrawn, (DateTimeOffset?)Now), (e.Status, e.EndedAt)));
        Assert.Equal(1, left.CodesRevoked);
        Assert.Equal(Now, s.ParentCodes.Single(c => c.Id == code.Id).RevokedAt);
        Assert.DoesNotContain(aiman, DemoStudents.Active(s));
        Assert.Contains(aiman, DemoStudents.Left(s));

        // Gone: no new parent code, no carrying into the next term; leaving again changes nothing.
        Assert.Null(DemoParents.Issue(s, aiman.Id, Now));
        var again = DemoStudents.Deactivate(s, aiman.Id, Today, Now, settled.Add);
        Assert.True(again.Ok);
        Assert.Empty(again.Ended);
        Assert.Equal(2, settled.Count);
    }

    [Fact]
    public void A_code_issued_before_leaving_no_longer_opens_the_summary()
    {
        var owen = Student("Owen (demo)");
        var code = DemoParents.Issue(s, owen.Id, Now)!;
        owen.IsActive = false; // left by some other way (the code itself was not cancelled)
        Assert.Null(DemoParents.Redeem(s, new ParentTries(), code.Code, Now).View);
    }

    [Fact]
    public void A_coming_make_up_booking_must_be_cancelled_first()
    {
        var owen = Student("Owen (demo)"); // his credit is booked into the weekend class this Saturday
        var booking = s.Credits.Single(c => c.StudentId == owen.Id && c.Status == CreditStatus.Booked);
        var places = s.Enrolments.Where(e => e.StudentId == owen.Id).Select(e => e.Status).ToList();

        var refused = DemoStudents.Deactivate(s, owen.Id, Today, Now, _ => Assert.Fail("nothing may change"));

        Assert.False(refused.Ok);
        Assert.Contains("Form 4 Add Maths (weekend)", refused.Error, StringComparison.Ordinal);
        Assert.Contains("Cancel them on the attendance page first", refused.Error, StringComparison.Ordinal);
        Assert.True(owen.IsActive);
        Assert.Equal(places, s.Enrolments.Where(e => e.StudentId == owen.Id).Select(e => e.Status).ToList());

        // Once that session has passed, the booking no longer stops it.
        var after = booking.BookedOn!.Value.AddDays(1);
        Assert.True(DemoStudents.Deactivate(s, owen.Id, after, Now.AddDays(4), _ => { }).Ok);
    }

    [Fact]
    public void Bringing_back_lists_the_student_again_without_the_old_places()
    {
        var aiman = Student("Aiman (demo)");
        DemoStudents.Deactivate(s, aiman.Id, Today, Now, _ => { });

        Assert.True(DemoStudents.Reactivate(s, aiman.Id).Ok);
        Assert.True(aiman.IsActive);
        Assert.DoesNotContain(s.Enrolments, e => e.StudentId == aiman.Id && WaitingList.IsLive(e.Status));
        Assert.NotNull(DemoStudents.Reactivate(s, 987654).Error);
    }

    [Fact]
    public void A_student_who_left_is_skipped_by_the_term_roll_over()
    {
        var bm = C("Form 1 Bahasa Melayu");
        var aiman = Student("Aiman (demo)");
        aiman.IsActive = false; // left, but (say) the place was kept by hand: roll-over still skips the student
        var preview = DemoRollover.Preview(s, bm.Id, new RolloverRequest(new DateOnly(2027, 3, 25), null, bm.Capacity, true), Today,
            (_, _) => new ClassCheck(new Dictionary<string, string[]>(), []))!;
        Assert.Equal(1, preview.Plan.Skipped);
        Assert.DoesNotContain(preview.Plan.Carried, p => p.StudentId == aiman.Id);
    }

    [Fact]
    public void A_copy_saved_before_this_change_reads_every_student_as_active()
    {
        var json = JsonNode.Parse(JsonSerializer.Serialize(s, CentreJson.Default.CentreState))!;
        foreach (var student in json["Students"]!.AsArray())
        {
            student!.AsObject().Remove("IsActive");
        }

        var loaded = JsonSerializer.Deserialize(json.ToJsonString(), CentreJson.Default.CentreState)!;
        Assert.Equal(CentreState.CurrentVersion, loaded.Version); // no reset to a fresh seed needed
        Assert.All(loaded.Students, x => Assert.True(x.IsActive));
    }
}
