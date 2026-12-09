using Tuisyen.Core;
using Tuisyen.Demo.Centre;

namespace Tuisyen.Demo.Tests;

/// <summary>
/// Term roll-over in the browser demo follows the server's ClassService.Rollover: same slot from the new dates, the old
/// class ends the day before, seats and queue order kept, once per class, refused for today / a booked make-up / too few
/// seats / a clash. "Today" is passed in (Wednesday 20 Jan 2027), so the tests never depend on the real date.
/// </summary>
public sealed class DemoRolloverTests
{
    private static readonly DateOnly Today = new(2027, 1, 20); // a Wednesday
    private static readonly DateOnly Mar22 = new(2027, 3, 22); // a Monday

    private readonly CentreState s = Seed.Build(Today);

    private ClassRow C(string name) => s.Classes.Single(c => c.Name == name);

    /// <summary>A stand-in for DemoCentre.Check: room seats and clashes with every other class (like the real one).</summary>
    private ClassCheck Check(ClassDraft d, int editingId)
    {
        var problems = new Dictionary<string, string[]>();
        var room = s.Rooms.Single(r => r.Id == d.RoomId);
        if (d.Capacity > room.Seats)
        {
            problems["capacity"] = ["room seats"];
        }

        var candidate = new ScheduledClass(editingId, d.Name, d.TeacherId, d.RoomId, new WeeklySlot(d.Day, d.Start, d.End), new DateSpan(d.StartsOn, d.EndsOn));
        var clashes = ClashChecker.Find(candidate, s.Classes.Select(c => c.ToScheduled()))
            .Select(c => new ClashView(s.Classes.Single(x => x.Id == c.Other.Id), c.Kind, "t", "r")).ToList();
        return new ClassCheck(problems, clashes);
    }

    private DemoRolloverPreview Preview(ClassRow c, RolloverRequest? r = null) =>
        DemoRollover.Preview(s, c.Id, r ?? new RolloverRequest(Mar22, null, c.Capacity, true), Today, Check)!;

    private ClassRow? Apply(ClassRow c, RolloverRequest? r = null) =>
        DemoRollover.Apply(s, c.Id, r ?? new RolloverRequest(Mar22, null, c.Capacity, true), Today, Check, _ => { }, out _);

    [Fact]
    public void Continues_a_full_class_with_its_queue_and_ends_the_old_one_the_day_before()
    {
        var old = C("Form 1 Bahasa Melayu"); // Thursday: 7 enrolled, 1 offered, 3 waiting
        var before = s.Enrolments.Where(e => e.ClassId == old.Id).ToList();
        var settled = new List<int>();
        var r = new RolloverRequest(new DateOnly(2027, 3, 25), new DateOnly(2027, 5, 27), old.Capacity, true);

        var preview = Preview(old, r);
        Assert.True(preview.Ok);
        Assert.Equal((7, 4, (DateOnly?)new DateOnly(2027, 3, 24)), (preview.Plan.Enrolled, preview.Plan.Waiting, preview.OldEndsOn));

        var created = DemoRollover.Apply(s, old.Id, r, Today, Check, settled.Add, out _)!;

        Assert.Equal((old.Name, old.Day, old.Start, old.TeacherId, old.RoomId), (created.Name, created.Day, created.Start, created.TeacherId, created.RoomId));
        Assert.Equal((new DateOnly(2027, 3, 25), (DateOnly?)new DateOnly(2027, 5, 27), old.Id), (created.FirstSession, created.LastSession, created.RolledFromId));
        Assert.Equal(new DateOnly(2027, 3, 24), old.EndsOn);
        Assert.Equal(new DateOnly(2027, 3, 18), old.LastSession);
        Assert.Equal([created.Id], settled);

        var carried = s.Enrolments.Where(e => e.ClassId == created.Id).ToList();
        Assert.Equal(before.Where(e => e.Status == EnrolmentStatus.Enrolled).Select(e => e.StudentId).Order(), carried.Where(e => e.Status == EnrolmentStatus.Enrolled).Select(e => e.StudentId).Order());
        var queue = before.Where(e => e.Status is EnrolmentStatus.Offered or EnrolmentStatus.Waiting).OrderBy(e => e.JoinedAt).Select(e => e.StudentId);
        Assert.Equal(queue, carried.Where(e => e.Status == EnrolmentStatus.Waiting).OrderBy(e => e.JoinedAt).Select(e => e.StudentId));
        Assert.Equal(before.Count, s.Enrolments.Count(e => e.ClassId == old.Id)); // the old class keeps its history
    }

