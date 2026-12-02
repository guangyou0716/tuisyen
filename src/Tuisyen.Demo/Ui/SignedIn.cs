using Microsoft.AspNetCore.Components;
using Tuisyen.Demo.Centre;

namespace Tuisyen.Demo.Ui;

/// <summary>Base for staff pages: sends visitors who are not signed in to /login, and redraws when the centre changes.</summary>
public abstract class SignedIn : ComponentBase, IDisposable
{
    [Inject] protected DemoCentre Centre { get; set; } = null!;
    [Inject] protected NavigationManager Nav { get; set; } = null!;

    /// <summary>Admin-only pages set this; a teacher then sees "Front desk only".</summary>
    protected virtual bool AdminOnly => false;

    protected bool Allowed => Centre.User is not null && (!AdminOnly || Centre.IsAdmin);

    protected override void OnInitialized()
    {
        Centre.Changed += Redraw;
        if (Centre.User is null)
        {
            Nav.NavigateTo($"/login?next={Uri.EscapeDataString(Nav.ToBaseRelativePath(Nav.Uri))}", replace: true);
        }
    }

    private void Redraw() => InvokeAsync(StateHasChanged);

    public void Dispose()
    {
        Centre.Changed -= Redraw;
        GC.SuppressFinalize(this);
    }
}
