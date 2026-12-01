# tuisyen

A web system for a small **tuition centre** (*pusat tuisyen*): weekly classes, rooms and teachers,
with a timetable that **cannot double-book a teacher or a room** – not even when two staff press
Save at the same moment.

Built with **ASP.NET Core (.NET 10 LTS) minimal APIs, EF Core 10 and PostgreSQL 17**.
All data in this repo is synthetic (made-up "Teacher Aina (demo)" style names, no phone numbers).

> **Status: increment 1 – backend.** Classes, timetable, clash rules, migrations, demo data and tests.
> Next: Blazor staff screens (weekly grid, class form with live clash hints), then enrolment with
> waiting lists and attendance. See [Roadmap](#roadmap).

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

dotnet run --project src/Tuisyen.Api      # http://localhost:5080
curl http://localhost:5080/api/timetable
```

In Development the app applies migrations and adds the synthetic demo centre (4 rooms, 5 teachers,
14 classes) to an **empty** database. Elsewhere both are off (`Database:MigrateOnStartup`,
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
  12-way race for one slot, and the exclusion constraints hit directly with EF Core.

CI (GitHub Actions) runs format check, a warnings-as-errors build, a migrations-match-model check
and all tests against PostgreSQL 17.

## Project layout

```
src/Tuisyen.Core      rules: WeeklySlot, DateSpan, ClashChecker, SlotRules (no dependencies)
src/Tuisyen.Api       minimal API, EF Core model + migrations, demo seed
tests/...             xUnit v3 tests for both
```

## Roadmap

1. ✅ Backend: classes, clash rules, timetable, migrations, demo data.
2. Blazor staff UI: weekly timetable grid (rooms × time), class form with live clash hints.
3. Students and guardians (synthetic), enrolment with capacity, **waiting list with timed offers**
   when a seat frees up, race-safe for the last seat.
4. Attendance on a tablet (present / absent / late), make-up classes, EN / BM / 简体中文.

Out of scope: fees and payments, real SMS / WhatsApp / email sending, real student data.

## License

[MIT](LICENSE)
