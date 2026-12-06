using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Mail;
using System.Text;
using System.Text.RegularExpressions;

using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

using ParksComputing.Engine.Identity;
using ParksComputing.Engine.Pages.Services;
using ParksComputing.XferLang.Serialization;

namespace ParksComputing.Engine.Forms;

/// <summary>One field of a form, as /etc/forms.xfer gives it.</summary>
public sealed class FormField {
    [XferPropertyName("name")] public string? Name { get; set; }
    [XferPropertyName("label")] public string? Label { get; set; }
    /// <summary>text, email, tel, textarea or checkbox; text unless given.</summary>
    [XferPropertyName("type")] public string? Type { get; set; }
    [XferPropertyName("required")] public bool Required { get; set; }
    /// <summary>The most characters it takes; 200 unless given, 4,000 for a textarea.</summary>
    [XferPropertyName("max")] public int Max { get; set; }
    /// <summary>A line of help under the field.</summary>
    [XferPropertyName("help")] public string? Help { get; set; }
    /// <summary>A checkbox's own wording, beside its box.</summary>
    [XferPropertyName("text")] public string? Text { get; set; }

    public string Kind => string.IsNullOrWhiteSpace(Type) ? "text" : Type!;
    public int Limit => Max > 0 ? Max : Kind == "textarea" ? 4000 : 200;
}

/// <summary>One form: its fields, where its submissions are sent, and what
/// the reader is told afterwards.</summary>
public sealed class FormDef {
    [XferPropertyName("name")] public string? Name { get; set; }
    [XferPropertyName("title")] public string? Title { get; set; }
    /// <summary>The address its submissions are sent to.</summary>
    [XferPropertyName("to")] public string? To { get; set; }
    [XferPropertyName("subject")] public string? Subject { get; set; }
    /// <summary>The send button's words; "Send" unless given.</summary>
    [XferPropertyName("button")] public string? Button { get; set; }
    /// <summary>Markdown shown on the page a sent form leads to.</summary>
    [XferPropertyName("sent")] public string? Sent { get; set; }
    /// <summary>Markdown shown when a submission could not be sent, such as
    /// other ways to get in touch.</summary>
    [XferPropertyName("failed")] public string? Failed { get; set; }
    [XferPropertyName("fields")] public FormField[] Fields { get; set; } = Array.Empty<FormField>();
}

public sealed class FormsFile {
    [XferPropertyName("forms")] public FormDef[] Forms { get; set; } = Array.Empty<FormDef>();
}

/// <summary>A form that has come back from a refused submission: what was
/// entered, what was wrong with it by field, and why it did not go.</summary>
public sealed record FormReturn(string Name, IReadOnlyDictionary<string, string> Values, IReadOnlyDictionary<string, string>? Errors, string NoticeHtml);

/// <summary>What the forms file holds: its forms, or why it cannot be used.</summary>
public sealed record FormsCatalog(IReadOnlyDictionary<string, FormDef> Forms, string? Problem);

/// <summary>
/// A site's forms (Architecture/site-forms-design.md). A form is defined in
/// /etc/forms.xfer, drawn in a page by {{form:name}}, and posted to
/// /forms/name, which sends it as one plain-text email to the form's own
/// address. Nothing a reader enters is stored or logged. The file is in /etc
/// because it holds the address submissions go to, which differs between a
/// site and its staging copy.
/// </summary>
public sealed class SiteForms {
    public const string FileName = "forms.xfer";
    /// <summary>A field a person never sees, so only a program fills it in.</summary>
    public const string TrapField = "website";
    /// <summary>The hidden field that says which page the form was drawn on.</summary>
    public const string PageField = "form-page";
    public static readonly string[] Kinds = { "text", "email", "tel", "textarea", "checkbox" };

    private static readonly Regex NameRule = new("^[a-z][a-z0-9-]{0,39}$", RegexOptions.Compiled);
    private static readonly FormsCatalog None = new(new Dictionary<string, FormDef>(), null);

    private readonly string _path;
    private readonly FileCache _cache;
    private readonly ILogger<SiteForms>? _log;

    public SiteForms(IOptions<AdminOptions> admin, FileCache cache, ILogger<SiteForms>? log = null) {
        _path = Path.Combine(admin.Value.EtcRoot, FileName); _cache = cache; _log = log;
    }

