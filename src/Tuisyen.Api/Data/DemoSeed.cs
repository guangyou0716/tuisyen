using Microsoft.EntityFrameworkCore;
using Tuisyen.Api.Sessions;
using Tuisyen.Core;

namespace Tuisyen.Api.Data;

/// <summary>
/// Synthetic demo data: made-up teacher, student and guardian names, no phone numbers, no real people.
/// Only runs on an empty database, so it never touches real data.
/// </summary>
public static class DemoSeed
{
    public static readonly string[] Subjects =
        ["Mathematics", "Additional Mathematics", "Physics", "Chemistry", "Biology", "English", "Bahasa Melayu", "Sejarah"];

    public static readonly string[] Teachers =
        ["Teacher Aina (demo)", "Teacher Boon (demo)", "Teacher Chandra (demo)", "Teacher Dewi (demo)", "Teacher Ezra (demo)"];

    private static readonly (string Name, int Seats)[] RoomList = [("Room A", 16), ("Room B", 12), ("Room C", 8), ("Science Lab", 20)];

    private static readonly (string Name, string Level, string Subject, int Teacher, string Room, DayOfWeek Day, string Start, string End, int Capacity)[] ClassList =
    [
        ("Form 4 Add Maths", "Form 4", "Additional Mathematics", 0, "Room B", DayOfWeek.Monday, "16:00", "17:30", 12),
        ("Form 5 Add Maths", "Form 5", "Additional Mathematics", 0, "Room B", DayOfWeek.Monday, "17:45", "19:15", 12),
        ("Form 4 Physics", "Form 4", "Physics", 1, "Science Lab", DayOfWeek.Monday, "16:00", "17:30", 18),
        ("Form 5 Chemistry", "Form 5", "Chemistry", 1, "Science Lab", DayOfWeek.Tuesday, "16:00", "17:30", 18),
        ("Form 3 Mathematics", "Form 3", "Mathematics", 0, "Room A", DayOfWeek.Tuesday, "17:00", "18:30", 16),
        ("Form 4 Biology", "Form 4", "Biology", 2, "Science Lab", DayOfWeek.Wednesday, "16:00", "17:30", 18),
        ("SPM English", "Form 5", "English", 3, "Room A", DayOfWeek.Wednesday, "16:00", "17:30", 16),
        ("Form 1 Bahasa Melayu", "Form 1", "Bahasa Melayu", 4, "Room C", DayOfWeek.Thursday, "15:30", "16:30", 8),
        ("Form 5 Sejarah", "Form 5", "Sejarah", 4, "Room A", DayOfWeek.Thursday, "20:00", "21:30", 16),
        ("Form 5 Physics", "Form 5", "Physics", 1, "Science Lab", DayOfWeek.Friday, "20:00", "21:30", 18),
        ("Form 2 Mathematics", "Form 2", "Mathematics", 0, "Room A", DayOfWeek.Saturday, "09:00", "10:30", 16),
        ("Form 4 Add Maths (weekend)", "Form 4", "Additional Mathematics", 0, "Room B", DayOfWeek.Saturday, "10:45", "12:15", 12),
        ("Form 3 English", "Form 3", "English", 3, "Room A", DayOfWeek.Saturday, "10:45", "12:15", 16),
        ("Form 5 Biology", "Form 5", "Biology", 2, "Science Lab", DayOfWeek.Saturday, "14:00", "15:30", 18),
    ];

    /// <summary>Students (all made up) with their guardian; siblings share one.</summary>
    private static readonly (string Name, string Level, int Guardian)[] StudentList =
    [
        ("Aiman (demo)", "Form 1", 0), ("Alya (demo)", "Form 4", 0), ("Bryan (demo)", "Form 1", 1), ("Chloe (demo)", "Form 1", 2),
        ("Darsh (demo)", "Form 1", 3), ("Elena (demo)", "Form 1", 4), ("Farid (demo)", "Form 1", 5), ("Grace (demo)", "Form 1", 6),
        ("Haziq (demo)", "Form 1", 7), ("Ivy (demo)", "Form 1", 8), ("Jun Hao (demo)", "Form 1", 9), ("Kavin (demo)", "Form 1", 9),
        ("Lina (demo)", "Form 4", 1), ("Marcus (demo)", "Form 4", 3), ("Nur (demo)", "Form 4", 5), ("Owen (demo)", "Form 4", 7),
    ];

    /// <summary>
    /// Form 1 Bahasa Melayu (8 seats) is full: 7 enrolled, one seat on offer to the first in the queue,
    /// three waiting. Form 4 Add Maths has 5 of 12 seats taken. Index = position in <see cref="StudentList"/>.
    /// </summary>
    private static readonly (string Class, int[] Enrolled, int? Offered, int[] Waiting)[] PlaceList =
    [
        ("Form 1 Bahasa Melayu", [0, 2, 3, 4, 5, 6, 7], 8, [9, 10, 11]),
        ("Form 4 Add Maths", [1, 12, 13, 14, 15], null, []),
    ];

