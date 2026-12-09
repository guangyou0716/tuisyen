# tuisyen

A web system for a small **tuition centre** (*pusat tuisyen*): weekly classes, rooms and teachers,
with a timetable that **cannot double-book a teacher or a room** – not even when two staff press
Save at the same moment.

Built with **ASP.NET Core (.NET 10 LTS) minimal APIs, EF Core 10 and PostgreSQL 17**.
All data in this repo is synthetic (made-up "Teacher Aina (demo)" style names, no phone numbers).

> **Status: increment 12 – attendance CSV export.** Classes, clash rules, a weekly timetable grid, a class
> form that checks for clashes as you type, students / guardians, enrolment with a waiting list and
> timed seat offers, attendance with make-up credits, staff sign-in with admin / teacher roles,
> teacher screens for their own classes, admin screens for teachers, rooms and staff accounts; plus a
> browser-only demo; the staff UI and the browser demo in English, Bahasa Melayu and 简体中文
> (I20-8); an accessibility pass with Playwright + axe-core browser tests in CI (I20-9); the server
> and PostgreSQL in one `docker compose up`, smoke-tested in CI (I20-10); a class roster as a CSV
> file for the front desk (I20-11), and each session's attendance sheet too (I20-12).
> See [Roadmap](#roadmap).

## Try it: browser-only demo

**<https://tuisyen-demo.guangyou.workers.dev>** – public, demo-only logins (password `demo-tuisyen` for all):

| Account | Who | Can do |
| --- | --- | --- |
| `admin` | front desk | timetable + new / edit class with the clash check, students and guardians (add, correct, mark as left, bring back), enrol / waiting list / offers, attendance, book and cancel make-ups, teachers & rooms (rename, seats, retire / bring back), staff accounts (add a teacher's sign-in, reset a password, turn off / on), parent one-time codes (*Students* page, *Parent code*) |
| `aina` | Teacher Aina (demo) | own timetable and attendance for her own classes (Add Maths and Maths), nothing else |
| `boon` | Teacher Boon (demo) | the same for his Physics / Chemistry classes |
| (no sign-in) | a parent | `/parent`: type a code from the front desk to see one child's classes, coming sessions, attendance and make-ups, once |

**What this demo is, honestly:** a Blazor WebAssembly build ([`src/Tuisyen.Demo`](src/Tuisyen.Demo)) that
runs the **same rule code** as the server – [`Tuisyen.Core`](src/Tuisyen.Core) (`ClashChecker`,
`SlotRules`, `WaitingList`, `MakeUp`, `AdminRules`, `SignInRules`, `ParentCodes`) compiled to WebAssembly – against made-up data kept in your
browser's `localStorage`. There is **no server, no PostgreSQL and no real security**: sign-in only
picks a role, anyone can read or edit the saved copy, and *Reset demo* (top banner) puts the made-up
centre back. On the Staff page, passwords you type are checked with the server's rules and then
thrown away: every demo account, new ones too, signs in with `demo-tuisyen`. Parent codes follow the server's
rules (shown once, only a hash of the secret part saved, one live code per student, single use, 24 h, cancel,
10 wrong tries per 15 minutes) but are kept in this browser, so they only work on the same device. *Next term* (on a class's page) continues a class into the next term with the server's roll-over rules (starts tomorrow at the earliest, after any marked or booked date, enrolled students keep their seats, the queue keeps its order, once per class). *Edit* on the Students page corrects a student or marks them as left with the server's rules (their places end and each class offers the seat on; refused while a make-up booking is still to come; live parent codes are cancelled), and *Students who left* brings them back. Things the real server adds that the demo cannot show: the database constraints that
back up the clash rule, row locks that keep the last seat and each make-up credit race-safe, hashed
passwords with lockout, antiforgery, and the background sweep that expires offers (the demo settles
offers whenever a roster or sheet is opened). It is static files on Cloudflare (Worker
`tuisyen-demo`, assets only, free plan); first load is about 3.3 MB (about 3 MB before the demo learned
BM / 中文; most of the difference is the ICU culture data).

The real server build never contains the demo: `Tuisyen.Api` has no reference to `Tuisyen.Demo`,
[`DemoIsolationTests`](tests/Tuisyen.Api.Tests/DemoIsolationTests.cs) check the server's build output and
source for demo files, code and the demo password, and CI publishes the server and searches it again.

| Clash check in the demo | Teacher taking attendance (phone) |
| --- | --- |
| ![Demo class form: same teacher and same room clash, Save disabled](docs/demo-clash.png) | ![Demo attendance on a phone as Teacher Aina](docs/demo-attendance-phone.png) |

Build and run it yourself: `dotnet publish src/Tuisyen.Demo -c Release -o artifacts/demo`, then
serve `artifacts/demo/wwwroot` with any static server that falls back to `index.html`
(`npx wrangler dev -c src/Tuisyen.Demo/wrangler.jsonc` does). Deploy:
`npx wrangler deploy -c src/Tuisyen.Demo/wrangler.jsonc`. Real-browser check:
`BASE=<url> node tools/demo-check.mjs` (sign-in, clash refusal, enrol + waiting list, teacher
attendance, make-up booking, retire refused while classes meet, room seat floor, add / turn off a
sign-in, own password reset, parent code issued / cancelled / used once on `/parent`, reset, zero console
errors, phone width).
Right after a deploy, Cloudflare's edge nodes switch to the new version a few seconds apart, so the new page
can ask a node still on the old version for the new `_framework/dotnet.<fingerprint>.js`; that node does not
have it and answers with its old `index.html`, which the browser's integrity check blocks. The demo therefore
starts Blazor itself ([`js/boot.js`](src/Tuisyen.Demo/wwwroot/js/boot.js)): if start-up fails it reloads once
(at most once a minute per tab), then shows the error bar. `BASE=<url> node tools/demo-skew-check.mjs` plays
that old node in a real browser. Publish into an empty folder (`rm -rf artifacts/demo` first) so files from
earlier builds are not uploaded again.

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
- **Teachers and rooms** (`/manage`, admins): rename teachers, edit a room's name and seats, add
  either, retire and bring back. Retiring someone who still teaches is refused with links to those
  classes; a seat cut below a class that still meets there is refused with the class named.
- **Staff accounts** (`/staff`, admins): every account with its state (turned off, teacher retired,
  locked after wrong passwords); add a teacher's sign-in (the teacher list only offers teachers
  without one), reset a password (ends that account's sessions; your own resets sign you out),
  turn off with a confirm step and turn on again. Your own row has no "Turn off".
- **Parent codes** (`/students`, admins): "Parent code" on a student's row shows a one-time code
  once, with its expiry, "Cancel this code" and "Done" (focus goes back to the row's button).
- **Parent view** (`/parent`, no sign-in): type the code, see the child's summary once
  (see "Parent view by one-time code"). A plain form: works without JavaScript, never echoes the code.

![Teachers and rooms: a refused seat cut](docs/admin-manage.png)
![Staff accounts](docs/admin-staff.png)

## Languages: English, Bahasa Melayu, 简体中文

The header has **EN / BM / 中文** buttons. The choice is kept in the standard ASP.NET Core culture
cookie for a year; without it the browser's language decides (any `ms-*` → BM; `zh-CN`, `zh-MY` or
a plain `zh` → 简体中文; Traditional-only and everything else → English).

- Standard ASP.NET Core localization: `IStringLocalizer<Text>` with
  [`Text.resx`](src/Tuisyen.Api/Localization/Text.resx), `Text.ms.resx` and `Text.zh-Hans.resx`;
  `UseRequestLocalization` runs first in the pipeline, and the Blazor Server circuit keeps the
  language of the page that started it.
- Server messages are translated too, in the pages and in API problem answers (they follow the
  cookie or `Accept-Language`): name / seat / sign-in rules, "still teaches 5 classes", last-admin
  and duplicate refusals, the wrong-password answer. `Tuisyen.Core` stays dependency-free and
  answers in English; [`CoreText`](src/Tuisyen.Api/Localization/CoreText.cs) maps each of its fixed
  sentences to a key.
- Dates: still Malaysia time (UTC+8); day and month names come from the language (`Isn 7 Dis`,
  `周一`), Chinese uses its own order (`2027年1月11日起的一周`), times stay 24-hour `16:00–17:30`.
  Class, teacher, room and student names are data and are never translated.
- Translated so far: the header and sign-in, timetable, teachers and rooms, staff accounts and
  "not for this account" pages (I20-8a); the class form with its live clash check and the class
  rule messages (opening hours, 5-minute marks, "would never meet", seats, double-booking) (I20-8b-1);
  the roster, students and attendance screens (front desk and teacher) with their enrolment,
  attendance and make-up messages (I20-8b-2).
- Browser-only demo (I20-8c): the same **EN / BM / 中文** header buttons, kept in `localStorage`
  (`tuisyen-demo-lang`, beside the demo centre's own data, which switching never resets); without a
  choice the browser's languages decide with the same mapping as the server. The demo reuses the
  server's `Text.resx` (linked, one way) plus a small `DemoText.resx` for demo-only words, and loads
  the full ICU data so day and month names work in any of the three whatever the browser's locale.
  Translated: every demo page and message (8c-1: banner, header, sign-in, timetable, students,
  make-up credits, roster, attendance; 8c-2: class form and clash check, teachers & rooms, staff
  accounts and their rule messages). Only the made-up data (names of people, classes, rooms) stays
  as it was entered.
- API problem `title`s stay short English codes for API clients; the `detail` and field messages are
  translated. The pages show only the translated detail.

| BM: timetable | 中文: sign-in on a phone | 中文: teachers and rooms on a phone |
| --- | --- | --- |
| ![Timetable in Bahasa Melayu: Jadual waktu, Minggu 7 Dis 2026, day tabs Isn to Ahd](docs/i18n-ms-timetable.png) | ![Staff sign-in in Simplified Chinese on a 390 px phone](docs/i18n-zh-login-phone.png) | ![Teachers and rooms in Simplified Chinese on a 390 px phone](docs/i18n-zh-manage-phone.png) |
| **BM: attendance on a phone** | **中文: class form on a phone** | |
| ![Attendance sheet in Bahasa Melayu on a 390 px phone: Hadir, Lewat, Tidak hadir buttons and make-up credits](docs/i18n-ms-attendance-phone.png) | ![New class form in Simplified Chinese on a 390 px phone with a translated field error](docs/i18n-zh-class-form-phone.png) | |

## Accessibility (WCAG 2.2 AA) and browser tests

<img src="docs/a11y-focus-confirm.png" alt="Staff accounts: after pressing Turn off with the keyboard, the focus ring is on the new 'Yes, turn off boon' button" width="640">

- **axe-core in a real browser on every staff page**, for the front desk and a teacher, at 1280 px
  and 390 px, in EN / BM / 中文, and in the states that only appear after a mistake (a clash in the
  class form, field errors, a refused retire, a wrong password): WCAG 2.0 / 2.1 / 2.2 A + AA and
  axe's best practices, zero violations allowed ([`e2e/tests/a11y.spec.mjs`](e2e/tests/a11y.spec.mjs)).
  It found one: the pressed **Late** button was white on amber at 3.9:1; it is now 5.9:1.
- **Keyboard focus never falls to the page body after an in-place change** (WCAG 2.4.3). Blazor
  re-renders a page in place; a button that is disabled while its change runs, or that is replaced
  by a confirm step, used to drop the focus, so a keyboard or screen-reader user started again at the
  top. Now ([`FocusingComponent`](src/Tuisyen.Api/Components/FocusingComponent.cs)): a confirm step
  takes the focus (*Yes, turn off*, *Yes, withdraw*, *Yes, cancel booking*) and *Keep* gives it back; an
  opened form focuses its field and *Cancel* returns to the button that opened it; a form with
  errors focuses its first wrong field; a finished change focuses the answer (the notice, which is
  also a live region). Attendance buttons stay focused while their mark is saved (`aria-disabled`
  instead of `disabled`, same one-save-per-row guard), so a teacher can mark a class from the keyboard.
- **Reflow at 320 px** (WCAG 1.4.10): no page scrolls sideways (the timetable grid itself may; it is
  a two-dimensional table); the day tabs wrap their counts.
- **Parent codes** (13c): [`e2e/tests/parent.spec.mjs`](e2e/tests/parent.spec.mjs) issues a code on the
  Students page, cancels one, and redeems one in each language: axe on the card, the form, a wrong
  code and the summary; focus; once only; no sideways scrolling from 320 px.
- **Every width, every language** (9c): [`e2e/tests/layout.spec.mjs`](e2e/tests/layout.spec.mjs)
  walks every main page from 320 to 1280 px in English, BM and Chinese and fails if the page scrolls
  sideways or any text sticks out of its box. Grid columns use `minmax(0, 1fr)` (a plain `1fr` never
  shrinks below its content), the day tabs go to two rows below 720 px, and start/end and date pairs
  stack when half a column would clip the value.
- **No flash when the page comes alive** (16): a staff page is first sent as finished HTML, then
  Blazor Server takes it over. The live page used to load its data again, so the roster, attendance,
  class form and next-term pages showed *Loading…* for a moment and the students, staff and teachers
  & rooms pages showed empty lists with counts of 0. Now the prerendered page hands its data to the
  live one (`[PersistentState]`, protected with ASP.NET Core Data Protection, used once at start; a
  resumed circuit loads afresh). [`e2e/tests/prerender.spec.mjs`](e2e/tests/prerender.spec.mjs)
  watches every change from the first byte, after a full load and after an in-app navigation.
- **Focus ring** in the brand blue (6.7:1 on white, 6.2:1 on the page background; was 2.1:1).
- Already in place and now checked: labels on every control, one `h1` per page with focus moved to it
  on navigation, `aria-pressed` attendance buttons, `role="status"` / `role="alert"` notices, a live
  clash panel, `lang` on `<html>` that follows the language switch, 24 px+ targets.
- [`e2e/tests/keyboard.spec.mjs`](e2e/tests/keyboard.spec.mjs) drives those flows with the keyboard
  only and checks where the focus is after each step.

CI job *browser tests* builds the server, starts it on a fresh PostgreSQL 17 with the demo seed and a
random demo password for that run, and runs the tests in Playwright's own Docker image (Chromium →
Blazor Server → PostgreSQL). Locally:

```bash
# server: Development, demo seed, a throw-away database, Seed__DemoPassword=<pw>, on port 5081
cd e2e && npm ci && npx playwright install chromium
BASE=http://127.0.0.1:5081 DEMO_PASSWORD=<pw> npx playwright test
```

## Staff sign-in

| Sign-in (wrong password) | Signed in: name and Sign out in the header |
| --- | --- |
| ![Staff sign-in form with the wrong-password message](docs/sign-in.png) | ![Timetable header with the signed-in name and a Sign out button](docs/signed-in-header.png) |

- **Every page and every `/api` route needs a signed-in staff account** (cookie, HttpOnly,
  SameSite=Strict, Secure behind HTTPS, 10 hours sliding). Only `/login`, `/health`, the stylesheet
  / scripts and `GET /api/auth/csrf` are open. Anonymous visitors to a page go to `/login`; the API
  answers 401.
- **Passwords are stored only as ASP.NET Core Identity hashes** (PBKDF2), never in the repo.
  At least 10 characters, not the user name.
- **Roles.** *Admin* (front desk) can do everything. *Teacher* accounts belong to one teacher and
  **see and mark only the classes they teach**: `GET /api/classes` and the timetable list only their
  classes; a class, its roster and its sessions of another teacher answer 403, and so does marking
  there. Everything else (classes, rooms, students, enrolment, booking make-ups) is admin only.
  **Teacher screens:** a teacher who signs in gets *My timetable* (only their classes; a class
  opens its attendance sheet), a read-only roster and the attendance sheet where they mark present /
  late / absent. No "New class", no enrolling, withdrawing, accepting offers or booking / cancelling
  make-ups (front desk work), and another teacher's class shows "Not your class" without its
  students. The front-desk pages (students, class form) show "not for this account".

| Teacher: own timetable | Teacher: marking on a phone |
|---|---|
| ![My timetable for Teacher Aina: only her classes, no New class button](docs/teacher-timetable.png) | ![Attendance sheet on a phone as a teacher: mark buttons, no make-up booking](docs/teacher-attendance-phone.png) |

- **Guessing limits.** 5 wrong passwords in a row lock an account for 15 minutes (the row is locked
  while counting, so wrong passwords sent at once all count); while locked even the right password
  is refused. One client address gets 20 wrong sign-ins per 15 minutes (`SignIn:FailuresPerClient`,
  `SignIn:WindowMinutes`), then 429 with `Retry-After`. Wrong name, wrong password, turned-off and
  locked accounts all get the same answer.
- **Antiforgery.** Every state-changing `/api` call needs the token from `GET /api/auth/csrf` in the
  `X-CSRF-TOKEN` header (the token belongs to the signed-in user: fetch a new one after signing in;
  `POST /api/auth/sign-in` returns it). The sign-in and sign-out forms carry the usual hidden field.
- **Sessions end** when an account is turned off or its security stamp changes (checked on every
  request, and every minute for an open interactive page).
- **Accounts at start-up** (only when there are none): `Bootstrap__AdminUserName` +
  `Bootstrap__AdminPassword` create the first admin. With the demo seed, made-up accounts `admin`
  and one per demo teacher (`aina`, `boon`, `chandra`, `dewi`, `ezra`) share `Seed__DemoPassword`;
  if it is not set, a random one is generated and written to the log once.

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
- **Term roll-over** (`POST /api/classes/{id}/rollover`): continue a class into the next term in one step. The new
  class keeps the subject, teacher, room, weekday and time; the old one ends the day before the new term (its
  students, attendance and history stay). Enrolled students keep their seats, open offers and (optionally) the
  waiting list keep their queue order, students who left are skipped. Refused when the new term starts today or
  earlier, not after the first session, on or before a date with marked attendance or a booked make-up, when the
  enrolled students do not fit the new seats, when the teacher or room is taken, or when the class was already
  continued (once per class).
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

## Retiring teachers and rooms, and staff accounts

- **Retiring is refused while classes still meet** with that teacher or in that room (any class whose
  last session is today or later, or that has no end date). The answer lists those classes. Chosen over
  a warning: a retired teacher cannot sign in to mark attendance, and a retired room drops out of the
  class form, so a "warned" retirement would leave classes nobody can run. Move the classes to another
  teacher / room, or end them, then retire. Bringing back (`unretire`) is always allowed.
- **Room seats** cannot drop below the capacity of a class that still meets there.
- Retiring and seat cuts take every weekday's class-write lock (the one class saves take), so a class
  cannot be booked onto the teacher or room between the check and the save.
- **Staff accounts**: admins add a sign-in for a teacher (one per teacher, checked in full before
  anything is written), reset passwords (which clears a lock and ends open sessions) and turn accounts
  off / on. An admin cannot turn off their own account, and the last active admin cannot be turned off:
  the admin rows are locked before counting, so two admins turning each other off at once leave one.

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
  guardian behind). **Edit** corrects a student's name, school year or guardian. **Mark as left**
  (asks first) ends every waiting, offered or enrolled place, gives each freed seat to that class's
  queue and cancels open parent codes; attendance and places stay as history. A student with a
  coming make-up booking is not marked as left until the booking is cancelled (the answer names it).
  **Students who left** are listed under the table with **Bring back** (old places stay ended).

| Edit a student | Marked as left, and the list of students who left | A coming make-up booking stops it |
| --- | --- | --- |
| ![Students page with the edit card open for Alya (demo): name, school year, guardian, Save changes, Cancel and Mark as left](docs/students-edit.png) | ![Answer "Lina (demo) has left. Places ended: Form 4 Add Maths." and the Students who left list with Bring back buttons](docs/students-left.png) | ![Answer "Owen (demo) still has coming make-up bookings: Form 4 Add Maths (weekend) on 12 Dec 2026. Cancel them on the attendance page first"](docs/students-leave-blocked.png) |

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
- **Make-up guests keep their seat.** A permanent place needs a seat in every coming session, so a
  new student (or an offer from the queue) only gets a seat that is still free on the busiest
  coming session once booked make-up guests are counted; otherwise they queue. The seat comes back
  when that session has passed (the sweep picks it up) or the make-up is cancelled (offered at
  once). Seats cannot be cut below students + guests on any coming session either.

<img src="docs/roster-guest.png" alt="Roster of the weekend Add Maths class: one seat kept for a make-up guest on a coming Saturday" width="640">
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

## Attendance and make-up classes

| Attendance on a tablet: one tap per student | Booking a make-up for an absence |
| --- | --- |
| ![Attendance sheet of Form 4 Add Maths: present, late and absent buttons per student, an open make-up credit and a booked make-up](docs/attendance.png) | ![Make-up sessions of the same subject and level with free seats, each with a Book button](docs/attendance-makeup.png) |

<img src="docs/attendance-phone.png" alt="Attendance on a phone: the three buttons fill the width" width="260" align="right">

- **Attendance screen** (`/classes/{id}/attendance`, from the roster's **Attendance** button):
  opens the latest session; arrows and a date list move between sessions. Big **Present / Late /
  Absent** buttons save on every tap (a row is locked while its tap is saving, so two quick taps
  can never be saved in the wrong order). **Mark the rest present** finishes a sheet in one tap.
  A coming session shows who is expected (enrolled + make-up guests) with the buttons off.
- An absent student's row shows the credit: **Book make-up** lists the sessions of the same subject
  and level with a free seat before the credit runs out; one tap books it. A booked make-up can be
  cancelled (two taps) until it has been held.

- **Sessions**: every real meeting date of a class (its weekday, from the first to the last
  session). `GET /api/classes/{id}/sessions` lists the last 8 and the next 4, with `latest` = the
  last one on or before today (Malaysia time).
- **Attendance sheet** per session date: the students enrolled now, make-up guests booked into
  that date, and anyone already marked (history stays even after they withdraw). Staff mark
  **Present / Absent / Late**, one student per request (a tap on a tablet). Only real sessions
  that have happened (today or earlier) can be marked; marking again replaces the mark.
- **An absence earns one make-up credit**, valid for **60 days** (`MakeUp:CreditDays`). Correcting
  the mark to present or late voids the unused credit; marking absent again reopens it (still one
  credit per absence). A make-up guest who misses the make-up earns no new credit.
- **Booking a credit** into another session: same subject **and** level (e.g. Form 4 Add Maths on
  Monday → Form 4 Add Maths on Saturday, not Form 4 Physics), not a class the student already has a
  seat in, today or later and on or before the credit's last day, with a free seat on that date
  (class capacity − seats held − make-ups already booked that date). `GET /api/credits/{id}/options`
  lists up to 20 bookable sessions with seats free. A booking can be cancelled (the credit opens
  again) until the session has been held or marked; while a credit is booked, its absence cannot
  be corrected (cancel the booking first).

### How a credit is never spent twice

Booking runs in a transaction that first locks the make-up session's class row (the same
`FOR UPDATE` lock enrolment uses) and then the credit's row. Two bookings for the last make-up
seat take turns on the class lock; two bookings of the **same credit** into different sessions
take turns on the credit lock, and the second one finds it already booked. Correcting an absence
locks the missed class, then the same credit row, so it either voids the credit or is refused
because it was booked a moment earlier. No path takes two class locks or locks a credit first, so
there is no lock cycle. Tests fire 10 credits at one free seat (exactly 1 booked), one credit at 6
sessions at once (booked once), and a booking against a correction 8 times (always one clear
winner, the other a 409); removing either lock makes those tests fail. Backstops in PostgreSQL:
one credit per absence (unique), one booking per student per session (partial unique), and check
constraints (valid status and mark; a booked credit always has a class, date and time; a booking
is never before the absence; a credit never expires before it was earned).

## Roster and attendance as spreadsheets (CSV)

On a class's roster page the front desk has **Download CSV**: enrolled students (by name), open seat
offers (by deadline), then the waiting list (by position), with school year, guardian name, when they
joined and the offer deadline in Malaysia time. Headers and statuses come in the page's language
(EN / BM / 中文); the file is UTF-8 with a byte-order mark so Excel shows Malay and Chinese text
correctly. No phone numbers or ids are in it, and it is sent with `Cache-Control: no-store`.
Teachers see the roster page but get neither the link nor the file (403), because it lists guardians.

The attendance sheet of a session has **Download CSV** too (front desk only, like the roster): one line
per student in the sheet's order with the date, class, student, school year, place (enrolled or
make-up guest), the mark and when it was made (Malaysia time); no guardians, phone numbers or ids.
File name `attendance-class-{id}-{date}.csv` (the session's date); a date the class does not meet → 400.

A cell that a spreadsheet would run as a formula (one starting with `=`, `+`, `-` or `@`, also after
spaces or in full-width form, or with a tab or line break) gets a leading `'`, so a student named
`=HYPERLINK(...)` stays text ([`Csv`](src/Tuisyen.Core/Csv.cs), OWASP "CSV injection"); commas,
semicolons, quotes and line breaks are quoted (RFC 4180).

## Parent view by one-time code

The front desk issues a code for one student and hands it to the parent (on screen or on paper: this
repository sends no SMS or email). The parent types it once and sees that child's classes, coming
sessions (next 14 days, make-ups included), last 10 attendance marks and make-up credits: no other
students, no guardian details and no staff other than each class's teacher display name.

- **Format:** 16 characters of Crockford base32 (80 random bits from the system's cryptographic
  generator), shown as `ABCD-EFGH-JKMN-PQRS`; case, spaces and hyphens do not matter and `O` / `I` / `L`
  read as `0` / `1` / `1` ([`ParentCodes`](src/Tuisyen.Core/ParentCodes.cs)).
- **Never stored:** only the first 5 characters (to find the row) and a SHA-256 of the other 11 are
  kept; the check uses a constant-time comparison, and an unknown code costs the same comparison.
- **Short-lived and single use:** 1 to 72 hours (default 24); using it is one atomic database update,
  so two tries at once give one view; issuing a new code ends the old one; the front desk can revoke.
- **Same answer for every failure** (mistyped, unknown, used, revoked, expired, student left), and
  wrong codes are limited per client address (`ParentCodes:FailuresPerClient` 10 per
  `ParentCodes:WindowMinutes` 15, then 429): behind a proxy that address comes from
  `X-Forwarded-For` only when the proxy is listed (see "Behind an HTTPS reverse proxy").

## API

| Method | Path | Notes |
| --- | --- | --- |
| GET | `/api/auth/csrf` | `{ token, headerName }` (open) |
| POST | `/api/auth/sign-in` `{ userName, password }` | 200 `{ user, csrf }` + cookie; 401 (one answer for every failure); 429 + `Retry-After` |
| POST | `/api/auth/sign-out` | 204 |
| GET | `/api/auth/me` | `{ id, userName, displayName, role, teacherId }` |
| GET | `/api/subjects`, `/api/teachers`, `/api/rooms` | Lists (active only) |
| POST | `/api/subjects`, `/api/teachers` `{ name }`, `/api/rooms` `{ name, seats }` | 201; duplicate name → 409 |
| GET | `/api/classes?day=&teacherId=&roomId=&on=YYYY-MM-DD` | Filters are optional |
| GET | `/api/classes/{id}` | |
| POST | `/api/classes` | 201, 400 (`errors` per field), 409 (`clashes`) |
| PUT | `/api/classes/{id}` | Same body plus `version`; 409 when stale or clashing |
| POST | `/api/classes/check?editingId=` | `{ ok, problems, clashes }`, saves nothing |
| POST | `/api/classes/{id}/rollover` | Front desk only: continue the class into the next term, body `{ startsOn, endsOn, capacity, carryWaiting, version }`; 201 `{ class, from, enrolled, waiting, skipped }`, 400 (`errors`), 409 (stale, `clashes`, or `rolledInto` when already continued) |
| POST | `/api/classes/{id}/rollover/check` | Same body; `{ ok, problems, clashes, oldEndsOn, enrolled, waiting, skipped, rolledInto }`, saves nothing |
| GET | `/api/timetable?weekOf=YYYY-MM-DD` | `{ weekStart, rooms, days[7] }` |
| GET / POST | `/api/guardians` `{ name, phone? }` | |
| GET | `/api/classes/{id}/roster.csv` | Front desk only: the roster as CSV in the caller's language (`Accept-Language` or the language cookie) |
| GET | `/api/classes/{id}/sessions/{date}/attendance.csv` | Front desk only: one session's attendance sheet as CSV in the caller's language; 400 for a date the class does not meet |
| GET / POST | `/api/students?q=` `{ name, schoolLevel, guardianId }` | Same name under one guardian → 409 |
| PUT | `/api/students/{id}` `{ name, schoolLevel, guardianId }` | Admin: correct a student's details; 400 (`errors`), same name under one guardian → 409 |
| POST | `/api/students/{id}/deactivate` | Admin: the student left. Every waiting, offered or enrolled place ends as withdrawn (each freed seat goes to that class's queue), open parent codes are cancelled, history stays; 200 `{ student, ended, codesRevoked }`; coming make-up bookings → 409 `bookings` (cancel them first) |
| POST | `/api/students/{id}/reactivate`; GET `/api/students/left` | Admin: bring a student back (old places stay ended); the students who left |
| GET | `/api/classes/{id}/roster` | `{ capacity, seatsHeld, seatsFree, enrolled, offered, waiting, makeUpGuestSeats }` (`seatsFree` = seats a new student can take) |
| POST | `/api/classes/{id}/enrolments` `{ studentId }` | 201 `Enrolled` or `Waiting` (+ `position`); already in → 409 |
| GET | `/api/enrolments/{id}` | One place |
| POST | `/api/enrolments/{id}/accept`, `/decline`, `/withdraw` | 409 when not possible (e.g. `Offer expired`) |
| GET | `/api/classes/{id}/sessions` | `{ latest, dates }`: last 8 and next 4 session dates |
| GET | `/api/classes/{id}/sessions/{YYYY-MM-DD}` | Attendance sheet: `{ canMark, previous, next, seatsFree, students[] }`; not a session → 400 |
| PUT | `/api/classes/{id}/sessions/{date}/attendance/{studentId}` `{ mark }` | `Present` / `Absent` / `Late`; future date or not on the list → 400; booked credit → 409 |
| GET | `/api/students/{id}/credits` | Make-up credits (`Open`, `Expired`, `Booked`, `Void`) |
| GET | `/api/credits/{id}/options` | Sessions this credit can be booked into |
| POST | `/api/credits/{id}/book` `{ classId, date }`, `/api/credits/{id}/cancel` | 400 wrong course/date; 409 full, already booked, expired |
| GET | `/api/manage/teachers`, `/api/manage/rooms` | Admin: every teacher / room, retired ones too, with `comingClasses` (and `largestComingClass` for rooms) |
| PUT | `/api/teachers/{id}` `{ name }`, `/api/rooms/{id}` `{ name, seats }` | Admin: 400 when seats drop below a class that still meets there; duplicate name → 409 |
| POST | `/api/teachers/{id}/retire`, `/unretire`; `/api/rooms/{id}/retire`, `/unretire` | Admin: retiring with classes still meeting → 409 `classes` (move or end them first) |
| GET | `/api/staff` | Admin: staff accounts (`isActive`, `teacherRetired`, `isLocked`; never hashes) |
| POST | `/api/staff` `{ userName, displayName, password, teacherId }` | Admin: 201 teacher sign-in; one per teacher, unique user name → 409 |
| POST | `/api/staff/{id}/password` `{ password }` | Admin: new password, clears a lock, ends the account's sessions |
| POST | `/api/staff/{id}/disable`, `/enable` | Admin: own account or the last active admin → 409 |
| POST | `/api/students/{id}/parent-codes` `{ hours? }` | Admin: 201 `{ id, code, expiresAt }`, the code shown once (1 to 72 hours, default 24); ends the student's earlier unused code |
| GET | `/api/students/{id}/parent-codes` | Admin: the student's codes (`Active`, `Used`, `Revoked`, `Expired`; never the code) |
| POST | `/api/parent-codes/{id}/revoke` | Admin: 204 (a used or expired code stays as it is) |
| POST | `/api/parent/view` `{ code }` | Open (antiforgery header): one child's summary, once; every failure → the same 404; 429 + `Retry-After` |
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

Seed__DemoPassword='pick-a-demo-password' dotnet run --project src/Tuisyen.Api   # open http://localhost:5080
```

Sign in as `admin` (front desk) or a teacher (`aina`, `boon`, ...) with that password. Without
`Seed__DemoPassword` the app makes a random one and prints it in the log. With curl:

```bash
TOKEN=$(curl -s -c jar http://localhost:5080/api/auth/csrf | jq -r .token)
CSRF=$(curl -s -b jar -c jar -H "X-CSRF-TOKEN: $TOKEN" -H 'Content-Type: application/json' \
  -d '{"userName":"admin","password":"pick-a-demo-password"}' http://localhost:5080/api/auth/sign-in | jq -r .csrf.token)
curl -s -b jar http://localhost:5080/api/timetable
```

In Development the app applies migrations and adds the synthetic demo centre (4 rooms, 5 teachers,
14 classes, 16 students, one full class with an open offer and a waiting list, last Monday's Form 4 Add Maths
marked with two absences: one open make-up credit, one booked into the weekend class) to an **empty** database. Elsewhere both are off (`Database:MigrateOnStartup`,
`Seed:Demo`) and the connection string comes from `ConnectionStrings__Tuisyen`.

## Run with Docker

Needs only Docker (with Compose v2). [`compose.yaml`](compose.yaml) starts PostgreSQL 17 and the
staff app ([`Dockerfile`](Dockerfile): multi-stage .NET 10 build, runs as the image's non-root `app`
user), applies the migrations and adds the synthetic demo centre. Both passwords come from your
environment; nothing secret is in the repository and there is no `.env` file to copy:

```bash
export TUISYEN_DB_PASSWORD=$(openssl rand -hex 16)    # database password (letters and digits)
export TUISYEN_DEMO_PASSWORD=$(openssl rand -hex 12)  # password of the demo staff accounts
echo "demo password: $TUISYEN_DEMO_PASSWORD"
docker compose up -d --build                          # open http://127.0.0.1:8080
```

Sign in as `admin` (front desk) or a teacher (`aina`, `boon`, ...) with the demo password.
`docker compose` refuses to start if either variable is missing.

- The app listens on **127.0.0.1 only** (port `TUISYEN_PORT`, default 8080); the database has no
  published port at all. To open it to a network, put an HTTPS reverse proxy in front (below).
- Data lives in the `pgdata` volume, and the keys that protect sign-in cookies in the `keys` volume,
  so `docker compose up -d --force-recreate app` keeps both the data and who is signed in.
- The demo accounts are made once, on an empty database: a later change of `TUISYEN_DEMO_PASSWORD`
  does not change them (reset passwords on the Staff accounts page, or start again below).
- Stop: `docker compose down`. Start again from nothing: `docker compose down --volumes`.
- Smoke test of a running stack (health, sign-in page in EN / BM, wrong password refused, admin
  signs in, seeded classes, the timetable with Malay day names):
  `BASE=http://127.0.0.1:8080 DEMO_PASSWORD="$TUISYEN_DEMO_PASSWORD" tools/compose-smoke.sh`
  ([`tools/compose-smoke.sh`](tools/compose-smoke.sh), needs curl and jq).

### Behind an HTTPS reverse proxy

The proxy (Caddy, nginx, Traefik, ...) ends HTTPS and passes requests to `http://127.0.0.1:8080`.
The app then needs two facts from the proxy's `X-Forwarded-For` (who the visitor is: the sign-in
limit counts wrong passwords per visitor address) and `X-Forwarded-Proto` (the visitor used HTTPS:
the sign-in cookie is marked `Secure`).

- **Off by default.** With no proxy listed the app reads no `X-Forwarded-*` header at all, so a
  visitor cannot fake another address to dodge the sign-in limit, or fake HTTPS.
- Turn it on by listing **only** the proxy: `TUISYEN_PROXY_NETWORK` in Docker Compose (the network
  the proxy's requests come from, as the container sees them; for a proxy on the same computer that
  is the compose network's gateway, see `docker network inspect tuisyen_default`), or in any other
  setup the settings `ReverseProxy:KnownProxies` (addresses) and `ReverseProxy:KnownNetworks` (CIDR
  networks), e.g. `ReverseProxy__KnownProxies__0=10.0.0.5`. Loopback is not trusted unless listed.
  A network of `/0` (everyone), a host name or a malformed entry stops the app at start.
- Only the last hop the proxy adds is believed (`ReverseProxy:ForwardLimit`, default 1), so a
  visitor who sends their own `X-Forwarded-For` cannot choose the address that is counted.
- Outside Development every HTTPS answer carries `Strict-Transport-Security: max-age=31536000`
  (one year; no `includeSubDomains`, no preload). Plain-HTTP answers never carry it.

```bash
export TUISYEN_PROXY_NETWORK=172.16.0.0/12   # example: Docker's private range; use your proxy's own
docker compose up -d app
```

The CI smoke job checks both sides: with no proxy listed a forged `X-Forwarded-Proto: https` gets
no HSTS; with `TUISYEN_PROXY_NETWORK` set it does.

## Tests

```bash
export TUISYEN_TEST_DB="Host=localhost;Port=5432;Username=tuisyen;Password=tuisyen-local-dev"
dotnet test
```

- `Tuisyen.Core.Tests` (no database): clash rule cases, house rules, and **randomised tests with
  fixed seeds** that compare the rule against a slow oracle walking real dates minute by minute,
  check symmetry, and add 300 random classes one by one (keeping only clash-free ones) to prove the
  result never double-books; the make-up rules (each refusal on its own, the last day, the
  mark → credit table) and session dates against a day-by-day oracle.
- `Tuisyen.Api.Tests`: the real app on a fresh PostgreSQL database per test class (migrations
  applied): HTTP behaviour, validation, edits and versions, the timetable, the demo seed, the
  12-way race for one slot, the exclusion constraints hit directly with EF Core, and the Blazor
  pages as served HTML (grid placement, empty days, highlight after save, form prefill, edit form,
  the attendance sheet: marks pressed, credit shown, latest session, future and impossible dates),
  enrolment and offers with a hand-moved clock (48 h deadline to the second), the background sweep,
  races for the last seat / the same student / a seat cut, unreadable bodies, and rows corrupted
  by hand around the API; attendance and make-up credits (earn, void, reopen, book, cancel,
  expire on the last day), races for the last make-up seat / one credit into six sessions / a
  booking against a correction, unknown marks (`"Sick"`, `7`, null) and impossible dates.
- Sign-in tests: every protected route answers 401 when signed out (a valid antiforgery token is
  not a sign-in) and pages redirect to `/login`; hashes not passwords in the table; the same answer
  for wrong name / wrong password; lockout after 5 and its end after 15 minutes (moved clock); 8
  wrong passwords at once all counted (row lock); the per-client limit with `Retry-After`; writes
  refused without the header or with the token from before sign-in; a stamp change or a turned-off
  account ends existing sessions; sign-out and session expiry; a teacher sees / marks only their
  own classes and gets 403 for another teacher's class (nothing written) and for every front-desk
  write; front-desk pages send a teacher to "not for this account"; a teacher's served pages show
  only their timetable (no "New class"), a roster without enrol / withdraw / edit, a sheet without
  "Book make-up", and "Not your class" (no student names) for another teacher's class; the sign-in form returns only
  to local pages (`//evil.example`, `/\evil.example` and absolute URLs go to `/`); the sign-out form
  needs its antiforgery field; bootstrap admin + demo accounts on a fresh database.
- `Tuisyen.Demo.Tests` (no browser, no database): the browser demo's admin rules on its seed with an
  injected date – retire refused while a class meets (today's session counts; the next day it does
  not), the room seat floor (rename not applied either), all field problems at once with nothing
  written, one sign-in per teacher, self / last-admin refusals, typed passwords never stored, and the
  saved `localStorage` shape round-tripping; students: edit rules and the duplicate check, leaving ends places,
  settles each class and cancels parent codes, refused while a make-up booking is coming, no parent code / summary
  / roll-over for a student who left, and an older saved copy reading every student as active.
- Language tests (`LocalizationTests`): every key in all three resource files with the same `{n}`
  placeholders (and actually translated: no English left in BM, Chinese characters in every 中文
  string); every key the code asks for exists; every `Tuisyen.Core` rule message has a translation
  (fixed sentences, and the "would never meet" sentence by pattern with its dates re-formatted);
  the culture cookie and `Accept-Language` pick the page language; the switcher needs its
  antiforgery field, refuses unknown languages, sets an HttpOnly SameSite=Lax cookie and returns
  only to local pages; signed-in pages and API / service messages come back in BM and 中文 with
  culture dates.
- Browser tests ([`e2e/`](e2e), Playwright + axe-core, in CI): see
  [Accessibility](#accessibility-wcag-22-aa-and-browser-tests).
- The `tools/ui-check*.mjs` scripts sign in through the real form first ([`tools/sign-in.mjs`](tools/sign-in.mjs));
  run the app with `Seed__DemoPassword` and pass the same value as `DEMO_PASSWORD`.
- [`tools/ui-check-sign-in.mjs`](tools/ui-check-sign-in.mjs): a staff page while signed out → the
  sign-in form, wrong password message, admin header with Sign out, signing out, the teacher `aina`
  kept out of front-desk pages and seeing only her 5 classes in the API. No console errors.
- [`tools/ui-check-admin.mjs`](tools/ui-check-admin.mjs) (changes data: use a throw-away database):
  retiring a busy teacher refused with class links, add / retire / bring back / rename a teacher, a
  seat cut refused, add a teacher's sign-in (weak password first), that teacher signs in, turned off
  → signed out, turned on, password reset → new password works; no "Turn off" on your own row; both
  pages at 390 px without sideways scrolling and every nav link on screen at 390 / 768 px; `aina`
  kept out. No console errors.
- [`tools/ui-check-teacher.mjs`](tools/ui-check-teacher.mjs): signed in as `aina`: own timetable
  blocks open attendance, marking a student present, no make-up booking, read-only roster, another
  teacher's class and the front-desk pages refused, the sheet on a 390 px phone without sideways
  scrolling. No console errors.
- [`tools/ui-check-attendance.mjs`](tools/ui-check-attendance.mjs): headless Chromium on a tablet
  viewport against the seed: the latest session opens with its marks, book Marcus's open credit
  into the first offered session, two quick taps on one row (the last one wins: present, credit
  voided), "Mark the rest present" on the previous session, a coming session (all buttons off), a
  date the class does not meet. No console errors.
- [`tools/ui-check-guest-seats.mjs`](tools/ui-check-guest-seats.mjs): the seeded weekend class
  with a make-up guest booked on the coming Saturday: the roster says one seat is kept for the
  guest. No console errors.
- [`tools/ui-check-roster.mjs`](tools/ui-check-roster.mjs): headless Chromium on the seeded full
  class: enrol into the full class (→ position 4), accept the open offer, withdraw a student (two
  clicks) → the seat is offered to the first in the queue with a 48-hour deadline; then add a
  student with a new guardian (a missing name is caught first). No console errors.
- [`tools/ui-check-i18n.mjs`](tools/ui-check-i18n.mjs): for EN, BM and 中文: switch on the sign-in
  page, sign in, timetable / teachers and rooms / staff accounts at 1280 and 390 px (page language,
  headings, a refused retire answered in that language, no sideways scrolling, header controls on
  screen), the class form (a class's edit page says it fits; a new class in the same room and time
  shows the live clash panel and a field error in that language; never saved), the roster and
  attendance of a class (headings, mark buttons, no English left; "Book make-up" opens the session
  choices in that language), the students page (an empty Add student shows translated field errors),
  a teacher's own timetable and attendance sheet and "not for this account"; a `zh-CN` browser gets Chinese.
  No console errors. Takes the language screenshots above.
- [`tools/ui-check.mjs`](tools/ui-check.mjs): headless-Chromium walk-through of the interactive
  form against a running Development app (fill in a clashing class → 2 clashes listed and Save
  disabled → move it to a free slot → "Fits" → save → highlighted on the timetable; no console
  errors). It also takes the screenshots above.

CI (GitHub Actions) runs format check, a warnings-as-errors build, a migrations-match-model check
and all tests against PostgreSQL 17; the browser tests; and a Docker job that builds and starts
`compose.yaml` with random passwords, checks the app is not root, the database is not published
and the app is on 127.0.0.1 only, runs `tools/compose-smoke.sh` (including a recreate of the app
container that must keep the sign-in), checks neither password is in the container logs, and
ends with `docker compose down --volumes`.

## Project layout

```
src/Tuisyen.Core      rules: WeeklySlot, DateSpan, ClashChecker, SlotRules, WaitingList, MakeUp (no dependencies)
src/Tuisyen.Api       minimal API, Blazor pages (Components/), EF Core model + migrations, demo seed
src/Tuisyen.Demo      browser-only demo: Blazor WebAssembly, Tuisyen.Core rules, localStorage (never part of the server)
tests/...             xUnit v3 tests for Core, Api (incl. DemoIsolationTests) and the demo's admin rules
e2e/                  Playwright + axe-core browser tests against a running server (CI job "browser tests")
Dockerfile            server image (src/Tuisyen.Api + Core only, non-root); compose.yaml adds PostgreSQL 17
```

## Roadmap

1. ✅ Backend: classes, clash rules, timetable, migrations, demo data.
2. ✅ Blazor staff UI: weekly timetable grid (rooms × time), class form with live clash check.
   Editing teachers and rooms: ✅ (7a / 7b).
3. Students and guardians (synthetic), enrolment with capacity, **waiting list with timed offers**
   when a seat frees up, race-safe for the last seat. ✅ API (3a) and roster / students screens (3b).
4. Attendance per session (present / absent / late) and make-up class credits, race-safe:
   ✅ API (4a) and the tablet attendance screen with make-up booking (4b).
5. Staff sign-in with admin / teacher roles: ✅ backend, API rules and sign-in page (5a), teacher
   screens for their own classes (5b).
6. ✅ Browser-only demo (Blazor WebAssembly + Core rules + localStorage) on Cloudflare; a retired
   teacher's account no longer signs in.
7. Admin management: ✅ API (7a) for editing / retiring teachers and rooms and for staff accounts
   (add a teacher's sign-in, reset a password, turn off / on), the Blazor screens (7b), and the same
   screens in the browser demo (7c).
8. EN / BM / 简体中文: ✅ first slice (8a: framework, switcher, header, sign-in, timetable, admin
   screens, their server messages; 8b-1: class form and clash check; 8b-2: roster, students,
   attendance and their messages; 8c-1 / 8c-2: the browser demo, every page).
9. Accessibility: ✅ axe-core (WCAG 2.2 AA) on every staff page and keyboard-focus checks in a real
   browser in CI, focus kept after in-place changes, 320 px reflow, contrast fixes (9a); field
   errors tied to their inputs with `aria-invalid` / `aria-describedby` (9b); no sideways scrolling
   or clipped text at any width from 320 to 1280 px in all three languages (9c).
10. ✅ Docker Compose (app + PostgreSQL 17) with a smoke test in CI.
11. ✅ Class roster as CSV for the front desk (EN / BM / 中文, formulas defused).
12. ✅ Session attendance sheet as CSV for the front desk (same rules).
13. Behind an HTTPS reverse proxy: ✅ forwarded headers from listed proxies only, HSTS (13a).
    Parent view by one-time code: ✅ API (13b), Students-page code card and the public `/parent`
    page in EN / BM / 中文 with axe checks (13c). Browser demo: ✅ (14).
15. ✅ Term roll-over: continue a class into the next term with its students and queue (API, admin page,
    browser demo).
16. ✅ No *Loading…* flash when a prerendered page comes alive (`[PersistentState]`).
17. Students: correct details, mark as left, bring back: ✅ API (17a), Students page in EN / BM / 中文 (17b), browser demo (17c).

Out of scope: fees and payments, real SMS / WhatsApp / email sending, real student data.

## License

[MIT](LICENSE)
