using System.Net;

namespace Tuisyen.Api.Tests;

/// <summary>The Students page as served: an Edit button per student, and the students who left with Bring back.</summary>
public sealed class StudentAdminPagesTests(ApiFixture app) : IClassFixture<ApiFixture>
{
    [Fact]
    public async Task Students_page_has_edit_buttons_and_lists_students_who_left()
    {
        var kit = new EnrolmentKit(app.Client, await app.NewSetupAsync(seats: 20));
        var staying = await kit.NewStudentAsync("Staying Pupil (demo)");
        var leaving = await kit.NewStudentAsync("Leaving Pupil (demo)");
        (await app.Client.PostAsync(new Uri($"/api/students/{leaving.Id}/deactivate", UriKind.Relative), null)).EnsureSuccessStatusCode().Dispose();

        using var res = await app.Client.GetAsync(new Uri("/students", UriKind.Relative));
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        var html = WebUtility.HtmlDecode(await res.Content.ReadAsStringAsync());

        Assert.Contains($"id=\"edit-btn-{staying.Id}\"", html, StringComparison.Ordinal);
        Assert.Contains("aria-label=\"Edit Staying Pupil (demo)\"", html, StringComparison.Ordinal);
        Assert.DoesNotContain($"id=\"edit-btn-{leaving.Id}\"", html, StringComparison.Ordinal); // not in the main list
        var leftList = html[html.IndexOf("class=\"card leftlist\"", StringComparison.Ordinal)..];
        Assert.Contains("Students who left", leftList, StringComparison.Ordinal);
        Assert.Contains("Leaving Pupil (demo)", leftList, StringComparison.Ordinal);
        Assert.Contains($"id=\"back-btn-{leaving.Id}\"", leftList, StringComparison.Ordinal);
        Assert.Contains("aria-label=\"Bring back Leaving Pupil (demo)\"", leftList, StringComparison.Ordinal);
        Assert.DoesNotContain("student-edit-card", html, StringComparison.Ordinal); // the card only opens on Edit
    }
}
