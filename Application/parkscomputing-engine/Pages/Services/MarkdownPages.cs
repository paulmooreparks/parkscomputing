using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using HtmlAgilityPack;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.Options;

namespace ParksComputing.Engine.Pages.Services;

/// <summary>A page as an AI reader or a search engine gets it: its title,
/// description, when it was written and last changed, the picture that
/// stands for it in a link preview (the one it chooses, or else its first)
/// with that picture's alt text, and its Markdown body. Faq holds the
/// questions and answers of a page whose front matter says faq: true
/// (FaqData), and is null for any other page. TermsVersion is the version of
/// the terms a page prints above a form's tick box, from terms-version in its
/// front matter, which goes with the tick to PFO (Forms/PfoSender.cs).</summary>
public sealed record MarkdownPage(string Slug, string Title, string? Description, DateTime? Date, DateTime Modified, string? Image, string Body, string? ImageAlt = null, bool Unlisted = false, IReadOnlyList<FaqItem>? Faq = null, string? TermsVersion = null) {
    /// <summary>The description, or else the page's opening words, for a
    /// page that gives none.</summary>
    public string Summary {
        get {
            if (!string.IsNullOrWhiteSpace(Description)) { return Description!; }
            var para = Body.Split("\n\n").Select(p => p.Trim())
                .FirstOrDefault(p => p.Length > 0 && !p.StartsWith('#') && !p.StartsWith('!') && !p.StartsWith('|') && !p.StartsWith('>'));
            if (para is null) { return Title; }
            var text = Regex.Replace(para, @"!\[[^\]]*\]\([^)]*\)", "");
            text = Regex.Replace(text, @"\[([^\]]*)\]\([^)]*\)", "$1");
            text = Regex.Replace(text, @"[*_`]+", "").Replace('\n', ' ').Trim();
            return text.Length <= 200 ? text : Regex.Replace(text[..200], @"\s+\S*$", "") + "…";
        }
    }
}

/// <summary>A page in the order the site gives its pages, with the group it
/// belongs to: "Pages" for the top level, a section's title for that
/// section's pages, and "Optional" for content pages the navigation does not
/// list, such as policies.</summary>
public sealed record SitePage(string Slug, string Title, string? Description, string Group);

/// <summary>
/// The site in the forms machines read (Architecture/padmajairam-port-
/// design.md, "Readable by AI" and "Search engines"): each page as Markdown
/// at its own address with .md added, /llms.txt, which lists the pages'
/// Markdown as llmstxt.org proposes, and the page list behind /sitemap.xml.
/// A page written in Markdown is given as it is written; one written in HTML
/// is turned into Markdown. A page that is part of the layout (a "-section"
/// file) or an applet is not a page to read.
/// </summary>
public sealed class MarkdownPages {
    private static readonly Regex SlugPattern = new(@"^[A-Za-z0-9_-]+$", RegexOptions.Compiled);
    private readonly IWebHostEnvironment _env;
    private readonly INavService _nav;
    private readonly SiteOptions _site;
    private readonly FileCache _cache;

    public MarkdownPages(IWebHostEnvironment env, INavService nav, IOptions<SiteOptions> site, FileCache cache) {
        _env = env; _nav = nav; _site = site.Value; _cache = cache;
    }

    private string ContentDir => Path.Combine(_env.WebRootPath, "content");

    /// <summary>The site's own origin for whole addresses: Site:Origin when
    /// it is set, since behind a tunnel the request says http and an
    /// internal host, or else the request's.</summary>
    public string OriginOr(string requestOrigin) =>
        string.IsNullOrWhiteSpace(_site.Origin) ? requestOrigin : _site.Origin!.TrimEnd('/');

    /// <summary>Whether a slug is a page someone reads: a content file that
    /// is not part of the layout and is not an applet.</summary>
    public bool IsReadable(string slug) => Load(slug) is not null;

    /// <summary>Whether a content path is a part of the layout, such as
    /// header-section or llms-section, rather than a page: its last name ends
    /// in -section. The site never serves one as a page of its own.</summary>
    public static bool IsLayoutPart(string slug) =>
        slug.TrimEnd('/').Split('/')[^1].EndsWith("-section", StringComparison.OrdinalIgnoreCase);

