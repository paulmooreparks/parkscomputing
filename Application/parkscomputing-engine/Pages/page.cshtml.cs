using System.Globalization;
using System.Linq;
using System.Net.Http;
using System.Text.Json;
using System.Threading.Tasks;
using System;
using System.Xml;
using HtmlAgilityPack;

using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.Extensions.Hosting;
using Microsoft.AspNetCore.Hosting;
using System.IO;
using ParksComputing.Engine.Pages.Services;
using ParksComputing.Engine.Pages.Models;
using System.Collections.Generic;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.DependencyInjection;
using Markdig;
using ParksComputing.Engine.Api;

namespace ParksComputing.Engine.Pages {
    public class PageLoaderModel : Microsoft.AspNetCore.Mvc.RazorPages.PageModel {
        public string? Title { get; set; }
        public string? PageContent { get; set; }
        public string? CreatedGmt { get; set; }
        public string? ModifiedGmt { get; set; }
        public DateTime CreateDate { get; set; } = DateTime.UtcNow;
        public DateTime ModifiedDate { get; set; } = DateTime.UtcNow;
        public string? Created { get; set; }
        public string? Modified { get; set; }
        public string Description { get; set; } = string.Empty;
        public string? Language { get; set; } = "en-us";

        public bool CommentsAllowed { get; set; } = false;
        public bool CommentsEnabled { get; set; } = false;
        public HtmlNodeCollection? MetaElements { get; set; }
        public HtmlNodeCollection? LinkElements { get; set; }
        public HtmlNodeCollection? StyleElements { get; set; }
        public HtmlNodeCollection? HeadScriptElements { get; set; }
        public HtmlNodeCollection? BodyScriptElements { get; set; }

        AppServices Services { get; set; }

        public INavService NavService { get; set; }
        protected IWebHostEnvironment Environment { get; set; }
        protected IHttpClientFactory ClientFactory { get; set; }

        public PageLoaderModel(AppServices services) {
            Services = services;
            Environment = services.Environment;
            ClientFactory = services.ClientFactory;
            NavService = services.NavService;
        }

        virtual public Task<IActionResult> OnGetAsync() {
            object? sectionObject = HttpContext.Request.RouteValues["section"]!;
            object? slugObject = HttpContext.Request.RouteValues["slug"];
            string slug = sectionObject?.ToString()!;

            if (slugObject is not null) {
                slug = slugObject.ToString()!.Trim('/');
            }

            // /preview/{token}: an unpublished draft from the edit origin's
            // Editor, rendered as the page it would become
            // (Architecture/admin-and-identity-design.md, A11). Never indexed
            // or cached; an unknown or expired token names nothing.
            if (string.Equals(sectionObject?.ToString(), "preview", StringComparison.OrdinalIgnoreCase) && slugObject is not null) {
                var draft = HttpContext.RequestServices.GetService<ParksComputing.Engine.Identity.PreviewDrafts>()?.Find(slug);
                if (draft is null) {
                    return Task.FromResult<IActionResult>(NotFound());
                }
                Response.Headers["X-Robots-Tag"] = "noindex, nofollow";
                Response.Headers.CacheControl = "no-cache, no-store";
                ViewData["PageId"] = draft.Slug;
                // A draft's preview shows no discussion (Pages/Shared/_DiscussionMount.cshtml).
                ViewData["Draft"] = true;
                return RetrievePage(draft.Slug, draft);
            }

            return RetrievePage(slug);
        }

