using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Tuisyen.Api.Classes;
using Tuisyen.Api.Enrolments;
using Tuisyen.Core;
using static Tuisyen.Api.Tests.SessionKit;

namespace Tuisyen.Api.Tests;

/// <summary>
/// A make-up guest already booked into a coming session keeps that seat: a new permanent student (or an offer
/// from the waiting list) only gets a seat that is free on every coming session, otherwise they queue until the
/// guest's session has passed or the booking is cancelled. Clock: Wednesday 20 Jan 2027, 10:00 MYT.
/// </summary>
public sealed class MakeUpGuestSeatTests(ApiFixture app) : IClassFixture<ApiFixture>
{
    /// <summary>A Wednesday class with <paramref name="capacity"/> seats, <paramref name="enrolled"/> students and one guest booked on 27 Jan.</summary>
    private static async Task<(ClassView Wednesday, ClassView Monday, int CreditId)> GuestBookedAsync(SessionKit k, int capacity, int enrolled)
    {
        var monday = await k.ClassAsync(DayOfWeek.Monday, capacity: 10);
        var wednesday = await k.ClassAsync(DayOfWeek.Wednesday, capacity: capacity);
        for (var i = 0; i < enrolled; i++)
        {
            await k.EnrolledStudentAsync(wednesday.Id);
        }

        var credit = await k.CreditAsync(monday.Id, (await k.EnrolledStudentAsync(monday.Id)).Id);
        using var res = await k.BookAsync(credit.Id, wednesday.Id, Jan27);
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        return (wednesday, monday, credit.Id);
    }

    [Fact]
    public async Task A_new_student_queues_instead_of_taking_a_seat_a_guest_holds()
    {
        using var k = await NewAsync(app);
        var (wednesday, _, _) = await GuestBookedAsync(k, capacity: 3, enrolled: 2);

        var before = await k.Kit.RosterAsync(wednesday.Id);
        Assert.Equal((2, 0, 1), (before.SeatsHeld, before.SeatsFree, before.MakeUpGuestSeats));

        var place = await k.Kit.EnrolAsync(wednesday.Id, (await k.Kit.NewStudentAsync()).Id);

        Assert.Equal(EnrolmentStatus.Waiting, place.Status); // was Enrolled: 27 Jan then had 4 students for 3 seats
        Assert.Equal(1, place.Position);
        var sheet = await k.SheetAsync(wednesday.Id, Jan27);
        Assert.Equal((2, 1, 0), (sheet.SeatsHeld, sheet.MakeUpsBooked, sheet.SeatsFree));
    }

    [Fact]
    public async Task A_seat_free_on_every_coming_session_is_still_given_straight_away()
    {
        using var k = await NewAsync(app);
        var (wednesday, _, _) = await GuestBookedAsync(k, capacity: 4, enrolled: 2);

        var place = await k.Kit.EnrolAsync(wednesday.Id, (await k.Kit.NewStudentAsync()).Id);

        Assert.Equal(EnrolmentStatus.Enrolled, place.Status);
        var sheet = await k.SheetAsync(wednesday.Id, Jan27);
        Assert.Equal((3, 1, 0), (sheet.SeatsHeld, sheet.MakeUpsBooked, sheet.SeatsFree));
    }

    [Fact]
    public async Task Cancelling_the_make_up_offers_the_seat_to_the_queue_at_once()
    {
        using var k = await NewAsync(app);
        var (wednesday, _, creditId) = await GuestBookedAsync(k, capacity: 3, enrolled: 2);
        var waiting = await k.Kit.EnrolAsync(wednesday.Id, (await k.Kit.NewStudentAsync()).Id);
        Assert.Equal(EnrolmentStatus.Waiting, waiting.Status);

        using (var res = await k.Client.PostAsync(new Uri($"/api/credits/{creditId}/cancel", UriKind.Relative), null))
        {
            Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        }

        await using var db = app.NewDb();
        var row = await db.Enrolments.SingleAsync(e => e.Id == waiting.Id);
        Assert.Equal(EnrolmentStatus.Offered, row.Status);
        Assert.Equal(k.Clock.Now.AddHours(48), row.OfferExpiresAt);
    }

