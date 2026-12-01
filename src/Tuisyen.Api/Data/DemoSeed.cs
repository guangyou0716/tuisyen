using Microsoft.EntityFrameworkCore;
using Tuisyen.Core;

namespace Tuisyen.Api.Data;

/// <summary>
/// Synthetic demo data: made-up teacher names, no phone numbers, no real people.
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

        await db.SaveChangesAsync(ct);
        return true;
    }
}