        protected Task<IActionResult> RetrievePage(string slug, ParksComputing.Engine.Identity.PreviewDrafts.Draft? draft = null) {
            try {
                // A content path is plain names joined by slashes, such as a
                // book's chapter (maize/version-2/isa), and nothing else, so
                // it can only name a file inside content/.
                if (!BookService.IsSafePath(slug)) {
                    return Task.FromResult<IActionResult>(NotFound());
                }
                // A part of the layout, such as header-section or llms-section,
                // is not a page. Only the editor's preview of a draft shows one.
                if (draft is null && MarkdownPages.IsLayoutPart(slug)) {
                    return Task.FromResult<IActionResult>(NotFound());
                }
                // The Account applet's page is /account, where a site has
                // accounts; its window's Open as a page names /page/account.
                if (slug == ArticleContentService.AccountKey && draft is null &&
                    HttpContext.RequestServices.GetService<Microsoft.Extensions.Options.IOptions<ParksComputing.Engine.Identity.AccountOptions>>()?.Value.Enabled == true) {
                    return Task.FromResult<IActionResult>(Redirect("/account"));
                }
                // The privacy policy and the terms of use are /privacy and /terms; their windows' Open as a page names /page/privacy and /page/terms.
                if (ParksComputing.Engine.Identity.PolicyDocuments.IsPolicy(slug) && draft is null) {
                    return Task.FromResult<IActionResult>(Redirect("/" + slug));
                }
                // The Server log's page is /logs.
                if (slug == ArticleContentService.LogsKey && draft is null) {
                    return Task.FromResult<IActionResult>(Redirect("/logs"));
                }
                // Visits' page is /visits.
                if (slug == ArticleContentService.VisitsKey && draft is null) {
                    return Task.FromResult<IActionResult>(Redirect("/visits"));
                }
                // The moderation queue's page is /moderation; its window's Open as a page names /page/moderation.
                if (slug == ArticleContentService.ModerationKey && draft is null) {
                    return Task.FromResult<IActionResult>(Redirect("/moderation"));
                }
                // A book's main page or chapter shows inside its contents. A
                // chapter's file is the one its book names, wherever the
                // book's front matter put its folder.
                var books = HttpContext.RequestServices.GetService<BookService>();
                string? chapterFile = null;
                if (draft is null && books?.Locate(slug) is { } inBook) {
                    ViewData["Book"] = inBook.Book;
                    ViewData["BookChapter"] = inBook.ChapterPath;
                    if (inBook.ChapterPath.Length > 0) { chapterFile = books.FileOf(inBook.Book, inBook.ChapterPath); }
                }
                if (chapterFile is not null) {
                    return LoadMarkdownAndRender(chapterFile, slug);
                }
                var baseDir = $"{Environment.WebRootPath}/content";
                // A draft stands in for its file, which may not exist yet.
                if (draft is not null) {
                    var draftPath = Path.Combine(baseDir, slug + draft.Extension);
                    if (draft.Extension == ".md") {
                        return LoadMarkdownAndRender(draftPath, slug, draft.Text);
                    }
                    var draftDoc = new HtmlDocument();
                    draftDoc.LoadHtml(draft.Text);
                    return ExtractAndRender(draftDoc, slug);
                }

                // Prefer markdown first
                var mdPath = Path.Combine(baseDir, slug + ".md");
                if (System.IO.File.Exists(mdPath)) {
                    return LoadMarkdownAndRender(mdPath, slug);
                }

                // Fallback to raw HTML
                var htmlPath = Path.Combine(baseDir, slug + ".html");
                if (System.IO.File.Exists(htmlPath)) {
                    var doc = new HtmlDocument();
                    doc.Load(htmlPath);
                    return ExtractAndRender(doc, slug);
                }

                // An installed applet package's page, which the catalogue
                // writes from its manifest (Pages/Services/AppletCatalog.cs).
                var packaged = HttpContext.RequestServices.GetService<AppletCatalog>()?.PageDocument(slug);
                if (packaged is not null) {
                    var packageDoc = new HtmlDocument();
                    packageDoc.LoadHtml(packaged);
                    return ExtractAndRender(packageDoc, slug);
                }

                return Task.FromResult<IActionResult>(NotFound());
            }
            catch (Exception) {
                return Task.FromResult<IActionResult>(StatusCode(500));
            }
        }

