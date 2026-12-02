using Tuisyen.Core;
using static Tuisyen.Core.EnrolmentStatus;

namespace Tuisyen.Core.Tests;

/// <summary>
/// Random runs of joins, accepts, declines, withdrawals and passing time against the rules.
/// After every step the class is settled and must satisfy: never more seats held than capacity,
/// no free seat while someone waits, every open offer still in the future, and seats are offered
/// strictly in the order students joined. Seeds are fixed so a failure is reproducible.
/// </summary>
public class WaitingListPropertyTests
{
    private static readonly DateTimeOffset T0 = new(2027, 1, 4, 0, 0, 0, TimeSpan.Zero);
    private static readonly TimeSpan OfferFor = TimeSpan.FromHours(48);

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    [InlineData(5)]
    public void Random_runs_keep_the_rules(int seed)
    {
        var rng = new Random(seed);
        for (var run = 0; run < 200; run++)
        {
            var capacity = rng.Next(1, 5);
            var now = T0;
            var places = new Dictionary<int, Place>();
            var offeredOrder = new List<int>();
            var nextId = 1;

            void Settle()
            {
                foreach (var c in WaitingList.Settle(capacity, places.Values, now, OfferFor))
                {
                    if (c.To == Offered)
                    {
                        offeredOrder.Add(c.Id);
                    }

                    places[c.Id] = places[c.Id] with { Status = c.To, OfferExpiresAt = c.OfferExpiresAt };
                }
            }

            for (var step = 0; step < 40; step++)
            {
                var live = places.Values.Where(p => WaitingList.IsLive(p.Status)).ToList();
                switch (rng.Next(5))
                {
                    case 0 or 1:
                        var id = nextId++;
                        places[id] = new Place(id, WaitingList.Join(capacity, places.Values), now, null);
                        break;
                    case 2 when live.Count > 0:
                        var leaving = live[rng.Next(live.Count)];
                        places[leaving.Id] = leaving with { Status = Withdrawn, OfferExpiresAt = null };
                        break;
                    case 3 when live.Any(p => p.Status == Offered):
                        var offers = live.Where(p => p.Status == Offered).ToList();
                        var answering = offers[rng.Next(offers.Count)];
                        places[answering.Id] = answering with { Status = rng.Next(2) == 0 ? Enrolled : Declined, OfferExpiresAt = null };
                        break;
                    default:
                        now = now.AddHours(rng.Next(1, 60));
                        break;
                }

                Settle();

                var settled = places.Values.Where(p => WaitingList.IsLive(p.Status)).ToList();
                var held = settled.Count(p => WaitingList.HoldsSeat(p.Status));
                Assert.True(held <= capacity, $"seed {seed} run {run}: {held} seats held of {capacity}");
                Assert.True(held == capacity || settled.All(p => p.Status != Waiting), $"seed {seed} run {run}: free seat while someone waits");
                Assert.All(settled.Where(p => p.Status == Offered), p => Assert.True(p.OfferExpiresAt > now));
                Assert.Empty(WaitingList.Settle(capacity, places.Values, now, OfferFor)); // settled means settled
            }

            // Ids are handed out in join order, so offers must go out in increasing id order.
            Assert.Equal(offeredOrder.Order(), offeredOrder);
        }
    }
}