    /// <summary>Adds the demo centre if the database has no subjects yet. Classes run from four weeks before <paramref name="today"/>, open-ended.</summary>
    public static async Task<bool> RunAsync(TuisyenDb db, DateOnly today, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(db);
        if (await db.Subjects.AnyAsync(ct))
        {
            return false;
        }

        var subjects = Subjects.ToDictionary(n => n, n => new Subject { Name = n });
        var teachers = Teachers.Select(n => new Teacher { Name = n }).ToArray();
        var rooms = RoomList.ToDictionary(r => r.Name, r => new Room { Name = r.Name, Seats = r.Seats });
        var startsOn = today.AddDays(-(((int)today.DayOfWeek + 6) % 7) - 28);

        db.Subjects.AddRange(subjects.Values);
        db.Teachers.AddRange(teachers);
        db.Rooms.AddRange(rooms.Values);
        foreach (var c in ClassList)
        {
            var day = c.Day;
            var sessions = new DateSpan(startsOn, null).SessionsOn(day)!.Value;
            db.Classes.Add(new TuitionClass
            {
                Name = c.Name,
                Level = c.Level,
                Subject = subjects[c.Subject],
                Teacher = teachers[c.Teacher],
                Room = rooms[c.Room],
                Day = day,
                StartTime = TimeOnly.ParseExact(c.Start, "HH:mm", null),
                EndTime = TimeOnly.ParseExact(c.End, "HH:mm", null),
                Capacity = c.Capacity,
                StartsOn = startsOn,
                FirstSession = sessions.From,
            });
        }

        var guardians = Enumerable.Range(1, 10).Select(i => new Guardian { Name = $"Guardian {i} (demo)" }).ToArray();
        var students = StudentList.Select(x => new Student { Name = x.Name, SchoolLevel = x.Level, Guardian = guardians[x.Guardian] }).ToArray();
        db.Guardians.AddRange(guardians);
        db.Students.AddRange(students);

        // Joined over the last two weeks, in list order; the open offer runs until tomorrow 21:00 Malaysia time.
        var midnight = new DateTimeOffset(today.ToDateTime(TimeOnly.MinValue), CentreClock.Offset).ToUniversalTime();
        var offerEnds = midnight.AddDays(1).AddHours(21);
        var joined = midnight.AddDays(-14).AddHours(10);
        var classes = db.Classes.Local.ToDictionary(c => c.Name);
        foreach (var (className, enrolled, offered, waiting) in PlaceList)
        {
            var order = enrolled.Select(i => (i, EnrolmentStatus.Enrolled))
                .Concat(offered is { } o ? [(o, EnrolmentStatus.Offered)] : [])
                .Concat(waiting.Select(i => (i, EnrolmentStatus.Waiting)));
            foreach (var (i, status) in order)
            {
                joined = joined.AddHours(5);
                db.Enrolments.Add(new Enrolment
                {
                    Class = classes[className],
                    Student = students[i],
                    Status = status,
                    JoinedAt = joined,
                    OfferExpiresAt = status == EnrolmentStatus.Offered ? offerEnds : null,
                });
            }
        }

        AddAttendance(db, classes["Form 4 Add Maths"], classes["Form 4 Add Maths (weekend)"], students, today);
        await db.SaveChangesAsync(ct);
        return true;
    }

    /// <summary>
    /// Form 4 Add Maths was marked at its last session before today: Marcus was absent (an open make-up
    /// credit) and Owen was absent too, with his credit booked into the coming weekend class.
    /// </summary>
    private static void AddAttendance(TuisyenDb db, TuitionClass weekday, TuitionClass weekend, Student[] students, DateOnly today)
    {
        var last = MakeUp.SessionsBetween(weekday.Day, weekday.FirstSession, null, today.AddDays(-7), today.AddDays(-1)).Last();
        var markedAt = new DateTimeOffset(last.ToDateTime(weekday.EndTime), CentreClock.Offset).ToUniversalTime();
        var makeUpOn = MakeUp.SessionsBetween(weekend.Day, weekend.FirstSession, null, today, today.AddDays(6)).First();
        (int Student, AttendanceMark Mark)[] marks = [(1, AttendanceMark.Present), (12, AttendanceMark.Late), (13, AttendanceMark.Absent), (14, AttendanceMark.Present), (15, AttendanceMark.Absent)];
        foreach (var (i, mark) in marks)
        {
            var row = new Attendance { Class = weekday, Student = students[i], SessionDate = last, Mark = mark, MarkedAt = markedAt };
            db.Attendance.Add(row);
            if (mark != AttendanceMark.Absent)
            {
                continue;
            }

            var booked = i == 15;
            db.MakeUpCredits.Add(new MakeUpCredit
            {
                Student = students[i],
                Attendance = row,
                FromClass = weekday,
                AbsentOn = last,
                ExpiresOn = last.AddDays(new MakeUpSettings().CreditDays),
                Status = booked ? CreditStatus.Booked : CreditStatus.Open,
                BookedClass = booked ? weekend : null,
                BookedOn = booked ? makeUpOn : null,
                BookedAt = booked ? markedAt.AddHours(1) : null,
            });
        }
    }
}
