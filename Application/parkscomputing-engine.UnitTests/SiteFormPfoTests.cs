using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Primitives;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using ParksComputing.Engine.Forms;
using ParksComputing.Engine.Identity;
using ParksComputing.Engine.Pages.Services;
using ParksComputing.Engine.Pages.SiteForms;

namespace ParksComputing.Engine.UnitTests;

/// <summary>
/// A form whose submissions go to PFO instead of by email (Forms/PfoSender.cs,
/// front-office docs/design/site-forms-into-pfo.md): one test for each rule,
/// against a stub PFO in the test process that checks each request as PFO does.
/// </summary>
[TestClass]
public class SiteFormPfoTests {
    private const string Invite = "AbCdEfGhIjKlMnOpQrSt_-"; // 22 characters of base64url
    private const string KeyHex = "000102030405060708090a0b0c0d0e0f101112131415161718191a1b1c1d1e1f";
    private static readonly byte[] Key = Convert.FromHexString(KeyHex);
    private static readonly DateTimeOffset Now = new(2026, 12, 7, 4, 20, 0, TimeSpan.Zero);

    /// <summary>PFO as the test process plays it: it checks the signature,
    /// the timestamp and the length as PFO does, keeps what it was sent, and
    /// answers what it is told to, or fails as it is told to.</summary>
    private sealed class StubPfo : HttpMessageHandler, IHttpClientFactory {
        public sealed record Seen(string Method, string Path, string ContentType, long? Length, string Timestamp, string Signature, byte[] Body, bool SignatureGood, IReadOnlyList<string> HeaderNames);
        public readonly List<Seen> Requests = new();
        /// <summary>One entry a try: an answer, or an exception to throw.</summary>
        public readonly Queue<object> Script = new();
        public HttpClient CreateClient(string name) => new(this, disposeHandler: false);
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token) {
            var body = await request.Content!.ReadAsByteArrayAsync(token);
            string ts = request.Headers.GetValues(PfoSender.TimestampHeader).Single(), sig = request.Headers.GetValues(PfoSender.SignatureHeader).Single();
            var input = Encoding.UTF8.GetBytes("pfo-site-submission-v1\n" + request.Method.Method + "\n" + request.RequestUri!.AbsolutePath + "\n" + ts + "\n").Concat(body).ToArray();
            bool good = CryptographicOperations.FixedTimeEquals(Convert.FromHexString(sig), HMACSHA256.HashData(Key, input))
                && Math.Abs(long.Parse(ts) - Now.ToUnixTimeSeconds()) <= 300 && sig == sig.ToLowerInvariant() && sig.Length == 64;
            Requests.Add(new Seen(request.Method.Method, request.RequestUri.AbsolutePath, request.Content.Headers.ContentType!.ToString(),
                request.Content.Headers.ContentLength, ts, sig, body, good,
                request.Headers.Select(h => h.Key).Concat(request.Content.Headers.Select(h => h.Key)).ToList()));
            var next = Script.Count > 0 ? Script.Dequeue() : HttpStatusCode.Created;
            if (next is Exception ex) { throw ex; }
            if (next is "hang") { await Task.Delay(Timeout.Infinite, token); }
            if (next is HttpResponseMessage m) { return m; }
            return new HttpResponseMessage((HttpStatusCode)next);
        }
    }

    /// <summary>Every line logged, to check nothing a person typed is in one.</summary>
    private sealed class Logs : ILoggerProvider, ILogger {
        public readonly List<string> Lines = new();
        public ILogger CreateLogger(string category) => this;
        public IDisposable BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel level) => true;
        public void Log<TState>(LogLevel level, EventId id, TState state, Exception exception, Func<TState, Exception, string> format) {
            lock (Lines) { Lines.Add(format(state, exception) + (exception is null ? "" : " " + exception)); }
        }
        public void Dispose() { }
    }

    private sealed class Env : Microsoft.AspNetCore.Hosting.IWebHostEnvironment {
        public string WebRootPath { get; set; } = "";
        public Microsoft.Extensions.FileProviders.IFileProvider WebRootFileProvider { get; set; } = new Microsoft.Extensions.FileProviders.NullFileProvider();
        public string ApplicationName { get; set; } = "test";
        public Microsoft.Extensions.FileProviders.IFileProvider ContentRootFileProvider { get; set; } = new Microsoft.Extensions.FileProviders.NullFileProvider();
        public string ContentRootPath { get; set; } = "";
        public string EnvironmentName { get; set; } = "Test";
    }

    private sealed class Nav : INavService {
        public NavNode GetRoot() => new() { Title = "Example", Name = "Example Practice" };
        public NavNode GetNavNode(string slug) => null;
    }

    private sealed class Site {
        public string Root = "", Etc = "", KeyPath = "";
        public SiteForms Forms = null!;
        public SiteMarkdown Markdown = null!;
        public MarkdownPages Pages = null!;
    }

    private static string FormsFile(string keyPath) => @"{ forms [
        {
            name ""intake"" title ""Client Intake"" terms ""terms"" failed ""Please phone +65 0000 0000."" nocode ""This form opens from **my link**.""
            pfo { address ""http://pfo.test:8081/site/submissions"" key """ + keyPath.Replace("\\", "/") + @""" kind ""intake"" }
            fields [
                { name ""name"" label ""Name"" required true max 100 }
                { name ""terms"" label ""Terms"" type ""checkbox"" required true text ""I agree."" }
                { name ""email"" label ""Email"" type ""email"" required true }
                { name ""phone"" label ""Phone"" type ""tel"" required true }
                { name ""invite"" type ""hidden"" required true length 22 }
            ]
        }
        {
            name ""contact"" title ""Contact"" to ""owner@example.test""
            fields [ { name ""message"" label ""Message"" type ""textarea"" required true } ]
        }
    ] }";

    private static Site MakeSite(string termsVersion = "2026-12-06", string keyText = KeyHex + "\n") {
        var s = new Site { Root = Path.Combine(Path.GetTempPath(), "site-form-pfo-" + Guid.NewGuid().ToString("n")) };
        s.Etc = Path.Combine(s.Root, "etc");
        Directory.CreateDirectory(s.Etc);
        Directory.CreateDirectory(Path.Combine(s.Root, "wwwroot", "content"));
        Directory.CreateDirectory(Path.Combine(s.Root, "wwwroot", "pudl"));
        File.WriteAllText(Path.Combine(s.Root, "wwwroot", "pudl", "pudl.css"), ":root { }");
        s.KeyPath = Path.Combine(s.Root, "pfo.key");
        File.WriteAllText(s.KeyPath, keyText);
        File.WriteAllText(Path.Combine(s.Etc, SiteForms.FileName), FormsFile(s.KeyPath));
        File.WriteAllText(Path.Combine(s.Root, "wwwroot", "content", "intake.md"),
            "---\ntitle: Client Intake\nunlisted: true\n" + (termsVersion is null ? "" : "terms-version: " + termsVersion + "\n") + "---\n\n# Client Intake\n\nThe terms.\n\n{{form:intake}}\n");
        var env = new Env { WebRootPath = Path.Combine(s.Root, "wwwroot") };
        s.Forms = new SiteForms(Options.Create(new AdminOptions { EtcRoot = s.Etc }), new FileCache());
        Assert.IsNull(s.Forms.Catalog.Problem, s.Forms.Catalog.Problem);
        s.Markdown = new SiteMarkdown(new Nav(), new BookService(env, new MemoryCache(new MemoryCacheOptions())), Options.Create(new SiteOptions()), env, new SiteShortcodes(), null, s.Forms);
        s.Pages = new MarkdownPages(env, new Nav(), Options.Create(new SiteOptions()), new FileCache());
        return s;
    }

    private static Dictionary<string, StringValues> Good() => new() {
        ["name"] = "Ada Lovelace", ["email"] = "ada@example.test", ["phone"] = "+65 9123 4567", ["terms"] = "on",
        ["invite"] = Invite, [SiteForms.PageField] = "intake", [SiteForms.TrapField] = ""
    };

    private static (FormModel Model, StubPfo Pfo, FormLimits Limits, Logs Logs) Post(Site site, Dictionary<string, StringValues> form, StubPfo pfo = null, FormLimits limits = null, TimeSpan? tryTimeout = null) {
        pfo ??= new StubPfo();
        limits ??= new FormLimits();
        var logs = new Logs();
        var mailer = new ResendMailer(new ThrowingFactory(), Options.Create(new EmailOptions { ApiKey = "dummy", From = "site@example.test" }), NullLogger<ResendMailer>.Instance);
        var sender = new PfoSender(pfo, new Logger<PfoSender>(new LoggerFactory(new[] { logs })), () => Now, tryTimeout ?? TimeSpan.FromSeconds(5));
        var model = new FormModel(site.Forms, limits, mailer, sender, new Turnstile(pfo, Options.Create(new AccountOptions()), NullLogger<Turnstile>.Instance), site.Markdown, site.Pages, new Nav(), Options.Create(new SiteOptions()),
            new Logger<FormModel>(new LoggerFactory(new[] { logs })));
        var http = new DefaultHttpContext();
        http.Request.Method = "POST";
        http.Request.ContentType = "application/x-www-form-urlencoded";
        http.Request.Form = new FormCollection(form);
        http.Request.Headers["CF-Connecting-IP"] = "203.0.113.7";
        model.PageContext = new PageContext {
            HttpContext = http,
            ViewData = new Microsoft.AspNetCore.Mvc.ViewFeatures.ViewDataDictionary(
                new Microsoft.AspNetCore.Mvc.ModelBinding.EmptyModelMetadataProvider(), new Microsoft.AspNetCore.Mvc.ModelBinding.ModelStateDictionary())
        };
        return (model, pfo, limits, logs);
    }

    /// <summary>Email must never be tried for a PFO form.</summary>
    private sealed class ThrowingFactory : IHttpClientFactory {
        public HttpClient CreateClient(string name) => throw new AssertFailedException("a PFO form tried to send email");
    }

    /* === The request ===================================================== */

    [TestMethod]
    public async Task AGoodSubmissionIsPostedOnceSignedWithTheAgreedBodyAndLeadsToTheSentPage() {
        var site = MakeSite();
        var (model, pfo, limits, _) = Post(site, Good());
        var result = await model.OnPostAsync("intake");
        Assert.AreEqual("/forms/intake/sent", ((RedirectResult)result).Url);
        var r = pfo.Requests.Single();
        Assert.AreEqual("POST", r.Method);
        Assert.AreEqual("/site/submissions", r.Path);
        Assert.AreEqual("application/json", r.ContentType);
        Assert.AreEqual(r.Body.Length, r.Length, "Content-Length is sent, with no chunked body");
        Assert.IsTrue(r.SignatureGood, "the signature verifies over the domain, method, path, timestamp and raw body");
        Assert.AreEqual(Now.ToUnixTimeSeconds().ToString(), r.Timestamp);
        using var json = JsonDocument.Parse(r.Body);
        var root = json.RootElement;
        CollectionAssert.AreEqual(new[] { "id", "form", "sent_at", "fields", "terms", "invite" }, root.EnumerateObject().Select(p => p.Name).ToArray());
        Assert.IsTrue(Guid.TryParse(root.GetProperty("id").GetString(), out _));
        Assert.AreEqual("intake", root.GetProperty("form").GetString());
        Assert.AreEqual("2026-12-07T04:20:00Z", root.GetProperty("sent_at").GetString());
        CollectionAssert.AreEqual(new[] { "name", "email", "phone" }, root.GetProperty("fields").EnumerateObject().Select(p => p.Name).ToArray());
        Assert.AreEqual("Ada Lovelace", root.GetProperty("fields").GetProperty("name").GetString());
        Assert.IsTrue(root.GetProperty("terms").GetProperty("accepted").GetBoolean());
        Assert.AreEqual("2026-12-06", root.GetProperty("terms").GetProperty("version").GetString());
        Assert.AreEqual(Invite, root.GetProperty("invite").GetString());
        /* Nothing about the visitor: no address, browser or cookie. */
        StringAssert.DoesNotMatch(Encoding.UTF8.GetString(r.Body), new System.Text.RegularExpressions.Regex("203\\.0\\.113\\.7"));
        Assert.IsFalse(r.HeaderNames.Any(h => h.Equals("Cookie", StringComparison.OrdinalIgnoreCase)));
        /* A stored submission counts against its source. */
        for (int i = 1; i < FormLimits.PerSourceAnHour; i++) { limits.Record("intake", "203.0.113.7"); }
        Assert.IsFalse(limits.Allows("intake", "203.0.113.7"));
    }

    [TestMethod]
    public async Task AnAnswerOf200ForARepeatAlsoLeadsToTheSentPage() {
        var pfo = new StubPfo(); pfo.Script.Enqueue(HttpStatusCode.OK);
        var (model, _, _, _) = Post(MakeSite(), Good(), pfo);
        Assert.AreEqual("/forms/intake/sent", ((RedirectResult)await model.OnPostAsync("intake")).Url);
    }

    [TestMethod]
    public void TheSignatureIsHmacSha256OverTheAgreedInputInLowerCaseHex() {
        var body = Encoding.UTF8.GetBytes("{\"id\":\"x\"}");
        var expected = Convert.ToHexString(HMACSHA256.HashData(Key, Encoding.UTF8.GetBytes("pfo-site-submission-v1\nPOST\n/site/submissions\n1765081200\n{\"id\":\"x\"}"))).ToLowerInvariant();
        Assert.AreEqual(expected, PfoSender.Sign(Key, "POST", "/site/submissions", "1765081200", body));
    }

    [TestMethod]
    public void TheKeyFileIs64HexDigitsWithOneOptionalNewlineAndNothingElse() {
        var dir = Path.Combine(Path.GetTempPath(), "pfo-key-" + Guid.NewGuid().ToString("n"));
        Directory.CreateDirectory(dir);
        string Write(string text) { var p = Path.Combine(dir, Guid.NewGuid().ToString("n")); File.WriteAllText(p, text); return p; }
        CollectionAssert.AreEqual(Key, PfoSender.ReadKey(Write(KeyHex)));
        CollectionAssert.AreEqual(Key, PfoSender.ReadKey(Write(KeyHex + "\n")));
        Assert.IsNull(PfoSender.ReadKey(Write(KeyHex + "\n\n")));
        Assert.IsNull(PfoSender.ReadKey(Write(KeyHex[..62])));
        Assert.IsNull(PfoSender.ReadKey(Write(Convert.ToBase64String(Key))));
        Assert.IsNull(PfoSender.ReadKey(Path.Combine(dir, "missing")));
    }

    [TestMethod]
    public async Task AKeyFileThatCannotBeUsedSendsNothingAndGivesTheFailedWords() {
        var (model, pfo, _, _) = Post(MakeSite(keyText: "not a key"), Good());
        Assert.IsInstanceOfType(await model.OnPostAsync("intake"), typeof(PageResult));
        Assert.AreEqual(0, pfo.Requests.Count);
        Assert.AreEqual(503, model.HttpContext.Response.StatusCode);
        StringAssert.Contains(model.Notice, "Please phone +65 0000 0000.");
    }

    /* === PFO's answers ==================================================== */

    [TestMethod]
    public async Task A400ForFieldsBringsTheFormBackWithWhatWasTypedAndCountsNothing() {
        var pfo = new StubPfo();
        pfo.Script.Enqueue(new HttpResponseMessage(HttpStatusCode.BadRequest) { Content = new StringContent("{\"errors\":{\"phone\":\"invalid_format\"}}") });
        var (model, _, limits, _) = Post(MakeSite(), Good(), pfo);
        Assert.IsInstanceOfType(await model.OnPostAsync("intake"), typeof(PageResult));
        Assert.AreEqual(400, model.HttpContext.Response.StatusCode);
        StringAssert.Contains(model.BodyHtml, "value=\"Ada Lovelace\"");
        StringAssert.Contains(model.BodyHtml, "Please check this.");
        StringAssert.Contains(model.Notice, "needs another look");
        for (int i = 0; i < FormLimits.PerSourceAnHour; i++) { limits.Record("intake", "203.0.113.8"); }
        Assert.IsTrue(limits.Allows("intake", "203.0.113.7"), "a refused submission doesn't count against the source");
    }

    [TestMethod]
    public async Task A400ForTheInviteSaysTheLinkIsUsedOrExpiredWithTheFailedWords() {
        var pfo = new StubPfo();
        pfo.Script.Enqueue(new HttpResponseMessage(HttpStatusCode.BadRequest) { Content = new StringContent("{\"errors\":{\"invite\":\"unusable\"}}") });
        var (model, _, _, _) = Post(MakeSite(), Good(), pfo);
        Assert.IsInstanceOfType(await model.OnPostAsync("intake"), typeof(PageResult));
        StringAssert.Contains(model.Notice, "has been used or has expired");
        StringAssert.Contains(model.Notice, "Please phone +65 0000 0000.");
    }

    [TestMethod]
    public async Task EveryOtherStatusGivesTheFailedWordsAndIsNeverRetried() {
        foreach (var status in new[] { HttpStatusCode.RequestEntityTooLarge, HttpStatusCode.TooManyRequests, HttpStatusCode.ServiceUnavailable, HttpStatusCode.InternalServerError, HttpStatusCode.NotFound }) {
            var pfo = new StubPfo(); pfo.Script.Enqueue(status);
            var (model, _, _, _) = Post(MakeSite(), Good(), pfo);
            Assert.IsInstanceOfType(await model.OnPostAsync("intake"), typeof(PageResult), status.ToString());
            Assert.AreEqual(503, model.HttpContext.Response.StatusCode, status.ToString());
            StringAssert.Contains(model.Notice, "could not be sent", status.ToString());
            StringAssert.Contains(model.Notice, "Please phone +65 0000 0000.", status.ToString());
            Assert.AreEqual(1, pfo.Requests.Count, status + " is not retried");
        }
    }

    /* === Retrying ========================================================= */

    [TestMethod]
    public async Task NoAnswerInTimeIsRetriedOnceWithTheSameIdAndAFreshSignature() {
        var pfo = new StubPfo(); pfo.Script.Enqueue("hang"); pfo.Script.Enqueue(HttpStatusCode.Created);
        var (model, _, _, _) = Post(MakeSite(), Good(), pfo, tryTimeout: TimeSpan.FromMilliseconds(200));
        Assert.AreEqual("/forms/intake/sent", ((RedirectResult)await model.OnPostAsync("intake")).Url);
        Assert.AreEqual(2, pfo.Requests.Count);
        CollectionAssert.AreEqual(pfo.Requests[0].Body, pfo.Requests[1].Body, "the same id and content");
        Assert.IsTrue(pfo.Requests.All(r => r.SignatureGood));
    }

    [TestMethod]
    public async Task AConnectionFailureIsRetriedOnceAndThenGivesTheFailedWords() {
        var pfo = new StubPfo();
        pfo.Script.Enqueue(new HttpRequestException("refused")); pfo.Script.Enqueue(new HttpRequestException("refused")); pfo.Script.Enqueue(HttpStatusCode.Created);
        var (model, _, limits, _) = Post(MakeSite(), Good(), pfo);
        Assert.IsInstanceOfType(await model.OnPostAsync("intake"), typeof(PageResult));
        Assert.AreEqual(2, pfo.Requests.Count, "one retry at most");
        Assert.AreEqual(503, model.HttpContext.Response.StatusCode);
        StringAssert.Contains(model.Notice, "Please phone +65 0000 0000.");
    }

    /* === The invite code ================================================== */

    [TestMethod]
    public void TheHiddenFieldTakesOnlyACodeFromTheAddress() {
        var site = MakeSite();
        var form = site.Forms.Find("intake")!;
        string Drawn(string q) => SiteForms.Html(form, page: "intake", query: k => k == "invite" ? q : null);
        StringAssert.Contains(Drawn(Invite), "name=\"invite\" value=\"" + Invite + "\"");
        foreach (var bad in new[] { "\"><script>alert(1)</script>", Invite + "x", Invite[..21], "AbCdEfGhIjKlMnOpQrSt+/", "" }) {
            StringAssert.Contains(Drawn(bad), "name=\"invite\" value=\"\"", bad);
            Assert.IsFalse(Drawn(bad).Contains("script"), bad);
        }
    }

    [TestMethod]
    public async Task APostWithoutAUsableCodeSendsNothingAndSaysTheLinkIsUsedOrExpired() {
        var posted = Good(); posted["invite"] = "<b>not-a-code</b>";
        var (model, pfo, _, _) = Post(MakeSite(), posted);
        Assert.IsInstanceOfType(await model.OnPostAsync("intake"), typeof(PageResult));
        Assert.AreEqual(0, pfo.Requests.Count);
        StringAssert.Contains(model.Notice, "this page was opened without it");
        Assert.IsFalse(model.BodyHtml.Contains("not-a-code"));
    }

    [TestMethod]
    public void APageThatDrawsTheFormFillsTheCodeFromItsQueryAndSaysAFormWasDrawn() {
        var site = MakeSite();
        var page = site.Pages.Load("intake")!;
        var ctx = ShortcodeContext.For(site.Markdown, "intake") with { Query = k => k == "invite" ? Invite : null };
        var html = site.Markdown.Render(site.Markdown.Parse(page.Body), ctx);
        StringAssert.Contains(html, "name=\"invite\" value=\"" + Invite + "\"");
        Assert.AreEqual("intake", ctx.FormsDrawn.Single().Name);
    }

    [TestMethod]
    public void APageOpenedWithoutAUsableCodeShowsTheNoCodeWordsInPlaceOfTheForm() {
        var site = MakeSite();
        var page = site.Pages.Load("intake")!;
        string Drawn(string? code, bool editing = false) => site.Markdown.Render(site.Markdown.Parse(page.Body),
            ShortcodeContext.For(site.Markdown, "intake", editing) with { Query = k => k == "invite" ? code : null });
        foreach (var bad in new string?[] { null, "", Invite[..21] }) {
            var html = Drawn(bad);
            StringAssert.Contains(html, "<strong>my link</strong>", bad ?? "null");
            Assert.IsFalse(html.Contains("<form"), bad ?? "null");
        }
        StringAssert.Contains(Drawn(Invite), "<form");
        StringAssert.Contains(Drawn(null, editing: true), "<form");
    }
    /* === The terms version ================================================ */

    [TestMethod]
    public void ThePageGivesItsTermsVersion() {
        Assert.AreEqual("2026-12-06", MakeSite().Pages.Load("intake")!.TermsVersion);
    }

    [TestMethod]
    public async Task APageWithoutATermsVersionSendsNothingAndGivesTheFailedWords() {
        var (model, pfo, _, _) = Post(MakeSite(termsVersion: null), Good());
        Assert.IsInstanceOfType(await model.OnPostAsync("intake"), typeof(PageResult));
        Assert.AreEqual(0, pfo.Requests.Count);
        Assert.AreEqual(503, model.HttpContext.Response.StatusCode);
    }

    /* === Headers and logs ================================================= */

    [TestMethod]
    public void AFormPageIsNeverCachedAndAnIntakePageSendsNoReferrer() {
        var site = MakeSite();
        var intake = new HeaderDictionary();
        SiteForms.SetPageHeaders(intake, new[] { site.Forms.Find("intake")! });
        Assert.AreEqual("no-store", intake["Cache-Control"].ToString());
        Assert.AreEqual("no-referrer", intake["Referrer-Policy"].ToString());
        var contact = new HeaderDictionary();
        SiteForms.SetPageHeaders(contact, new[] { site.Forms.Find("contact")! });
        Assert.AreEqual("no-store", contact["Cache-Control"].ToString());
        Assert.IsFalse(contact.ContainsKey("Referrer-Policy"));
        var none = new HeaderDictionary();
        SiteForms.SetPageHeaders(none, Array.Empty<FormDef>());
        Assert.AreEqual(0, none.Count);
    }

    [TestMethod]
    public async Task TheFormThatComesBackIsNotCachedAndSendsNoReferrer() {
        var pfo = new StubPfo(); pfo.Script.Enqueue(HttpStatusCode.ServiceUnavailable);
        var (model, _, _, _) = Post(MakeSite(), Good(), pfo);
        await model.OnPostAsync("intake");
        Assert.AreEqual("no-store", model.HttpContext.Response.Headers["Cache-Control"].ToString());
        Assert.AreEqual("no-referrer", model.HttpContext.Response.Headers["Referrer-Policy"].ToString());
        StringAssert.Contains(model.BodyHtml, "The terms.", "it comes back on its own page");
    }

    [TestMethod]
    public async Task NothingTypedNoCodeAndNoDetailOfA400IsEverLogged() {
        var pfo = new StubPfo();
        pfo.Script.Enqueue(new HttpRequestException("refused"));
        pfo.Script.Enqueue(new HttpResponseMessage(HttpStatusCode.BadRequest) { Content = new StringContent("{\"errors\":{\"invite\":\"unusable\",\"phone\":\"too_long\"}}") });
        var (model, _, _, logs) = Post(MakeSite(), Good(), pfo);
        await model.OnPostAsync("intake");
        Assert.IsTrue(logs.Lines.Count > 0, "the status is logged");
        foreach (var line in logs.Lines) {
            foreach (var secret in new[] { "Ada", "ada@example.test", "9123", Invite, "unusable", "too_long", "phone", "2026-12-06" }) {
                Assert.IsFalse(line.Contains(secret, StringComparison.OrdinalIgnoreCase), "logged \"" + secret + "\": " + line);
            }
        }
    }

    /* === Limits and the forms file ======================================== */

    [TestMethod]
    public void OneSourceGetsFiveAnHourAndTenADay() {
        var now = Now;
        var limits = new FormLimits(() => now);
        for (int day = 0; day < 2; day++) {
            for (int i = 0; i < FormLimits.PerSourceAnHour; i++) { Assert.IsTrue(limits.Allows("intake", "a")); limits.Record("intake", "a"); }
            Assert.IsFalse(limits.Allows("intake", "a"), "the sixth in an hour");
            now = now.AddHours(1).AddMinutes(1);
        }
        Assert.IsFalse(limits.Allows("intake", "a"), "the eleventh in a day, though the hour is clear");
        Assert.IsTrue(limits.Allows("intake", "b"), "another source");
        now = now.AddDays(1);
        Assert.IsTrue(limits.Allows("intake", "a"), "the next day");
    }

    [TestMethod]
    public void TheFormsFileRefusesAPfoFormItCannotSend() {
        string Form(string extra, string fields = @"{ name ""name"" label ""Name"" }") =>
            @"{ forms [ { name ""f"" " + extra + @" fields [ " + fields + @" ] } ] }";
        const string pfo = @"pfo { address ""http://pfo.test:8081/site/submissions"" key ""/run/pfo.key"" kind ""intake"" }";
        Assert.IsNull(SiteForms.Read(Form(pfo)).Problem);
        StringAssert.Contains(SiteForms.Read(Form(pfo + @" to ""a@example.test""")).Problem, "both to and pfo");
        StringAssert.Contains(SiteForms.Read(Form(@"pfo { address ""ftp://x/y"" key ""/k"" kind ""intake"" }")).Problem, "address");
        StringAssert.Contains(SiteForms.Read(Form(@"pfo { address ""http://x/y"" key ""k"" kind ""intake"" }")).Problem, "key");
        StringAssert.Contains(SiteForms.Read(Form(@"pfo { address ""http://x/y"" key ""/k"" kind ""survey"" }")).Problem, "kind");
        StringAssert.Contains(SiteForms.Read(Form(pfo + @" terms ""name""")).Problem, "terms");
        StringAssert.Contains(SiteForms.Read(Form(pfo, @"{ name ""code"" type ""hidden"" }")).Problem, "only hidden field");
        StringAssert.Contains(SiteForms.Read(Form(pfo, @"{ name ""news"" label ""News"" type ""checkbox"" text ""Yes"" }")).Problem, "only checkbox");
        StringAssert.Contains(SiteForms.Read(Form(@"to ""a@example.test""", @"{ name ""name"" label ""Name"" length 5 }")).Problem, "length");
    }
}