        private Task<IActionResult> LoadMarkdownAndRender(string mdPath, string slug, string? text = null) {
            try {
                string raw = text ?? System.IO.File.ReadAllText(mdPath);
                var (frontMatter, body) = SplitFrontMatter(raw);
                var metadata = ParseFrontMatter(frontMatter, mdPath);

                // The site's one renderer, which the window and the editor
                // share (Pages/Services/SiteMarkdown.cs). If the title is
                // missing, the first heading gives it below.
                // A form in the page takes its hidden fields, such as an
                // invitation code, from the address's query, and a page with a
                // form is never cached (Forms/SiteForms.cs).
                var markdown = HttpContext.RequestServices.GetRequiredService<SiteMarkdown>();
                var query = Request.Query;
                var context = ShortcodeContext.For(markdown, slug) with { Query = key => query.TryGetValue(key, out var v) && v.Count == 1 ? v[0] : null };
                string htmlBody = markdown.Render(markdown.Parse(body), context);
                ParksComputing.Engine.Forms.SiteForms.SetPageHeaders(Response.Headers, context.FormsDrawn);

                // Detect code blocks to decide whether to inject highlight.js assets.
                bool hasCodeBlocks = htmlBody.Contains("<pre><code", StringComparison.OrdinalIgnoreCase);
                bool hasMermaidBlocks = htmlBody.Contains("language-mermaid", StringComparison.OrdinalIgnoreCase);
                ViewData["IsMarkdown"] = true; // signal to layout
                if (hasCodeBlocks) { ViewData["HasCodeBlocks"] = true; }
                if (hasMermaidBlocks) { ViewData["HasMermaid"] = true; }

                if (string.IsNullOrWhiteSpace(metadata.Title)) {
                    metadata.Title = ExtractFirstHeading(htmlBody) ?? slug;
                }

                // Build synthetic HTML document so existing parsing logic still works
                string bodyHighlight = hasCodeBlocks ? "<script>hljs.highlightAll();</script>" : string.Empty;

                string synthetic = $"<html lang=\"{metadata.Lang}\"><head><title>{System.Net.WebUtility.HtmlEncode(metadata.Title)}</title>" +
                                   $"<meta http-equiv=\"date\" content=\"{metadata.DateUtc:yyyy'-'MM'-'dd'T'HH':'mm':'ss}\" />" +
                                   $"<meta http-equiv=\"last-modified\" content=\"{metadata.LastModifiedUtc:yyyy'-'MM'-'dd'T'HH':'mm':'ss}\" />" +
                                   (string.IsNullOrWhiteSpace(metadata.Description) ? string.Empty : $"<meta name=\"description\" content=\"{System.Net.WebUtility.HtmlEncode(metadata.Description)}\" />") +
                                   $"<meta name=\"comments-allowed\" content=\"{metadata.CommentsAllowed.ToString().ToLowerInvariant()}\" />" +
                                   $"<meta name=\"comments-enabled\" content=\"{metadata.CommentsEnabled.ToString().ToLowerInvariant()}\" />" +
                                   // Audio metadata
                                   $"<meta name=\"has-audio\" content=\"{metadata.HasAudio.ToString().ToLowerInvariant()}\" />" +
                                   (string.IsNullOrWhiteSpace(metadata.AudioFile) ? string.Empty : $"<meta name=\"audio-file\" content=\"{System.Net.WebUtility.HtmlEncode(metadata.AudioFile)}\" />") +
                                   $"<meta name=\"audio-transcript\" content=\"{metadata.AudioTranscript.ToString().ToLowerInvariant()}\" />" +
                                   // Video metadata
                                   (string.IsNullOrWhiteSpace(metadata.VideoLink) ? string.Empty : $"<meta name=\"youtube-link\" content=\"{System.Net.WebUtility.HtmlEncode(metadata.VideoLink)}\" />") +
                                   (metadata.ReadingTimeMinutes > 0 ? $"<meta name=\"reading-time\" content=\"{metadata.ReadingTimeMinutes}\" />" : string.Empty) +
                                   (metadata.Keywords.Length > 0 ? $"<meta name=\"keywords\" content=\"{System.Net.WebUtility.HtmlEncode(string.Join(", ", metadata.Keywords))}\" />" : string.Empty) +
                                   "</head><body>" + PageMenu.Render(frontMatter) + htmlBody + bodyHighlight + "</body></html>";

                var doc = new HtmlDocument();
                doc.LoadHtml(synthetic);
                return ExtractAndRender(doc, slug);
            }
            catch (Exception) {
                return Task.FromResult<IActionResult>(StatusCode(500));
            }
        }

        private static (string frontMatter, string body) SplitFrontMatter(string raw) => SiteMarkdown.SplitFrontMatter(raw);