    [Fact]
    public void The_waiting_list_can_stay_behind()
    {
        var old = C("Form 1 Bahasa Melayu");
        var preview = Preview(old, new RolloverRequest(new DateOnly(2027, 3, 25), null, old.Capacity, false));
        Assert.Equal((7, 1), (preview.Plan.Enrolled, preview.Plan.Waiting)); // the open offer still comes, as waiting
    }

    [Fact]
    public void A_class_is_continued_only_once()
    {
        var old = C("Form 4 Add Maths");
        var created = Apply(old)!;

        var again = Preview(old, new RolloverRequest(new DateOnly(2027, 6, 7), null, old.Capacity, true));
        Assert.False(again.Ok);
        Assert.Equal(created.Id, again.RolledInto);
        Assert.Null(Apply(old, new RolloverRequest(new DateOnly(2027, 6, 7), null, old.Capacity, true)));
        Assert.Single(s.Classes, c => c.RolledFromId == old.Id);

        Assert.NotNull(Apply(created, new RolloverRequest(new DateOnly(2027, 6, 7), null, created.Capacity, true))); // the next one can go on
    }

    [Fact]
    public void Today_is_too_soon_and_nothing_changes()
    {
        var old = C("Form 4 Add Maths");
        var r = new RolloverRequest(Today, null, old.Capacity, true);

        var preview = Preview(old, r);

        Assert.False(preview.Ok);
        Assert.Contains("The new term must start on 21 Jan 2027 or later.", preview.Check.Problems["startsOn"]);
        var classes = s.Classes.Count;
        Assert.Null(Apply(old, r));
        Assert.Equal(classes, s.Classes.Count);
        Assert.Null(old.EndsOn);
    }

    [Fact]
    public void A_booked_make_up_keeps_its_date_in_the_old_class()
    {
        var weekend = C("Form 4 Add Maths (weekend)"); // Owen's make-up is booked on Saturday 23 Jan
        var refused = Preview(weekend, new RolloverRequest(new DateOnly(2027, 1, 21), null, weekend.Capacity, true));
        Assert.Equal(["Attendance is marked or a make-up is booked on 23 Jan 2027; start the new term after that date."], refused.Check.Problems["startsOn"]);

        Assert.True(Preview(weekend, new RolloverRequest(new DateOnly(2027, 1, 24), null, weekend.Capacity, true)).Ok);
    }

    [Fact]
    public void Enrolled_students_must_fit_the_new_seats()
    {
        var old = C("Form 4 Add Maths"); // 5 enrolled
        var preview = Preview(old, new RolloverRequest(Mar22, null, 4, true));
        Assert.Equal(["5 enrolled students would carry over but the new class has only 4 seats."], preview.Check.Problems["capacity"]);
    }

    [Fact]
    public void The_old_class_is_not_a_clash_but_another_class_is()
    {
        var old = C("Form 4 Add Maths");
        Assert.Empty(Preview(old).Check.Clashes); // it overlaps only until it is trimmed

        var room = s.Rooms.Single(r => r.Id == old.RoomId);
        s.Classes.Add(new ClassRow
        {
            Id = s.NewId(),
            Name = "Taken later",
            Level = "Form 4",
            SubjectId = old.SubjectId,
            TeacherId = s.Teachers.Last().Id,
            RoomId = room.Id,
            Day = old.Day,
            Start = old.Start,
            End = old.End,
            Capacity = 4,
            StartsOn = Mar22,
            FirstSession = Mar22,
        });

        var preview = Preview(old);
        Assert.False(preview.Ok);
        Assert.Equal("Taken later", Assert.Single(preview.Check.Clashes).Other.Name);
        Assert.Null(Apply(old));
    }

    [Fact]
    public void An_unknown_class_has_no_preview()
    {
        Assert.Null(DemoRollover.Preview(s, int.MaxValue, new RolloverRequest(Mar22, null, 4, true), Today, Check));
    }
}
