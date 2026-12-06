using System;
using System.IO;
using System.Linq;
using System.Security.Claims;
using System.Threading.Tasks;

using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Options;

using ParksComputing.Engine.Pages.Services;

namespace ParksComputing.Engine.Identity;

/// <summary>Who is calling the server's file and editor tools: the account,
/// its home folder's name, and whether it has the pages and pictures alone.</summary>
public sealed record ToolCaller(IdentityUser User, string Home, bool PagesOnly);

/// <summary>
/// Who may use the server's file tools (the admin mount under Files and the
/// Editor, and the visual editor's document), and how much of the server.
///
/// The super-user, or on the edit origin any admin, has all of it, as
/// before. On a brochure site an Admin who is not the super-user has the
/// pages and the pictures and nothing else (<see cref="PagesScope"/>): the
/// same pages /admin/pages already lets them rewrite, with the Editor's
/// visual view, new pages, and pictures to put in them. The stylesheet, the
/// navigation file, the header, footer and head sections, the server's
/// settings and every home folder stay the super-user's. Elsewhere an Admin
/// has none of it, as before.
/// </summary>
public sealed class ServerToolAccess {
    private readonly UserManager<IdentityUser> _users;
    private readonly AdminSessions _sessions;
    private readonly StaffAccess _staff;
    private readonly SiteOptions _site;

    public ServerToolAccess(UserManager<IdentityUser> users, AdminSessions sessions, StaffAccess staff, IOptions<SiteOptions> site) {
        _users = users; _sessions = sessions; _staff = staff; _site = site.Value;
    }

    /// <summary>The caller, or null for anyone the tools do not serve.</summary>
    public async Task<ToolCaller?> ForAsync(ClaimsPrincipal principal) {
        if (principal.Identity?.IsAuthenticated != true) { return null; }
        var me = await _users.GetUserAsync(principal);
        if (me is null) { return null; }
        if (principal.IsInRole(AdminOptions.Role) && await _sessions.MaySignInAsync(me)) {
            return new ToolCaller(me, ServerFiles.HomeNameOf(me), false);
        }
        if (_site.Brochure && me.EmailConfirmed && await _staff.AllowedAsync(principal, confirmed: false)) {
            return new ToolCaller(me, ServerFiles.HomeNameOf(me), true);
        }
        return null;
    }
}

/// <summary>
/// What an Admin of a brochure site has of the server's files: the pages,
/// which are the Markdown and HTML files directly in content/, and the
/// pictures, which are the picture files and folders under images/. A
/// layout part (a file whose name ends in -section) is not a page, an SVG
/// is not offered as a picture because it can hold script, and no name may
/// begin with a dot. Everything is in the web root; no other root is theirs.
/// </summary>
public static class PagesScope {
    private static readonly string[] PageTypes = { ".md", ".html" };
    private static readonly string[] PictureTypes = { ".png", ".jpg", ".jpeg", ".webp", ".gif", ".avif" };

    private static string[]? Parts(string root, string? rel) {
        if (root != ServerFiles.WebRoot) { return null; }
        var parts = (rel ?? "").Replace('\\', '/').Trim('/').Split('/', StringSplitOptions.RemoveEmptyEntries);
        return parts.Length == 0 || parts.Any(p => p.StartsWith('.')) ? null : parts;
    }

    /// <summary>Whether a path is a page or a picture, or with directory a
    /// folder of pictures: something an Admin may read, write, move, delete
    /// and restore.</summary>
    public static bool Allows(string root, string? rel, bool directory) {
        if (Parts(root, rel) is not { } parts) { return false; }
        var name = parts[^1];
        var type = Path.GetExtension(name).ToLowerInvariant();
        if (parts[0] == "content") {
            return !directory && parts.Length == 2 && PageTypes.Contains(type)
                && !Path.GetFileNameWithoutExtension(name).EndsWith("-section", StringComparison.OrdinalIgnoreCase);
        }
        if (parts[0] == "images") {
            return parts.Length >= 2 && (directory || PictureTypes.Contains(type));
        }
        return false;
    }

    /// <summary>Whether a listing shows a path: what <see cref="Allows"/>
    /// allows, and the two folders that hold it.</summary>
    public static bool Shows(string root, string? rel, bool directory) =>
        Allows(root, rel, directory) || (directory && root == ServerFiles.WebRoot && (rel == "content" || rel == "images"));
}
