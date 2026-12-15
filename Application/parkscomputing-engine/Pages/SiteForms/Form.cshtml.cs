using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

using ParksComputing.Engine.Forms;
using ParksComputing.Engine.Identity;
using ParksComputing.Engine.Pages.Services;

namespace ParksComputing.Engine.Pages.SiteForms;

/// <summary>
/// Where every form posts, at /forms/name (Architecture/site-forms-design.md).
/// A page draws a form with {{form:name}}. A submission that passes is sent
/// as one email and leads to /forms/name/sent, which holds nothing from it,
/// so reloading sends nothing twice. One that doesn't pass comes back as the
/// page it was sent from, with everything else that page says, such as the
/// terms a tick box agrees to, and with what was entered. The address is no
/// page to visit: a form is always read on the page that holds it.
/// Anyone may post without a session, so there is no antiforgery token: the
/// post uses no one's authority. A body over 16 KB is refused unread.
/// The form's name is taken from the address alone ([FromRoute]), since a
/// form may well have a field called name.
/// </summary>
[IgnoreAntiforgeryToken]
[SmallPost]
[RequestSizeLimit(SmallPostAttribute.Limit)]
[RequestFormLimits(ValueCountLimit = 64, ValueLengthLimit = SmallPostAttribute.Limit)]
public sealed class FormModel : PageModel {
    private readonly Forms.SiteForms _forms;
    private readonly FormLimits _limits;
    private readonly ResendMailer _mail;
    private readonly PfoSender _pfo;
    private readonly Turnstile _turnstile;
    private readonly SiteMarkdown _markdown;
    private readonly MarkdownPages _pages;
    private readonly INavService _nav;
    private readonly SiteOptions _site;
    private readonly ILogger<FormModel> _log;

    public FormModel(Forms.SiteForms forms, FormLimits limits, ResendMailer mail, PfoSender pfo, Turnstile turnstile, SiteMarkdown markdown, MarkdownPages pages, INavService nav, IOptions<SiteOptions> site, ILogger<FormModel> log) {
        _forms = forms; _limits = limits; _mail = mail; _pfo = pfo; _turnstile = turnstile; _markdown = markdown; _pages = pages; _nav = nav; _site = site.Value; _log = log;
    }

    /// <summary>What a reader is told when the code in their link is
    /// missing, used, expired or for the other form, which are not told
    /// apart, so the page gives nothing away about a code.</summary>
    /// <summary>The form came without the code its link gives, so the page
    /// was opened without that link, or with only part of it.</summary>
    public const string NoCodeNotice = "<p>This form can be sent only from the link you were given, and this page was opened without it, so nothing has been sent.</p>";
    /// <summary>PFO refused the code: used, expired or for the other form.</summary>
    public const string LinkNotice = "<p>The link this page was opened from has been used or has expired, so nothing has been sent.</p>";

    /// <summary>The heading of what is shown: the page's title, or the form's.</summary>
    public string Heading { get; private set; } = "";
    /// <summary>The page the form came back on, with the form in it, or the form alone.</summary>
    public string BodyHtml { get; private set; } = "";
    /// <summary>Why the submission did not go, as HTML.</summary>
    public string? Notice { get; private set; }

    public IActionResult OnGet() => NotFound();