    /// <summary>The address of a page's Markdown: the page's own address
    /// with .md added, and /index.md for the home page.</summary>
    public string MarkdownUrlOf(string slug) =>
        slug == "index" ? "/index.md" : _site.UrlOf(slug).TrimEnd('/') + ".md";

    /// <summary>The page's own address: / for the home page.</summary>
    public string PageUrlOf(string slug) => slug == "index" ? "/" : _site.UrlOf(slug);

    /// <summary>A page as machines read it, made from its file only when the
    /// file has changed since it was last made (FileCache), since the layout
    /// asks for it on every page view and llms.txt and the sitemap for every
    /// page at once.</summary>
    public MarkdownPage? Load(string slug) {
        if (!SlugPattern.IsMatch(slug) || IsLayoutPart(slug)) { return null; }
        var md = Path.Combine(ContentDir, slug + ".md");
        if (File.Exists(md)) { return WithLists(_cache.Get(md, "markdown-page", p => FromMarkdown(slug, File.ReadAllText(p), File.GetLastWriteTimeUtc(p)))); }
        var html = Path.Combine(ContentDir, slug + ".html");
        if (File.Exists(html)) { return WithLists(_cache.Get(html, "markdown-page", p => FromHtml(slug, File.ReadAllText(p), File.GetLastWriteTimeUtc(p)))); }
        return null;
    }

    /* A <posts-content section="..."> list in an HTML page stands in its
       Markdown as a placeholder of letters and digits, which the Markdown
       conversion leaves alone, so the cached page doesn't hold the list.
       The list is filled in from the section's entries each time the page
       is read, since their titles, dates and descriptions come from the
       entries' own files and change without this page changing. */
    private static readonly Regex ListPlaceholder = new("POSTSLIST([0-9A-F]+)END", RegexOptions.Compiled);

    private static string PlaceholderFor(string section) => "POSTSLIST" + Convert.ToHexString(Encoding.UTF8.GetBytes(section)) + "END";

    private MarkdownPage? WithLists(MarkdownPage? page) {
        if (page is null || !page.Body.Contains("POSTSLIST", StringComparison.Ordinal)) { return page; }
        var root = _nav.GetRoot();
        return page with {
            Body = ListPlaceholder.Replace(page.Body, m => {
                var section = Encoding.UTF8.GetString(Convert.FromHexString(m.Groups[1].Value));
                return string.Join("\n", NavService.SectionEntries(root, section).Select(n => {
                    var line = new StringBuilder("- [").Append(n.Title ?? n.Slug).Append("](").Append(n.Url ?? _site.UrlOf(n.Slug!)).Append(')');
                    if (n.Date is { } d) { line.Append(", ").Append(d.ToString("yyyy-MM-dd")); }
                    if (!string.IsNullOrWhiteSpace(n.Description)) { line.Append(": ").Append(n.Description); }
                    return line.ToString();
                }));
            })
        };
    }

    private static MarkdownPage FromMarkdown(string slug, string raw, DateTime written) {
        string body = raw;
        var fields = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (raw.StartsWith("---")) {
            int second = raw.IndexOf("\n---", 3, StringComparison.Ordinal);
            if (second > -1) {
                foreach (var line in raw.Substring(3, second - 3).Split('\n')) {
                    if (line.Length == 0 || char.IsWhiteSpace(line[0])) { continue; }
                    int colon = line.IndexOf(':');
                    if (colon > 0) { fields[line[..colon].Trim()] = line[(colon + 1)..].Trim().Trim('"'); }
                }
                body = raw[(second + 4)..].TrimStart('\r', '\n');
            }
        }
        var title = fields.GetValueOrDefault("title") ?? Regex.Match(body, @"^#\s+(.+)$", RegexOptions.Multiline).Groups[1].Value.Trim();
        // The page's own first heading is its title, which the export puts
        // first itself.
        body = Regex.Replace(body, @"\A\s*#\s+.+\r?\n", "").Trim();
        body = Regex.Replace(body, @"<posts-content\b[^>]*?\bsection=""([^""]+)""[^>]*>\s*(</posts-content>)?", m => PlaceholderFor(m.Groups[1].Value));
        var date = ParseDate(fields.GetValueOrDefault("date"));
        var modified = ParseDate(fields.GetValueOrDefault("lastmodified")) ?? date ?? written;
        // The picture for a link preview: the one the front matter chooses,
        // or else the first in the page, each with its alt text.
        var first = Regex.Match(body, @"!\[(?<alt>[^\]]*)\]\((?<src>[^)\s]+)");
        var chosen = fields.GetValueOrDefault("image");
        var image = string.IsNullOrWhiteSpace(chosen) ? (first.Success ? first.Groups["src"].Value : null) : chosen;
        var alt = string.IsNullOrWhiteSpace(chosen) ? (first.Success ? first.Groups["alt"].Value : null) : fields.GetValueOrDefault("image-alt");
        return new MarkdownPage(slug, title.Length > 0 ? title : slug, fields.GetValueOrDefault("description"), date, modified,
            image, body, string.IsNullOrWhiteSpace(alt) ? null : alt,
            Yes(fields.GetValueOrDefault("unlisted")),
            Yes(fields.GetValueOrDefault("faq")) && FaqData.From(body) is { Count: > 0 } faq ? faq : null,
            fields.GetValueOrDefault("terms-version") is { Length: > 0 } terms ? terms : null);
    }

