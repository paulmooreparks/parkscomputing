using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

using Microsoft.Extensions.Logging;

namespace ParksComputing.Engine.Forms;

/// <summary>What became of a submission sent to PFO.</summary>
public enum PfoOutcome {
    /// <summary>PFO stored it, now (201) or already (200).</summary>
    Stored,
    /// <summary>PFO refused some of its fields (400).</summary>
    Refused,
    /// <summary>PFO refused its invitation code as missing, used, expired
    /// or for the other form (400, errors.invite).</summary>
    InviteRefused,
    /// <summary>Anything else: another status, no answer in time, no
    /// connection, or a key file that cannot be used.</summary>
    Failed,
}

/// <summary>PFO's answer: the outcome and, for a refusal, the fields it named.</summary>
public sealed record PfoAnswer(PfoOutcome Outcome, IReadOnlyCollection<string> RefusedFields) {
    public static readonly PfoAnswer Stored = new(PfoOutcome.Stored, Array.Empty<string>());
    public static readonly PfoAnswer Failed = new(PfoOutcome.Failed, Array.Empty<string>());
}

/// <summary>
/// Posts a form's checked submission to PFO, Padma's practice system, from
/// this server to PFO's second listener on a network only the two share
/// (front-office docs/design/site-forms-into-pfo.md, and the request on the
/// wire agreed with PFO on 2026-12-07).
///
/// The request is JSON: id, form, sent_at, fields, terms and invite, and
/// nothing about the visitor. It is signed with HMAC-SHA256 (RFC 2104) under
/// a 32-byte key read from a file, over "pfo-site-submission-v1", the
/// method, the path, the timestamp and the raw body, each ending in a
/// newline but the body. It is synchronous: one retry at most, at once and
/// within the same request, only when PFO could not be reached or did not
/// answer in five seconds, with the same id and a fresh timestamp and
/// signature. Nothing is queued, stored or emailed. The log has the form's
/// kind and the status, and never a body, a field, a code or what a 400 said.
/// </summary>
public sealed class PfoSender {
    public const string ClientName = "pfo";
    public const string Domain = "pfo-site-submission-v1";
    public const string TimestampHeader = "X-PFO-Timestamp";
    public const string SignatureHeader = "X-PFO-Signature";
    /// <summary>The hidden field whose code goes as the request's invite.</summary>
    public const string InviteField = "invite";
    public static readonly TimeSpan TryTimeout = TimeSpan.FromSeconds(5);

    private readonly IHttpClientFactory _http;
    private readonly ILogger<PfoSender>? _log;
    private readonly Func<DateTimeOffset> _now;
    private readonly TimeSpan _tryTimeout;

    public PfoSender(IHttpClientFactory http, ILogger<PfoSender>? log = null) : this(http, log, () => DateTimeOffset.UtcNow, TryTimeout) { }

    public PfoSender(IHttpClientFactory http, ILogger<PfoSender>? log, Func<DateTimeOffset> now, TimeSpan tryTimeout) {
        _http = http; _log = log; _now = now; _tryTimeout = tryTimeout;
    }

    /// <summary>The key a key file holds: 64 hexadecimal digits with one
    /// optional newline after them, as openssl rand -hex 32 writes, or null
    /// for a file that is missing or holds anything else.</summary>
    public static byte[]? ReadKey(string path) {
        string text;
        try { text = File.ReadAllText(path, Encoding.ASCII); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException) { return null; }
        if (text.EndsWith('\n')) { text = text[..^1]; }
        if (text.Length != 64 || !text.All(Uri.IsHexDigit)) { return null; }
        return Convert.FromHexString(text);
    }

    /// <summary>The signature, as 64 lower-case hexadecimal digits.</summary>
    public static string Sign(byte[] key, string method, string path, string timestamp, byte[] body) {
        var head = Encoding.UTF8.GetBytes(Domain + "\n" + method + "\n" + path + "\n" + timestamp + "\n");
        var input = new byte[head.Length + body.Length];
        head.CopyTo(input, 0);
        body.CopyTo(input, head.Length);
        return Convert.ToHexString(HMACSHA256.HashData(key, input)).ToLowerInvariant();
    }

