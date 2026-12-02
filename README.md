# tuisyen

A web system for a small **tuition centre** (*pusat tuisyen*): weekly classes, rooms and teachers,
with a timetable that **cannot double-book a teacher or a room** – not even when two staff press
Save at the same moment.

Built with **ASP.NET Core (.NET 10 LTS) minimal APIs, EF Core 10 and PostgreSQL 17**.
All data in this repo is synthetic (made-up "Teacher Aina (demo)" style names, no phone numbers).

> **Status: increment 3 – enrolment and waiting lists.** Classes, clash rules, migrations, demo
> data, a weekly timetable grid, a class form that checks for clashes as you type, students /
> guardians, and a class roster with enrolment, a waiting list and timed seat offers.
> Next: attendance. See [Roadmap](#roadmap).

| Timetable (rooms × time, one tab per day) | Class form with the live clash check |
| --- | --- |
| ![Timetable for one day: rooms as columns, classes as coloured blocks](docs/timetable.png) | ![New class form showing two clashes: same teacher and same room](docs/class-form-clash.png) |

<img src="docs/timetable-phone.png" alt="Timetable on a phone" width="260" align="right">

## Staff screens (Blazor)

- **Timetable** (`/`): pick a week and a day; rooms are columns, time runs down, each class is a
  block coloured by subject (click to edit). The grid only shows the hours that day uses.
  "+" in a room header starts a new class in that room. After saving, the new class is highlighted.
- **Class form** (`/classes/new`, `/classes/{id}`): as you change the teacher, room, day, time or
  dates, the panel on the right says **Fits** or lists every class in the way and why (same
  teacher / same room). Save stays disabled while there is a problem; the same rules run again on
  save, and a clash that appears in the meantime (someone else saved first) or an edit over a newer
  version is explained instead of lost.
- Server-rendered timetable (fast, works without JavaScript); the form is interactive Blazor Server.
  The pages call the same `ClassService` as the API, so the screens and the API cannot disagree.
- Works on a phone (390 px): day tabs wrap, the grid scrolls sideways.

## What it does today

- **Subjects, teachers and rooms** (room = name + seats).
- **Weekly classes**: e.g. *Form 4 Add Maths, Monday 16:00–17:30, Room B, 12 seats, from 4 Jan 2027*
  (end date optional – set one to close a class at the end of a term).
- **Clash check** before every save. A class is refused when another class, on the same weekday and
  at an overlapping time, uses the same **teacher** or the same **room** on at least one real date.
  The answer names the classes in the way:

  ```json
  HTTP/1.1 409 Conflict
  { "title": "Double-booked",
    "clashes": [ { "classId": 1, "name": "Form 4 Add Maths", "kinds": ["teacher"],
                   "teacher": "Teacher Aina (demo)", "room": "Room B",
                   "day": "Monday", "start": "16:00", "end": "17:30" } ] }
  ```
- **Dry-run check** (`POST /api/classes/check`) for forms: "would this fit?" without saving.
- **Weekly timetable** (`GET /api/timetable?weekOf=2027-01-14`): Monday–Sunday with the classes that
  really meet on each date. Without a date it shows this week in Malaysia time (UTC+8).
- **Safe edits**: each class has a version; saving over someone else's newer change is refused
  (`409 Changed by someone else`) instead of silently overwriting it.

### House rules (all in [`SlotRules`](src/Tuisyen.Core/SlotRules.cs))

| Rule | Example of a refusal |
| --- | --- |
| Between 08:00 and 22:00 | 07:30–09:00 |
| 30 to 240 minutes long | 16:00–16:20 |
| Times on a 5-minute mark | 16:03 |
| Ends after it starts | 17:00–16:00 |
| Seats ≤ the room's seats | 14 seats in an 8-seat room |
| The dates contain at least one meeting day | a Monday class from Tue 23 Feb to Sun 28 Feb |

Back-to-back is fine: 16:00–17:00 and 17:00–18:00 do not clash (times are half-open, `[start, end)`).

## How double-booking is prevented

Three layers, each tested on its own:

1. **The rule** – [`ClashChecker`](src/Tuisyen.Core/ClashChecker.cs) (plain C#, no database).
   Besides the obvious cases it handles one that a naive "do the date ranges overlap?" check gets
   wrong: two Monday classes whose date ranges overlap only on days that are not Mondays never
   actually meet at the same time. The rule compares the *first and last real meeting dates*
   instead. This case was found by the randomised test below, not by hand.
2. **One writer per weekday** – saves take a PostgreSQL transaction-scoped advisory lock for the
   weekday(s) involved, so "check, then save" acts as one step. Without it, a test firing 12 saves
   at one slot produced deadlocks (HTTP 500) between the teacher and room constraints.
3. **The database itself** – two `EXCLUDE USING gist` constraints (with `btree_gist`) on
   `(teacher_id | room_id, day, time range, meeting-date range)` refuse any double-booking, even
   one written around the API. See the
   [InitialSchema migration](src/Tuisyen.Api/Data/Migrations).

## Enrolment and the waiting list

| Class roster: seats, the open offer, enrolled, the queue | Students and guardians |
| --- | --- |
| ![Roster of a full class: 7 enrolled, 1 seat on offer with its deadline, 3 waiting in order](docs/roster.png) | ![Students list with search and an add-student form that can add a new guardian](docs/students.png) |

<img src="docs/roster-phone.png" alt="Roster on a phone" width="260" align="right">

- **Roster screen** (`/classes/{id}/roster`, linked from the class form): a seat bar (taken /
  on offer / free), the open offers with their deadline in Malaysia time and **Accept / Decline**,
  the enrolled list, and the numbered waiting list. **Enrol** picks a student and says first
  whether they will get a seat or join the queue (and at which position). Withdrawing asks for a
  second click. Every action reloads the roster, so a change made by someone else shows up too.
- **Students screen** (`/students`): search, and add a student with an existing or a new
  guardian (all fields are checked before anything is saved, so a typo does not leave a stray
  guardian behind).

- **Students and guardians** (synthetic only; a guardian's phone number is optional). Siblings can
  share a guardian.
- **Enrol** a student into a class: if a seat is free they get it; if the class is full they join
  the **waiting list** at the end (the answer says their position).
- When a seat frees up (someone withdraws, declines, or staff add seats), the **first student in
  the queue gets an offer** that holds the seat for **48 hours** (`Offers:Hours`). Staff record the
  answer: **accept** → enrolled; **decline** → the offer goes to the next student.
- An offer nobody answers **expires** at its deadline and the seat moves on, with a fresh 48 hours
  for the next student. A background sweep does this every minute (`Offers:SweepSeconds`), and
  every read or change of a class does it too, so the roster is never out of date.
- Nobody jumps the queue: while anyone is waiting, a new student joins the end even if a seat is
  on offer. A class's seats cannot be cut below the number of students holding one.
- Places are never deleted (withdrawn / declined / expired stay as history), and a student can
  hold only one live place per class.

### How the last seat stays race-safe

Every enrolment change runs in a transaction that first locks the class's row
(`SELECT … FOR UPDATE`), so two staff pressing **Enrol** for the last seat at the same moment take
turns: one gets the seat, the other is put in the queue. A test fires 12 enrolments at once for one
free seat and checks that exactly one is enrolled and 11 are queued at positions 1–11; with the
lock removed that test fails. Editing a class's seats takes the same lock, so a seat cannot be
taken between the "enough seats?" check and the save. Backstops in PostgreSQL: a partial unique
index (one live place per student per class) and check constraints (valid status; an offer always
has a deadline; ended places have an end time). The seat rules themselves are plain C# in
[`WaitingList`](src/Tuisyen.Core/WaitingList.cs), with randomised tests (fixed seeds) that run
joins, answers, withdrawals and passing time and check: never more seats held than the class has,
no free seat while someone waits, offers handed out strictly in joining order.

## API

| Method | Path | Notes |
| --- | --- | --- |
| GET | `/api/subjects`, `/api/teachers`, `/api/rooms` | Lists (active only) |
| POST | `/api/subjects`, `/api/teachers` `{ name }`, `/api/rooms` `{ name, seats }` | 201; duplicate name → 409 |
| GET | `/api/classes?day=&teacherId=&roomId=&on=YYYY-MM-DD` | Filters are optional |
| GET | `/api/classes/{id}` | |
| POST | `/api/classes` | 201, 400 (`errors` per field), 409 (`clashes`) |
| PUT | `/api/classes/{id}` | Same body plus `version`; 409 when stale or clashing |
| POST | `/api/classes/check?editingId=` | `{ ok, problems, clashes }`, saves nothing |
| GET | `/api/timetable?weekOf=YYYY-MM-DD` | `{ weekStart, rooms, days[7] }` |
| GET / POST | `/api/guardians` `{ name, phone? }` | |
| GET / POST | `/api/students?q=` `{ name, schoolLevel, guardianId }` | Same name under one guardian → 409 |
| GET | `/api/classes/{id}/roster` | `{ capacity, seatsHeld, seatsFree, enrolled, offered, waiting }` |
| POST | `/api/classes/{id}/enrolments` `{ studentId }` | 201 `Enrolled` or `Waiting` (+ `position`); already in → 409 |
| GET | `/api/enrolments/{id}` | One place |
| POST | `/api/enrolments/{id}/accept`, `/decline`, `/withdraw` | 409 when not possible (e.g. `Offer expired`) |
| GET | `/openapi/v1.json` | OpenAPI document (Development only) |

Class body: `{ "name", "level", "subjectId", "teacherId", "roomId", "day": "Monday", "start": "16:00",
"end": "17:30", "capacity", "startsOn": "2027-01-04", "endsOn": null }`. Errors are
[RFC 9457 problem details](https://www.rfc-editor.org/rfc/rfc9457); unreadable JSON is a 400 with a
hint, never a 500.

## Run it locally

Needs the [.NET 10 SDK](https://dotnet.microsoft.com/download) and PostgreSQL 17, for example:

```bash
docker run -d --name tuisyen-db -p 5432:5432 \
  -e POSTGRES_USER=tuisyen -e POSTGRES_PASSWORD=tuisyen-local-dev -e POSTGRES_DB=tuisyen postgres:17

dotnet run --project src/Tuisyen.Api      # open http://localhost:5080
curl http://localhost:5080/api/timetable
```

There is **no staff sign-in yet**, so run it only on your own machine (not on the internet).

In Development the app applies migrations and adds the synthetic demo centre (4 rooms, 5 teachers,
14 classes, 16 students, one full class with an open offer and a waiting list) to an **empty** database. Elsewhere both are off (`Database:MigrateOnStartup`,
`Seed:Demo`) and the connection string comes from `ConnectionStrings__Tuisyen`.

## Tests

```bash
export TUISYEN_TEST_DB="Host=localhost;Port=5432;Username=tuisyen;Password=tuisyen-local-dev"
dotnet test
```

- `Tuisyen.Core.Tests` (no database): clash rule cases, house rules, and **randomised tests with
  fixed seeds** that compare the rule against a slow oracle walking real dates minute by minute,
  check symmetry, and add 300 random classes one by one (keeping only clash-free ones) to prove the
  result never double-books.
- `Tuisyen.Api.Tests`: the real app on a fresh PostgreSQL database per test class (migrations
  applied): HTTP behaviour, validation, edits and versions, the timetable, the demo seed, the
  12-way race for one slot, the exclusion constraints hit directly with EF Core, and the Blazor
  pages as served HTML (grid placement, empty days, highlight after save, form prefill, edit form),
  enrolment and offers with a hand-moved clock (48 h deadline to the second), the background sweep,
  races for the last seat / the same student / a seat cut, unreadable bodies, and rows corrupted
  by hand around the API.
- [`tools/ui-check-roster.mjs`](tools/ui-check-roster.mjs): headless Chromium on the seeded full
  class: enrol into the full class (→ position 4), accept the open offer, withdraw a student (two
  clicks) → the seat is offered to the first in the queue with a 48-hour deadline; then add a
  student with a new guardian (a missing name is caught first). No console errors.
- [`tools/ui-check.mjs`](tools/ui-check.mjs): headless-Chromium walk-through of the interactive
  form against a running Development app (fill in a clashing class → 2 clashes listed and Save
  disabled → move it to a free slot → "Fits" → save → highlighted on the timetable; no console
  errors). It also takes the screenshots above.

CI (GitHub Actions) runs format check, a warnings-as-errors build, a migrations-match-model check
and all tests against PostgreSQL 17.

## Project layout

```
src/Tuisyen.Core      rules: WeeklySlot, DateSpan, ClashChecker, SlotRules, WaitingList (no dependencies)
src/Tuisyen.Api       minimal API, Blazor pages (Components/), EF Core model + migrations, demo seed
tests/...             xUnit v3 tests for both
```

## Roadmap

1. ✅ Backend: classes, clash rules, timetable, migrations, demo data.
2. ✅ Blazor staff UI: weekly timetable grid (rooms × time), class form with live clash check.
   Still to come here: staff sign-in, editing teachers and rooms.
3. Students and guardians (synthetic), enrolment with capacity, **waiting list with timed offers**
   when a seat frees up, race-safe for the last seat. ✅ API (3a) and roster / students screens (3b).
4. Next: attendance on a tablet (present / absent / late), make-up classes, EN / BM / 简体中文.

Out of scope: fees and payments, real SMS / WhatsApp / email sending, real student data.

## License

[MIT](LICENSE)
