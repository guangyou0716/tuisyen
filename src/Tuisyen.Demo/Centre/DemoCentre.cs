using System.Text.Json;
using Microsoft.JSInterop;
using Tuisyen.Api.Localization;
using Tuisyen.Core;
using static Tuisyen.Demo.Localization.Words;

namespace Tuisyen.Demo.Centre;

public sealed record PlaceView(EnrolmentRow Place, StudentRow Student, string Guardian, int? Position);

public sealed record RosterView(ClassRow Class, int Held, int SeatsFree, int GuestSeats, IReadOnlyList<PlaceView> Enrolled, IReadOnlyList<PlaceView> Offered, IReadOnlyList<PlaceView> Waiting);

public enum CreditState
{
    Open,
    Booked,
    Void,
    Expired,
}

/// <summary>A make-up credit as the pages show it; <see cref="Booking"/> is the booked class's name (the date is <c>Credit.BookedOn</c>).</summary>
public sealed record CreditView(CreditRow Credit, string Student, string FromClass, CreditState State, string? Booking);

public sealed record SheetRow(StudentRow Student, bool IsMakeUp, AttendanceMark? Mark, CreditView? Credit);

public sealed record SessionSheet(ClassRow Class, DateOnly Date, bool CanMark, DateOnly? Previous, DateOnly? Next, int SeatsFree, IReadOnlyList<SheetRow> Rows);

public sealed record MakeUpOption(ClassRow Class, string Teacher, string Room, DateOnly Date, int SeatsFree);

/// <summary>What an action came to: <see cref="Error"/> is null when it worked.</summary>
public sealed record Outcome(string? Error)
{
    public static readonly Outcome Done = new((string?)null);

    public bool Ok => Error is null;
}

/// <summary>
/// The demo centre: the same rules as the server (<see cref="ClashChecker"/>, <see cref="SlotRules"/>,
/// <see cref="WaitingList"/>, <see cref="MakeUp"/> from Tuisyen.Core), applied to synthetic data in
/// this browser. One visitor, one tab at a time, so there are no locks; every change is saved to
/// localStorage straight away. There is no server and no real security: anyone can read or edit
/// the saved copy in their own browser.
/// </summary>
public sealed class DemoCentre(IJSRuntime js)
{
    public const int CreditDays = Seed.CreditDays;
    public const int OfferHours = 48;
    private const string StoreKey = "tuisyen-demo-v1";
    private const string SessionKey = "tuisyen-demo-user";
    private const int NameMax = 80;
    private const int LevelMax = 20;

    private readonly IJSInProcessRuntime store = (IJSInProcessRuntime)js;
    private CentreState? state;

    public event Action? Changed;

    public CentreState State => state ??= Load();

    public AccountRow? User { get; private set; }

    public bool IsAdmin => User?.Role == DemoRole.Admin;

    public static DateOnly Today => Clock.Today;

    // ---------- sign-in ----------

    public void RestoreUser()
    {
        var name = store.Invoke<string?>("sessionStorage.getItem", SessionKey);
        User = State.Accounts.FirstOrDefault(a => a.UserName == name && CanUse(a));
    }

    public bool SignIn(string? userName, string? password)
    {
        var name = SignInRules.NormalizeUserName(userName);
        var account = State.Accounts.FirstOrDefault(a => a.UserName == name);
        if (account is null || !CanUse(account) || password != Seed.Password)
        {
            return false;
        }

        User = account;
        store.InvokeVoid("sessionStorage.setItem", SessionKey, account.UserName);
        Changed?.Invoke();
        return true;
    }

    public void SignOut()
    {
        User = null;
        store.InvokeVoid("sessionStorage.removeItem", SessionKey);
        Changed?.Invoke();
    }

    /// <summary>Same rules as the server: a turned-off account cannot sign in, and a teacher account only works while its teacher is active.</summary>
    private bool CanUse(AccountRow a) =>
        a.IsActive && (a.Role == DemoRole.Admin || State.Teachers.Any(t => t.Id == a.TeacherId && t.IsActive));

    public void Reset()
    {
        state = Seed.Build(Today);
        Save();
        RestoreUser();
    }

    // ---------- look-ups ----------

    public string SubjectName(int id) => State.Subjects.FirstOrDefault(s => s.Id == id)?.Name ?? "?";

    public string TeacherName(int id) => State.Teachers.FirstOrDefault(t => t.Id == id)?.Name ?? "?";

