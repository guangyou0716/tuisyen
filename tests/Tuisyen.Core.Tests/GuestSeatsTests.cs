using Tuisyen.Core;

namespace Tuisyen.Core.Tests;

/// <summary>Make-up guests already booked take seats away from new permanent places on their date.</summary>
public class GuestSeatsTests
{
    private static readonly DateOnly Today = new(2027, 1, 20);

    [Fact]
    public void No_bookings_take_no_seats() => Assert.Equal(0, MakeUp.GuestSeats([], Today));

    [Fact]
    public void The_busiest_coming_session_counts()
    {
        DateOnly[] booked = [Today.AddDays(7), Today.AddDays(14), Today.AddDays(14), Today.AddDays(21)];
        Assert.Equal(2, MakeUp.GuestSeats(booked, Today));
    }

    [Fact]
    public void Past_sessions_do_not_count_but_today_does()
    {
        DateOnly[] booked = [Today.AddDays(-7), Today.AddDays(-7), Today.AddDays(-7), Today];
        Assert.Equal(1, MakeUp.GuestSeats(booked, Today));
        Assert.Equal(0, MakeUp.GuestSeats(booked, Today.AddDays(1)));
    }

    [Theory]
    [InlineData(10, 0, 10)]
    [InlineData(10, 3, 7)]
    [InlineData(2, 5, 0)]
    [InlineData(4, -1, 4)]
    public void Permanent_seats_never_go_negative(int capacity, int guests, int expected) =>
        Assert.Equal(expected, MakeUp.PermanentSeats(capacity, guests));

    /// <summary>
    /// Property: if every permanent place fits into <see cref="MakeUp.PermanentSeats"/>, then no coming session
    /// is over capacity, whatever the bookings are. Fixed seeds so a failure repeats.
    /// </summary>
    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    public void Places_that_fit_never_overfill_any_coming_session(int seed)
    {
        var rng = new Random(seed);
        for (var round = 0; round < 500; round++)
        {
            var capacity = rng.Next(1, 15);
            var booked = Enumerable.Range(0, rng.Next(0, 12)).Select(_ => Today.AddDays(7 * rng.Next(-3, 6))).ToList();
            var permanent = MakeUp.PermanentSeats(capacity, MakeUp.GuestSeats(booked, Today));
            var held = rng.Next(0, permanent + 1);
            foreach (var date in booked.Where(d => d >= Today).Distinct())
            {
                var guests = booked.Count(d => d == date);
                // Guests may already exceed capacity only if they were booked over it; permanent places never add to that.
                Assert.True(held + guests <= Math.Max(capacity, guests), $"seed {seed} round {round}: {held} + {guests} > {capacity} on {date}");
            }

            // And the rule is tight: one more permanent place would overfill the busiest date (when it has room at all).
            if (permanent > 0 && booked.Any(d => d >= Today))
            {
                var busiest = booked.Where(d => d >= Today).GroupBy(d => d).Max(g => g.Count());
                Assert.Equal(capacity, permanent + busiest);
            }
        }
    }
}