    public FormsCatalog Catalog => _cache.Get(_path, "site-forms", p => {
        var catalog = Read(File.ReadAllText(p));
        if (catalog.Problem is not null) { _log?.LogWarning("forms.xfer cannot be used: {Problem}", catalog.Problem); }
        return catalog;
    }) ?? None;

    public FormDef? Find(string? name) => name is not null && Catalog.Forms.TryGetValue(name, out var f) ? f : null;

    /// <summary>The forms a file's text defines. One mistake anywhere
    /// refuses the whole file, so a form is never half of what was meant.</summary>
    public static FormsCatalog Read(string text) {
        FormsFile? file;
        try { file = XferSerializer.Deserialize<FormsFile>(text); }
        catch (Exception ex) { return new(None.Forms, "it isn't valid Xfer (" + ex.GetType().Name + ")"); }
        var forms = new Dictionary<string, FormDef>(StringComparer.Ordinal);
        foreach (var form in file?.Forms ?? Array.Empty<FormDef>()) {
            if (form.Name is null || !NameRule.IsMatch(form.Name)) { return Bad("a form's name is lower-case letters, digits and dashes, starting with a letter"); }
            if (forms.ContainsKey(form.Name)) { return Bad("two forms are called " + form.Name); }
            if (!IsAddress(form.To)) { return Bad(form.Name + " needs to, the address its submissions are sent to"); }
            if (form.Fields.Length == 0) { return Bad(form.Name + " has no fields"); }
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (var field in form.Fields) {
                if (field.Name is null || !NameRule.IsMatch(field.Name) || field.Name == TrapField || field.Name == PageField) { return Bad(form.Name + " has a field without a usable name"); }
                if (!seen.Add(field.Name)) { return Bad(form.Name + " has two fields called " + field.Name); }
                if (!Kinds.Contains(field.Kind)) { return Bad(form.Name + "'s field " + field.Name + " has a type that isn't one of " + string.Join(", ", Kinds)); }
                if (string.IsNullOrWhiteSpace(field.Label)) { return Bad(form.Name + "'s field " + field.Name + " needs a label"); }
                if (field.Kind == "checkbox" && string.IsNullOrWhiteSpace(field.Text)) { return Bad(form.Name + "'s checkbox " + field.Name + " needs text, its wording"); }
            }
            forms[form.Name] = form;
        }
        return new(forms, null);

        static FormsCatalog Bad(string why) => new(None.Forms, why);
    }

    /// <summary>One address and nothing else: no display name, no second
    /// address, no line break.</summary>
    public static bool IsAddress(string? s) =>
        !string.IsNullOrWhiteSpace(s) && s.Length <= 254 && !s.Any(char.IsControl) && !s.Any(char.IsWhiteSpace) &&
        MailAddress.TryCreate(s, out var a) && a.Address == s && a.Host.Contains('.');

    /* === What a reader sent ============================================= */