    public RoomRow? Room(int id) => State.Rooms.FirstOrDefault(r => r.Id == id);

    public string RoomName(int id) => Room(id)?.Name ?? "?";

    public ClassRow? Class(int id) => State.Classes.FirstOrDefault(c => c.Id == id);

    public StudentRow? Student(int id) => State.Students.FirstOrDefault(s => s.Id == id);

    public string GuardianName(int id) => State.Guardians.FirstOrDefault(g => g.Id == id)?.Name ?? "?";

    /// <summary>Admins see every class; a teacher only their own.</summary>
    public bool MaySee(ClassRow c) => IsAdmin || (User is { TeacherId: { } t } && c.TeacherId == t);

    public IEnumerable<ClassRow> VisibleClasses() => State.Classes.Where(MaySee);

    // ---------- timetable and classes ----------

    public static DateOnly WeekStart(DateOnly anyDay) => anyDay.AddDays(-(((int)anyDay.DayOfWeek + 6) % 7));

    public IReadOnlyList<ClassRow> ClassesOn(DateOnly date) =>
        [.. VisibleClasses().Where(c => c.MeetsOn(date)).OrderBy(c => c.Start).ThenBy(c => c.Name, StringComparer.Ordinal)];

    public ClassCheck Check(ClassDraft d, int editingId)
    {
        ArgumentNullException.ThrowIfNull(d);
        var problems = new Dictionary<string, string[]>();
        void Add(string field, string message) =>
            problems[field] = problems.TryGetValue(field, out var existing) ? [.. existing, message] : [message];

        if (d.Name.Trim().Length is 0 or > NameMax)
        {
            Add("name", L["Class.NameRule", NameMax]);
        }

        if (d.Level.Trim().Length is 0 or > LevelMax)
        {
            Add("level", L["Class.LevelRule", LevelMax]);
        }

        if (State.Subjects.All(s => s.Id != d.SubjectId))
        {
            Add("subjectId", L["Class.PickSubject"]);
        }

        var teacher = State.Teachers.FirstOrDefault(t => t.Id == d.TeacherId);
        if (teacher is null)
        {
            Add("teacherId", L["Class.PickTeacher"]);
        }
        else if (!teacher.IsActive)
        {
            Add("teacherId", L["Class.TeacherGone", teacher.Name]);
        }

        var room = Room(d.RoomId);
        if (room is null)
        {
            Add("roomId", L["Class.PickRoom"]);
        }
        else if (!room.IsActive)
        {
            Add("roomId", L["Class.RoomGone", room.Name]);
        }

        if (d.Capacity < 1)
        {
            Add("capacity", L["Class.MinSeat"]);
        }
        else if (room is not null && d.Capacity > room.Seats)
        {
            Add("capacity", L["Class.RoomSeats", room.Name, room.Seats]);
        }
        else if (editingId > 0)
        {
            var held = State.Enrolments.Count(e => e.ClassId == editingId && WaitingList.HoldsSeat(e.Status));
            var guests = GuestSeats(editingId);
            if (d.Capacity < held)
            {
                Add("capacity", L["Class.HeldSeats", held]);
            }
            else if (d.Capacity < held + guests)
            {
                Add("capacity", guests == 1 ? L["Class.GuestSeats.One", held, held + guests] : L["Class.GuestSeats.Many", held, guests, held + guests]);
            }
        }

        foreach (var p in SlotRules.Check(new WeeklySlot(d.Day, d.Start, d.End)))
        {
            Add("time", CoreText.Localize(L, p));
        }

        foreach (var p in SlotRules.Check(new DateSpan(d.StartsOn, d.EndsOn), d.Day))
        {
            Add("dates", CoreText.Localize(L, p));
        }

        IReadOnlyList<ClashView> clashes = [];
        if (!problems.ContainsKey("time") && !problems.ContainsKey("dates"))
        {
            var candidate = new ScheduledClass(editingId, d.Name, d.TeacherId, d.RoomId, new WeeklySlot(d.Day, d.Start, d.End), new DateSpan(d.StartsOn, d.EndsOn));
            clashes = [.. ClashChecker.Find(candidate, State.Classes.Select(c => c.ToScheduled()))
                .Select(c => new ClashView(Class(c.Other.Id)!, c.Kind, TeacherName(c.Other.TeacherId), RoomName(c.Other.RoomId)))];
        }

        return new ClassCheck(problems, clashes);
    }