    public async Task<IActionResult> OnPostAsync([FromRoute] string name) {
        if (_forms.Find(name) is not { } form) { return NotFound(); }
        if (!Request.HasFormContentType) { return BadRequest(); }
        /* A post over the size or the form limits above fails as it is read. */
        Microsoft.AspNetCore.Http.IFormCollection posted;
        try { posted = await Request.ReadFormAsync(); }
        catch (Exception ex) when (ex is Microsoft.AspNetCore.Http.BadHttpRequestException or System.IO.InvalidDataException) { return StatusCode(413); }
        var sent = Redirect("/forms/" + form.Name + "/sent");
        /* A program filled in the field no person sees: it is told it worked. */
        if (!string.IsNullOrEmpty(posted[Forms.SiteForms.TrapField])) {
            _log.LogWarning("The {Form} form dropped a submission: its trap field was filled", form.Name);
            return sent;
        }

        string? page = posted[Forms.SiteForms.PageField];
        var (values, errors) = Forms.SiteForms.Check(form, key => posted[key].ToString());
        /* A hidden field the form needs is missing: the link's fault, which
           the reader can't fix by typing. */
        if (form.Fields.Any(f => f.Kind == "hidden" && errors.ContainsKey(f.Name!))) {
            return Back(form, page, values, null, NoCodeNotice + Other(form));
        }
        if (errors.Count > 0) {
            return Back(form, page, values, errors, "<p>Some of the form needs another look. Nothing has been sent yet.</p>");
        }
        string source = AdminOptions.ClientIp(HttpContext);
        /* A form that asks for Cloudflare's check is sent only when it passes. A
           missing or failed token, Cloudflare not answering or timing out, and a
           site with no keys all refuse, so nothing goes out unchecked. It comes before the limits, so a bot that fails
           it uses up none of a form's limit. Only the
           form and the reason are logged, never what was entered. */
        if (form.Turnstile) {
            if (!_turnstile.On) {
                _log.LogError("The {Form} form asks for Turnstile, and this site has no Turnstile keys; nothing was sent", form.Name);
                Response.StatusCode = 503;
                return Back(form, page, values, null, "<p>Sorry, your form could not be sent just now. Please try again later.</p>" + Other(form));
            }
            if (!await _turnstile.PassesAsync(posted[Turnstile.FieldName].ToString(), source, Forms.SiteForms.TurnstileAction(form))) {
                _log.LogWarning("The {Form} form turned a submission away: the check that the sender is a person did not pass", form.Name);
                Response.StatusCode = 400;
                return Back(form, page, values, null, "<p>The check that you are a person did not pass, so nothing has been sent. Please try again; what you entered is still here.</p>");
            }
        }
        if (!_limits.Allows(form.Name!, source)) {
            _log.LogWarning("The {Form} form turned a submission away: its limit was reached", form.Name);
            Response.StatusCode = 429;
            return Back(form, page, values, null, "<p>This form has taken as many messages as it can for now, so yours has not been sent.</p>" + Other(form));
        }
        if (form.Pfo is not null) { return await ToPfo(form, page, values, source); }
        var zone = TimeZoneInfo.Utc;
        if (!string.IsNullOrWhiteSpace(_site.TimeZone)) {
            try { zone = TimeZoneInfo.FindSystemTimeZoneById(_site.TimeZone!); } catch (TimeZoneNotFoundException) { } catch (InvalidTimeZoneException) { }
        }
        string siteName = _nav.GetRoot()?.FullName() is { Length: > 0 } full ? full : Request.Host.Host;
        string text = Forms.SiteForms.MailText(form, values, siteName, TimeZoneInfo.ConvertTime(DateTimeOffset.UtcNow, zone), zone.Id);
        if (!await _mail.SendAsync(form.To!, Forms.SiteForms.SubjectOf(form, siteName), text, Forms.SiteForms.ReplyTo(form, values))) {
            _log.LogError("The {Form} form's submission could not be sent", form.Name);
            Response.StatusCode = 503;
            return Back(form, page, values, null, "<p>Sorry, your message could not be sent just now. Nothing you entered has been kept.</p>" + Other(form));
        }
        _limits.Record(form.Name!, source);
        return sent;
    }

    /// <summary>A submission to PFO instead of an email
    /// (front-office docs/design/site-forms-into-pfo.md). PFO's 200 and 201
    /// lead to the sent words, its 400 brings the form back, and anything
    /// else, no answer included, gives the failed words. Nothing is queued,
    /// kept or emailed.</summary>
    private async Task<IActionResult> ToPfo(FormDef form, string? page, Dictionary<string, string> values, string source) {
        const string failed = "<p>Sorry, your form could not be sent just now. Nothing you entered has been kept.</p>";
        /* The terms the box agreed to are the ones printed on the page it was
           sent from, which has to hold this form. */
        string? version = null;
        if (form.Terms is not null) {
            var holder = string.IsNullOrEmpty(page) ? null : _pages.Load(page);
            version = holder is not null && holder.Body.Contains("{{form:" + form.Name, StringComparison.Ordinal) ? holder.TermsVersion : null;
            if (version is null) {
                _log.LogError("The {Form} form was not sent: the page it came from gives no terms-version", form.Name);
                Response.StatusCode = 503;
                return Back(form, page, values, null, failed + Other(form));
            }
        }
        var answer = await _pfo.SendAsync(form, values, version, HttpContext.RequestAborted);
        switch (answer.Outcome) {
            case PfoOutcome.Stored:
                _limits.Record(form.Name!, source);
                return Redirect("/forms/" + form.Name + "/sent");
            case PfoOutcome.InviteRefused:
                Response.StatusCode = 400;
                return Back(form, page, values, null, LinkNotice + Other(form));
            case PfoOutcome.Refused:
                Response.StatusCode = 400;
                var marked = new Dictionary<string, string>(StringComparer.Ordinal);
                foreach (var f in form.Fields.Where(f => f.Kind != "hidden" && answer.RefusedFields.Contains(f.Name!))) { marked[f.Name!] = "Please check this."; }
                return Back(form, page, values, marked, "<p>Some of the form needs another look. Nothing has been sent yet.</p>");
            default:
                Response.StatusCode = 503;
                return Back(form, page, values, null, failed + Other(form));
        }
    }

