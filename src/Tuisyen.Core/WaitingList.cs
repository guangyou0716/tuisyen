namespace Tuisyen.Core;

/// <summary>Where a student stands in one class.</summary>
public enum EnrolmentStatus
{
    /// <summary>In the queue for a seat.</summary>
    Waiting,

    /// <summary>A seat is held for them until the offer expires; they accept or decline.</summary>
    Offered,

    /// <summary>Has a seat.</summary>
    Enrolled,

    /// <summary>Left the class or the queue (ended).</summary>
    Withdrawn,

    /// <summary>Said no to an offer (ended).</summary>
    Declined,

    /// <summary>Did not answer an offer in time (ended).</summary>
    Expired,
}

/// <summary>One live (waiting, offered or enrolled) place in a class.</summary>
public sealed record Place(int Id, EnrolmentStatus Status, DateTimeOffset JoinedAt, DateTimeOffset? OfferExpiresAt);

/// <summary>A status change that <see cref="WaitingList.Settle"/> asks the caller to save.</summary>
public sealed record PlaceChange(int Id, EnrolmentStatus To, DateTimeOffset? OfferExpiresAt);

/// <summary>
/// The seat rules for one class, with no database: enrolled students and open offers hold seats;
/// when a seat is free the first student in the queue gets a timed offer; an offer not answered in
/// time expires and the seat moves on to the next student. Nobody jumps the queue: a new student
/// only gets a seat straight away when nobody is waiting.
/// </summary>
public static class WaitingList
{
    public static bool IsLive(EnrolmentStatus status) =>
        status is EnrolmentStatus.Waiting or EnrolmentStatus.Offered or EnrolmentStatus.Enrolled;

    public static bool HoldsSeat(EnrolmentStatus status) =>
        status is EnrolmentStatus.Offered or EnrolmentStatus.Enrolled;

    /// <summary>Queue order: who joined first (ties broken by id, which the database hands out in order).</summary>
    public static IEnumerable<Place> InQueueOrder(IEnumerable<Place> places) =>
        places.OrderBy(p => p.JoinedAt).ThenBy(p => p.Id);

    /// <summary>
    /// What must change so the class is in a settled state at <paramref name="now"/>:
    /// offers due at or before now expire, then free seats are offered to the queue in order.
    /// An offer lasts <paramref name="offerFor"/> from now (not from when the seat was freed), so a
    /// late sweep never hands out an offer that is already almost over.
    /// Seats held beyond <paramref name="capacity"/> (capacity cut by hand) are never taken away.
    /// </summary>
    public static IReadOnlyList<PlaceChange> Settle(int capacity, IEnumerable<Place> places, DateTimeOffset now, TimeSpan offerFor)
    {
        ArgumentNullException.ThrowIfNull(places);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(offerFor.Ticks, nameof(offerFor));

        var live = places.Where(p => IsLive(p.Status)).ToList();
        var changes = new List<PlaceChange>();

        var expired = live.Where(p => p.Status == EnrolmentStatus.Offered && (p.OfferExpiresAt is null || p.OfferExpiresAt <= now)).ToList();
        changes.AddRange(expired.Select(p => new PlaceChange(p.Id, EnrolmentStatus.Expired, null)));

        var held = live.Count(p => HoldsSeat(p.Status)) - expired.Count;
        var free = Math.Max(0, capacity - held);
        changes.AddRange(InQueueOrder(live.Where(p => p.Status == EnrolmentStatus.Waiting))
            .Take(free)
            .Select(p => new PlaceChange(p.Id, EnrolmentStatus.Offered, now + offerFor)));
        return changes;
    }

    /// <summary>Free seats in a settled class (never negative).</summary>
    public static int FreeSeats(int capacity, IEnumerable<Place> places) =>
        Math.Max(0, capacity - places.Count(p => HoldsSeat(p.Status)));

    /// <summary>
    /// The status a new student gets in a settled class: a seat when one is free (in a settled class
    /// that means nobody is waiting), otherwise the end of the queue.
    /// </summary>
    public static EnrolmentStatus Join(int capacity, IEnumerable<Place> settledPlaces)
    {
        ArgumentNullException.ThrowIfNull(settledPlaces);
        var live = settledPlaces.Where(p => IsLive(p.Status)).ToList();
        return FreeSeats(capacity, live) > 0 && live.All(p => p.Status != EnrolmentStatus.Waiting)
            ? EnrolmentStatus.Enrolled
            : EnrolmentStatus.Waiting;
    }

    /// <summary>Which moves a student (or staff for them) may make from <paramref name="from"/>.</summary>
    public static bool CanMove(EnrolmentStatus from, EnrolmentStatus to) => (from, to) switch
    {
        (EnrolmentStatus.Offered, EnrolmentStatus.Enrolled) => true,
        (EnrolmentStatus.Offered, EnrolmentStatus.Declined) => true,
        (EnrolmentStatus.Waiting or EnrolmentStatus.Offered or EnrolmentStatus.Enrolled, EnrolmentStatus.Withdrawn) => true,
        _ => false,
    };
}