    /// <summary>Saves a new or edited class; refused (nothing written) while <see cref="Check"/> finds a problem or a clash.</summary>
    public (ClassCheck Check, ClassRow? Saved) SaveClass(ClassDraft d, int editingId)
    {
        RequireAdmin();
        var check = Check(d, editingId);
        if (!check.CanSave)
        {
            return (check, null);
        }

        var row = editingId > 0 ? Class(editingId)! : new ClassRow { Id = State.NewId() };
        var sessions = new DateSpan(d.StartsOn, d.EndsOn).SessionsOn(d.Day)!.Value;
        row.Name = d.Name.Trim();
        row.Level = d.Level.Trim();
        row.SubjectId = d.SubjectId;
        row.TeacherId = d.TeacherId;
        row.RoomId = d.RoomId;
        row.Day = d.Day;
        row.Start = d.Start;
        row.End = d.End;
        row.Capacity = d.Capacity;
        row.StartsOn = d.StartsOn;
        row.EndsOn = d.EndsOn;
        row.FirstSession = sessions.From;
        row.LastSession = sessions.To;
        if (editingId == 0)
        {
            State.Classes.Add(row);
        }

        SettleClass(row.Id);
        Save();
        return (check, row);
    }

    /// <summary>Dry run of a term roll-over (see <see cref="DemoRollover"/>); null when there is no such class.</summary>
    public DemoRolloverPreview? PreviewRollover(int classId, RolloverRequest r) => DemoRollover.Preview(State, classId, r, Today, Check);

    /// <summary>Continues the class into the next term; null (nothing written) while the preview is not fine.</summary>
    public ClassRow? Rollover(int classId, RolloverRequest r, out DemoRolloverPreview? preview)
    {
        RequireAdmin();
        var created = DemoRollover.Apply(State, classId, r, Today, Check, id => SettleClass(id), out preview);
        if (created is not null)
        {
            Save();
        }

        return created;
    }

    // ---------- students and guardians ----------

    public Outcome AddStudent(string? name, string? level, int? guardianId, string? newGuardian, out StudentRow? added)
    {
        RequireAdmin();
        added = null;
        name = name?.Trim() ?? "";
        level = level?.Trim() ?? "";
        if (name.Length is 0 or > NameMax)
        {
            return new(L["Student.NameRule", NameMax]);
        }

        if (level.Length is 0 or > LevelMax)
        {
            return new(L["Student.LevelRule", LevelMax]);
        }

        int gid;
        if (guardianId is { } g && State.Guardians.Any(x => x.Id == g))
        {
            gid = g;
        }
        else if (newGuardian?.Trim() is { Length: > 0 and <= NameMax } gname)
        {
            gid = State.NewId();
            State.Guardians.Add(new GuardianRow { Id = gid, Name = gname });
        }
        else
        {
            return new(D["Student.PickOrNewGuardian", NameMax]);
        }

        added = new StudentRow { Id = State.NewId(), Name = name, SchoolLevel = level, GuardianId = gid };
        State.Students.Add(added);
        Save();
        return Outcome.Done;
    }

    /// <summary>Front desk: correct a student's name, school year or guardian.</summary>
    public StudentChange EditStudent(int id, string? name, string? level, int guardianId) =>
        StudentChangeSaved(() => DemoStudents.Edit(State, id, name, level, guardianId));

    /// <summary>Front desk: the student left (places end, seats go to the queue, live parent codes cancelled).</summary>
    public StudentChange DeactivateStudent(int id) =>
        StudentChangeSaved(() => DemoStudents.Deactivate(State, id, Today, Clock.Now, classId => SettleClass(classId)));

    /// <summary>Front desk: bring a student who left back into the lists.</summary>
    public StudentChange ReactivateStudent(int id) => StudentChangeSaved(() => DemoStudents.Reactivate(State, id));

    private StudentChange StudentChangeSaved(Func<StudentChange> run)
    {
        RequireAdmin();
        var change = run();
        if (change.Ok)
        {
            Save();
        }

        return change;
    }

    public IReadOnlyList<(EnrolmentRow Place, ClassRow Class)> PlacesOf(int studentId) =>
        [.. State.Enrolments.Where(e => e.StudentId == studentId && WaitingList.IsLive(e.Status))
            .Select(e => (e, Class(e.ClassId)!)).OrderBy(x => x.Item2.Day).ThenBy(x => x.Item2.Start)];

