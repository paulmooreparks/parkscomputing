using System;
using System.Collections.Generic;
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
/// A form on a page of its own at /forms/name, and where every form posts
/// (Architecture/site-forms-design.md). A page draws the same form with
/// {{form:name}}. A submission that passes is sent as one email and leads to
/// /forms/name/sent, which holds nothing from it, so reloading sends nothing
/// twice. One that doesn't pass comes back here with what was entered.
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
    private readonly SiteMarkdown _markdown;
    private readonly INavService _nav;
    private readonly SiteOptions _site;
    private readonly ILogger<FormModel> _log;

    public FormModel(Forms.SiteForms forms, FormLimits limits, ResendMailer mail, SiteMarkdown markdown, INavService nav, IOptions<SiteOptions> site, ILogger<FormModel> log) {
        _forms = forms; _limits = limits; _mail = mail; _markdown = markdown; _nav = nav; _site = site.Value; _log = log;
    }

    public FormDef Form { get; private set; } = default!;
    public string FormHtml { get; private set; } = "";
    /// <summary>Why the submission did not go, as HTML, when it didn't.</summary>
    public string? Notice { get; private set; }

    public IActionResult OnGet([FromRoute] string name) {
        if (_forms.Find(name) is not { } form) { return NotFound(); }
        Show(form, null, null);
        return Page();
    }

    public async Task<IActionResult> OnPostAsync([FromRoute] string name) {
        if (_forms.Find(name) is not { } form) { return NotFound(); }
        if (!Request.HasFormContentType) { return BadRequest(); }
        /* A post over the size or the form limits above fails as it is read. */
        Microsoft.AspNetCore.Http.IFormCollection posted;
        try { posted = await Request.ReadFormAsync(); }
        catch (Exception ex) when (ex is Microsoft.AspNetCore.Http.BadHttpRequestException or System.IO.InvalidDataException) { return StatusCode(413); }
        var sent = Redirect("/forms/" + form.Name + "/sent");
        /* A program filled in the field no person sees: it is told it worked. */
        if (!string.IsNullOrEmpty(posted[Forms.SiteForms.TrapField])) { return sent; }

        var (values, errors) = Forms.SiteForms.Check(form, key => posted[key].ToString());
        if (errors.Count > 0) {
            Notice = "<p>Some of the form needs another look. Nothing has been sent yet.</p>";
            Show(form, values, errors);
            return Page();
        }
        string source = AdminOptions.ClientIp(HttpContext);
        if (!_limits.Allows(form.Name!, source)) {
            _log.LogWarning("The {Form} form turned a submission away: its limit was reached", form.Name);
            Response.StatusCode = 429;
            Notice = "<p>This form has taken as many messages as it can for now, so yours has not been sent.</p>" + Other(form);
            Show(form, values, null);
            return Page();
        }
        var zone = TimeZoneInfo.Utc;
        if (!string.IsNullOrWhiteSpace(_site.TimeZone)) {
            try { zone = TimeZoneInfo.FindSystemTimeZoneById(_site.TimeZone!); } catch (TimeZoneNotFoundException) { } catch (InvalidTimeZoneException) { }
        }
        string siteName = _nav.GetRoot()?.FullName() is { Length: > 0 } full ? full : Request.Host.Host;
        string text = Forms.SiteForms.MailText(form, values, siteName, TimeZoneInfo.ConvertTime(DateTimeOffset.UtcNow, zone), zone.Id);
        if (!await _mail.SendAsync(form.To!, Forms.SiteForms.SubjectOf(form, siteName), text, Forms.SiteForms.ReplyTo(form, values))) {
            _log.LogError("The {Form} form's submission could not be sent", form.Name);
            Response.StatusCode = 503;
            Notice = "<p>Sorry, your message could not be sent just now. Nothing you entered has been kept.</p>" + Other(form);
            Show(form, values, null);
            return Page();
        }
        _limits.Record(form.Name!, source);
        return sent;
    }

    private string Other(FormDef form) => string.IsNullOrWhiteSpace(form.Failed) ? "" : _markdown.Render(form.Failed!);

    private void Show(FormDef form, IReadOnlyDictionary<string, string>? values, IReadOnlyDictionary<string, string>? errors) {
        Form = form;
        FormHtml = Forms.SiteForms.Html(form, values, errors);
        ViewData["Title"] = form.Title ?? "Form";
        /* A form holds what a person typed: never kept by a cache, and no
           search engine has a use for it apart from the page it belongs to. */
        Response.Headers["Cache-Control"] = "no-store";
        Response.Headers["X-Robots-Tag"] = "noindex";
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
        Response.Headers["Cache-Control"] = "no-store";
        Response.Headers["X-Robots-Tag"] = "noindex";
        return Page();
    }
}