    /// <summary>The values a submission gave, cleaned, and what is wrong
    /// with them, by field.</summary>
    public static (Dictionary<string, string> Values, Dictionary<string, string> Errors) Check(FormDef form, Func<string, string?> posted) {
        var values = new Dictionary<string, string>(StringComparer.Ordinal);
        var errors = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var f in form.Fields) {
            var raw = posted(f.Name!) ?? "";
            if (f.Kind == "checkbox") {
                bool on = raw.Length > 0;
                values[f.Name!] = on ? "on" : "";
                if (f.Required && !on) { errors[f.Name!] = "Please tick this box to go on."; }
                continue;
            }
            var v = Clean(raw, f.Kind == "textarea");
            values[f.Name!] = v;
            if (v.Length == 0) {
                if (f.Required) { errors[f.Name!] = "Please fill this in."; }
                continue;
            }
            if (v.Length > f.Limit) { errors[f.Name!] = "Please keep this to " + f.Limit.ToString("N0", CultureInfo.InvariantCulture) + " characters."; continue; }
            if (f.Kind == "email" && !IsAddress(v)) { errors[f.Name!] = "This doesn't look like an email address."; }
            if (f.Kind == "tel" && !Regex.IsMatch(v, @"^[0-9+()\-. ]{5,30}$")) { errors[f.Name!] = "Please give a phone number in digits, such as +65 9123 4567."; }
        }
        return (values, errors);
    }

    /// <summary>Text as a person typed it: no control characters, line
    /// breaks kept only where a field has lines.</summary>
    private static string Clean(string s, bool lines) {
        var sb = new StringBuilder(s.Length);
        foreach (var c in s.Replace("\r\n", "\n").Replace('\r', '\n')) {
            if (c == '\n') { sb.Append(lines ? '\n' : ' '); }
            else if (c == '\t') { sb.Append(' '); }
            else if (!char.IsControl(c)) { sb.Append(c); }
        }
        return sb.ToString().Trim();
    }

    /// <summary>The address a reply goes to: the first email field's value.</summary>
    public static string? ReplyTo(FormDef form, IReadOnlyDictionary<string, string> values) =>
        form.Fields.Where(f => f.Kind == "email").Select(f => values.GetValueOrDefault(f.Name!)).FirstOrDefault(IsAddress);

    public static string SubjectOf(FormDef form, string siteName) =>
        Clean(string.IsNullOrWhiteSpace(form.Subject) ? (form.Title ?? form.Name!) + ", " + siteName : form.Subject!, false);

    /// <summary>The email a submission becomes.</summary>
    public static string MailText(FormDef form, IReadOnlyDictionary<string, string> values, string siteName, DateTimeOffset when, string zone) {
        var sb = new StringBuilder();
        sb.Append(form.Title ?? form.Name).Append(", ").Append(siteName).Append('\n');
        sb.Append("Sent ").Append(when.ToString("d MMMM yyyy, HH:mm", CultureInfo.InvariantCulture)).Append(" (").Append(zone).Append(")\n\n");
        foreach (var f in form.Fields) {
            var v = values.GetValueOrDefault(f.Name!) ?? "";
            if (f.Kind == "checkbox") { sb.Append(f.Label).Append(": ").Append(v.Length > 0 ? "Ticked, \"" + f.Text + "\"" : "Not ticked").Append('\n'); }
            else if (f.Kind == "textarea") { sb.Append('\n').Append(f.Label).Append(":\n").Append(v.Length > 0 ? v : "(nothing)").Append('\n'); }
            else { sb.Append(f.Label).Append(": ").Append(v.Length > 0 ? v : "(nothing)").Append('\n'); }
        }
        return sb.ToString();
    }

    /* === Drawing ======================================================== */

    private static string H(string? s) => WebUtility.HtmlEncode(s ?? "");

    /// <summary>The form as HTML, with what was entered and what was wrong
    /// with it when it comes back from a refused submission.</summary>
    public static string Html(FormDef form, IReadOnlyDictionary<string, string>? values = null, IReadOnlyDictionary<string, string>? errors = null,
        string? page = null, string? noticeHtml = null) {
        string id = "form-" + form.Name;
        var sb = new StringBuilder();
        sb.Append("<form class=\"site-form\" id=\"").Append(id).Append("\" method=\"post\" action=\"/forms/").Append(form.Name).Append("\">");
        /* Why a submission did not go, where the reader is looking: at the form. */
        if (noticeHtml is not null) {
            sb.Append("<div class=\"notice danger site-form-notice\" role=\"alert\"><div class=\"notice-content\"><div class=\"notice-body\">").Append(noticeHtml).Append("</div></div></div>");
        }
        /* The page the form is on, so a refused submission comes back on it. */
        if (page is not null) { sb.Append("<input type=\"hidden\" name=\"").Append(PageField).Append("\" value=\"").Append(H(page)).Append("\" />"); }
        /* A form that has come back opens at its first mistake, or at its top
           when the fault was not the reader's: the browser scrolls to the
           element that has autofocus. */
        bool back = values is not null, focused = false;
        foreach (var f in form.Fields) {
            string fid = id + "-" + f.Name, value = values?.GetValueOrDefault(f.Name!) ?? "";
            string? error = errors?.GetValueOrDefault(f.Name!);
            bool focus = back && !focused && (error is not null || errors is null || errors.Count == 0);
            if (focus) { focused = true; }
            var described = new List<string>();
            if (!string.IsNullOrWhiteSpace(f.Help)) { described.Add(fid + "-help"); }
            if (error is not null) { described.Add(fid + "-error"); }
            string common = " id=\"" + fid + "\" name=\"" + f.Name + "\"" + (f.Required ? " required" : "") + (focus ? " autofocus" : "") +
                (error is not null ? " aria-invalid=\"true\"" : "") + (described.Count > 0 ? " aria-describedby=\"" + string.Join(' ', described) + "\"" : "");
            sb.Append("<div class=\"form-group\">");
            if (f.Kind == "checkbox") {
                sb.Append("<span class=\"form-label\" id=\"").Append(fid).Append("-label\">").Append(H(f.Label)).Append("</span>");
                sb.Append("<label class=\"check\"><input type=\"checkbox\" value=\"on\"").Append(common).Append(value.Length > 0 ? " checked" : "").Append(" /> <span>").Append(H(f.Text)).Append("</span></label>");
            }
            else {
                sb.Append("<label class=\"form-label\" for=\"").Append(fid).Append("\">").Append(H(f.Label)).Append("</label>");
                if (f.Kind == "textarea") {
                    sb.Append("<textarea class=\"form-textarea\" rows=\"6\" maxlength=\"").Append(f.Limit).Append('"').Append(common).Append('>').Append(H(value)).Append("</textarea>");
                }
                else {
                    string auto = f.Kind switch { "email" => "email", "tel" => "tel", _ => f.Name == "name" ? "name" : "off" };
                    sb.Append("<input class=\"form-input\" type=\"").Append(f.Kind).Append("\" maxlength=\"").Append(f.Limit).Append("\" autocomplete=\"").Append(auto).Append("\" value=\"").Append(H(value)).Append('"').Append(common).Append(" />");
                }
            }
            if (!string.IsNullOrWhiteSpace(f.Help)) { sb.Append("<p class=\"form-help\" id=\"").Append(fid).Append("-help\">").Append(H(f.Help)).Append("</p>"); }
            if (error is not null) { sb.Append("<p class=\"form-error\" id=\"").Append(fid).Append("-error\">").Append(H(error)).Append("</p>"); }
            sb.Append("</div>");
        }
        /* The trap: hidden from sight and from assistive technology, and out of the tab order. */
        sb.Append("<div hidden><label for=\"").Append(id).Append("-trap\">Leave this empty</label><input type=\"text\" id=\"").Append(id)
          .Append("-trap\" name=\"").Append(TrapField).Append("\" tabindex=\"-1\" autocomplete=\"off\" /></div>");
        sb.Append("<div class=\"site-form-actions\"><button class=\"btn btn-primary\" type=\"submit\">").Append(H(string.IsNullOrWhiteSpace(form.Button) ? "Send" : form.Button)).Append("</button></div>");
        return sb.Append("</form>").ToString();
    }
}