    /// <summary>Whether a front matter setting is switched on.</summary>
    private static bool Yes(string? value) =>
        value is not null && (value.Equals("true", StringComparison.OrdinalIgnoreCase) || value.Equals("yes", StringComparison.OrdinalIgnoreCase));

    private static MarkdownPage? FromHtml(string slug, string raw, DateTime written) {
        var doc = new HtmlDocument();
        doc.LoadHtml(raw);
        if (doc.DocumentNode.SelectSingleNode("//meta[@name='applet-page']") is not null) { return null; }
        var body = doc.DocumentNode.SelectSingleNode("//body") ?? doc.DocumentNode;
        // A page that is only an applet mount has nothing to read.
        if (body.SelectSingleNode(".//*[@data-applet]") is not null && body.InnerText.Trim().Length < 40) { return null; }
        foreach (var n in body.SelectNodes(".//script|.//style|.//noscript|.//iframe|.//nav[@data-page-menu]")?.ToList() ?? new()) { n.Remove(); }
        foreach (var list in body.SelectNodes(".//posts-content[@section]")?.ToList() ?? new()) {
            var placeholder = HtmlNode.CreateNode("<p>" + PlaceholderFor(list.GetAttributeValue("section", "")) + "</p>");
            list.ParentNode.ReplaceChild(placeholder, list);
        }
        var title = WebDecode(doc.DocumentNode.SelectSingleNode("//title")?.InnerText);
        var h1 = body.SelectSingleNode(".//h1");
        if (h1 is not null) { title = WebDecode(h1.InnerText) ?? title; h1.Remove(); }
        var description = WebDecode(doc.DocumentNode.SelectSingleNode("//meta[@name='description']")?.GetAttributeValue("content", null));
        var date = ParseDate(Meta(doc, "date"));
        var modified = ParseDate(Meta(doc, "last-modified")) ?? date ?? written;
        // The picture for a link preview: the one the page's head chooses
        // with og:image, or else the first in the page, each with its alt text.
        var chosen = Property(doc, "og:image");
        var firstImg = body.SelectSingleNode(".//img[@src]");
        var image = chosen ?? firstImg?.GetAttributeValue("src", null);
        var alt = chosen is not null ? Property(doc, "og:image:alt") : WebDecode(firstImg?.GetAttributeValue("alt", null));
        var converter = new ReverseMarkdown.Converter(new ReverseMarkdown.Config {
            UnknownTags = ReverseMarkdown.Config.UnknownTagsOption.Bypass,
            GithubFlavored = true,
            RemoveComments = true,
            SmartHrefHandling = true
        });
        var md = converter.Convert(body.InnerHtml);
        md = Regex.Replace(md, @"\n{3,}", "\n\n").Trim();
        // An HTML page is unlisted when its own head asks search engines not to index it.
        bool unlisted = (Meta(doc, "robots") ?? "").Contains("noindex", StringComparison.OrdinalIgnoreCase);
        return new MarkdownPage(slug, title ?? slug, description, date, modified, image, md, string.IsNullOrWhiteSpace(alt) ? null : alt, unlisted);
    }

