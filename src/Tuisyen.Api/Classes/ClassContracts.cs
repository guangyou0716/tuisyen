namespace Tuisyen.Api.Classes;

/// <summary>What staff send to create, edit or dry-run check a class. <see cref="Version"/> is required for edits.</summary>
public sealed record ClassInput(
    string? Name,
    string? Level,
    int SubjectId,
    int TeacherId,
    int RoomId,
    DayOfWeek Day,
    TimeOnly Start,
    TimeOnly End,
    int Capacity,
    DateOnly StartsOn,
    DateOnly? EndsOn,
    uint? Version = null);

public sealed record NamedRef(int Id, string Name);

public sealed record RoomRef(int Id, string Name, int Seats);

public sealed record ClassView(
    int Id,
    string Name,
    string Level,
    NamedRef Subject,
    NamedRef Teacher,
    RoomRef Room,
    DayOfWeek Day,
    TimeOnly Start,
    TimeOnly End,
    int Capacity,
    DateOnly StartsOn,
    DateOnly? EndsOn,
    uint Version);

/// <summary>One class that would be double-booked. <see cref="Kinds"/> is "teacher", "room" or both.</summary>
public sealed record ClashView(
    int ClassId,
    string Name,
    IReadOnlyList<string> Kinds,
    string Teacher,
    string Room,
    DayOfWeek Day,
    TimeOnly Start,
    TimeOnly End,
    DateOnly StartsOn,
    DateOnly? EndsOn);

public sealed record CheckResult(bool Ok, IDictionary<string, string[]> Problems, IReadOnlyList<ClashView> Clashes);

public sealed record TimetableDay(DateOnly Date, DayOfWeek Day, IReadOnlyList<ClassView> Classes);

public sealed record Timetable(DateOnly WeekStart, IReadOnlyList<RoomRef> Rooms, IReadOnlyList<TimetableDay> Days);

public sealed record CatalogLists(IReadOnlyList<NamedRef> Subjects, IReadOnlyList<NamedRef> Teachers, IReadOnlyList<RoomRef> Rooms);
