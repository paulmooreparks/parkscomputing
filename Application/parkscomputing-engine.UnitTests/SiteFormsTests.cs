using System;
using System.Collections.Generic;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using ParksComputing.Engine.Forms;

namespace ParksComputing.Engine.UnitTests;

[TestClass]
public class SiteFormsTests {
    private const string File = @"{
    forms [
        {
            name ""contact""
            title ""Contact form""
            to ""owner@example.test""
            button ""Send message""
            sent ""Thank you.""
            fields [
                { name ""name"" label ""Name"" required true max 100 }
                { name ""email"" label ""Email"" type ""email"" required true }
                { name ""phone"" label ""Phone"" type ""tel"" }
                { name ""message"" label ""Message"" type ""textarea"" required true help ""A line of help."" }
                { name ""terms"" label ""Terms"" type ""checkbox"" required true text ""I have read the terms."" }
            ]
        }
    ]
}";

    private static FormDef Contact() {
        var catalog = SiteForms.Read(File);
        Assert.IsNull(catalog.Problem, catalog.Problem);
        return catalog.Forms["contact"];
    }

    private static Func<string, string> Posted(params (string Key, string Value)[] pairs) {
        var d = new Dictionary<string, string>();
        foreach (var (k, v) in pairs) { d[k] = v; }
        return k => d.TryGetValue(k, out var v) ? v : null;
    }

    [TestMethod]
    public void AFileGivesItsFormsAndTheirFields() {
        var form = Contact();
        Assert.AreEqual("owner@example.test", form.To);
        Assert.AreEqual(5, form.Fields.Length);
        Assert.AreEqual(100, form.Fields[0].Limit);
        Assert.AreEqual(200, form.Fields[1].Limit);
        Assert.AreEqual(4000, form.Fields[3].Limit);
        Assert.IsTrue(form.Fields[4].Required);
    }

    [DataTestMethod]
    [DataRow(@"{ forms [ { name ""Contact"" to ""a@example.test"" fields [ { name ""x"" label ""X"" } ] } ] }", "name")]
    [DataRow(@"{ forms [ { name ""contact"" fields [ { name ""x"" label ""X"" } ] } ] }", "needs to")]
    [DataRow(@"{ forms [ { name ""contact"" to ""a@example.test, b@example.test"" fields [ { name ""x"" label ""X"" } ] } ] }", "needs to")]
    [DataRow(@"{ forms [ { name ""contact"" to ""a@example.test"" fields [ ] } ] }", "no fields")]
    [DataRow(@"{ forms [ { name ""contact"" to ""a@example.test"" fields [ { name ""x"" label ""X"" } { name ""x"" label ""Y"" } ] } ] }", "two fields")]
    [DataRow(@"{ forms [ { name ""contact"" to ""a@example.test"" fields [ { name ""x"" label ""X"" type ""file"" } ] } ] }", "type")]
    [DataRow(@"{ forms [ { name ""contact"" to ""a@example.test"" fields [ { name ""x"" } ] } ] }", "label")]
    [DataRow(@"{ forms [ { name ""contact"" to ""a@example.test"" fields [ { name ""website"" label ""X"" } ] } ] }", "usable name")]
    [DataRow(@"{ forms [ { name ""contact"" to ""a@example.test"" fields [ { name ""x"" label ""X"" type ""checkbox"" } ] } ] }", "wording")]
    [DataRow(@"{ forms [", "Xfer")]
    public void AMistakeRefusesTheWholeFile(string text, string says) {
        var catalog = SiteForms.Read(text);
        Assert.IsNotNull(catalog.Problem);
        StringAssert.Contains(catalog.Problem, says);
        Assert.AreEqual(0, catalog.Forms.Count);
    }

    [TestMethod]
    public void AGoodSubmissionPassesCleaned() {
        var (values, errors) = SiteForms.Check(Contact(), Posted(("name", "  Ada\tLovelace \r\n"), ("email", "ada@example.test"), ("phone", ""),
            ("message", "First line\r\nSecond\u0007 line"), ("terms", "on")));
        Assert.AreEqual(0, errors.Count);
        Assert.AreEqual("Ada Lovelace", values["name"]);
        Assert.AreEqual("First line\nSecond line", values["message"]);
        Assert.AreEqual("on", values["terms"]);
    }

    [TestMethod]
    public void WhatIsMissingOrWrongIsSaidByField() {
        var (_, errors) = SiteForms.Check(Contact(), Posted(("name", ""), ("email", "not an address"), ("phone", "call me"), ("message", new string('x', 4001))));
        CollectionAssert.AreEquivalent(new[] { "name", "email", "phone", "message", "terms" }, new List<string>(errors.Keys));
    }

    [DataTestMethod]
    [DataRow("a@example.test", true)]
    [DataRow("a@example.test\nBcc: b@example.test", false)]
    [DataRow("A <a@example.test>", false)]
    [DataRow("a@example.test,b@example.test", false)]
    [DataRow("a@localhost", false)]
    [DataRow("", false)]
    public void AnAddressIsOneAddressAndNothingElse(string s, bool good) => Assert.AreEqual(good, SiteForms.IsAddress(s));

    [TestMethod]
    public void TheEmailSaysWhatWasSentAndRepliesGoToTheSender() {
        var form = Contact();
        var (values, _) = SiteForms.Check(form, Posted(("name", "Ada"), ("email", "ada@example.test"), ("message", "Hello\nthere"), ("terms", "on")));
        var text = SiteForms.MailText(form, values, "Example Site", new DateTimeOffset(2026, 12, 6, 17, 30, 0, TimeSpan.FromHours(8)), "Asia/Singapore");
        StringAssert.Contains(text, "Contact form, Example Site\nSent 6 December 2026, 17:30 (Asia/Singapore)");
        StringAssert.Contains(text, "Name: Ada\nEmail: ada@example.test\nPhone: (nothing)\n");
        StringAssert.Contains(text, "Message:\nHello\nthere\n");
        StringAssert.Contains(text, "Terms: Ticked, \"I have read the terms.\"");
        Assert.AreEqual("ada@example.test", SiteForms.ReplyTo(form, values));
        Assert.AreEqual("Contact form, Example Site", SiteForms.SubjectOf(form, "Example Site"));
    }

    [TestMethod]
    public void TheFormIsDrawnWithItsValuesEscapedAndItsErrors() {
        var form = Contact();
        var html = SiteForms.Html(form, new Dictionary<string, string> { ["name"] = "<b>\"Ada\"", ["message"] = "</textarea><script>" },
            new Dictionary<string, string> { ["email"] = "This doesn't look like an email address." });
        StringAssert.Contains(html, "action=\"/forms/contact\"");
        StringAssert.Contains(html, "value=\"&lt;b&gt;&quot;Ada&quot;\"");
        StringAssert.Contains(html, "&lt;/textarea&gt;&lt;script&gt;</textarea>");
        StringAssert.Contains(html, "id=\"form-contact-email\" name=\"email\" required autofocus");
        Assert.IsFalse(html.Contains("name=\"" + SiteForms.PageField + "\""));
        StringAssert.Contains(SiteForms.Html(form, page: "contact"), "<input type=\"hidden\" name=\"form-page\" value=\"contact\" />");
        Assert.IsFalse(SiteForms.Html(form, page: "contact").Contains("autofocus"));
        StringAssert.Contains(html, "aria-invalid=\"true\" aria-describedby=\"form-contact-email-error\"");
        StringAssert.Contains(html, "<div hidden>");
        StringAssert.Contains(html, "name=\"" + SiteForms.TrapField + "\"");
        StringAssert.Contains(html, ">Send message</button>");
        Assert.IsFalse(html.Contains("owner@example.test"), "the page never shows where a form is sent");
    }

    [TestMethod]
    public void ASourceSendsFiveAnHourAndAFormAHundredADay() {
        var now = new DateTimeOffset(2026, 12, 6, 9, 0, 0, TimeSpan.Zero);
        var limits = new FormLimits(() => now);
        for (int i = 0; i < FormLimits.PerSourceAnHour; i++) { Assert.IsTrue(limits.Allows("contact", "1.1.1.1")); limits.Record("contact", "1.1.1.1"); }
        Assert.IsFalse(limits.Allows("contact", "1.1.1.1"));
        Assert.IsTrue(limits.Allows("contact", "2.2.2.2"));
        now = now.AddMinutes(61);
        Assert.IsTrue(limits.Allows("contact", "1.1.1.1"));
        for (int i = 0; i < FormLimits.PerFormADay - FormLimits.PerSourceAnHour; i++) { limits.Record("contact", "10.0.0." + i); }
        Assert.IsFalse(limits.Allows("contact", "3.3.3.3"));
        Assert.IsTrue(limits.Allows("intake", "3.3.3.3"));
        now = now.AddHours(25);
        Assert.IsTrue(limits.Allows("contact", "3.3.3.3"));
    }
}