    /// <summary>A meta element's content by http-equiv or name, either case.</summary>
    private static string? Meta(HtmlDocument doc, string key) =>
        doc.DocumentNode.SelectNodes("//meta")?.FirstOrDefault(m =>
            string.Equals(m.GetAttributeValue("http-equiv", ""), key, StringComparison.OrdinalIgnoreCase)
            || string.Equals(m.GetAttributeValue("name", ""), key, StringComparison.OrdinalIgnoreCase))
        ?.GetAttributeValue("content", null);

    /// <summary>Whether a meta element is a link-preview tag: an og: or
    /// article: property, or a twitter: name.</summary>
    public static bool IsSharingTag(HtmlNode meta) =>
        meta.GetAttributeValue("property", "") is var p && (p.StartsWith("og:", StringComparison.OrdinalIgnoreCase) || p.StartsWith("article:", StringComparison.OrdinalIgnoreCase))
        || meta.GetAttributeValue("name", "").StartsWith("twitter:", StringComparison.OrdinalIgnoreCase);

    /// <summary>An Open Graph meta element's content by its property, or
    /// null when the head has none or it is empty.</summary>
    private static string? Property(HtmlDocument doc, string property) =>
        WebDecode(doc.DocumentNode.SelectNodes("//head/meta[@property]")?.FirstOrDefault(m =>
            string.Equals(m.GetAttributeValue("property", ""), property, StringComparison.OrdinalIgnoreCase))
        ?.GetAttributeValue("content", null)) is { Length: > 0 } v ? v : null;

    private static string? WebDecode(string? s) => s is null ? null : System.Net.WebUtility.HtmlDecode(s).Trim();

    private static DateTime? ParseDate(string? s) =>
        DateTime.TryParse(s, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.AssumeUniversal | System.Globalization.DateTimeStyles.AdjustToUniversal, out var d) ? d : null;

    /// <summary>Every page of the site in order, each once, and only pages
    /// there is something to read on, leaving out a page that is unlisted
    /// (unlisted: true in its front matter, or a noindex robots meta in an
    /// HTML page's head), which is reached only by its own address: first the groups sitenav.xfer's llms
    /// list gives, if it has one, then the home page and the other top-level
    /// pages, then each section's pages, then any other content page.</summary>
    public IReadOnlyList<SitePage> Pages() {
        var root = _nav.GetRoot();
        var list = new List<SitePage>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        void Add(string slug, string? title, string? description, string group) {
            if (seen.Contains(slug)) { return; }
            var page = Load(slug);
            if (page is null) { return; }
            seen.Add(slug);
            if (page.Unlisted) { return; }
            list.Add(new SitePage(slug, title ?? page.Title, description ?? page.Description, group));
        }
        foreach (var group in (root.Llms ?? Array.Empty<NavNode>()).Where(g => !string.IsNullOrWhiteSpace(g.Title))) {
            foreach (var n in group.Nav ?? Array.Empty<NavNode>()) {
                if (n.Url == "/" || string.Equals(n.Slug, "index", StringComparison.OrdinalIgnoreCase)) {
                    Add("index", n.Title ?? "Home", n.Description ?? root.Description, group.Title!);
                    continue;
                }
                if (string.IsNullOrEmpty(n.Slug) || !string.IsNullOrEmpty(n.Url)) { continue; }
                // The menu's entry for the page gives what this one leaves out,
                // as the menu's grouping below would have.
                var listed = _nav.GetNavNode(n.Slug);
                Add(n.Slug, n.Title ?? listed?.Title, n.Description ?? listed?.Description, group.Title!);
            }
        }
        Add("index", "Home", root.Description, "Pages");
        foreach (var n in (root.Nav ?? Array.Empty<NavNode>()).Where(n => !string.IsNullOrEmpty(n.Slug) && !n.External && n.Url != "/")) {
            if (n.Nav is { Length: > 0 }) { continue; }
            Add(n.Slug!, n.Title, n.Description, "Pages");
        }
        foreach (var section in NavService.Sections(root)) {
            var group = section.Title ?? section.Slug!;
            Add(section.Slug!, section.Title, section.Description, group);
            foreach (var n in section.Nav!.Where(n => !string.IsNullOrEmpty(n.Slug) && !n.External)) { Add(n.Slug!, n.Title, n.Description, group); }
        }
        if (Directory.Exists(ContentDir)) {
            foreach (var slug in Directory.EnumerateFiles(ContentDir).Where(f => f.EndsWith(".md") || f.EndsWith(".html"))
                         .Select(Path.GetFileNameWithoutExtension).OfType<string>().Distinct().OrderBy(s => s)) {
                Add(slug, null, null, "Optional");
            }
        }
        return list;
    }

