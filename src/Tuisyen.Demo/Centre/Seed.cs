using System.Globalization;
using Tuisyen.Core;

namespace Tuisyen.Demo.Centre;

/// <summary>
/// A made-up Malaysian tuition centre (same shape as the server's development seed): no real people,
/// no phone numbers. Dates are relative to <c>today</c>, so the demo always has a last session to mark
/// and coming sessions to book.
/// </summary>
public static class Seed
{
    /// <summary>Public demo password, shown on the sign-in page. Only this browser demo knows it.</summary>
    public const string Password = "demo-tuisyen";

    /// <summary>Days a make-up credit stays valid (as on the server).</summary>
    public const int CreditDays = 60;

    private static readonly string[] SubjectList =
        ["Mathematics", "Additional Mathematics", "Physics", "Chemistry", "Biology", "English", "Bahasa Melayu", "Sejarah"];

    private static readonly string[] TeacherList =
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

    private static readonly (string Name, string Level, int Guardian)[] StudentList =
    [
        ("Aiman (demo)", "Form 1", 0), ("Alya (demo)", "Form 4", 0), ("Bryan (demo)", "Form 1", 1), ("Chloe (demo)", "Form 1", 2),
        ("Darsh (demo)", "Form 1", 3), ("Elena (demo)", "Form 1", 4), ("Farid (demo)", "Form 1", 5), ("Grace (demo)", "Form 1", 6),
        ("Haziq (demo)", "Form 1", 7), ("Ivy (demo)", "Form 1", 8), ("Jun Hao (demo)", "Form 1", 9), ("Kavin (demo)", "Form 1", 9),
        ("Lina (demo)", "Form 4", 1), ("Marcus (demo)", "Form 4", 3), ("Nur (demo)", "Form 4", 5), ("Owen (demo)", "Form 4", 7),
    ];

    /// <summary>Form 1 Bahasa Melayu (8 seats) is full with one open offer and three waiting; Form 4 Add Maths has 5 of 12.</summary>
    private static readonly (string Class, int[] Enrolled, int? Offered, int[] Waiting)[] PlaceList =
    [
        ("Form 1 Bahasa Melayu", [0, 2, 3, 4, 5, 6, 7], 8, [9, 10, 11]),
        ("Form 4 Add Maths", [1, 12, 13, 14, 15], null, []),
    ];

    public static CentreState Build(DateOnly today)
    {
        var s = new CentreState { SeededOn = today };
        var subjects = SubjectList.ToDictionary(n => n, n => Add(s, s.Subjects, new SubjectRow { Name = n }, (r, id) => r.Id = id));
        var teachers = TeacherList.Select(n => Add(s, s.Teachers, new TeacherRow { Name = n }, (r, id) => r.Id = id)).ToArray();
        var rooms = RoomList.ToDictionary(r => r.Name, r => Add(s, s.Rooms, new RoomRow { Name = r.Name, Seats = r.Seats }, (x, id) => x.Id = id));
        var startsOn = today.AddDays(-(((int)today.DayOfWeek + 6) % 7) - 28);
        var classes = new Dictionary<string, ClassRow>();
        foreach (var c in ClassList)
        {
            var first = new DateSpan(startsOn, null).SessionsOn(c.Day)!.Value.From;
            classes[c.Name] = Add(s, s.Classes, new ClassRow
            {
                Name = c.Name,
                Level = c.Level,
                SubjectId = subjects[c.Subject].Id,
                TeacherId = teachers[c.Teacher].Id,
                RoomId = rooms[c.Room].Id,
                Day = c.Day,
                Start = TimeOnly.ParseExact(c.Start, "HH:mm", CultureInfo.InvariantCulture),
                End = TimeOnly.ParseExact(c.End, "HH:mm", CultureInfo.InvariantCulture),
                Capacity = c.Capacity,
                StartsOn = startsOn,
                FirstSession = first,
            }, (r, id) => r.Id = id);
        }

        var guardians = Enumerable.Range(1, 10)
            .Select(i => Add(s, s.Guardians, new GuardianRow { Name = $"Guardian {i} (demo)" }, (r, id) => r.Id = id)).ToArray();
        var students = StudentList
            .Select(x => Add(s, s.Students, new StudentRow { Name = x.Name, SchoolLevel = x.Level, GuardianId = guardians[x.Guardian].Id }, (r, id) => r.Id = id))
            .ToArray();

        var midnight = Clock.MidnightUtc(today);
        var offerEnds = midnight.AddDays(1).AddHours(21);
        var joined = midnight.AddDays(-14).AddHours(10);
        foreach (var (className, enrolled, offered, waiting) in PlaceList)
        {
            var order = enrolled.Select(i => (i, EnrolmentStatus.Enrolled))
                .Concat(offered is { } o ? [(o, EnrolmentStatus.Offered)] : [])
                .Concat(waiting.Select(i => (i, EnrolmentStatus.Waiting)));
            foreach (var (i, status) in order)
            {
                joined = joined.AddHours(5);
                Add(s, s.Enrolments, new EnrolmentRow
                {
                    ClassId = classes[className].Id,
                    StudentId = students[i].Id,
                    Status = status,
                    JoinedAt = joined,
                    OfferExpiresAt = status == EnrolmentStatus.Offered ? offerEnds : null,
                }, (r, id) => r.Id = id);
            }
        }

        AddAttendance(s, classes["Form 4 Add Maths"], classes["Form 4 Add Maths (weekend)"], students, today);

        s.Accounts.Add(new AccountRow { Id = s.NewId(), UserName = "admin", DisplayName = "Front desk (demo)", Role = DemoRole.Admin });
        s.Accounts.Add(new AccountRow { Id = s.NewId(), UserName = "aina", DisplayName = teachers[0].Name, Role = DemoRole.Teacher, TeacherId = teachers[0].Id });
        s.Accounts.Add(new AccountRow { Id = s.NewId(), UserName = "boon", DisplayName = teachers[1].Name, Role = DemoRole.Teacher, TeacherId = teachers[1].Id });
        return s;
    }

