using Tuisyen.Core;

namespace Tuisyen.Core.Tests;

public class SignInRulesTests
{
    private static readonly DateTimeOffset Now = new(2027, 1, 20, 2, 0, 0, TimeSpan.Zero);

    [Fact]
    public void Five_wrong_passwords_in_a_row_lock_the_account_for_fifteen_minutes()
    {
        var s = SignInRules.AfterSuccess();
        for (var i = 1; i < SignInRules.MaxFailures; i++)
        {
            s = SignInRules.AfterFailure(s, Now);
            Assert.Equal(i, s.Failures);
            Assert.False(SignInRules.IsLocked(s, Now));
        }

        s = SignInRules.AfterFailure(s, Now);
        Assert.True(SignInRules.IsLocked(s, Now));
        Assert.True(SignInRules.IsLocked(s, Now.AddMinutes(15).AddTicks(-1)));
        Assert.False(SignInRules.IsLocked(s, Now.AddMinutes(15)));
    }

    [Fact]
    public void After_a_lock_ends_one_more_wrong_password_does_not_lock_again_at_once()
    {
        var locked = new SignInState(0, Now);
        var s = SignInRules.AfterFailure(locked, Now.AddMinutes(1));
        Assert.Equal(new SignInState(1, null), s);
    }

    [Fact]
    public void A_right_password_resets_the_count() =>
        Assert.Equal(new SignInState(0, null), SignInRules.AfterSuccess());

    [Theory]
    [InlineData(null, false)]
    [InlineData("", false)]
    [InlineData("short", false)]
    [InlineData("nine-char", false)]
    [InlineData("ten-chars!", true)]
    [InlineData("teacher.aina", false)] // same as the user name
    [InlineData(" Teacher.Aina ", false)]
    public void Password_rules(string? password, bool ok) =>
        Assert.Equal(ok, SignInRules.CheckPassword(password, "teacher.aina").Count == 0);

    [Fact]
    public void Very_long_passwords_are_refused() =>
        Assert.NotEmpty(SignInRules.CheckPassword(new string('x', SignInRules.PasswordMax + 1), "admin"));

    [Theory]
    [InlineData(" Admin ", "admin")]
    [InlineData("TEACHER.AINA", "teacher.aina")]
    [InlineData(null, "")]
    public void User_names_compare_lower_case_and_trimmed(string? input, string expected) =>
        Assert.Equal(expected, SignInRules.NormalizeUserName(input));
}
