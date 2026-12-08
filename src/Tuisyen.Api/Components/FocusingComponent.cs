using Microsoft.AspNetCore.Components;
using Microsoft.JSInterop;

namespace Tuisyen.Api.Components;

/// <summary>
/// Base for interactive pages that change in place. A button that is disabled while its change runs, or that
/// disappears because the row changed, takes the keyboard focus with it (the browser drops it on the page body), so
/// a keyboard or screen-reader user would start again from the top. Handlers call <see cref="FocusAfterRender"/> with
/// the id of where focus belongs next (the field of a form that opened, the confirm button that replaced the one
/// pressed, the opener when a form closes, or the result notice); the next render moves focus there.
/// After-render runs when the browser has acknowledged a render, which under load can be the render before the
/// target exists; wwwroot/js/focus.js then waits briefly for the element to appear.
/// </summary>
public abstract class FocusingComponent : ComponentBase
{
    /// <summary>Id of the result notice; give the page's message element this id and tabindex="-1".</summary>
    public const string NoticeId = "page-notice";

    private string? focusId;

    [Inject]
    private IJSRuntime Js { get; set; } = null!;

    /// <summary>Moves focus to the element with this id after the next render (if it is there by then).</summary>
    protected void FocusAfterRender(string id) => focusId = id;

    /// <summary>Moves focus to the result notice after the next render.</summary>
    protected void FocusNotice() => focusId = NoticeId;

    protected override async Task OnAfterRenderAsync(bool firstRender)
    {
        try
        {
            if (firstRender)
            {
                // Only the interactive renderer runs this: from now on the page's buttons work. Marked on <body>
                // (data-interactive = this path) for browser tests, which otherwise could click too early; if this
                // first render is the Loading line ([data-loading]), focus.js sets the mark once the content is shown.
                await Js.InvokeVoidAsync("tuisyenInteractive");
            }

            if (focusId is { } id)
            {
                focusId = null;
                await Js.InvokeVoidAsync("tuisyenFocus", id);
            }
        }
        catch (JSDisconnectedException)
        {
            // the circuit went away (tab closed); nothing to mark or focus
        }
    }
}
