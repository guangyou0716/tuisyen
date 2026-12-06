using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Tuisyen.Api.Catalog;
using Tuisyen.Api.Classes;
using Tuisyen.Api.Data;
using Tuisyen.Api.Staff;
using Tuisyen.Core;
using static Tuisyen.Api.Tests.SessionKit;

namespace Tuisyen.Api.Tests;

/// <summary>Admins managing staff accounts: list, add a teacher's sign-in, reset a password, turn off and on.</summary>
public sealed class StaffAdminTests(ApiFixture app) : IClassFixture<ApiFixture>
{
    private static string NewName(string prefix) => $"{prefix}.{Guid.NewGuid().ToString("N")[..8]}";

    private static string NewPassword() => $"pw-{Guid.NewGuid():N}";

    private HttpClient Anonymous(WebApplicationFactory<Program>? factory = null) =>
        (factory ?? app.Factory).CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });

    private async Task<HttpStatusCode> SignInCodeAsync(string user, string password, WebApplicationFactory<Program>? factory = null)
    {
        using var c = Anonymous(factory);
        await ApiFixture.UseCsrfAsync(c);
        using var res = await c.PostAsJsonAsync("/api/auth/sign-in", new SignInInput(user, password), ApiFixture.Json);
        return res.StatusCode;
    }

    private static async Task<JsonElement> ProblemAsync(HttpResponseMessage res, HttpStatusCode expected)
    {
        var body = await res.Content.ReadAsStringAsync();
        Assert.True(res.StatusCode == expected, $"{(int)res.StatusCode}: {body}");
        return JsonDocument.Parse(body).RootElement.Clone();
    }

    private async Task<NamedRef> NewTeacherAsync() =>
        await app.PostAsync<NamedRef>("/api/teachers", new NameInput(NewName("Cikgu")));

    private async Task<int> AccountCountAsync()
    {
        await using var db = app.NewDb();
        return await db.StaffUsers.CountAsync();
    }

    private async Task<StaffAccountView> CreateAsync(string userName, string password, int teacherId)
    {
        using var res = await app.Client.PostAsJsonAsync("/api/staff", new NewTeacherAccountInput(userName, "Cikgu Test", password, teacherId), ApiFixture.Json);
        Assert.True(res.StatusCode == HttpStatusCode.Created, await res.Content.ReadAsStringAsync());
        return (await res.Content.ReadFromJsonAsync<StaffAccountView>(ApiFixture.Json))!;
    }

    [Fact]
    public async Task An_admin_adds_a_sign_in_for_a_teacher_and_it_works_as_that_teacher()
    {
        var teacher = await NewTeacherAsync();
        var name = NewName("aina");
        var password = NewPassword();
        var made = await CreateAsync($"  {name.ToUpperInvariant()} ", password, teacher.Id);
        Assert.Equal((name, StaffRole.Teacher, teacher.Id, teacher.Name, true, false), (made.UserName, made.Role, made.TeacherId, made.TeacherName, made.IsActive, made.TeacherRetired));

        using var t = await ApiFixture.SignedInClientAsync(app.Factory, name, password);
        var me = await t.GetFromJsonAsync<StaffProfile>("/api/auth/me", ApiFixture.Json);
        Assert.Equal((StaffRole.Teacher, (int?)teacher.Id), (me!.Role, me.TeacherId));

        await using var db = app.NewDb();
        var row = await db.StaffUsers.SingleAsync(u => u.UserName == name);
        Assert.DoesNotContain(password, row.PasswordHash, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_new_account_is_checked_in_full_before_anything_is_written()
    {
        var before = await AccountCountAsync();
        using (var all = await app.Client.PostAsJsonAsync("/api/staff", new NewTeacherAccountInput("a b", " ", "short", 999999), ApiFixture.Json))
        {
            var errors = (await ProblemAsync(all, HttpStatusCode.BadRequest)).GetProperty("errors");
            Assert.Equal(["displayName", "password", "teacherId", "userName"], errors.EnumerateObject().Select(p => p.Name).Order(StringComparer.Ordinal));
        }

        var teacher = await NewTeacherAsync();
        var name = NewName("same");
        using (var same = await app.Client.PostAsJsonAsync("/api/staff", new NewTeacherAccountInput(name, "X", name.ToUpperInvariant(), teacher.Id), ApiFixture.Json))
        {
            Assert.Equal(["password"], (await ProblemAsync(same, HttpStatusCode.BadRequest)).GetProperty("errors").EnumerateObject().Select(p => p.Name));
        }

        foreach (var raw in new[] { "{\"userName\":\"x\",\"teacherId\":\"one\"}", "{\"userName\":", "[]" })
        {
            using var content = new StringContent(raw, Encoding.UTF8, "application/json");
            using var res = await app.Client.PostAsync(new Uri("/api/staff", UriKind.Relative), content);
            await ProblemAsync(res, HttpStatusCode.BadRequest);
        }

        Assert.Equal(before, await AccountCountAsync());
    }

    [Fact]
    public async Task One_sign_in_per_teacher_unique_user_names_and_no_sign_in_for_a_retired_teacher()
    {
        var teacher = await NewTeacherAsync();
        var name = NewName("boon");
        await CreateAsync(name, NewPassword(), teacher.Id);

        using (var second = await app.Client.PostAsJsonAsync("/api/staff", new NewTeacherAccountInput(NewName("boon2"), "X", NewPassword(), teacher.Id), ApiFixture.Json))
        {
            Assert.Contains(name, (await ProblemAsync(second, HttpStatusCode.Conflict)).GetProperty("detail").GetString(), StringComparison.Ordinal);
        }

        var other = await NewTeacherAsync();
        using (var taken = await app.Client.PostAsJsonAsync("/api/staff", new NewTeacherAccountInput(name.ToUpperInvariant(), "X", NewPassword(), other.Id), ApiFixture.Json))
        {
            await ProblemAsync(taken, HttpStatusCode.Conflict);
        }

        using (var retire = await app.Client.PostAsync(new Uri($"/api/teachers/{other.Id}/retire", UriKind.Relative), null))
        {
            Assert.Equal(HttpStatusCode.OK, retire.StatusCode);
        }

        using (var retired = await app.Client.PostAsJsonAsync("/api/staff", new NewTeacherAccountInput(NewName("ret"), "X", NewPassword(), other.Id), ApiFixture.Json))
        {
            Assert.True((await ProblemAsync(retired, HttpStatusCode.BadRequest)).GetProperty("errors").TryGetProperty("teacherId", out _));
        }

        await using var db = app.NewDb();
        Assert.False(await db.StaffUsers.AnyAsync(u => u.TeacherId == other.Id));
    }

    [Fact]
    public async Task Two_quick_requests_for_the_same_teacher_make_one_account()
    {
        var teacher = await NewTeacherAsync();
        var codes = await AllAtOnceAsync(6, async i =>
        {
            using var res = await app.Client.PostAsJsonAsync("/api/staff", new NewTeacherAccountInput(NewName($"q{i}"), "X", NewPassword(), teacher.Id), ApiFixture.Json);
            return res.StatusCode;
        });

        Assert.Equal(1, codes.Count(c => c == HttpStatusCode.Created));
        Assert.All(codes.Where(c => c != HttpStatusCode.Created), c => Assert.Equal(HttpStatusCode.Conflict, c));
        await using var db = app.NewDb();
        Assert.Equal(1, await db.StaffUsers.CountAsync(u => u.TeacherId == teacher.Id));
    }

    [Fact]
    public async Task The_list_shows_accounts_without_password_hashes_or_stamps()
    {
        var teacher = await NewTeacherAsync();
        var made = await CreateAsync(NewName("list"), NewPassword(), teacher.Id);
        using var res = await app.Client.GetAsync(new Uri("/api/staff", UriKind.Relative));
        var raw = await res.Content.ReadAsStringAsync();
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        Assert.DoesNotContain("hash", raw, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("stamp", raw, StringComparison.OrdinalIgnoreCase);
        var list = JsonSerializer.Deserialize<List<StaffAccountView>>(raw, ApiFixture.Json)!;
        Assert.Contains(list, a => a.UserName == ApiFixture.AdminUserName && a.Role == StaffRole.Admin);
        Assert.Contains(list, a => a.Id == made.Id && a.TeacherName == teacher.Name);
    }

    [Fact]
    public async Task Resetting_a_password_replaces_it_clears_a_lock_and_ends_open_sessions()
    {
        var clock = new MovableClock(Start);
        using var factory = EnrolmentKit.WithClock(app, clock);
        using var admin = await app.AdminClientAsync(factory);
        var teacher = await NewTeacherAsync();
        var name = NewName("reset");
        var oldPassword = NewPassword();
        var made = await CreateAsync(name, oldPassword, teacher.Id);
        using var open = await ApiFixture.SignedInClientAsync(factory, name, oldPassword);
        for (var i = 0; i < SignInRules.MaxFailures; i++)
        {
            Assert.Equal(HttpStatusCode.Unauthorized, await SignInCodeAsync(name, "wrong-password", factory));
        }

        Assert.True((await admin.GetFromJsonAsync<List<StaffAccountView>>("/api/staff", ApiFixture.Json))!.Single(a => a.Id == made.Id).IsLocked);

        using (var weak = await admin.PostAsJsonAsync($"/api/staff/{made.Id}/password", new PasswordInput("short"), ApiFixture.Json))
        {
            await ProblemAsync(weak, HttpStatusCode.BadRequest);
        }

        using (var missing = await admin.PostAsJsonAsync("/api/staff/999999/password", new PasswordInput(NewPassword()), ApiFixture.Json))
        {
            Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
        }

        Assert.Equal(HttpStatusCode.OK, (await open.GetAsync(new Uri("/api/auth/me", UriKind.Relative))).StatusCode); // weak reset changed nothing

        var newPassword = NewPassword();
        using (var ok = await admin.PostAsJsonAsync($"/api/staff/{made.Id}/password", new PasswordInput(newPassword), ApiFixture.Json))
        {
            Assert.Equal(HttpStatusCode.OK, ok.StatusCode);
            Assert.False((await ok.Content.ReadFromJsonAsync<StaffAccountView>(ApiFixture.Json))!.IsLocked);
        }

        Assert.Equal(HttpStatusCode.Unauthorized, (await open.GetAsync(new Uri("/api/auth/me", UriKind.Relative))).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, await SignInCodeAsync(name, oldPassword, factory));
        Assert.Equal(HttpStatusCode.OK, await SignInCodeAsync(name, newPassword, factory)); // no 15-minute wait
    }

    [Fact]
    public async Task Turning_a_teacher_account_off_ends_its_sessions_and_on_again_lets_it_back()
    {
        var teacher = await NewTeacherAsync();
        var name = NewName("off");
        var password = NewPassword();
        var made = await CreateAsync(name, password, teacher.Id);
        using var open = await ApiFixture.SignedInClientAsync(app.Factory, name, password);

        using (var off = await app.Client.PostAsync(new Uri($"/api/staff/{made.Id}/disable", UriKind.Relative), null))
        {
            Assert.False((await off.Content.ReadFromJsonAsync<StaffAccountView>(ApiFixture.Json))!.IsActive);
        }

        Assert.Equal(HttpStatusCode.Unauthorized, (await open.GetAsync(new Uri("/api/auth/me", UriKind.Relative))).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, await SignInCodeAsync(name, password));

        using (var twice = await app.Client.PostAsync(new Uri($"/api/staff/{made.Id}/disable", UriKind.Relative), null))
        {
            Assert.Equal(HttpStatusCode.OK, twice.StatusCode);
        }

        using (var on = await app.Client.PostAsync(new Uri($"/api/staff/{made.Id}/enable", UriKind.Relative), null))
        {
            Assert.True((await on.Content.ReadFromJsonAsync<StaffAccountView>(ApiFixture.Json))!.IsActive);
        }

        Assert.Equal(HttpStatusCode.OK, await SignInCodeAsync(name, password));
        using var missing = await app.Client.PostAsync(new Uri("/api/staff/999999/disable", UriKind.Relative), null);
        Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
    }

    [Fact]
    public async Task An_admin_cannot_turn_off_their_own_account()
    {
        var name = NewName("self");
        var password = NewPassword();
        var me = await ApiFixture.CreateAccountAsync(app.Factory, name, password, StaffRole.Admin, null);
        using var c = await ApiFixture.SignedInClientAsync(app.Factory, name, password);
        using (var res = await c.PostAsync(new Uri($"/api/staff/{me.Id}/disable", UriKind.Relative), null))
        {
            Assert.Equal("Not your own account", (await ProblemAsync(res, HttpStatusCode.Conflict)).GetProperty("title").GetString());
        }

        Assert.Equal(HttpStatusCode.OK, (await c.GetAsync(new Uri("/api/auth/me", UriKind.Relative))).StatusCode);

        // Another admin can.
        using (var other = await app.Client.PostAsync(new Uri($"/api/staff/{me.Id}/disable", UriKind.Relative), null))
        {
            Assert.Equal(HttpStatusCode.OK, other.StatusCode);
        }

        Assert.Equal(HttpStatusCode.Unauthorized, (await c.GetAsync(new Uri("/api/auth/me", UriKind.Relative))).StatusCode);
    }

    [Fact]
    public async Task Teachers_cannot_use_any_admin_management_api()
    {
        var teacher = await NewTeacherAsync();
        var name = NewName("nosy");
        var password = NewPassword();
        var made = await CreateAsync(name, password, teacher.Id);
        var victim = await NewTeacherAsync();
        using var t = await ApiFixture.SignedInClientAsync(app.Factory, name, password);
        var calls = new (string Method, string Url, object? Body)[]
        {
            ("GET", "/api/staff", null),
            ("POST", "/api/staff", new NewTeacherAccountInput(NewName("x"), "X", NewPassword(), victim.Id)),
            ("POST", $"/api/staff/{made.Id}/password", new PasswordInput(NewPassword())),
            ("POST", "/api/staff/1/disable", null),
            ("POST", $"/api/staff/{made.Id}/enable", null),
            ("GET", "/api/manage/teachers", null),
            ("GET", "/api/manage/rooms", null),
            ("PUT", $"/api/teachers/{victim.Id}", new NameInput("Renamed by a teacher")),
            ("POST", $"/api/teachers/{victim.Id}/retire", null),
            ("POST", $"/api/teachers/{victim.Id}/unretire", null),
            ("PUT", "/api/rooms/1", new RoomEditInput("Teacher room", 3)),
            ("POST", "/api/rooms/1/retire", null),
            ("POST", "/api/rooms/1/unretire", null),
        };
        foreach (var (method, url, body) in calls)
        {
            using var req = new HttpRequestMessage(new HttpMethod(method), url) { Content = body is null ? null : JsonContent.Create(body, options: ApiFixture.Json) };
            using var res = await t.SendAsync(req);
            Assert.True(res.StatusCode == HttpStatusCode.Forbidden, $"{method} {url} -> {(int)res.StatusCode}");
        }

        await using var db = app.NewDb();
        var v = await db.Teachers.SingleAsync(x => x.Id == victim.Id);
        Assert.Equal((victim.Name, true), (v.Name, v.IsActive));
        Assert.False(await db.StaffUsers.AnyAsync(u => u.TeacherId == victim.Id));
    }
}

/// <summary>Own database: these tests turn admins off, which other tests' fixture admin must not see.</summary>
public sealed class LastAdminRaceTests(ApiFixture app) : IClassFixture<ApiFixture>
{
    [Fact]
    public async Task Two_admins_turning_each_other_off_at_once_leave_exactly_one_admin()
    {
        var survivor = (Client: app.Client, Id: 0);
        await using (var db = app.NewDb())
        {
            survivor.Id = (await db.StaffUsers.SingleAsync(u => u.UserName == ApiFixture.AdminUserName)).Id;
        }

        var clients = new List<HttpClient>();
        for (var round = 0; round < 6; round++)
        {
            var pair = new List<(HttpClient Client, int Id)>();
            for (var i = 0; i < 2; i++)
            {
                var name = $"race{round}.{i}.{Guid.NewGuid().ToString("N")[..6]}";
                var password = $"pw-{Guid.NewGuid():N}";
                var user = await ApiFixture.CreateAccountAsync(app.Factory, name, password, StaffRole.Admin, null);
                var client = await ApiFixture.SignedInClientAsync(app.Factory, name, password);
                clients.Add(client);
                pair.Add((client, user.Id));
            }

            // The new pair are now the only two active admins.
            using (var off = await pair[0].Client.PostAsync(new Uri($"/api/staff/{survivor.Id}/disable", UriKind.Relative), null))
            {
                Assert.Equal(HttpStatusCode.OK, off.StatusCode);
            }

            var codes = await AllAtOnceAsync(2, async i =>
            {
                using var res = await pair[i].Client.PostAsync(new Uri($"/api/staff/{pair[1 - i].Id}/disable", UriKind.Relative), null);
                return res.StatusCode;
            });

            await using var check = app.NewDb();
            var active = await check.StaffUsers.Where(u => u.Role == StaffRole.Admin && u.IsActive).Select(u => u.Id).ToListAsync();
            Assert.True(active.Count == 1, $"round {round}: {active.Count} active admins, codes {string.Join(",", codes)}");
            Assert.Single(codes, c => c == HttpStatusCode.OK);
            survivor = pair.Single(p => p.Id == active[0]);
        }

        clients.ForEach(c => c.Dispose());
    }
}
