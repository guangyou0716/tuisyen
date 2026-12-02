using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Tuisyen.Api.Enrolments;

namespace Tuisyen.Api.Tests;

public sealed class StudentApiTests(ApiFixture app) : IClassFixture<ApiFixture>
{
    [Fact]
    public async Task Guardian_and_student_can_be_added_and_listed()
    {
        var g = await app.PostAsync<GuardianView>("/api/guardians", new GuardianInput("  Guardian Lim (demo) ", "012-000 0000"));
        Assert.Equal(("Guardian Lim (demo)", "012-000 0000"), (g.Name, g.Phone));

        var s = await app.PostAsync<StudentView>("/api/students", new StudentInput("Mei (demo)", "Form 4", g.Id));
        Assert.Equal(g.Id, s.Guardian.Id);

        var all = await app.Client.GetFromJsonAsync<List<StudentView>>("/api/students?q=mei", ApiFixture.Json);
        Assert.Contains(all!, x => x.Id == s.Id);
        Assert.Contains(await app.Client.GetFromJsonAsync<List<GuardianView>>("/api/guardians", ApiFixture.Json) ?? [], x => x.Id == g.Id);
    }

    [Fact]
    public async Task Search_treats_percent_and_underscore_as_plain_text()
    {
        var g = await app.PostAsync<GuardianView>("/api/guardians", new GuardianInput("Guardian Wild (demo)", null));
        await app.PostAsync<StudentView>("/api/students", new StudentInput("Plain Name (demo)", "Form 1", g.Id));

        Assert.Empty((await app.Client.GetFromJsonAsync<List<StudentView>>("/api/students?q=%25", ApiFixture.Json))!);
        Assert.Empty((await app.Client.GetFromJsonAsync<List<StudentView>>("/api/students?q=_", ApiFixture.Json))!);
    }

    [Theory]
    [InlineData("12345")] // too short
    [InlineData("012-ABC-4567")]
    [InlineData("call me")]
    [InlineData("+60 12 345 6789 1234 5")] // too many digits
    public async Task Bad_phone_numbers_are_refused(string phone)
    {
        using var res = await app.Client.PostAsJsonAsync("/api/guardians", new GuardianInput("Guardian (demo)", phone), ApiFixture.Json);
        Assert.Equal(HttpStatusCode.BadRequest, res.StatusCode);
        Assert.True((await res.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("errors").TryGetProperty("phone", out _));
    }

    [Theory]
    [InlineData("+60 12-345 6789")]
    [InlineData("0123456789")]
    [InlineData("")]
    public async Task Good_or_empty_phone_numbers_are_accepted(string phone)
    {
        var g = await app.PostAsync<GuardianView>("/api/guardians", new GuardianInput("Guardian (demo)", phone));
        Assert.Equal(phone.Length == 0 ? null : phone, g.Phone);
    }

    [Fact]
    public async Task Missing_fields_and_unknown_guardian_are_named()
    {
        using var res = await app.Client.PostAsJsonAsync("/api/students", new StudentInput(" ", null, 424242), ApiFixture.Json);
        Assert.Equal(HttpStatusCode.BadRequest, res.StatusCode);
        var errors = (await res.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("errors");
        Assert.Equal(["guardianId", "name", "schoolLevel"], errors.EnumerateObject().Select(p => p.Name).Order());
    }

    [Fact]
    public async Task Name_with_a_control_character_is_refused()
    {
        using var res = await app.Client.PostAsJsonAsync("/api/guardians", new GuardianInput("Guardian\u0000 (demo)", null), ApiFixture.Json);
        Assert.Equal(HttpStatusCode.BadRequest, res.StatusCode);
    }

    [Fact]
    public async Task Same_student_twice_under_one_guardian_is_a_409()
    {
        var g = await app.PostAsync<GuardianView>("/api/guardians", new GuardianInput("Guardian Twin (demo)", null));
        await app.PostAsync<StudentView>("/api/students", new StudentInput("Twin (demo)", "Form 2", g.Id));

        using var res = await app.Client.PostAsJsonAsync("/api/students", new StudentInput("Twin (demo)", "Form 2", g.Id), ApiFixture.Json);
        Assert.Equal(HttpStatusCode.Conflict, res.StatusCode);
    }
}
