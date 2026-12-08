using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Tuisyen.Api.Data;
using Tuisyen.Api.Enrolments;
using Tuisyen.Api.Parents;
using Tuisyen.Api.Sessions;
using Tuisyen.Core;
using static Tuisyen.Api.Tests.SessionKit;

namespace Tuisyen.Api.Tests;

/// <summary>
/// Parent view by one-time code: only the front desk issues, lists and revokes; a code shows one student's summary once;
/// used, revoked, expired, wrong and malformed codes all get the same answer; wrong tries are limited per client.
/// The kit's clock is Wednesday 20 Jan 2027, 10:00 Malaysia time.
/// </summary>
public sealed class ParentCodeTests(ApiFixture app) : IClassFixture<ApiFixture>
{
    private static HttpClient Anonymous(WebApplicationFactory<Program> factory) =>
        factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });

    private static async Task<HttpClient> ParentAsync(WebApplicationFactory<Program> factory)
    {
        var c = Anonymous(factory);
        await ApiFixture.UseCsrfAsync(c);
        return c;
    }

    private static async Task<ParentCodeIssued> IssueAsync(SessionKit kit, int studentId, int? hours = null) =>
        await kit.Kit.PostAsync<ParentCodeIssued>($"/api/students/{studentId}/parent-codes", new ParentCodeInput(hours));

    private static Task<HttpResponseMessage> ViewAsync(HttpClient parent, string? code) =>
        parent.PostAsJsonAsync("/api/parent/view", new ParentViewInput(code), ApiFixture.Json);

    private static async Task<List<ParentCodeView>> ListAsync(SessionKit kit, int studentId) =>
        (await kit.Client.GetFromJsonAsync<List<ParentCodeView>>($"/api/students/{studentId}/parent-codes", ApiFixture.Json))!;

    private static async Task AssertNotValidAsync(HttpResponseMessage res)
    {
        Assert.Equal(HttpStatusCode.NotFound, res.StatusCode);
        var body = await res.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("Code not valid", body.GetProperty("title").GetString());
        Assert.StartsWith("This code is not valid.", body.GetProperty("detail").GetString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_code_shows_that_student_only_classes_sessions_marks_and_credits_and_no_other_people()
    {
        using var kit = await NewAsync(app);
        var monday = await kit.ClassAsync(DayOfWeek.Monday, 10);
        var wednesday = await kit.ClassAsync(DayOfWeek.Wednesday, 10);
        var friday = await kit.ClassAsync(DayOfWeek.Friday, 10);
        var child = await kit.EnrolledStudentAsync(monday.Id);
        await kit.Kit.EnrolAsync(wednesday.Id, child.Id);
        var classmate = await kit.EnrolledStudentAsync(monday.Id);

        await kit.MarkOkAsync(monday.Id, new DateOnly(2027, 1, 11), child.Id, AttendanceMark.Absent); // open credit
        var wedAbsence = await kit.MarkOkAsync(wednesday.Id, new DateOnly(2027, 1, 13), child.Id, AttendanceMark.Absent);
        await kit.MarkOkAsync(monday.Id, Jan18, child.Id, AttendanceMark.Present);
        await kit.MarkOkAsync(monday.Id, Jan18, classmate.Id, AttendanceMark.Absent);
        using (var booked = await kit.BookAsync(wedAbsence.Credit!.Id, friday.Id, new DateOnly(2027, 1, 22)))
        {
            Assert.Equal(HttpStatusCode.OK, booked.StatusCode);
        }

        var issued = await IssueAsync(kit, child.Id);
        using var parent = await ParentAsync(kit.Factory);
        using var res = await ViewAsync(parent, issued.Code);
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        Assert.Equal("no-store", res.Headers.CacheControl?.ToString());
        var raw = await res.Content.ReadAsStringAsync();
        var summary = JsonSerializer.Deserialize<ParentSummary>(raw, ApiFixture.Json)!;

        Assert.Equal(child.Name, summary.StudentName);
        Assert.Equal(new DateOnly(2027, 1, 20), summary.Today);
        Assert.Equal([monday.Name, wednesday.Name], summary.Classes.Select(c => c.Name));
        Assert.All(summary.Classes, c => Assert.StartsWith("Teacher ", c.Teacher, StringComparison.Ordinal)); // the teacher's display name
        Assert.Equal(
            [(new DateOnly(2027, 1, 20), wednesday.Name, false), (new DateOnly(2027, 1, 22), friday.Name, true), (Jan25, monday.Name, false),
             (Jan27, wednesday.Name, false), (new DateOnly(2027, 2, 1), monday.Name, false)],
            summary.Upcoming.Select(s => (s.Date, s.ClassName, s.IsMakeUp)));
        Assert.Equal(
            [(Jan18, AttendanceMark.Present), (new DateOnly(2027, 1, 13), AttendanceMark.Absent), (new DateOnly(2027, 1, 11), AttendanceMark.Absent)],
            summary.RecentAttendance.Select(m => (m.Date, m.Mark)));
        Assert.Equal([CreditState.Open, CreditState.Booked], summary.Credits.Select(c => c.State));
        Assert.Equal((friday.Name, new DateOnly(2027, 1, 22)), (summary.Credits[1].BookedClass, summary.Credits[1].BookedOn));

        // Nothing about anyone else: no classmate, no guardian, no staff account, no ids.
        Assert.DoesNotContain(classmate.Name, raw, StringComparison.Ordinal);
        Assert.DoesNotContain(child.Guardian.Name, raw, StringComparison.Ordinal);
        Assert.DoesNotContain(ApiFixture.AdminUserName, raw, StringComparison.Ordinal);
        Assert.DoesNotContain("\"id\"", raw, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("Id\"", raw, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_code_works_once_and_typing_differences_do_not_matter()
    {
        using var kit = await NewAsync(app);
        var cls = await kit.ClassAsync(DayOfWeek.Monday, 10);
        var child = await kit.EnrolledStudentAsync(cls.Id);
        var issued = await IssueAsync(kit, child.Id);
        Assert.Matches("^[0-9A-HJKMNP-TV-Z]{4}(-[0-9A-HJKMNP-TV-Z]{4}){3}$", issued.Code);
        Assert.Equal(Start.AddHours(24), issued.ExpiresAt);
        using var parent = await ParentAsync(kit.Factory);

        using (var first = await ViewAsync(parent, " " + issued.Code.ToLowerInvariant().Replace("-", " ", StringComparison.Ordinal) + " "))
        {
            Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        }

        using var again = await ViewAsync(parent, issued.Code);
        await AssertNotValidAsync(again);
        var row = Assert.Single(await ListAsync(kit, child.Id));
        Assert.Equal((ParentCodeState.Used, Start), (row.State, row.UsedAt));
    }

    [Fact]
    public async Task Two_tries_at_once_get_one_view()
    {
        using var kit = await NewAsync(app);
        var child = await kit.Kit.NewStudentAsync();
        var issued = await IssueAsync(kit, child.Id);
        var parents = new List<HttpClient>();
        for (var i = 0; i < 6; i++)
        {
            parents.Add(await ParentAsync(kit.Factory));
        }

        var codes = await AllAtOnceAsync(parents.Count, async i =>
        {
            using var r = await ViewAsync(parents[i], issued.Code);
            return r.StatusCode;
        });
        Assert.Single(codes, c => c == HttpStatusCode.OK);
        Assert.Equal(5, codes.Count(c => c == HttpStatusCode.NotFound));
        parents.ForEach(p => p.Dispose());
    }

    [Fact]
    public async Task Revoked_codes_and_codes_replaced_by_a_new_one_no_longer_work()
    {
        using var kit = await NewAsync(app);
        var child = await kit.Kit.NewStudentAsync();
        var first = await IssueAsync(kit, child.Id);
        var second = await IssueAsync(kit, child.Id); // ends the first
        using var parent = await ParentAsync(kit.Factory);
        await AssertNotValidAsync(await ViewAsync(parent, first.Code));

        using (var revoke = await kit.Client.PostAsync(new Uri($"/api/parent-codes/{second.Id}/revoke", UriKind.Relative), null))
        {
            Assert.Equal(HttpStatusCode.NoContent, revoke.StatusCode);
        }

        using (var again = await kit.Client.PostAsync(new Uri($"/api/parent-codes/{second.Id}/revoke", UriKind.Relative), null))
        {
            Assert.Equal(HttpStatusCode.NoContent, again.StatusCode); // idempotent
        }

        await AssertNotValidAsync(await ViewAsync(parent, second.Code));
        Assert.Equal([ParentCodeState.Revoked, ParentCodeState.Revoked], (await ListAsync(kit, child.Id)).Select(c => c.State));

        var third = await IssueAsync(kit, child.Id);
        using (var ok = await ViewAsync(parent, third.Code))
        {
            Assert.Equal(HttpStatusCode.OK, ok.StatusCode);
        }

        using (var revokeUsed = await kit.Client.PostAsync(new Uri($"/api/parent-codes/{third.Id}/revoke", UriKind.Relative), null))
        {
            Assert.Equal(HttpStatusCode.NoContent, revokeUsed.StatusCode);
        }

        var list = await ListAsync(kit, child.Id);
        Assert.Equal([ParentCodeState.Used, ParentCodeState.Revoked, ParentCodeState.Revoked], list.Select(c => c.State)); // newest first; used stays used
        Assert.Null(list[0].RevokedAt);

        using var missing = await kit.Client.PostAsync(new Uri("/api/parent-codes/999999/revoke", UriKind.Relative), null);
        Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
    }

    [Fact]
    public async Task A_code_expires_after_its_hours()
    {
        using var kit = await NewAsync(app);
        var child = await kit.Kit.NewStudentAsync();
        var issued = await IssueAsync(kit, child.Id, hours: 1);
        Assert.Equal(Start.AddHours(1), issued.ExpiresAt);
        kit.Clock.Advance(TimeSpan.FromMinutes(60));
        using var parent = await ParentAsync(kit.Factory);
        await AssertNotValidAsync(await ViewAsync(parent, issued.Code));
        Assert.Equal(ParentCodeState.Expired, Assert.Single(await ListAsync(kit, child.Id)).State);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(73)]
    [InlineData(-5)]
    public async Task Hours_must_be_1_to_72(int hours)
    {
        using var kit = await NewAsync(app);
        var child = await kit.Kit.NewStudentAsync();
        using var res = await kit.Client.PostAsJsonAsync($"/api/students/{child.Id}/parent-codes", new ParentCodeInput(hours), ApiFixture.Json);
        Assert.Equal(HttpStatusCode.BadRequest, res.StatusCode);
        var errors = (await res.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("errors");
        Assert.Equal("A code lasts 1 to 72 hours.", errors.GetProperty("hours")[0].GetString());
        Assert.Empty(await ListAsync(kit, child.Id));
    }

    [Fact]
    public async Task Only_the_front_desk_issues_lists_and_revokes()
    {
        using var kit = await NewAsync(app);
        var cls = await kit.ClassAsync(DayOfWeek.Monday, 10);
        var child = await kit.EnrolledStudentAsync(cls.Id);
        var issued = await IssueAsync(kit, child.Id);

        // The class's own teacher.
        var name = $"t.{Guid.NewGuid().ToString("N")[..8]}";
        var password = $"pw-{Guid.NewGuid():N}";
        await ApiFixture.CreateAccountAsync(kit.Factory, name, password, StaffRole.Teacher, kit.Kit.Setup.Teacher2Id);
        using var teacher = await ApiFixture.SignedInClientAsync(kit.Factory, name, password);
        using var anonymous = await ParentAsync(kit.Factory);

        foreach (var (client, expected) in new[] { (teacher, HttpStatusCode.Forbidden), (anonymous, HttpStatusCode.Unauthorized) })
        {
            using var issue = await client.PostAsJsonAsync($"/api/students/{child.Id}/parent-codes", new ParentCodeInput(null), ApiFixture.Json);
            Assert.Equal(expected, issue.StatusCode);
            using var list = await client.GetAsync(new Uri($"/api/students/{child.Id}/parent-codes", UriKind.Relative));
            Assert.Equal(expected, list.StatusCode);
            using var revoke = await client.PostAsync(new Uri($"/api/parent-codes/{issued.Id}/revoke", UriKind.Relative), null);
            Assert.Equal(expected, revoke.StatusCode);
        }

        Assert.Equal(ParentCodeState.Active, Assert.Single(await ListAsync(kit, child.Id)).State); // untouched

        using var unknown = await kit.Client.PostAsJsonAsync("/api/students/999999/parent-codes", new ParentCodeInput(null), ApiFixture.Json);
        Assert.Equal(HttpStatusCode.NotFound, unknown.StatusCode);
        using var unknownList = await kit.Client.GetAsync(new Uri("/api/students/999999/parent-codes", UriKind.Relative));
        Assert.Equal(HttpStatusCode.NotFound, unknownList.StatusCode);
    }

    [Fact]
    public async Task A_student_who_left_gets_no_code_and_an_old_code_stops_working()
    {
        using var kit = await NewAsync(app);
        var child = await kit.Kit.NewStudentAsync();
        var issued = await IssueAsync(kit, child.Id);
        await using (var db = app.NewDb())
        {
            await db.Students.Where(s => s.Id == child.Id).ExecuteUpdateAsync(u => u.SetProperty(s => s.IsActive, false));
        }

        using var parent = await ParentAsync(kit.Factory);
        await AssertNotValidAsync(await ViewAsync(parent, issued.Code));
        using var res = await kit.Client.PostAsJsonAsync($"/api/students/{child.Id}/parent-codes", new ParentCodeInput(null), ApiFixture.Json);
        Assert.Equal(HttpStatusCode.NotFound, res.StatusCode);
    }

    [Fact]
    public async Task Wrong_unknown_and_malformed_codes_all_get_the_same_answer()
    {
        using var kit = await NewAsync(app);
        var child = await kit.Kit.NewStudentAsync();
        var issued = await IssueAsync(kit, child.Id);
        var code = ParentCodes.Normalize(issued.Code)!;
        var wrongVerifier = code[..15] + (code[15] == '0' ? '1' : '0');
        var otherSelector = (code[0] == '0' ? '1' : '0') + code[1..];
        using var parent = await ParentAsync(kit.Factory);

        foreach (var typed in new[] { wrongVerifier, otherSelector, "not a code", "", new string('A', 500) })
        {
            await AssertNotValidAsync(await ViewAsync(parent, typed));
        }

        await AssertNotValidAsync(await ViewAsync(parent, null));
        using var ok = await ViewAsync(parent, issued.Code); // the real one was not used up by the misses
        Assert.Equal(HttpStatusCode.OK, ok.StatusCode);
    }

    [Fact]
    public async Task Wrong_codes_from_one_client_are_limited_and_the_wait_ends()
    {
        using var kit = await NewAsync(app);
        using var factory = kit.Factory.WithWebHostBuilder(b => b.UseSetting("ParentCodes:FailuresPerClient", "3"));
        var child = await kit.Kit.NewStudentAsync();
        var issued = await IssueAsync(kit, child.Id);
        using var parent = await ParentAsync(factory);
        for (var i = 0; i < 3; i++)
        {
            await AssertNotValidAsync(await ViewAsync(parent, ParentCodes.NewCode()));
        }

        using (var blocked = await ViewAsync(parent, issued.Code))
        {
            Assert.Equal(HttpStatusCode.TooManyRequests, blocked.StatusCode);
            Assert.True(blocked.Headers.RetryAfter?.Delta > TimeSpan.Zero);
        }

        kit.Clock.Advance(TimeSpan.FromMinutes(15));
        using var after = await ViewAsync(parent, issued.Code); // the blocked try did not use the code
        Assert.Equal(HttpStatusCode.OK, after.StatusCode);
    }

    [Fact]
    public async Task Only_the_selector_and_a_hash_of_the_rest_are_stored()
    {
        using var kit = await NewAsync(app);
        var child = await kit.Kit.NewStudentAsync();
        var issued = await IssueAsync(kit, child.Id);
        var code = ParentCodes.Normalize(issued.Code)!;
        await using var db = app.NewDb();
        var row = await db.ParentCodes.AsNoTracking().SingleAsync(c => c.Id == issued.Id);
        Assert.Equal(code[..5], row.Selector);
        Assert.Equal(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.ASCII.GetBytes(code[5..])), row.VerifierHash);
        Assert.DoesNotContain(code[5..], System.Text.Encoding.ASCII.GetString(row.VerifierHash), StringComparison.Ordinal);
        Assert.Equal(child.Id, row.StudentId);
    }

    [Fact]
    public async Task The_parent_view_needs_the_antiforgery_header_and_answers_in_the_callers_language()
    {
        using var kit = await NewAsync(app);
        using var bare = Anonymous(kit.Factory);
        using (var res = await ViewAsync(bare, ParentCodes.NewCode()))
        {
            Assert.Equal(HttpStatusCode.BadRequest, res.StatusCode);
        }

        using var parent = await ParentAsync(kit.Factory);
        using var req = new HttpRequestMessage(HttpMethod.Post, "/api/parent/view") { Content = JsonContent.Create(new ParentViewInput("x"), options: ApiFixture.Json) };
        req.Headers.AcceptLanguage.ParseAdd("ms-MY");
        using var bm = await parent.SendAsync(req);
        Assert.Equal(HttpStatusCode.NotFound, bm.StatusCode);
        Assert.StartsWith("Kod ini tidak sah.", (await bm.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("detail").GetString(), StringComparison.Ordinal);
    }
}
