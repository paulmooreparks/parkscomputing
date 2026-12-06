using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;
using ParksComputing.Engine.Identity;
using ParksComputing.Engine.Pages.Services;

namespace ParksComputing.Engine.Pages.SiteAdmin;

/// <summary>
/// /admin/pages/menu: the site's menu as lists of entries, which an Admin
/// reorders, renames, removes from and adds pages to, each with a button.
/// It shows the top list of sitenav.xfer and the list inside any of its
/// entries, and the pages that have no entry yet. Each change rewrites only
/// the entry it concerns (Pages/Services/SiteNavDocument.cs) and is saved as
/// any edit is: it names the version it started from, keeps the version it
/// replaces in the history, and needs a session confirmed with a passkey.
/// The rest of the file (the site's name, description and picture, the
/// llms groups) is the super-user's, in the Editor or the text box.
/// </summary>
public sealed class MenuModel : SiteAdminModel {
    private readonly MarkdownPages _pages;

    public MenuModel(SiteEditor editor, StaffAccess staff, IOptions<AccountOptions> accounts, IOptions<SiteOptions> site, MarkdownPages pages)
        : base(editor, staff, accounts, site) { _pages = pages; }

    /// <summary>The lists, or none when the file is one this page cannot
    /// change safely.</summary>
    public IReadOnlyList<SiteNavList> Lists { get; private set; } = Array.Empty<SiteNavList>();
    /// <summary>The pages with no entry in the menu.</summary>
    public IReadOnlyList<SitePage> Loose { get; private set; } = Array.Empty<SitePage>();
    public bool Editable { get; private set; }
    public string? Message { get; private set; }
    public bool Saved { get; private set; }

    [BindProperty] public string Version { get; set; } = "";
    [BindProperty] public string List { get; set; } = "";
    [BindProperty] public int Index { get; set; }
    [BindProperty] public string? Slug { get; set; }
    [BindProperty] public string? Title { get; set; }

    private EditableFile? _file;
    private SiteNavDocument? _doc;
    private Dictionary<string, string> _titles = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>What to call an entry: its own title, else its page's, else its slug.</summary>
    public string NameOf(SiteNavEntry e) =>
        !string.IsNullOrWhiteSpace(e.Title) ? e.Title! : e.Slug is not null && _titles.TryGetValue(e.Slug, out var t) ? t : e.Slug ?? e.Url ?? "(no name)";

    public string HeadingOf(SiteNavList l) => l.Key == SiteNavDocument.Top ? "Main menu" : l.Title;

    private async Task<IActionResult?> LoadAsync() {
        if (await GateAsync() is { } away) { return away; }
        _file = Editor.MenuFile();
        if (_file is null) { return NotFound(); }
        var current = Editor.Read(_file);
        var posted = Version;
        Version = current.Version;
        _doc = SiteNavDocument.Read(current.Text);
        Editable = _doc is not null;
        var pages = _pages.Pages();
        _titles = pages.GroupBy(p => p.Slug, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First().Title, StringComparer.OrdinalIgnoreCase);
        if (_doc is not null) {
            Lists = _doc.Lists;
            var listed = _doc.Slugs();
            Loose = pages.Where(p => !listed.Contains(p.Slug) && !string.Equals(p.Slug, "index", StringComparison.OrdinalIgnoreCase)
                && !p.Slug.EndsWith("-section", StringComparison.OrdinalIgnoreCase)).ToList();
        }
        // A form's version is compared with the file's by the change itself.
        ViewData["PostedVersion"] = posted;
        return null;
    }

    public async Task<IActionResult> OnGetAsync() {
        if (await LoadAsync() is { } away) { return away; }
        // The address says what just happened, rather than a cookie.
        if (Request.Query.ContainsKey("saved")) { Saved = true; Message = "Saved. The menu shows the change now."; }
        return Page();
    }

    private async Task<IActionResult> ChangeAsync(Func<SiteNavDocument, string?> change) {
        if (await LoadAsync() is { } away) { return away; }
        var posted = ViewData["PostedVersion"] as string ?? "";
        if (_doc is null) { Message = "The menu file has something this page can’t change. The super-user can edit it in the Editor."; return Page(); }
        if (!Confirmed) { Message = "Confirm with your passkey first (above), then make the change again."; return Page(); }
        if (!string.Equals(posted, Version, StringComparison.Ordinal)) {
            Message = "The menu changed after you opened this page, so nothing was saved. This is the menu as it is now: make your change again.";
            return Page();
        }
        var text = change(_doc);
        if (text is null) { Message = "That change could not be made. Nothing was saved."; return Page(); }
        var (saved, _) = await Editor.SaveAsync(_file!, text, Version, Who, ClientIp);
        if (!saved) {
            Message = "Someone changed the menu at the same moment, so nothing was saved. Open this page again and make your change.";
            return Page();
        }
        return Redirect("/admin/pages/menu?saved=1");
    }

    public Task<IActionResult> OnPostUpAsync() => ChangeAsync(d => d.Move(List, Index, -1));
    public Task<IActionResult> OnPostDownAsync() => ChangeAsync(d => d.Move(List, Index, 1));
    public Task<IActionResult> OnPostRenameAsync() => ChangeAsync(d => d.Rename(List, Index, Title));
    public Task<IActionResult> OnPostRemoveAsync() => ChangeAsync(d => d.Remove(List, Index));
    /// <summary>Adds a page that exists and has no entry yet.</summary>
    public Task<IActionResult> OnPostAddAsync() => ChangeAsync(d => Loose.Any(p => string.Equals(p.Slug, Slug, StringComparison.Ordinal)) ? d.Add(List, Slug, Title) : null);
}