    [Fact]
    public async Task Once_the_guest_session_has_passed_the_sweep_offers_the_seat()
    {
        using var k = await NewAsync(app);
        var (wednesday, _, _) = await GuestBookedAsync(k, capacity: 3, enrolled: 2);
        var waiting = await k.Kit.EnrolAsync(wednesday.Id, (await k.Kit.NewStudentAsync()).Id);

        using var host = EnrolmentKit.WithClock(app, k.Clock);
        await using (var scope = host.Services.CreateAsyncScope())
        {
            var svc = scope.ServiceProvider.GetRequiredService<EnrolmentService>();
            k.Clock.Advance(TimeSpan.FromDays(7)); // Wed 27 Jan, the guest's day: still held
            await svc.SettleDueOffersAsync(default);
            await using (var db = app.NewDb())
            {
                Assert.Equal(EnrolmentStatus.Waiting, (await db.Enrolments.SingleAsync(e => e.Id == waiting.Id)).Status);
            }

            k.Clock.Advance(TimeSpan.FromDays(1)); // Thu 28 Jan: the session is over
            Assert.True(await svc.SettleDueOffersAsync(default) >= 1);
        }

        await using var after = app.NewDb();
        Assert.Equal(EnrolmentStatus.Offered, (await after.Enrolments.SingleAsync(e => e.Id == waiting.Id)).Status);
    }

    [Fact]
    public async Task A_capacity_cut_that_would_leave_a_guest_without_a_seat_is_refused()
    {
        using var k = await NewAsync(app);
        var (wednesday, _, _) = await GuestBookedAsync(k, capacity: 4, enrolled: 2);
        ClassInput Edit(int capacity) => new(wednesday.Name, wednesday.Level, wednesday.Subject.Id, wednesday.Teacher.Id, wednesday.Room.Id,
            wednesday.Day, wednesday.Start, wednesday.End, capacity, wednesday.StartsOn, wednesday.EndsOn, wednesday.Version);

        using (var res = await k.Client.PutAsJsonAsync($"/api/classes/{wednesday.Id}", Edit(2), ApiFixture.Json))
        {
            Assert.Equal(HttpStatusCode.BadRequest, res.StatusCode);
            var message = (await res.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("errors").GetProperty("capacity")[0].GetString();
            Assert.Contains("make-up guest", message, StringComparison.Ordinal);
            Assert.Contains("at least 3", message, StringComparison.Ordinal);
        }

        using (var ok = await k.Client.PutAsJsonAsync($"/api/classes/{wednesday.Id}", Edit(3), ApiFixture.Json))
        {
            Assert.Equal(HttpStatusCode.OK, ok.StatusCode);
        }

        Assert.Equal(0, (await k.SheetAsync(wednesday.Id, Jan27)).SeatsFree);
    }

    /// <summary>
    /// Guests booking and new students enrolling at the same moment, for the last seat on 27 Jan. Both take the
    /// class row lock, so the seats are shared out exactly once: never more people than seats on that date.
    /// </summary>
    [Fact]
    public async Task Guests_and_new_students_racing_for_the_last_seats_never_overfill_a_session()
    {
        using var k = await NewAsync(app);
        var monday = await k.ClassAsync(DayOfWeek.Monday, capacity: 12);
        var wednesday = await k.ClassAsync(DayOfWeek.Wednesday, capacity: 4);
        await k.EnrolledStudentAsync(wednesday.Id);
        await k.EnrolledStudentAsync(wednesday.Id);
        var credits = new List<int>();
        var newcomers = new List<int>();
        for (var i = 0; i < 7; i++)
        {
            credits.Add((await k.CreditAsync(monday.Id, (await k.EnrolledStudentAsync(monday.Id)).Id)).Id);
            newcomers.Add((await k.Kit.NewStudentAsync()).Id);
        }

        // One guest is already booked, so one seat is left on 27 Jan (but two for weeks without guests).
        using (var first = await k.BookAsync(credits[6], wednesday.Id, Jan27))
        {
            Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        }

        var codes = await AllAtOnceAsync(12, async i =>
        {
            using var res = i % 2 == 0
                ? await k.BookAsync(credits[i / 2], wednesday.Id, Jan27)
                : await k.Client.PostAsJsonAsync($"/api/classes/{wednesday.Id}/enrolments", new EnrolInput(newcomers[i / 2]), ApiFixture.Json);
            return res.StatusCode;
        });

        Assert.DoesNotContain(codes, c => c == HttpStatusCode.InternalServerError);
        var sheet = await k.SheetAsync(wednesday.Id, Jan27);
        Assert.Equal(4, sheet.SeatsHeld + sheet.MakeUpsBooked); // every seat used, none twice
        Assert.Equal(0, sheet.SeatsFree);
        var roster = await k.Kit.RosterAsync(wednesday.Id);
        Assert.Equal(6, roster.Enrolled.Count - 2 + roster.Waiting.Count); // every newcomer is either seated or queued
        Assert.Equal(sheet.MakeUpsBooked, roster.MakeUpGuestSeats);
    }
}