    // ---------- enrolment, waiting list, offers ----------

    public RosterView? Roster(int classId)
    {
        if (Class(classId) is not { } cls || !MaySee(cls))
        {
            return null;
        }

        if (SettleClass(classId) > 0)
        {
            Save();
        }

        var live = State.Enrolments.Where(e => e.ClassId == classId && WaitingList.IsLive(e.Status)).ToList();
        PlaceView View(EnrolmentRow e, int? pos)
        {
            var s = Student(e.StudentId)!;
            return new PlaceView(e, s, GuardianName(s.GuardianId), pos);
        }

        var enrolled = live.Where(e => e.Status == EnrolmentStatus.Enrolled).Select(e => View(e, null)).OrderBy(p => p.Student.Name, StringComparer.Ordinal).ToList();
        var offered = live.Where(e => e.Status == EnrolmentStatus.Offered).OrderBy(e => e.OfferExpiresAt).Select(e => View(e, null)).ToList();
        var waiting = WaitingList.InQueueOrder(live.Where(e => e.Status == EnrolmentStatus.Waiting).Select(e => e.ToPlace()))
            .Select((p, i) => View(live.Single(e => e.Id == p.Id), i + 1)).ToList();
        var guests = GuestSeats(classId);
        var held = enrolled.Count + offered.Count;
        return new RosterView(cls, held, Math.Max(0, MakeUp.PermanentSeats(cls.Capacity, guests) - held), guests, enrolled, offered, waiting);
    }

    public Outcome Enrol(int classId, int studentId)
    {
        RequireAdmin();
        if (Class(classId) is not { } cls)
        {
            return new(L["Session.PickClass"]);
        }

        SettleClass(classId);
        if (Student(studentId) is not { IsActive: true } student)
        {
            return new(L["Enrol.PickStudent"]); // as the server: a student who left cannot be enrolled
        }

        if (cls.EndsOn is { } ends && ends < Today)
        {
            return new(L["Enrol.ClassEnded", cls.Name, CentreFormat.Date(ends)]);
        }

        var live = State.Enrolments.Where(e => e.ClassId == classId && WaitingList.IsLive(e.Status)).ToList();
        if (live.FirstOrDefault(e => e.StudentId == studentId) is { } existing)
        {
            Save();
            return new(existing.Status switch
            {
                EnrolmentStatus.Waiting => L["Enrol.Already.Waiting", student.Name, cls.Name],
                EnrolmentStatus.Offered => L["Enrol.Already.Offered", student.Name, cls.Name],
                _ => L["Enrol.Already.Enrolled", student.Name, cls.Name],
            });
        }

        var status = WaitingList.Join(MakeUp.PermanentSeats(cls.Capacity, GuestSeats(classId)), live.Select(e => e.ToPlace()));
        State.Enrolments.Add(new EnrolmentRow { Id = State.NewId(), ClassId = classId, StudentId = studentId, Status = status, JoinedAt = Clock.Now });
        Save();
        return Outcome.Done;
    }

    public Outcome Accept(int placeId) => Move(placeId, EnrolmentStatus.Enrolled);

    public Outcome Decline(int placeId) => Move(placeId, EnrolmentStatus.Declined);

    public Outcome Withdraw(int placeId) => Move(placeId, EnrolmentStatus.Withdrawn);

    private Outcome Move(int placeId, EnrolmentStatus to)
    {
        RequireAdmin();
        if (State.Enrolments.FirstOrDefault(e => e.Id == placeId) is not { } place)
        {
            return new(L["Roster.Gone"]);
        }

        SettleClass(place.ClassId);
        if (!WaitingList.CanMove(place.Status, to))
        {
            Save();
            var className = Class(place.ClassId)?.Name ?? "?";
            return new((place.Status, to) switch
            {
                (EnrolmentStatus.Expired, _) => L["Enrol.OfferExpired", className],
                (EnrolmentStatus.Enrolled, EnrolmentStatus.Enrolled) => L["Enrol.AlreadyEnrolledIn", className],
                (EnrolmentStatus.Enrolled, _) => L["Enrol.EnrolledNoOffer", className],
                (EnrolmentStatus.Waiting, _) => L["Enrol.StillWaiting", className],
                (EnrolmentStatus.Withdrawn, _) => L["Enrol.EndedWithdrawn", className],
                (EnrolmentStatus.Declined, _) => L["Enrol.EndedDeclined", className],
                _ => L["Enrol.CannotChange", className],
            });
        }

        place.Status = to;
        place.OfferExpiresAt = null;
        place.EndedAt = WaitingList.IsLive(to) ? null : Clock.Now;
        SettleClass(place.ClassId); // a freed seat goes to the next in the queue
        Save();
        return Outcome.Done;
    }