        private (string Title, string Description, DateTime DateUtc, DateTime LastModifiedUtc, bool CommentsAllowed, bool CommentsEnabled, string Lang, bool HasAudio, string AudioFile, bool AudioTranscript, string VideoLink, int ReadingTimeMinutes, string[] Keywords) ParseFrontMatter(string fm, string path) {
            DateTime fileCreate = System.IO.File.GetCreationTimeUtc(path);
            DateTime fileMod = System.IO.File.GetLastWriteTimeUtc(path);
            string title = string.Empty;
            string description = string.Empty;
            DateTime dateUtc = fileCreate;
            DateTime lastModUtc = fileMod;
            bool commentsAllowed = false;
            bool commentsEnabled = false;
            string lang = "en-us";
            bool hasAudio = false;
            string audioFile = string.Empty;
            bool audioTranscript = false;
            string videoLink = string.Empty;
            int readingTimeMinutes = 0;
            string[] keywords = Array.Empty<string>();

            if (!string.IsNullOrWhiteSpace(fm)) {
                using var reader = new StringReader(fm);
                string? line;
                while ((line = reader.ReadLine()) is not null) {
                    // An indented line belongs to a nested value, such as the
                    // titles of the article's menu (PageMenu), not to a key here.
                    if (line.Length > 0 && char.IsWhiteSpace(line[0])) { continue; }
                    line = line.Trim();
                    if (line.Length == 0 || line.StartsWith('#')) { continue; }
                    int colon = line.IndexOf(':');
                    if (colon <= 0) { continue; }
                    string key = line.Substring(0, colon).Trim();
                    string val = line.Substring(colon + 1).Trim().Trim('"');
                    switch (key.ToLowerInvariant()) {
                        case "title": title = val; break;
                        case "description": description = val; break;
                        case "date":
                            if (DateTime.TryParse(val, out var d)) { dateUtc = DateTime.SpecifyKind(d, DateTimeKind.Utc); }
                            break;
                        case "lastmodified":
                            if (DateTime.TryParse(val, out var m)) { lastModUtc = DateTime.SpecifyKind(m, DateTimeKind.Utc); }
                            break;
                        case "commentsallowed":
                            if (bool.TryParse(val, out var ca)) { commentsAllowed = ca; }
                            break;
                        case "commentsenabled":
                            if (bool.TryParse(val, out var ce)) { commentsEnabled = ce; }
                            break;
                        case "lang": lang = val; break;
                        case "hasaudio":
                            if (bool.TryParse(val, out var ha)) { hasAudio = ha; }
                            break;
                        case "audiofile": audioFile = val; break;
                        case "audiotranscript":
                            if (bool.TryParse(val, out var at)) { audioTranscript = at; }
                            break;
                        case "youtubelink":
                        case "videolink":
                            videoLink = val;
                            break;
                        case "readingtime":
                            if (int.TryParse(val, out var rt)) { readingTimeMinutes = rt; }
                            break;
                        case "keywords":
                            keywords = val.Split(',', StringSplitOptions.RemoveEmptyEntries)
                                          .Select(k => k.Trim())
                                          .ToArray();
                            break;
                    }
                }
            }

            return (title, description, dateUtc, lastModUtc, commentsAllowed, commentsEnabled, lang, hasAudio, audioFile, audioTranscript, videoLink, readingTimeMinutes, keywords);
        }

        private string? ExtractFirstHeading(string htmlBody) {
            try {
                var temp = new HtmlDocument();
                temp.LoadHtml(htmlBody);
                var h1 = temp.DocumentNode.SelectSingleNode("//h1");
                return h1?.InnerText.Trim();
            }
            catch { return null; }
        }

        protected virtual string ProcessContentPlaceholders(string content) {
            // Process custom elements
            var customElements = CustomElementParser.ParseCustomElements(content);

            foreach (var element in customElements) {
                if (element.TagName == "nav-content") {
                    var marker = $"RENDER_NAV_{Guid.NewGuid():N}";
                    var navModel = NavContentModel.FromAttributes(element.Attributes, NavService.GetRoot());
                    ViewData[marker] = navModel; // Store NavContentModel for rendering
                    content = CustomElementParser.ReplaceCustomElement(content, element, marker);
                }
                // A list of a section's entries, such as a Thoughts page's
                // article cards; the view draws it (Pages/Shared/ContentMarkers.cs).
                else if (element.TagName == "posts-content" && element.Attributes.TryGetValue("section", out var section) && !string.IsNullOrWhiteSpace(section)) {
                    var marker = $"RENDER_POSTS_{Guid.NewGuid():N}";
                    ViewData[marker] = PostsContentModel.FromAttributes(element.Attributes, ParksComputing.Engine.Pages.Services.NavService.SectionEntries(NavService.GetRoot(), section));
                    content = CustomElementParser.ReplaceCustomElement(content, element, marker);
                }
            }

            return content;
        }