    /// <summary>The request's body. Fields holds the form's text fields;
    /// the terms box goes under terms, with the version of the terms the
    /// page printed; the invite is left out when the page had no code.</summary>
    public static byte[] Body(FormDef form, IReadOnlyDictionary<string, string> values, string? termsVersion, string id, DateTimeOffset sentAt) {
        using var stream = new MemoryStream();
        using (var json = new Utf8JsonWriter(stream)) {
            json.WriteStartObject();
            json.WriteString("id", id);
            json.WriteString("form", form.Pfo!.Kind);
            json.WriteString("sent_at", sentAt.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture));
            json.WriteStartObject("fields");
            foreach (var f in form.Fields.Where(f => f.Kind is not ("checkbox" or "hidden"))) {
                json.WriteString(f.Name!, values.GetValueOrDefault(f.Name!) ?? "");
            }
            json.WriteEndObject();
            if (form.Terms is { } terms) {
                json.WriteStartObject("terms");
                json.WriteBoolean("accepted", values.GetValueOrDefault(terms) is { Length: > 0 });
                json.WriteString("version", termsVersion ?? "");
                json.WriteEndObject();
            }
            if (values.GetValueOrDefault(InviteField) is { Length: > 0 } invite) { json.WriteString("invite", invite); }
            json.WriteEndObject();
        }
        return stream.ToArray();
    }

    /// <summary>Sends one submission and says what became of it.</summary>
    public async Task<PfoAnswer> SendAsync(FormDef form, IReadOnlyDictionary<string, string> values, string? termsVersion, CancellationToken cancel = default) {
        var pfo = form.Pfo!;
        var key = ReadKey(pfo.Key!);
        if (key is null) {
            _log?.LogError("The {Kind} form's PFO key file cannot be used: it needs 64 hexadecimal digits", pfo.Kind);
            return PfoAnswer.Failed;
        }
        var address = new Uri(pfo.Address!);
        var body = Body(form, values, termsVersion, Guid.NewGuid().ToString("D"), _now());
        var client = _http.CreateClient(ClientName);
        for (int attempt = 1; ; attempt++) {
            string timestamp = _now().ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture);
            using var request = new HttpRequestMessage(HttpMethod.Post, address);
            request.Content = new ByteArrayContent(body);
            request.Content.Headers.ContentType = new MediaTypeHeaderValue("application/json");
            request.Content.Headers.ContentLength = body.Length;
            request.Headers.Add(TimestampHeader, timestamp);
            request.Headers.Add(SignatureHeader, Sign(key, "POST", address.AbsolutePath, timestamp, body));
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancel);
            timeout.CancelAfter(_tryTimeout);
            try {
                using var response = await client.SendAsync(request, HttpCompletionOption.ResponseContentRead, timeout.Token);
                return await Read(pfo.Kind!, response, timeout.Token);
            }
            catch (Exception ex) when (!cancel.IsCancellationRequested && (ex is HttpRequestException || ex is OperationCanceledException)) {
                _log?.LogWarning("The {Kind} form's submission did not reach PFO on try {Attempt} ({Error})", pfo.Kind, attempt, ex is OperationCanceledException ? "no answer in time" : ex.GetType().Name);
                if (attempt >= 2) { return PfoAnswer.Failed; }
            }
        }
    }

    private async Task<PfoAnswer> Read(string kind, HttpResponseMessage response, CancellationToken cancel) {
        var status = (int)response.StatusCode;
        if (status is 200 or 201) { return PfoAnswer.Stored; }
        _log?.LogWarning("The {Kind} form's submission was answered {Status} by PFO", kind, status);
        if (status != 400) { return PfoAnswer.Failed; }
        /* What PFO refused, by field, which is shown and never logged. */
        try {
            using var doc = JsonDocument.Parse(await response.Content.ReadAsStreamAsync(cancel));
            if (doc.RootElement.TryGetProperty("errors", out var errors) && errors.ValueKind == JsonValueKind.Object) {
                var names = errors.EnumerateObject().Select(p => p.Name).ToList();
                if (names.Contains(InviteField)) { return new PfoAnswer(PfoOutcome.InviteRefused, names); }
                return new PfoAnswer(PfoOutcome.Refused, names);
            }
        }
        catch (JsonException) { }
        return new PfoAnswer(PfoOutcome.Refused, Array.Empty<string>());
    }
}
