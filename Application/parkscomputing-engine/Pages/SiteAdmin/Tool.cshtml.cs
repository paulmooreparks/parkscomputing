using System;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.Extensions.Options;
using ParksComputing.Engine.Identity;
using ParksComputing.Engine.Pages.Services;

namespace ParksComputing.Engine.Pages.SiteAdmin;

/// <summary>
/// /admin/pages/editor and /admin/pages/files on a brochure site: the Editor and Files
/// applets, each on a page of its own, since a brochure site has no window
/// view to open them in. They work over the server's own tools (the admin
/// mount, a draft's preview, the visual editor's document), which answer
/// only the super-user, so these pages do too: anyone else gets 404, and
/// someone signed out is sent to sign in. An Admin who is not the super-user
/// edits pages at /admin/pages.
/// </summary>
public sealed class ToolModel : PageModel {
    private readonly AccountMenu _menu;
    private readonly AccountOptions _accounts;
    private readonly SiteOptions _site;

    public ToolModel(AccountMenu menu, IOptions<AccountOptions> accounts, IOptions<SiteOptions> site) {
        _menu = menu; _accounts = accounts.Value; _site = site.Value;
    }

    [BindProperty(SupportsGet = true, Name = "tool")] public string Tool { get; set; } = "";
    public string Title => Tool == "files" ? "Files" : "Editor";
    /// <summary>The super-user's home folder's name, which the applets show
    /// as ~.</summary>
    public string? HomeName { get; private set; }

    public async Task<IActionResult> OnGetAsync() {
        if (Tool != "editor" && Tool != "files") { return NotFound(); }
        if (!_site.Brochure || !_accounts.Enabled || !_accounts.StaffEnabled) { return NotFound(); }
        if (User.Identity?.IsAuthenticated != true) {
            return Redirect("/account/signin?returnUrl=" + Uri.EscapeDataString(Request.Path + Request.QueryString));
        }
        var state = await _menu.StateAsync(HttpContext);
        if (!state.ServerTools) { return NotFound(); }
        HomeName = state.HomeName;
        return Page();
    }
}
