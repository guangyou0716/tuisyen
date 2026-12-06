using Tuisyen.Core;

namespace Tuisyen.Core.Tests;

public sealed class AdminRulesTests
{
    private static readonly DateOnly Today = new(2027, 1, 20);

    [Theory]
    [InlineData(null, true)] // no end date: runs on
    [InlineData("2027-01-20", true)] // last session today
    [InlineData("2027-03-01", true)]
    [InlineData("2027-01-19", false)] // ended yesterday
    [InlineData("2026-11-02", false)]
    public void A_class_still_runs_until_its_last_session_day_has_passed(string? last, bool runs) =>
        Assert.Equal(runs, AdminRules.StillRuns(last is null ? null : DateOnly.Parse(last, System.Globalization.CultureInfo.InvariantCulture), Today));

    [Theory]
    [InlineData("aina")]
    [InlineData(" Cikgu.Boon_2 ")] // trimmed and lower-cased first
    [InlineData("t-01")]
    [InlineData("abc")]
    public void Sensible_user_names_pass(string name) => Assert.Empty(AdminRules.CheckUserName(name));

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("ab")]
    [InlineData("a b c")]
    [InlineData("aina@centre")]
    [InlineData("élise")]
    [InlineData(".hidden")]
    [InlineData("-dash")]
    public void Odd_user_names_are_refused(string? name) => Assert.Single(AdminRules.CheckUserName(name));

    [Fact]
    public void User_names_longer_than_forty_characters_are_refused()
    {
        Assert.Empty(AdminRules.CheckUserName(new string('a', 40)));
        Assert.Single(AdminRules.CheckUserName(new string('a', 41)));
    }

    [Theory]
    [InlineData(1, 1, true, 3, DisableRefusal.Self)]
    [InlineData(1, 1, false, 3, DisableRefusal.Self)]
    [InlineData(1, 2, true, 1, DisableRefusal.LastAdmin)]
    [InlineData(1, 2, true, 0, DisableRefusal.LastAdmin)]
    [InlineData(1, 2, true, 2, DisableRefusal.None)]
    [InlineData(1, 2, false, 1, DisableRefusal.None)] // a teacher account, or an admin already off
    public void Admins_cannot_turn_off_themselves_or_the_last_admin(int actor, int target, bool targetIsActiveAdmin, int activeAdmins, DisableRefusal expected) =>
        Assert.Equal(expected, AdminRules.CanDisable(actor, target, targetIsActiveAdmin, activeAdmins));
}