    /// <summary>Form 4 Add Maths' last session: Marcus absent (open make-up credit), Owen absent with his credit booked into the weekend class.</summary>
    private static void AddAttendance(CentreState s, ClassRow weekday, ClassRow weekend, StudentRow[] students, DateOnly today)
    {
        var last = MakeUp.SessionsBetween(weekday.Day, weekday.FirstSession, null, today.AddDays(-7), today.AddDays(-1)).Last();
        var markedAt = new DateTimeOffset(last.ToDateTime(weekday.End), Clock.Offset).ToUniversalTime();
        var makeUpOn = MakeUp.SessionsBetween(weekend.Day, weekend.FirstSession, null, today, today.AddDays(6)).First();
        (int Student, AttendanceMark Mark)[] marks = [(1, AttendanceMark.Present), (12, AttendanceMark.Late), (13, AttendanceMark.Absent), (14, AttendanceMark.Present), (15, AttendanceMark.Absent)];
        foreach (var (i, mark) in marks)
        {
            var row = Add(s, s.Attendance, new AttendanceRow { ClassId = weekday.Id, StudentId = students[i].Id, SessionDate = last, Mark = mark, MarkedAt = markedAt }, (r, id) => r.Id = id);
            if (mark != AttendanceMark.Absent)
            {
                continue;
            }

            var booked = i == 15;
            Add(s, s.Credits, new CreditRow
            {
                StudentId = students[i].Id,
                AttendanceId = row.Id,
                FromClassId = weekday.Id,
                AbsentOn = last,
                ExpiresOn = last.AddDays(CreditDays),
                Status = booked ? CreditStatus.Booked : CreditStatus.Open,
                BookedClassId = booked ? weekend.Id : null,
                BookedOn = booked ? makeUpOn : null,
            }, (r, id) => r.Id = id);
        }
    }

    private static T Add<T>(CentreState s, List<T> list, T row, Action<T, int> setId)
    {
        setId(row, s.NewId());
        list.Add(row);
        return row;
    }
}

/// <summary>Malaysia time (fixed UTC+8, no daylight saving), from the visitor's own clock.</summary>
public static class Clock
{
    public static readonly TimeSpan Offset = TimeSpan.FromHours(8);

    public static DateTimeOffset Now => DateTimeOffset.UtcNow;

    public static DateOnly Today => DateOnly.FromDateTime(DateTimeOffset.UtcNow.ToOffset(Offset).DateTime);

    public static DateTimeOffset MidnightUtc(DateOnly day) =>
        new DateTimeOffset(day.ToDateTime(TimeOnly.MinValue), Offset).ToUniversalTime();

    public static string Local(DateTimeOffset t) => t.ToOffset(Offset).ToString("ddd d MMM, HH:mm", CultureInfo.InvariantCulture);
}
