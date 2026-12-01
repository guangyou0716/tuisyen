using System.Net;
using System.Net.Http.Json;
using Tuisyen.Api.Catalog;
using Tuisyen.Api.Classes;

namespace Tuisyen.Api.Tests;

public sealed class CatalogApiTests(ApiFixture app) : IClassFixture<ApiFixture>
{
    [Fact]
    public async Task Rooms_teachers_and_subjects_can_be_added_and_listed()
    {
        var tag = Guid.NewGuid().ToString("N")[..6];
        var room = await app.PostAsync<RoomRef>("/api/rooms", new RoomInput($"  Room {tag}  ", 14));
        var teacher = await app.PostAsync<NamedRef>("/api/teachers", new NameInput($"Teacher {tag}"));
        var subject = await app.PostAsync<NamedRef>("/api/subjects", new NameInput($"Subject {tag}"));

        Assert.Equal($"Room {tag}", room.Name); // trimmed
        Assert.Contains(room, (await app.Client.GetFromJsonAsync<List<RoomRef>>("/api/rooms"))!);
        Assert.Contains(teacher, (await app.Client.GetFromJsonAsync<List<NamedRef>>("/api/teachers"))!);
        Assert.Contains(subject, (await app.Client.GetFromJsonAsync<List<NamedRef>>("/api/subjects"))!);
    }

    [Fact]
    public async Task Duplicate_names_are_a_409()
    {
        var name = $"Room {Guid.NewGuid():N}"[..20];
        await app.PostAsync<RoomRef>("/api/rooms", new RoomInput(name, 10));

        using var res = await app.Client.PostAsJsonAsync("/api/rooms", new RoomInput(name, 12));

        Assert.Equal(HttpStatusCode.Conflict, res.StatusCode);
    }

    [Theory]
    [InlineData("", 10)]
    [InlineData("Room Z", 0)]
    [InlineData("Room Z", 501)]
    public async Task Bad_rooms_are_a_400(string name, int seats)
    {
        using var res = await app.Client.PostAsJsonAsync("/api/rooms", new RoomInput(name, seats));
        Assert.Equal(HttpStatusCode.BadRequest, res.StatusCode);
    }

    [Fact]
    public async Task Blank_teacher_name_is_a_400()
    {
        using var res = await app.Client.PostAsJsonAsync("/api/teachers", new NameInput("   "));
        Assert.Equal(HttpStatusCode.BadRequest, res.StatusCode);
    }
}
