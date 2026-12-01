using Tuisyen.Core;

namespace Tuisyen.Core.Tests;

/// <summary>
/// Randomised checks against a slow, obviously-correct oracle: two weekly classes clash when some
/// real date and minute exists at which both are running with the same teacher or room.
/// The seeds are fixed so a failure is reproducible.
/// </summary>
public class ClashCheckerPropertyTests
{
    private static readonly DateOnly Base = new(2027, 1, 4); // a Monday

    private static ScheduledClass RandomClass(Random rng, int id)
    {
        var day = (DayOfWeek)rng.Next(0, 3);
        var startMinute = 8 * 60 + rng.Next(0, 24) * 30;
        var length = rng.Next(1, 7) * 30;
        var from = Base.AddDays(rng.Next(0, 60));
        DateOnly? to = rng.Next(4) == 0 ? null : from.AddDays(rng.Next(0, 60));
        return new ScheduledClass(
            id,
            $"C{id}",
            TeacherId: rng.Next(1, 4),
            RoomId: rng.Next(1, 4),
            new WeeklySlot(day, TimeOnly.FromTimeSpan(TimeSpan.FromMinutes(startMinute)), TimeOnly.FromTimeSpan(TimeSpan.FromMinutes(startMinute + length))),
            new DateSpan(from, to));
    }

    /// <summary>Walks real calendar days and minutes. Open-ended spans are cut far past every generated date.</summary>
    private static bool OracleRunTogether(ScheduledClass a, ScheduledClass b)
    {
        var horizon = Base.AddDays(400);
        for (var d = Base; d <= horizon; d = d.AddDays(1))
        {
            if (d.DayOfWeek != a.Slot.Day || d.DayOfWeek != b.Slot.Day || !a.Runs.Contains(d) || !b.Runs.Contains(d))
            {
                continue;
            }

            for (var m = 0; m < 24 * 60; m += 5)
            {
                var t = TimeOnly.FromTimeSpan(TimeSpan.FromMinutes(m));
                var aOn = t >= a.Slot.Start && t < a.Slot.End;
                var bOn = t >= b.Slot.Start && t < b.Slot.End;
                if (aOn && bOn)
                {
                    return true;
                }
            }
        }

        return false;
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(20261202)]
    public void Matches_the_oracle_for_random_pairs(int seed)
    {
        var rng = new Random(seed);
        var clashesSeen = 0;
        for (var i = 0; i < 400; i++)
        {
            var a = RandomClass(rng, 1);
            var b = RandomClass(rng, 2);

            var together = OracleRunTogether(a, b);
            var expected = ClashKind.None;
            if (together && a.TeacherId == b.TeacherId)
            {
                expected |= ClashKind.Teacher;
            }

            if (together && a.RoomId == b.RoomId)
            {
                expected |= ClashKind.Room;
            }

            var found = ClashChecker.Find(a, [b]);
            var actual = found.Count == 0 ? ClashKind.None : Assert.Single(found).Kind;
            Assert.True(expected == actual, $"seed {seed} pair {i}: expected {expected}, got {actual} for {a} vs {b}");
            if (actual != ClashKind.None)
            {
                clashesSeen++;
            }
        }

        // Guard against a generator that never produces clashes (which would make this test pass vacuously).
        Assert.InRange(clashesSeen, 10, 390);
    }

    [Theory]
    [InlineData(7)]
    [InlineData(42)]
    public void Clash_is_symmetric(int seed)
    {
        var rng = new Random(seed);
        for (var i = 0; i < 500; i++)
        {
            var a = RandomClass(rng, 1);
            var b = RandomClass(rng, 2);
            var ab = ClashChecker.Find(a, [b]).Select(c => c.Kind).SingleOrDefault();
            var ba = ClashChecker.Find(b, [a]).Select(c => c.Kind).SingleOrDefault();
            Assert.Equal(ab, ba);
        }
    }

    [Fact]
    public void A_timetable_built_by_only_adding_clash_free_classes_never_double_books()
    {
        var rng = new Random(99);
        var accepted = new List<ScheduledClass>();
        for (var id = 1; id <= 300; id++)
        {
            var c = RandomClass(rng, id);
            if (ClashChecker.Find(c, accepted).Count == 0)
            {
                accepted.Add(c);
            }
        }

        Assert.True(accepted.Count > 10);
        for (var i = 0; i < accepted.Count; i++)
        {
            for (var j = i + 1; j < accepted.Count; j++)
            {
                var (a, b) = (accepted[i], accepted[j]);
                if (a.TeacherId == b.TeacherId || a.RoomId == b.RoomId)
                {
                    Assert.False(OracleRunTogether(a, b), $"{a} and {b} are double-booked");
                }
            }
        }
    }
}