    /// <summary>Most make-up guests booked into one coming session of the class.</summary>
    public int GuestSeats(int classId) =>
        MakeUp.GuestSeats(State.Credits.Where(c => c.Status == CreditStatus.Booked && c.BookedClassId == classId).Select(c => c.BookedOn!.Value), Today);

    /// <summary>Expires due offers and offers free seats to the queue (the server does this under a row lock).</summary>
    private int SettleClass(int classId)
    {
        var cls = Class(classId)!;
        var live = State.Enrolments.Where(e => e.ClassId == classId && WaitingList.IsLive(e.Status)).ToList();
        var now = Clock.Now;
        var changes = WaitingList.Settle(MakeUp.PermanentSeats(cls.Capacity, GuestSeats(classId)), live.Select(e => e.ToPlace()), now, TimeSpan.FromHours(OfferHours));
        foreach (var change in changes)
        {
            var e = live.Single(x => x.Id == change.Id);
            e.Status = change.To;
            e.OfferExpiresAt = change.OfferExpiresAt;
            e.EndedAt = WaitingList.IsLive(change.To) ? null : now;
        }

        return changes.Count;
    }

    // ---------- attendance and make-up credits ----------

    /// <summary>The last eight session dates up to today and the next four.</summary>
    public static IReadOnlyList<DateOnly> SessionDates(ClassRow cls)
    {
        ArgumentNullException.ThrowIfNull(cls);
        var today = Today;
        return [.. MakeUp.SessionsBetween(cls.Day, cls.FirstSession, cls.LastSession, today.AddDays(-56), today.AddDays(28))];
    }