    /// <summary>A page's Markdown as it is served: its title, its
    /// description as a quotation, where it lives and when it was written,
    /// then the page, with the site's own links made whole so they still
    /// lead somewhere when the text is read elsewhere.</summary>
    public string Render(MarkdownPage page, string origin) {
        var sb = new StringBuilder();
        sb.Append("# ").AppendLine(page.Title).AppendLine();
        if (!string.IsNullOrWhiteSpace(page.Description)) { sb.Append("> ").AppendLine(page.Description).AppendLine(); }
        sb.Append("Address: ").AppendLine(origin + PageUrlOf(page.Slug));
        if (page.Date is { } d) { sb.Append("Published: ").AppendLine(d.ToString("yyyy-MM-dd")); }
        sb.AppendLine();
        sb.AppendLine(Absolute(page.Body, origin));
        return sb.ToString();
    }

    private static string Absolute(string md, string origin) =>
        Regex.Replace(md, @"\]\((/[^)\s]*)", m => "](" + origin + m.Groups[1].Value);

    /// <summary>The file a site writes by hand for llms.txt, such as a list
    /// of key facts. It is a "-section" file, so it is never a page of its
    /// own.</summary>
    public const string LlmsSectionFile = "llms-section.md";

    /// <summary>/llms.txt: the site's name and description, then what the
    /// site wrote by hand in content/llms-section.md, if anything, then its
    /// pages in the order Pages() gives them, each group under its own
    /// heading; Optional is the heading llmstxt.org reserves for what a
    /// reader may skip.</summary>
    public string LlmsTxt(string origin) {
        var root = _nav.GetRoot();
        var sb = new StringBuilder();
        sb.Append("# ").AppendLine(root.FullName() is { Length: > 0 } name ? name : "This site").AppendLine();
        if (!string.IsNullOrWhiteSpace(root.Description)) { sb.Append("> ").AppendLine(root.Description).AppendLine(); }
        var section = _cache.Get(Path.Combine(ContentDir, LlmsSectionFile), "llms-section", p => File.ReadAllText(p).Replace("\r\n", "\n").Trim());
        if (!string.IsNullOrEmpty(section)) { sb.AppendLine(Absolute(section, origin)).AppendLine(); }
        sb.AppendLine("Each page below is also available as Markdown at the address listed. The site's pages are the same text in HTML at the same address without .md.");
        foreach (var group in Pages().GroupBy(p => p.Group)) {
            sb.AppendLine().Append("## ").AppendLine(group.Key).AppendLine();
            foreach (var p in group) {
                sb.Append("- [").Append(p.Title).Append("](").Append(origin).Append(MarkdownUrlOf(p.Slug)).Append(')');
                if (!string.IsNullOrWhiteSpace(p.Description)) { sb.Append(": ").Append(p.Description); }
                sb.AppendLine();
            }
        }
        return sb.ToString();
    }

    /// <summary>/sitemap.xml: every page's address and when it last
    /// changed, as sitemaps.org defines.</summary>
    public string SitemapXml(string origin) {
        var sb = new StringBuilder();
        sb.AppendLine("<?xml version=\"1.0\" encoding=\"UTF-8\"?>");
        sb.AppendLine("<urlset xmlns=\"http://www.sitemaps.org/schemas/sitemap/0.9\">");
        foreach (var p in Pages()) {
            var page = Load(p.Slug)!;
            sb.Append("  <url><loc>").Append(System.Security.SecurityElement.Escape(origin + PageUrlOf(p.Slug))).Append("</loc>")
              .Append("<lastmod>").Append(page.Modified.ToString("yyyy-MM-dd")).AppendLine("</lastmod></url>");
        }
        sb.AppendLine("</urlset>");
        return sb.ToString();
    }
}
