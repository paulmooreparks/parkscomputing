using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Primitives;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using ParksComputing.Engine.Forms;
using ParksComputing.Engine.Identity;
using ParksComputing.Engine.Pages.Services;
using ParksComputing.Engine.Pages.SiteForms;

namespace ParksComputing.Engine.UnitTests;

/// <summary>A form's post, from the request to the email Resend is asked to send.</summary>
[TestClass]
public class SiteFormPostTests {
    private sealed class Mail : HttpMessageHandler, IHttpClientFactory {
        public readonly List<JsonElement> Sent = new();
        public HttpStatusCode Answer = HttpStatusCode.OK;
        public HttpClient CreateClient(string name) => new(this, disposeHandler: false);
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token) {
            Sent.Add(JsonDocument.Parse(await request.Content!.ReadAsStringAsync(token)).RootElement.Clone());
            return new HttpResponseMessage(Answer);
        }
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

    private const string File = @"{ forms [ {
        name ""contact"" title ""Contact form"" to ""owner@example.test"" failed ""Please phone instead.""
        fields [
            { name ""name"" label ""Name"" required true }
            { name ""email"" label ""Email"" type ""email"" required true }
            { name ""message"" label ""Message"" type ""textarea"" required true }
        ] } ] }";

    private static (FormModel Model, Mail Mail, FormLimits Limits) Make(Dictionary<string, StringValues> form, FormLimits limits = null, Mail mail = null) {
        var etc = Path.Combine(Path.GetTempPath(), "site-form-tests-" + Guid.NewGuid().ToString("n"));
        Directory.CreateDirectory(etc);
        System.IO.File.WriteAllText(Path.Combine(etc, SiteForms.FileName), File);
        mail ??= new Mail();
        limits ??= new FormLimits();
        var mailer = new ResendMailer(mail, Options.Create(new EmailOptions { ApiKey = "dummy-api-key", From = "site@example.test", ReplyTo = "owner@example.test" }), NullLogger<ResendMailer>.Instance);
        var model = new FormModel(new SiteForms(Options.Create(new AdminOptions { EtcRoot = etc }), new FileCache()), limits, mailer, new PfoSender(mail), new Turnstile(mail, Options.Create(new AccountOptions()), NullLogger<Turnstile>.Instance),
            SiteMarkdownTests.SiteForTests(), new MarkdownPages(new Env { WebRootPath = etc }, new Nav(), Options.Create(new SiteOptions()), new FileCache()), new Nav(), Options.Create(new SiteOptions { TimeZone = "Asia/Singapore" }), NullLogger<FormModel>.Instance);
        var http = new DefaultHttpContext();
        http.Request.Method = "POST";
        http.Request.Form = new FormCollection(form);
        http.Request.Headers["CF-Connecting-IP"] = "203.0.113.7";
        model.PageContext = new PageContext {
            HttpContext = http,
            ViewData = new Microsoft.AspNetCore.Mvc.ViewFeatures.ViewDataDictionary(
                new Microsoft.AspNetCore.Mvc.ModelBinding.EmptyModelMetadataProvider(), new Microsoft.AspNetCore.Mvc.ModelBinding.ModelStateDictionary())
        };
        return (model, mail, limits);
    }

    private static Dictionary<string, StringValues> Good() => new() {
        ["name"] = "Ada Lovelace", ["email"] = "ada@example.test", ["message"] = "Hello,\r\nplease call me.", [SiteForms.TrapField] = ""
    };

    [TestMethod]
    public async Task AGoodSubmissionIsSentOnceToTheFormsAddressAndLeadsToTheSentPage() {
        var (model, mail, limits) = Make(Good());
        var result = await model.OnPostAsync("contact");
        Assert.AreEqual("/forms/contact/sent", ((RedirectResult)result).Url);
        Assert.AreEqual(1, mail.Sent.Count);
        var sent = mail.Sent[0];
        Assert.AreEqual("owner@example.test", sent.GetProperty("to")[0].GetString());
        Assert.AreEqual("ada@example.test", sent.GetProperty("reply_to").GetString());
        Assert.AreEqual("Contact form, Example Practice", sent.GetProperty("subject").GetString());
        StringAssert.Contains(sent.GetProperty("text").GetString(), "Name: Ada Lovelace\nEmail: ada@example.test\n\nMessage:\nHello,\nplease call me.\n");
        StringAssert.Contains(sent.GetProperty("text").GetString(), "(Asia/Singapore)");
        Assert.IsTrue(limits.Allows("contact", "203.0.113.7"));
    }

    [TestMethod]
    public async Task AProgramThatFillsTheTrapIsToldItWorkedAndNothingIsSent() {
        var form = Good(); form[SiteForms.TrapField] = "https://spam.example";
        var (model, mail, _) = Make(form);
        Assert.AreEqual("/forms/contact/sent", ((RedirectResult)await model.OnPostAsync("contact")).Url);
        Assert.AreEqual(0, mail.Sent.Count);
    }

    [TestMethod]
    public async Task ASubmissionWithMistakesComesBackWithWhatWasEnteredAndSendsNothing() {
        var form = Good(); form["email"] = "ada at example";
        var (model, mail, _) = Make(form);
        Assert.IsInstanceOfType(await model.OnPostAsync("contact"), typeof(PageResult));
        Assert.AreEqual(0, mail.Sent.Count);
        StringAssert.Contains(model.BodyHtml, "value=\"Ada Lovelace\"");
        StringAssert.Contains(model.BodyHtml, "This doesn&#39;t look like an email address.");
        Assert.IsNotNull(model.Notice);
    }

    [TestMethod]
    public async Task WhenTheMailCannotBeSentTheReaderIsToldAndKeepsWhatTheyWrote() {
        var (model, mail, limits) = Make(Good(), mail: new Mail { Answer = HttpStatusCode.InternalServerError });
        Assert.IsInstanceOfType(await model.OnPostAsync("contact"), typeof(PageResult));
        Assert.AreEqual(503, model.HttpContext.Response.StatusCode);
        StringAssert.Contains(model.Notice, "could not be sent");
        StringAssert.Contains(model.Notice, "Please phone instead.");
        StringAssert.Contains(model.BodyHtml, "please call me.</textarea>");
    }

    [TestMethod]
    public async Task TheSixthSubmissionInAnHourFromOneSourceIsTurnedAway() {
        var limits = new FormLimits();
        var mail = new Mail();
        for (int i = 0; i < FormLimits.PerSourceAnHour; i++) {
            Assert.IsInstanceOfType(await Make(Good(), limits, mail).Model.OnPostAsync("contact"), typeof(RedirectResult));
        }
        var (model, _, _) = Make(Good(), limits, mail);
        Assert.IsInstanceOfType(await model.OnPostAsync("contact"), typeof(PageResult));
        Assert.AreEqual(429, model.HttpContext.Response.StatusCode);
        Assert.AreEqual(FormLimits.PerSourceAnHour, mail.Sent.Count);
    }

    [TestMethod]
    public async Task AFormThatIsNotDefinedIsNotFound() {
        var (model, mail, _) = Make(Good());
        Assert.IsInstanceOfType(await model.OnPostAsync("intake"), typeof(NotFoundResult));
        Assert.IsInstanceOfType(model.OnGet(), typeof(NotFoundResult));
        Assert.AreEqual(0, mail.Sent.Count);
    }
}
