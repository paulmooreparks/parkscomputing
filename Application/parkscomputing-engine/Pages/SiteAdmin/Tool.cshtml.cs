using System;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.Extensions.Options;
using ParksComputing.Engine.Identity;
using ParksComputing.Engine.Pages.Services;

namespace ParksComputing.Engine.Pages.SiteAdmin;

/// <summary>
/// /admin/pages/editor and /admin/pages/files on a brochure site: the Editor
/// and Files applets, each on a page of its own, since a brochure site has
/// no window view to open them in. They work over the server's file tools,
/// which serve the super-user with everything and an Admin with the pages
/// and pictures alone (Identity/ServerToolAccess.cs), so these pages serve
/// the same people: anyone else gets 404, and someone signed out is sent to
/// sign in.
/// </summary>
public sealed class ToolModel : PageModel {
    private readonly ServerToolAccess _access;
    private readonly AccountOptions _accounts;
    private readonly SiteOptions _site;

    public ToolModel(ServerToolAccess access, IOptions<AccountOptions> accounts, IOptions<SiteOptions> site) {
        _access = access; _accounts = accounts.Value; _site = site.Value;
    }

    [BindProperty(SupportsGet = true, Name = "tool")] public string Tool { get; set; } = "";
    public string Title => Tool == "files" ? "Files" : "Editor";
    /// <summary>The caller's home folder's name, which the applets show as ~.</summary>
    public string? HomeName { get; private set; }

    public async Task<IActionResult> OnGetAsync() {
        if (Tool != "editor" && Tool != "files") { return NotFound(); }
        if (!_site.Brochure || !_accounts.Enabled || !_accounts.StaffEnabled) { return NotFound(); }
        if (User.Identity?.IsAuthenticated != true) {
            return Redirect("/account/signin?returnUrl=" + Uri.EscapeDataString(Request.Path + Request.QueryString));
        }
        var caller = await _access.ForAsync(User);
        if (caller is null) { return NotFound(); }
        HomeName = caller.Home;
        return Page();
    }
}
