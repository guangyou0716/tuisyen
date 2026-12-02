using Tuisyen.Core;
using static Tuisyen.Core.EnrolmentStatus;

namespace Tuisyen.Core.Tests;

public class WaitingListTests
{
    private static readonly DateTimeOffset T0 = new(2027, 1, 4, 8, 0, 0, TimeSpan.Zero);
    private static readonly TimeSpan Day2 = TimeSpan.FromHours(48);

    private static Place P(int id, EnrolmentStatus s, int joinedMinute = 0, DateTimeOffset? expires = null) =>
        new(id, s, T0.AddMinutes(joinedMinute == 0 ? id : joinedMinute), expires);

    [Fact]
    public void Free_seat_goes_to_the_first_in_the_queue_with_a_timed_offer()
    {
        var places = new[] { P(1, Enrolled), P(2, Waiting, 30), P(3, Waiting, 20) };

        var changes = WaitingList.Settle(2, places, T0, Day2);

        Assert.Equal([new PlaceChange(3, Offered, T0 + Day2)], changes);
    }

    [Fact]
    public void Full_class_changes_nothing()
    {
        var places = new[] { P(1, Enrolled), P(2, Offered, expires: T0.AddHours(1)), P(3, Waiting) };

        Assert.Empty(WaitingList.Settle(2, places, T0, Day2));
    }

    [Fact]
    public void Expired_offer_moves_on_to_the_next_student_with_a_fresh_full_offer()
    {
        var places = new[] { P(1, Enrolled), P(2, Offered, expires: T0), P(3, Waiting), P(4, Waiting) };
        var late = T0.AddHours(5); // the sweep ran late

        var changes = WaitingList.Settle(2, places, late, Day2);

        Assert.Equal([new PlaceChange(2, Expired, null), new PlaceChange(3, Offered, late + Day2)], changes);
    }

    [Fact]
    public void Offer_is_still_open_one_tick_before_it_expires()
    {
        var places = new[] { P(1, Offered, expires: T0.AddTicks(1)), P(2, Waiting) };

        Assert.Empty(WaitingList.Settle(1, places, T0, Day2));
    }

    [Fact]
    public void Offer_without_an_expiry_counts_as_expired_rather_than_holding_a_seat_forever()
    {
        // Only reachable through bad data (the database has a check constraint against it).
        var places = new[] { P(1, Offered, expires: null), P(2, Waiting) };

        var changes = WaitingList.Settle(1, places, T0, Day2);

        Assert.Equal([new PlaceChange(1, Expired, null), new PlaceChange(2, Offered, T0 + Day2)], changes);
    }

    [Fact]
    public void Seats_held_beyond_a_cut_capacity_are_kept_and_nobody_new_is_offered()
    {
        var places = new[] { P(1, Enrolled), P(2, Enrolled), P(3, Enrolled), P(4, Waiting) };

        Assert.Empty(WaitingList.Settle(2, places, T0, Day2));
        Assert.Equal(0, WaitingList.FreeSeats(2, places));
    }

    [Fact]
    public void Ended_places_are_ignored()
    {
        var places = new[] { P(1, Withdrawn), P(2, Declined), P(3, Expired), P(4, Waiting) };

        Assert.Equal([new PlaceChange(4, Offered, T0 + Day2)], WaitingList.Settle(1, places, T0, Day2));
    }

    [Fact]
    public void New_student_gets_a_seat_only_when_one_is_free_and_nobody_waits()
    {
        Assert.Equal(Enrolled, WaitingList.Join(2, [P(1, Enrolled)]));
        Assert.Equal(Waiting, WaitingList.Join(1, [P(1, Enrolled)]));
        Assert.Equal(Enrolled, WaitingList.Join(2, [P(1, Offered, expires: T0.AddDays(1))]));
        Assert.Equal(Waiting, WaitingList.Join(1, [P(1, Offered, expires: T0.AddDays(1))]));
        Assert.Equal(Waiting, WaitingList.Join(3, [P(1, Enrolled), P(2, Waiting)]));
    }

    [Theory]
    [InlineData(Offered, Enrolled, true)]
    [InlineData(Offered, Declined, true)]
    [InlineData(Waiting, Withdrawn, true)]
    [InlineData(Enrolled, Withdrawn, true)]
    [InlineData(Offered, Withdrawn, true)]
    [InlineData(Waiting, Enrolled, false)]
    [InlineData(Enrolled, Declined, false)]
    [InlineData(Expired, Enrolled, false)]
    [InlineData(Withdrawn, Withdrawn, false)]
    [InlineData(Declined, Enrolled, false)]
    public void Allowed_moves(EnrolmentStatus from, EnrolmentStatus to, bool allowed) =>
        Assert.Equal(allowed, WaitingList.CanMove(from, to));

    [Fact]
    public void Offer_length_must_be_positive() =>
        Assert.Throws<ArgumentOutOfRangeException>(() => WaitingList.Settle(1, [], T0, TimeSpan.Zero));
}