    public SessionSheet? Sheet(int classId, DateOnly date)
    {
        if (Class(classId) is not { } cls || !MaySee(cls) || !cls.MeetsOn(date))
        {
            return null;
        }

        if (SettleClass(classId) > 0)
        {
            Save();
        }

        var enrolled = State.Enrolments.Where(e => e.ClassId == classId && e.Status == EnrolmentStatus.Enrolled).Select(e => e.StudentId).ToList();
        var guests = State.Credits.Where(c => c.Status == CreditStatus.Booked && c.BookedClassId == classId && c.BookedOn == date).Select(c => c.StudentId).ToList();
        var marks = State.Attendance.Where(a => a.ClassId == classId && a.SessionDate == date).ToList();
        var rows = enrolled.Concat(guests).Concat(marks.Select(m => m.StudentId)).Distinct()
            .Select(id =>
            {
                var m = marks.FirstOrDefault(x => x.StudentId == id);
                var isMakeUp = m?.IsMakeUp ?? (!enrolled.Contains(id) && guests.Contains(id));
                var credit = m is null ? null : State.Credits.FirstOrDefault(c => c.AttendanceId == m.Id);
                return new SheetRow(Student(id)!, isMakeUp, m?.Mark, credit is null ? null : CreditOf(credit));
            })
            .OrderBy(r => r.IsMakeUp).ThenBy(r => r.Student.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();
        var held = State.Enrolments.Count(e => e.ClassId == classId && WaitingList.HoldsSeat(e.Status));
        DateOnly? prev = cls.MeetsOn(date.AddDays(-7)) ? date.AddDays(-7) : null;
        DateOnly? next = cls.MeetsOn(date.AddDays(7)) ? date.AddDays(7) : null;
        return new SessionSheet(cls, date, date <= Today, prev, next, MakeUp.FreeSeats(cls.Capacity, held, guests.Count), rows);
    }

    public Outcome Mark(int classId, DateOnly date, int studentId, AttendanceMark mark)
    {
        if (Class(classId) is not { } cls || !MaySee(cls))
        {
            return new(L["Attendance.NotYours"]);
        }

        if (!cls.MeetsOn(date))
        {
            return new(NotASession(cls, date));
        }

        if (date > Today)
        {
            return new(L["Session.NotYet", CentreFormat.Date(date)]);
        }

        var row = State.Attendance.FirstOrDefault(a => a.ClassId == classId && a.SessionDate == date && a.StudentId == studentId);
        if (row is null)
        {
            var enrolled = State.Enrolments.Any(e => e.ClassId == classId && e.StudentId == studentId && e.Status == EnrolmentStatus.Enrolled);
            var guest = !enrolled && State.Credits.Any(c => c.StudentId == studentId && c.Status == CreditStatus.Booked && c.BookedClassId == classId && c.BookedOn == date);
            if (!enrolled && !guest)
            {
                return new(L["Session.NotOnList", cls.Name, CentreFormat.Date(date)]);
            }

            row = new AttendanceRow { Id = State.NewId(), ClassId = classId, StudentId = studentId, SessionDate = date, IsMakeUp = guest };
            State.Attendance.Add(row);
        }

        var credit = State.Credits.FirstOrDefault(c => c.AttendanceId == row.Id);
        switch (MakeUp.OnMark(mark, earnsCredits: !row.IsMakeUp, credit?.Status))
        {
            case CreditEffect.Refuse:
                if (row.MarkedAt == default)
                {
                    State.Attendance.Remove(row);
                }

                return new(L["Session.CreditBookedFor", BookingText(credit!)]);
            case CreditEffect.Earn when credit is null:
                State.Credits.Add(new CreditRow
                {
                    Id = State.NewId(),
                    StudentId = studentId,
                    AttendanceId = row.Id,
                    FromClassId = classId,
                    AbsentOn = date,
                    ExpiresOn = date.AddDays(CreditDays),
                    Status = CreditStatus.Open,
                });
                break;
            case CreditEffect.Earn:
                credit!.Status = CreditStatus.Open;
                credit.ExpiresOn = date.AddDays(CreditDays);
                break;
            case CreditEffect.Void:
                credit!.Status = CreditStatus.Void;
                break;
            default:
                break;
        }

        row.Mark = mark;
        row.MarkedAt = Clock.Now;
        Save();
        return Outcome.Done;
    }

    public IReadOnlyList<CreditView> OpenCredits() =>
        [.. State.Credits.Where(c => Student(c.StudentId) is { IsActive: true }).Select(CreditOf)
            .Where(c => c.State is CreditState.Open or CreditState.Booked).OrderBy(c => c.Credit.AbsentOn)];

    /// <summary>Sessions of the same subject and level with a free seat, before the credit runs out (at most 20).</summary>
    public IReadOnlyList<MakeUpOption> Choices(int creditId)
    {
        if (State.Credits.FirstOrDefault(c => c.Id == creditId) is not { } credit || CreditOf(credit).State != CreditState.Open)
        {
            return [];
        }

        var from = Today > credit.AbsentOn ? Today : credit.AbsentOn;
        var missed = Class(credit.FromClassId)!;
        var course = new Course(missed.SubjectId, missed.Level);
        return [.. State.Classes
            .Where(c => course.Matches(new Course(c.SubjectId, c.Level)))
            .Where(c => !State.Enrolments.Any(e => e.ClassId == c.Id && e.StudentId == credit.StudentId && WaitingList.HoldsSeat(e.Status)))
            .SelectMany(c => MakeUp.SessionsBetween(c.Day, c.FirstSession, c.LastSession, from, credit.ExpiresOn)
                .Select(d => new MakeUpOption(c, TeacherName(c.TeacherId), RoomName(c.RoomId), d, SeatsFreeFor(c, d))))
            .Where(o => o.SeatsFree > 0 && !State.Credits.Any(b => b.StudentId == credit.StudentId && b.Status == CreditStatus.Booked && b.BookedClassId == o.Class.Id && b.BookedOn == o.Date))
            .OrderBy(o => o.Date).ThenBy(o => o.Class.Start)
            .Take(20)];
    }

    public Outcome Book(int creditId, int classId, DateOnly date)
    {
        RequireAdmin();
        if (State.Credits.FirstOrDefault(c => c.Id == creditId) is not { } credit || Class(classId) is not { } target)
        {
            return new(D["MakeUp.PickCredit"]);
        }

        SettleClass(classId);
        var missed = Class(credit.FromClassId)!;
        var request = new MakeUpRequest(
            credit.Status,
            credit.ExpiresOn,
            new Course(missed.SubjectId, missed.Level),
            new Course(target.SubjectId, target.Level),
            target.MeetsOn(date),
            date,
            Today,
            HasPlaceInTarget: State.Enrolments.Any(e => e.ClassId == classId && e.StudentId == credit.StudentId && WaitingList.HoldsSeat(e.Status)),
            AlreadyBookedThere: State.Credits.Any(c => c.StudentId == credit.StudentId && c.Status == CreditStatus.Booked && c.BookedClassId == classId && c.BookedOn == date),
            SeatsFree: SeatsFreeFor(target, date));
        var refusal = Student(credit.StudentId) is { IsActive: true } ? MakeUp.Check(request) : MakeUpRefusal.CreditNotOpen; // as the server
        if (refusal != MakeUpRefusal.None)
        {
            Save();
            var when = L["Session.When", target.Name, CentreFormat.Date(date)];
            var student = Student(credit.StudentId)?.Name ?? "?";
            return new(refusal switch
            {
                MakeUpRefusal.CreditNotOpen => credit.Status == CreditStatus.Void ? L["MakeUp.CreditVoid"] : L["MakeUp.CreditBooked"],
                MakeUpRefusal.CreditExpired => L["MakeUp.CreditExpired", CentreFormat.Date(credit.ExpiresOn)],
                MakeUpRefusal.DifferentCourse => L["MakeUp.DifferentCourse", target.Name, missed.Name],
                MakeUpRefusal.NotASession => L["MakeUp.NotASession", target.Name, WeekdayDate(date)],
                MakeUpRefusal.InThePast => L["MakeUp.InThePast", when],
                MakeUpRefusal.AfterExpiry => L["MakeUp.AfterExpiry", CentreFormat.Date(credit.ExpiresOn)],
                MakeUpRefusal.AlreadyInClass => L["MakeUp.AlreadyInClass", student, target.Name],
                MakeUpRefusal.AlreadyBookedThere => L["MakeUp.AlreadyBookedThere", student, when],
                _ => L["MakeUp.Full", when],
            });
        }

        credit.Status = CreditStatus.Booked;
        credit.BookedClassId = classId;
        credit.BookedOn = date;
        Save();
        return Outcome.Done;
    }

    public Outcome Cancel(int creditId)
    {
        RequireAdmin();
        if (State.Credits.FirstOrDefault(c => c.Id == creditId) is not { Status: CreditStatus.Booked, BookedClassId: { } classId, BookedOn: { } date } credit)
        {
            return new(L["Session.NotBooked"]);
        }

        if (date < Today || State.Attendance.Any(a => a.ClassId == classId && a.SessionDate == date && a.StudentId == credit.StudentId))
        {
            return new(L["Session.MakeUpHappened", CentreFormat.Date(date)]);
        }

        credit.Status = CreditStatus.Open;
        credit.BookedClassId = null;
        credit.BookedOn = null;
        SettleClass(classId); // the guest seat may let the next student in the queue in
        Save();
        return Outcome.Done;
    }

    private int SeatsFreeFor(ClassRow c, DateOnly date) =>
        MakeUp.FreeSeats(
            c.Capacity,
            State.Enrolments.Count(e => e.ClassId == c.Id && WaitingList.HoldsSeat(e.Status)),
            State.Credits.Count(b => b.Status == CreditStatus.Booked && b.BookedClassId == c.Id && b.BookedOn == date));

    private CreditView CreditOf(CreditRow c) => new(
        c,
        Student(c.StudentId)?.Name ?? "?",
        Class(c.FromClassId)?.Name ?? "?",
        c.Status switch
        {
            CreditStatus.Booked => CreditState.Booked,
            CreditStatus.Void => CreditState.Void,
            _ => c.ExpiresOn < Today ? CreditState.Expired : CreditState.Open,
        },
        c.Status == CreditStatus.Booked ? Class(c.BookedClassId ?? 0)?.Name ?? "?" : null);

    /// <summary>"Form 4 Add Maths on 13 Jan 2027", in the current language.</summary>
    private string BookingText(CreditRow c) =>
        L["Session.When", Class(c.BookedClassId ?? 0)?.Name ?? "?", c.BookedOn is { } d ? CentreFormat.Date(d) : "?"];

    /// <summary>"Form 4 Add Maths does not meet on Wednesday 13 Jan 2027; it meets on Mondays." (same sentence as the server).</summary>
    public static string NotASession(ClassRow cls, DateOnly date)
    {
        ArgumentNullException.ThrowIfNull(cls);
        return L["Session.NotASession", cls.Name, WeekdayDate(date), CentreFormat.Weekday(cls.Day)];
    }

    private static string WeekdayDate(DateOnly date) => L["Format.DayDate", CentreFormat.Weekday(date.DayOfWeek), CentreFormat.Date(date)];

    // ---------- parent one-time codes (rules in DemoParents, code format from Tuisyen.Core) ----------

    private readonly ParentTries parentTries = new();

    /// <summary>Front desk: a new code for the student (ends their earlier live one); null when there is no such student.</summary>
    public IssuedParentCode? IssueParentCode(int studentId)
    {
        RequireAdmin();
        var issued = DemoParents.Issue(State, studentId, Clock.Now);
        if (issued is not null)
        {
            Save();
        }

        return issued;
    }

    /// <summary>Front desk: cancels a live code.</summary>
    public void RevokeParentCode(int codeId)
    {
        RequireAdmin();
        if (DemoParents.Revoke(State, codeId, Clock.Now))
        {
            Save();
        }
    }

    /// <summary>Anyone with the code, once; no sign-in needed (the /parent page).</summary>
    public ParentRedeem RedeemParentCode(string? typed)
    {
        var outcome = DemoParents.Redeem(State, parentTries, typed, Clock.Now);
        if (outcome.View is not null)
        {
            Save(); // the code is now used
        }

        return outcome;
    }

    // ---------- admin: teachers, rooms, staff accounts (rules in DemoAdmin, decisions from Tuisyen.Core) ----------

    public IReadOnlyList<TeacherAdminRow> AdminTeachers() => DemoAdmin.Teachers(State, Today);

    public IReadOnlyList<RoomAdminRow> AdminRooms() => DemoAdmin.Rooms(State, Today);

    public IReadOnlyList<AccountAdminRow> AdminAccounts() => DemoAdmin.Accounts(State);

    public AdminOutcome AddTeacher(string? name) => AdminChange(s => DemoAdmin.AddTeacher(s, name));

    public AdminOutcome RenameTeacher(int id, string? name) => AdminChange(s => DemoAdmin.RenameTeacher(s, id, name));

    public AdminOutcome SetTeacherActive(int id, bool active) => AdminChange(s => DemoAdmin.SetTeacherActive(s, Today, id, active));

    public AdminOutcome AddRoom(string? name, int seats) => AdminChange(s => DemoAdmin.AddRoom(s, name, seats));

    public AdminOutcome UpdateRoom(int id, string? name, int seats) => AdminChange(s => DemoAdmin.UpdateRoom(s, Today, id, name, seats));

    public AdminOutcome SetRoomActive(int id, bool active) => AdminChange(s => DemoAdmin.SetRoomActive(s, Today, id, active));

    public AdminOutcome CreateTeacherAccount(string? userName, string? displayName, string? password, int teacherId) =>
        AdminChange(s => DemoAdmin.CreateTeacherAccount(s, userName, displayName, password, teacherId));

    public AdminOutcome ResetPassword(int id, string? password) => AdminChange(s => DemoAdmin.ResetPassword(s, id, password));

    public AdminOutcome SetAccountActive(int id, bool active) => AdminChange(s => DemoAdmin.SetAccountActive(s, User!.Id, id, active));

    private AdminOutcome AdminChange(Func<CentreState, AdminOutcome> change)
    {
        RequireAdmin();
        var outcome = change(State);
        if (outcome.Ok)
        {
            Save();
        }

        return outcome;
    }

    // ---------- storage ----------

    private void RequireAdmin()
    {
        if (!IsAdmin)
        {
            throw new InvalidOperationException("Front-desk work needs the admin sign-in.");
        }
    }

    private CentreState Load()
    {
        try
        {
            var json = store.Invoke<string?>("localStorage.getItem", StoreKey);
            if (json is not null && JsonSerializer.Deserialize(json, CentreJson.Default.CentreState) is { Version: CentreState.CurrentVersion } saved)
            {
                return saved;
            }
        }
        catch (JsonException)
        {
            // A damaged or hand-edited copy: start again from the seed.
        }

        var fresh = Seed.Build(Today);
        state = fresh;
        Save();
        return fresh;
    }

    private void Save()
    {
        store.InvokeVoid("localStorage.setItem", StoreKey, JsonSerializer.Serialize(State, CentreJson.Default.CentreState));
        Changed?.Invoke();
    }
}