        private Task<IActionResult> ExtractAndRender(HtmlDocument doc, string slug) {
            var node = doc.DocumentNode.SelectSingleNode("//body");
            if (node is null) { return Task.FromResult<IActionResult>(NotFound()); }

            // Code blocks in an HTML article get the site's highlighting, as
            // a Markdown article's do, so the article need not load its own.
            if (node.SelectSingleNode("//pre/code") is not null) { ViewData["HasCodeBlocks"] = true; }

            // Check for audio content - first check meta tag from Markdown front matter
            var hasAudioMeta = doc.DocumentNode.SelectSingleNode("//meta[@name='has-audio']");
            var audioFileMeta = doc.DocumentNode.SelectSingleNode("//meta[@name='audio-file']");
            var audioTranscriptMeta = doc.DocumentNode.SelectSingleNode("//meta[@name='audio-transcript']");
            var readingTimeMeta = doc.DocumentNode.SelectSingleNode("//meta[@name='reading-time']");
            var keywordsMeta = doc.DocumentNode.SelectSingleNode("//meta[@name='keywords']");

            bool hasAudio = false;
            string audioFile = string.Empty;
            bool audioTranscript = false;
            int readingTime = 0;
            string keywords = string.Empty;

            // Parse metadata from front matter if available
            if (hasAudioMeta is not null && bool.TryParse(hasAudioMeta.GetAttributeValue("content", "false"), out var ha)) {
                hasAudio = ha;
            }
            if (audioFileMeta is not null) {
                audioFile = audioFileMeta.GetAttributeValue("content", string.Empty);
            }
            if (audioTranscriptMeta is not null && bool.TryParse(audioTranscriptMeta.GetAttributeValue("content", "false"), out var at)) {
                audioTranscript = at;
            }
            if (readingTimeMeta is not null && int.TryParse(readingTimeMeta.GetAttributeValue("content", "0"), out var rt)) {
                readingTime = rt;
            }
            if (keywordsMeta is not null) {
                keywords = keywordsMeta.GetAttributeValue("content", string.Empty);
            }

            // Fallback to file-based detection if no metadata
            if (!hasAudio && string.IsNullOrEmpty(audioFile)) {
                hasAudio = Environment.HasAudioVersion(slug);
                if (hasAudio) {
                    // Use default audio file path
                    audioFile = $"/audio/articles/{slug}.mp3";
                }
            }

            ViewData["HasAudio"] = hasAudio;

            if (hasAudio && !string.IsNullOrEmpty(audioFile)) {
                var audioMetadata = new {
                    FilePath = audioFile,
                    HasTranscript = audioTranscript,
                    ReadingTime = readingTime,
                    Keywords = keywords
                };
                ViewData["AudioMetadata"] = audioMetadata;
                ViewData["AudioFilePath"] = audioFile;
                ViewData["HasTranscript"] = audioTranscript;

                // If transcript is enabled, try to load it
                if (audioTranscript) {
                    var transcript = Environment.GetTranscript(slug);
                    ViewData["AudioTranscript"] = transcript;
                }
            }

            // Process video metadata
            var videoMeta = doc.DocumentNode.SelectSingleNode("//meta[@name='youtube-link']") ??
                           doc.DocumentNode.SelectSingleNode("//meta[@name='video-link']");

            if (videoMeta != null) {
                var videoLink = videoMeta.GetAttributeValue("content", string.Empty);
                if (!string.IsNullOrEmpty(videoLink)) {
                    var videoInfo = AudioContentExtensions.ParseVideoUrl(videoLink);
                    if (videoInfo != null) {
                        ViewData["HasVideo"] = true;
                        ViewData["VideoInfo"] = videoInfo;
                        ViewData["VideoLink"] = videoLink;
                    }
                }
            }

            // Process placeholders in the content
            PageContent = ProcessContentPlaceholders(node.InnerHtml);

            var titleElement = doc.DocumentNode.SelectSingleNode("//title");
            if (titleElement is not null) { Title = titleElement.InnerText; }

            // On a brochure site the layout writes the link-preview tags
            // itself, taking the page's own og:image and og:image:alt into
            // account (Pages/Services/MarkdownPages.cs), so the page's own
            // og:, article: and twitter: tags would only repeat them.
            if (HttpContext.RequestServices.GetService<IOptions<SiteOptions>>()?.Value.Brochure == true) {
                foreach (var tag in doc.DocumentNode.SelectNodes("//head/meta")?.Where(MarkdownPages.IsSharingTag).ToList() ?? new()) { tag.Remove(); }
            }

            MetaElements = doc.DocumentNode.SelectNodes("//head/meta");
            LinkElements = doc.DocumentNode.SelectNodes("//head/link");
            StyleElements = doc.DocumentNode.SelectNodes("//head/style");
            HeadScriptElements = doc.DocumentNode.SelectNodes("//head/script");
            BodyScriptElements = doc.DocumentNode.SelectNodes("//body/script");

            var createMeta = doc.DocumentNode.SelectSingleNode("//meta[@http-equiv='date']/@content");
            if (createMeta is not null) {
                CreatedGmt = createMeta.Attributes["content"].Value;
                CreateDate = DateTime.ParseExact(CreatedGmt, "s", DateTimeFormatInfo.InvariantInfo);
                Created = CreateDate.ToLongDateString();
            }

            var modMeta = doc.DocumentNode.SelectSingleNode("//meta[@http-equiv='last-modified']/@content");
            if (modMeta is not null) {
                ModifiedGmt = modMeta.Attributes["content"].Value;
                ModifiedDate = DateTime.ParseExact(ModifiedGmt, "s", DateTimeFormatInfo.InvariantInfo);
                Modified = ModifiedDate.ToLongDateString();
            }

            var descriptionNode = doc.DocumentNode.SelectSingleNode("//meta[@name='description']/@content");
            if (descriptionNode is not null) { Description = descriptionNode.Attributes["content"].Value; }

            // Fallback: if no description meta supplied, derive from first paragraph and inject meta tag
            if (string.IsNullOrWhiteSpace(Description)) {
                try {
                    var firstPara = doc.DocumentNode.SelectSingleNode("//body//p");
                    if (firstPara is not null) {
                        var text = HtmlEntity.DeEntitize(firstPara.InnerText).Trim();
                        if (!string.IsNullOrEmpty(text)) {
                            // Trim to a reasonable meta description length (200 chars cap)
                            if (text.Length > 200) { text = text.Substring(0, 200).TrimEnd(); }
                            Description = text;
                            // Inject a meta description so downstream consumers (feeds, SEO) see it
                            var head = doc.DocumentNode.SelectSingleNode("//head");
                            if (head is not null) {
                                var meta = doc.CreateElement("meta");
                                meta.SetAttributeValue("name", "description");
                                meta.SetAttributeValue("content", Description);
                                head.AppendChild(meta);
                                // Refresh MetaElements collection so layout sections include injected node
                                MetaElements = doc.DocumentNode.SelectNodes("//head/meta");
                            }
                        }
                    }
                }
                catch { /* swallow fallback errors */ }
            }

            var commentNode = doc.DocumentNode.SelectSingleNode("//meta[@name='comments-allowed']/@content");
            if (commentNode is not null) { CommentsAllowed = commentNode.Attributes["content"].Value.Equals("true", StringComparison.InvariantCultureIgnoreCase); }

            commentNode = doc.DocumentNode.SelectSingleNode("//meta[@name='comments-enabled']/@content");
            if (commentNode is not null) { CommentsEnabled = commentNode.Attributes["content"].Value.Equals("true", StringComparison.InvariantCultureIgnoreCase); }

            ViewData["PageId"] = slug;
            ViewData["CommentsAllowed"] = CommentsAllowed;
            ViewData["CommentsEnabled"] = CommentsEnabled;

            var langNode = doc.DocumentNode.SelectSingleNode("/html/@lang");
            if (langNode is not null) { Language = langNode.Attributes["lang"]?.Value; }

            return Task.FromResult<IActionResult>(Page());
        }
    }
}