    private string Other(FormDef form) => string.IsNullOrWhiteSpace(form.Failed) ? "" : _markdown.Render(form.Failed!);

    /// <summary>The form as it comes back: on the page it was sent from,
    /// when the post says which and that page does hold this form, or else
    /// alone under its own title.</summary>
    private IActionResult Back(FormDef form, string? slug, IReadOnlyDictionary<string, string> values, IReadOnlyDictionary<string, string>? errors, string notice) {
        Notice = notice;
        var page = string.IsNullOrEmpty(slug) ? null : _pages.Load(slug);
        if (page is not null && page.Body.Contains("{{form:" + form.Name, StringComparison.Ordinal)) {
            var ctx = ShortcodeContext.For(_markdown, page.Slug) with { FormReturn = new FormReturn(form.Name!, values, errors, notice) };
            Heading = page.Title;
            BodyHtml = _markdown.Render(_markdown.Parse(page.Body), ctx);
            ViewData["PageId"] = page.Slug;
        }
        else {
            Heading = form.Title ?? "Form";
            BodyHtml = Forms.SiteForms.Html(form, values, errors, null, notice, turnstileKey: _forms.TurnstileKeyFor(form));
        }
        ViewData["Title"] = Heading;
        /* What comes back holds what a person typed: never kept by a cache
           and never indexed, and a code in it goes to no other site. */
        Forms.SiteForms.SetPageHeaders(Response.Headers, new[] { form });
        Response.Headers["X-Robots-Tag"] = "noindex";
        return Page();
    }
}

/// <summary>Answers 413 to a post that says it is over 16 KB, before anything
/// reads it: a resource filter runs before model binding. A post that gives
/// no length is left to the request size limit, which stops it as it is read.</summary>
[AttributeUsage(AttributeTargets.Class)]
public sealed class SmallPostAttribute : Attribute, Microsoft.AspNetCore.Mvc.Filters.IResourceFilter {
    public const int Limit = 16 * 1024;
    public void OnResourceExecuting(Microsoft.AspNetCore.Mvc.Filters.ResourceExecutingContext context) {
        if (context.HttpContext.Request.ContentLength > Limit) { context.Result = new StatusCodeResult(413); }
    }
    public void OnResourceExecuted(Microsoft.AspNetCore.Mvc.Filters.ResourceExecutedContext context) { }
}

/// <summary>Where a sent form leads: the form's own words of thanks, and
/// nothing of what was sent.</summary>
public sealed class SentModel : PageModel {
    private readonly Forms.SiteForms _forms;
    private readonly SiteMarkdown _markdown;
    public SentModel(Forms.SiteForms forms, SiteMarkdown markdown) { _forms = forms; _markdown = markdown; }

    public FormDef Form { get; private set; } = default!;
    public string BodyHtml { get; private set; } = "";

    public IActionResult OnGet([FromRoute] string name) {
        if (_forms.Find(name) is not { } form) { return NotFound(); }
        Form = form;
        BodyHtml = _markdown.Render(string.IsNullOrWhiteSpace(form.Sent) ? "Thank you. Your message has been sent." : form.Sent!);
        ViewData["Title"] = "Sent";
        Forms.SiteForms.SetPageHeaders(Response.Headers, new[] { form });
        Response.Headers["X-Robots-Tag"] = "noindex";
        return Page();
    }
}
