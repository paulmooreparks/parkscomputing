using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Primitives;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using ParksComputing.Engine.Forms;
using ParksComputing.Engine.Identity;
using ParksComputing.Engine.Pages.Services;
using ParksComputing.Engine.Pages.SiteForms;

namespace ParksComputing.Engine.UnitTests;

/// <summary>
/// A form that asks for Cloudflare Turnstile (Forms/SiteForms.cs, Identity/Turnstile.cs):
/// the post is sent only when Cloudflare's siteverify passes, and a program that fills
/// the trap field is told it worked. Cloudflare, PFO and the mail service are all played
/// by one stub in the test process.
/// </summary>
[TestClass]
public class SiteFormTurnstileTests {
    private const string TestSite = "1x00000000000000000000AA", TestSecret = "1x0000000000000000000000000000000AA";
    private const string RealSecret = "0xSecretThatIsNotACloudflareTestKey";
    private const string KeyHex = "000102030405060708090a0b0c0d0e0f101112131415161718191a1b1c1d1e1f";
    private const string Invite = "AbCdEfGhIjKlMnOpQrSt_-";

    /// <summary>What the siteverify call is told to do, a try at a time.</summary>
    private sealed class Cloudflare : HttpMessageHandler, IHttpClientFactory {
        public readonly List<string> Verifications = new();
        public readonly List<string> Pfo = new();
        public readonly List<string> Mail = new();
        /// <summary>The answer of the next siteverify call: the JSON to return, or an exception to throw.</summary>
        public object VerifyAnswer = "{\"success\":true}";
        public HttpClient CreateClient(string name) => new(this, disposeHandler: false) { Timeout = TimeSpan.FromSeconds(10) };
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token) {
            string body = request.Content is null ? "" : await request.Content.ReadAsStringAsync(token);
            if (request.RequestUri!.Host == "challenges.cloudflare.com") {
                Verifications.Add(body);
                if (VerifyAnswer is Exception ex) { throw ex; }
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent((string)VerifyAnswer, Encoding.UTF8, "application/json") };
            }
            if (request.RequestUri.Host == "pfo.test") { Pfo.Add(body); return new HttpResponseMessage(HttpStatusCode.Created); }
            Mail.Add(body);
            return new HttpResponseMessage(HttpStatusCode.OK);
        }
    }

    private sealed class Logs : ILoggerProvider, ILogger {
        public readonly List<string> Lines = new();
        public ILogger CreateLogger(string category) => this;
        public IDisposable BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel level) => true;
        public void Log<TState>(LogLevel level, EventId id, TState state, Exception exception, Func<TState, Exception, string> format) {
            lock (Lines) { Lines.Add(format(state, exception) + (exception is null ? "" : " " + exception.GetType().Name)); }
        }
        public void Dispose() { }
    }

    private sealed class Nav : INavService {
        public NavNode GetRoot() => new() { Title = "Example", Name = "Example Practice" };
        public NavNode GetNavNode(string slug) => null;
    }

    private sealed class Env : Microsoft.AspNetCore.Hosting.IWebHostEnvironment {
        public string WebRootPath { get; set; } = "";
        public Microsoft.Extensions.FileProviders.IFileProvider WebRootFileProvider { get; set; } = new Microsoft.Extensions.FileProviders.NullFileProvider();
        public string ApplicationName { get; set; } = "test";
        public Microsoft.Extensions.FileProviders.IFileProvider ContentRootFileProvider { get; set; } = new Microsoft.Extensions.FileProviders.NullFileProvider();
        public string ContentRootPath { get; set; } = "";
        public string EnvironmentName { get; set; } = "Test";
    }

    private static AccountOptions Keys(string secret = TestSecret) => new() { Origin = "https://staging.padmajairam.com", TurnstileSiteKey = TestSite, TurnstileSecret = secret };

    private static string FormsText(string key) => @"{ forms [
        { name ""contact"" title ""Contact"" to ""owner@example.test"" turnstile true failed ""Please phone instead.""
          fields [ { name ""name"" label ""Name"" required true } { name ""message"" label ""Message"" type ""textarea"" required true } ] }
        { name ""intake"" title ""Intake"" pfo { address ""http://pfo.test:8081/site/submissions"" key """ + key + @""" kind ""intake"" }
          fields [ { name ""name"" label ""Name"" required true } { name ""invite"" type ""hidden"" required true length 22 } ] }
    ] }";

    private sealed record Made(FormModel Model, Cloudflare Cf, Logs Logs, SiteForms Forms);

    private static Made Make(Dictionary<string, StringValues> form, AccountOptions accounts, Cloudflare cf = null, FormLimits limits = null) {
        cf ??= new Cloudflare();
        var logs = new Logs();
        var root = Path.Combine(Path.GetTempPath(), "site-form-turnstile-" + Guid.NewGuid().ToString("n"));
        Directory.CreateDirectory(root);
        var keyPath = Path.Combine(root, "pfo.key").Replace("\\", "/");
        File.WriteAllText(keyPath, KeyHex + "\n");
        File.WriteAllText(Path.Combine(root, SiteForms.FileName), FormsText(keyPath));
        var forms = new SiteForms(Options.Create(new AdminOptions { EtcRoot = root }), new FileCache(), null, Options.Create(accounts));
        Assert.IsNull(forms.Catalog.Problem, forms.Catalog.Problem);
        var mailer = new ResendMailer(cf, Options.Create(new EmailOptions { ApiKey = "dummy-api-key", From = "site@example.test" }), new Logger<ResendMailer>(new LoggerFactory(new[] { logs })));
        var factory = new LoggerFactory(new[] { logs });
        var model = new FormModel(forms, limits ?? new FormLimits(), mailer, new PfoSender(cf), new Turnstile(cf, Options.Create(accounts), new Logger<Turnstile>(factory)),
            SiteMarkdownTests.SiteForTests(), new MarkdownPages(new Env { WebRootPath = root }, new Nav(), Options.Create(new SiteOptions()), new FileCache()),
            new Nav(), Options.Create(new SiteOptions()), new Logger<FormModel>(factory));
        var http = new DefaultHttpContext();
        http.Request.Method = "POST";
        http.Request.Form = new FormCollection(form);
        http.Request.Headers["CF-Connecting-IP"] = "203.0.113.7";
        model.PageContext = new PageContext {
            HttpContext = http,
            ViewData = new Microsoft.AspNetCore.Mvc.ViewFeatures.ViewDataDictionary(
                new Microsoft.AspNetCore.Mvc.ModelBinding.EmptyModelMetadataProvider(), new Microsoft.AspNetCore.Mvc.ModelBinding.ModelStateDictionary())
        };
        return new Made(model, cf, logs, forms);
    }

    private const string Message = "My private worry about Grandmother";
    private static Dictionary<string, StringValues> Contact(string token = "a-good-token") {
        var form = new Dictionary<string, StringValues> { ["name"] = "Ada Lovelace", ["message"] = Message, [SiteForms.TrapField] = "" };
        if (token is not null) { form[Turnstile.FieldName] = token; }
        return form;
    }

    private static void NoFieldValuesIn(Logs logs) {
        foreach (var line in logs.Lines) {
            Assert.IsFalse(line.Contains("Ada Lovelace") || line.Contains(Message), "a log line holds what was entered: " + line);
        }
    }

    [TestMethod]
    public async Task AValidTokenLetsTheSubmissionThroughAndCloudflareIsAskedWithTheSecretAndTheToken() {
        var m = Make(Contact(), Keys());
        var result = await m.Model.OnPostAsync("contact");
        Assert.AreEqual("/forms/contact/sent", ((RedirectResult)result).Url);
        Assert.AreEqual(1, m.Cf.Mail.Count, "the email is sent once");
        var asked = m.Cf.Verifications.Single();
        StringAssert.Contains(asked, "secret=" + TestSecret);
        StringAssert.Contains(asked, "response=a-good-token");
        Assert.IsFalse(asked.Contains("Ada") || asked.Contains("Grandmother"), "nothing the visitor typed goes to Cloudflare");
    }

    [TestMethod]
    public async Task AMissingTokenIsRefusedKeepsTheEntriesAndSendsNothing() {
        var m = Make(Contact(token: null), Keys());
        var result = await m.Model.OnPostAsync("contact");
        Assert.IsInstanceOfType(result, typeof(PageResult));
        Assert.AreEqual(400, m.Model.Response.StatusCode);
        Assert.AreEqual(0, m.Cf.Mail.Count);
        Assert.AreEqual(0, m.Cf.Verifications.Count, "no token, so Cloudflare is not asked");
        StringAssert.Contains(m.Model.Notice, "Please try again");
        StringAssert.Contains(m.Model.BodyHtml, Message);
        StringAssert.Contains(m.Model.BodyHtml, "Ada Lovelace");
        StringAssert.Contains(m.Model.BodyHtml, "data-sitekey=\"" + TestSite + "\"");
        Assert.IsTrue(m.Logs.Lines.Any(l => l.Contains("no token") && l.Contains("form-contact")), "the refusal is logged with its reason and the form");
        NoFieldValuesIn(m.Logs);
    }

    [TestMethod]
    public async Task AFailedTokenIsRefusedWithTheReasonLoggedAndNothingSent() {
        var cf = new Cloudflare { VerifyAnswer = "{\"success\":false,\"error-codes\":[\"invalid-input-response\"]}" };
        var m = Make(Contact("a-bad-token"), Keys(), cf);
        Assert.IsInstanceOfType(await m.Model.OnPostAsync("contact"), typeof(PageResult));
        Assert.AreEqual(400, m.Model.Response.StatusCode);
        Assert.AreEqual(0, m.Cf.Mail.Count);
        StringAssert.Contains(m.Model.BodyHtml, Message);
        Assert.IsTrue(m.Logs.Lines.Any(l => l.Contains("invalid-input-response") && l.Contains("form-contact")));
        NoFieldValuesIn(m.Logs);
    }

    [TestMethod]
    public async Task SubmissionsThatFailTheCheckUseUpNoneOfTheLimitSoARealClientIsStillLetIn() {
        var limits = new FormLimits();
        var bad = new Cloudflare { VerifyAnswer = "{\"success\":false,\"error-codes\":[\"invalid-input-response\"]}" };
        for (int i = 0; i < FormLimits.PerSourceAnHour * 3; i++) {
            var m = Make(Contact("a-bad-token"), Keys(), bad, limits);
            Assert.IsInstanceOfType(await m.Model.OnPostAsync("contact"), typeof(PageResult));
            Assert.AreEqual(400, m.Model.Response.StatusCode, "a failed check is refused as such, never as a full form");
        }
        Assert.IsTrue(limits.Allows("contact", "203.0.113.7"), "the source is still within its limit");
        var real = Make(Contact(), Keys(), new Cloudflare(), limits);
        Assert.AreEqual("/forms/contact/sent", ((RedirectResult)await real.Model.OnPostAsync("contact")).Url);
        Assert.AreEqual(1, real.Cf.Mail.Count);
    }

    [TestMethod]
    public async Task CloudflareNotAnsweringOrTimingOutRefusesTheSubmissionAndSendsNothing() {
        foreach (Exception failure in new Exception[] { new HttpRequestException("unreachable"), new TaskCanceledException("timed out") }) {
            var m = Make(Contact(), Keys(), new Cloudflare { VerifyAnswer = failure });
            Assert.IsInstanceOfType(await m.Model.OnPostAsync("contact"), typeof(PageResult), failure.GetType().Name);
            Assert.AreEqual(400, m.Model.Response.StatusCode);
            Assert.AreEqual(0, m.Cf.Mail.Count);
            StringAssert.Contains(m.Model.Notice, "Please try again");
            StringAssert.Contains(m.Model.BodyHtml, Message);
            Assert.IsTrue(m.Logs.Lines.Any(l => l.Contains("could not be reached")));
            NoFieldValuesIn(m.Logs);
        }
    }

    [TestMethod]
    public async Task CloudflareAnsweringWithAnErrorStatusRefusesTheSubmission() {
        var cf = new Cloudflare { VerifyAnswer = "not json at all" };
        var m = Make(Contact(), Keys(), cf);
        Assert.IsInstanceOfType(await m.Model.OnPostAsync("contact"), typeof(PageResult));
        Assert.AreEqual(0, m.Cf.Mail.Count);
    }

    [TestMethod]
    public async Task AFilledHoneypotIsToldItWorkedAndNothingIsSentOrChecked() {
        var form = Contact(token: null); form[SiteForms.TrapField] = "https://spam.example";
        var m = Make(form, Keys());
        Assert.AreEqual("/forms/contact/sent", ((RedirectResult)await m.Model.OnPostAsync("contact")).Url);
        Assert.AreEqual(0, m.Cf.Mail.Count);
        Assert.AreEqual(0, m.Cf.Verifications.Count);
        Assert.IsTrue(m.Logs.Lines.Any(l => l.Contains("trap field") && l.Contains("contact")));
        NoFieldValuesIn(m.Logs);
        Assert.IsFalse(m.Logs.Lines.Any(l => l.Contains("spam.example")));
    }

    [TestMethod]
    public async Task AFormThatAsksForTheCheckOnASiteWithNoKeysIsRefusedRatherThanSentUnchecked() {
        var m = Make(Contact(token: null), new AccountOptions { Origin = "https://staging.padmajairam.com" });
        Assert.IsInstanceOfType(await m.Model.OnPostAsync("contact"), typeof(PageResult));
        Assert.AreEqual(503, m.Model.Response.StatusCode);
        Assert.AreEqual(0, m.Cf.Mail.Count);
        StringAssert.Contains(m.Model.Notice, "Please try again later");
        Assert.IsFalse(m.Model.Notice.Contains("Nothing you entered has been kept"), "the entries are put back, so the words must not say otherwise");
        Assert.IsFalse(m.Model.BodyHtml.Contains("cf-turnstile"), "no widget is drawn where the check cannot run");
    }

    [TestMethod]
    public async Task IntakeFormsAreUnaffectedAndNeedNoTokenEvenWhenTheSiteHasKeys() {
        var form = new Dictionary<string, StringValues> { ["name"] = "Ada Lovelace", ["invite"] = Invite, [SiteForms.PageField] = "intake", [SiteForms.TrapField] = "" };
        var m = Make(form, Keys());
        Assert.AreEqual("/forms/intake/sent", ((RedirectResult)await m.Model.OnPostAsync("intake")).Url);
        Assert.AreEqual(1, m.Cf.Pfo.Count, "the intake reaches PFO");
        Assert.AreEqual(0, m.Cf.Verifications.Count, "Cloudflare is not asked for an intake form");
        Assert.IsFalse(SiteForms.Html(m.Forms.Find("intake")!, turnstileKey: m.Forms.TurnstileKeyFor(m.Forms.Find("intake")!)).Contains("cf-turnstile"));
    }

    [TestMethod]
    public async Task ATokenMustBeForThisFormAndThisSitesHostname() {
        /* A secret that is not one of Cloudflare's test secrets, so the action and hostname are checked. */
        var wrongAction = new Cloudflare { VerifyAnswer = "{\"success\":true,\"action\":\"form-other\",\"hostname\":\"staging.padmajairam.com\"}" };
        var m = Make(Contact(), Keys(RealSecret), wrongAction);
        Assert.IsInstanceOfType(await m.Model.OnPostAsync("contact"), typeof(PageResult));
        Assert.AreEqual(0, m.Cf.Mail.Count);

        var wrongHost = new Cloudflare { VerifyAnswer = "{\"success\":true,\"action\":\"form-contact\",\"hostname\":\"padmajairam.com\"}" };
        m = Make(Contact(), Keys(RealSecret), wrongHost);
        Assert.IsInstanceOfType(await m.Model.OnPostAsync("contact"), typeof(PageResult));
        Assert.AreEqual(0, m.Cf.Mail.Count);

        var right = new Cloudflare { VerifyAnswer = "{\"success\":true,\"action\":\"form-contact\",\"hostname\":\"staging.padmajairam.com\"}" };
        m = Make(Contact(), Keys(RealSecret), right);
        Assert.AreEqual("/forms/contact/sent", ((RedirectResult)await m.Model.OnPostAsync("contact")).Url);
        Assert.AreEqual(1, m.Cf.Mail.Count);
    }

    [TestMethod]
    public void OnlyAFormThatAsksForTheCheckIsDrawnWithTheWidgetAndItsScriptOnce() {
        var m = Make(Contact(), Keys());
        var contact = m.Forms.Find("contact")!;
        string html = SiteForms.Html(contact, turnstileKey: m.Forms.TurnstileKeyFor(contact));
        StringAssert.Contains(html, "class=\"cf-turnstile\"");
        StringAssert.Contains(html, "data-action=\"form-contact\"");
        StringAssert.Contains(html, "https://challenges.cloudflare.com/turnstile/v0/api.js");
        string again = SiteForms.Html(contact, turnstileKey: m.Forms.TurnstileKeyFor(contact), turnstileScript: false);
        Assert.IsFalse(again.Contains("api.js"), "a second form on the page does not load the script again");
        Assert.IsNull(m.Forms.TurnstileKeyFor(m.Forms.Find("intake")!));
        Assert.IsFalse(SiteForms.Html(m.Forms.Find("intake")!).Contains("turnstile"));
    }

    [TestMethod]
    public void AFormNameThatIsTooLongForTheWidgetsActionIsRefused() {
        var text = @"{ forms [ { name ""a-form-with-a-name-that-is-too-long"" to ""o@example.test"" turnstile true fields [ { name ""x"" label ""X"" } ] } ] }";
        StringAssert.Contains(SiteForms.Read(text).Problem, "27 characters");
    }
}