/// <summary>
/// How many submissions are let through: five an hour from one source and a
/// hundred a day for one form, by this server's own clock, counted only for
/// submissions that were sent. The counts are kept in memory, hold no
/// address beyond the hour, and start again when the server does.
/// </summary>
public sealed class FormLimits {
    public const int PerSourceAnHour = 5, PerFormADay = 100;
    private readonly ConcurrentDictionary<string, List<DateTimeOffset>> _sent = new(StringComparer.Ordinal);
    private readonly Func<DateTimeOffset> _now;

    public FormLimits() : this(() => DateTimeOffset.UtcNow) { }
    public FormLimits(Func<DateTimeOffset> now) { _now = now; }

    /// <summary>Whether this source may send this form now.</summary>
    public bool Allows(string form, string source) =>
        Count("s:" + source, TimeSpan.FromHours(1)) < PerSourceAnHour && Count("f:" + form, TimeSpan.FromDays(1)) < PerFormADay;

    public void Record(string form, string source) {
        var now = _now();
        foreach (var key in new[] { "s:" + source, "f:" + form }) {
            var list = _sent.GetOrAdd(key, _ => new List<DateTimeOffset>());
            lock (list) { list.Add(now); }
        }
        /* Forget sources that have sent nothing for an hour. */
        foreach (var (key, list) in _sent) {
            if (!key.StartsWith("s:", StringComparison.Ordinal)) { continue; }
            lock (list) { if (list.Count > 0 && now - list[^1] > TimeSpan.FromHours(1)) { _sent.TryRemove(key, out _); } }
        }
    }

    private int Count(string key, TimeSpan window) {
        if (!_sent.TryGetValue(key, out var list)) { return 0; }
        var from = _now() - window;
        lock (list) { list.RemoveAll(t => t < from); return list.Count; }
    }
}
