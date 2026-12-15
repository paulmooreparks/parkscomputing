# Site forms

A site on the engine can put a form in a page, and the engine sends each submission as one plain-text email. Paul asked for this on 2026-12-06 for padmajairam.com, whose WordPress site had a contact form and two client-intake forms. The feature belongs to the engine and any site can use it.

## What a site writes

A form is defined in `/etc/forms.xfer` and drawn in a Markdown page by the shortcode `{{form:name}}`, alone on its line. The file is in `/etc` because it holds the address each form's submissions are sent to. That address differs between a site and its staging copy, it is never shown on a page, and only the super-user can change it.

```xfer
{
    forms [
        {
            name "contact"
            title "Contact form"
            to "someone@example.com"
            button "Send message"
            sent "Thank you. I will reply as soon as I have read your message."
            failed "Please email or phone me instead."
            fields [
                { name "name" label "Name" required true max 100 }
                { name "email" label "Email" type "email" required true }
                { name "phone" label "Phone" type "tel" }
                { name "message" label "Message" type "textarea" required true }
            ]
        }
    ]
}
```

Table 1 lists what a form and a field accept. One mistake anywhere in the file refuses the whole file, and every `{{form}}` on the site then shows the reason in place of the form, so a form is never half of what was meant.

**Table 1** *Settings of a Form and of a Field*

| Where | Setting | Meaning |
|---|---|---|
| Form | `name` | Lower-case letters, digits and dashes. It is the name in `{{form:name}}` and in `/forms/name`. |
| Form | `title` | The heading of the form's own page and the first line of the email. |
| Form | `to` | One email address. A form has `to` or `pfo`, never both. |
| Form | `pfo` | Where submissions are posted to PFO instead of emailed: `address`, the route's full http address; `key`, the full path of the key file; and `kind`, which is `intake`, `intake-minors` or `contact`. See "Sending to PFO instead of by email". |
| Form | `terms` | The name of the checkbox that agrees to the terms printed on the page. The page's `terms-version` goes with the tick. |
| Form | `subject` | The email's subject. Without it the subject is the title and the site's name. |
| Form | `button` | The send button's words. Without it the button says "Send". |
| Form | `sent` | Markdown shown after a submission is sent. |
| Form | `failed` | Markdown shown when a submission could not be sent, such as other ways to get in touch. |
| Form | `nocode` | Markdown shown in place of the form when the page's address has no usable code for a required hidden field, such as an intake page opened without its invitation. Without it the form is drawn anyway. The editor always shows the form. |
| Field | `name`, `label` | Both required, except that a hidden field has no label. The label is what the reader and the email show. |
| Field | `type` | `text` (the default), `email`, `tel`, `textarea`, `checkbox` or `hidden`. A hidden field is filled from the page address's query value of the same name, such as `?invite=`, and takes only the characters of base64url. |
| Field | `required` | `true` when the form cannot be sent without it. A required checkbox must be ticked. A required hidden field that is missing means the page was opened without its link, and the reader is told so, with the `failed` words, and nothing is sent. |
| Field | `max` | The most characters. The default is 200, 4,000 for a textarea, and 64 for a hidden field. |
| Field | `length` | A hidden field's exact number of characters, such as 22 for PFO's invitation codes. |
| Field | `help` | A line of help under the field. |
| Field | `text` | A checkbox's own wording, required for a checkbox. The email quotes it when the box is ticked. |

## A page reached only by its address

A page that holds a form is sometimes one a practice sends to a client by link, such as an intake page, and should not be found by searching. A Markdown page with `unlisted: true` in its front matter is left out of `sitemap.xml` and `llms.txt`, is served with `X-Robots-Tag: noindex`, and on a brochure site has a `noindex` robots meta. An HTML page is unlisted when its own head has a robots meta that says `noindex`. The page is still served to anyone who has its address, so the setting hides nothing that must stay private.

## What a reader meets

The form is plain HTML that posts to `/forms/name`, so it works without scripts. A submission that is sent leads to `/forms/name/sent`, which shows the form's `sent` words and nothing of what was sent, so reloading that page sends nothing twice.

A submission with a mistake comes back as the page it was sent from, with everything else that page says and with what was entered, a message under each field that needs another look, and the first of those fields in focus. A form is often read together with the text above it, such as the terms a tick box agrees to, so it never comes back without that text. The form carries its page's slug in a hidden field for this, and the server uses it only when that page does hold the form. `/forms/name` is where forms post and is no page to visit: a GET answers 404.

When the email cannot be sent, the reader is told so, keeps what they wrote, and sees the form's `failed` words. Nothing is queued for a later try, because a queue would be a store of what readers wrote.

## What the server does with a submission

The server reads a submission, checks it, and hands it to Resend as one email to the form's address, with the reader's own email address as the reply address. It writes nothing a reader entered to disk, to the database or to a log. The log records that a form sent, refused or failed to send, and never a value. Every page that holds a form is served with `Cache-Control: no-store`, and so are the page a refused submission comes back on and the sent page. A page whose form carries a code from its address, which is any form with a hidden field and any intake for PFO, is also served with `Referrer-Policy: no-referrer`, so the code stays out of other sites' logs. The engine's production log level is Warning, so the request lines that would hold a query string are never written.

A reader is sent no acknowledgement by email. A form that mailed whatever address a stranger typed would let anyone use the site to send mail to third parties.

The email passes through Resend and then rests in the recipient's mailbox, so a form is unsuitable for anything that must stay sealed from a mail service. Padma's Front Office seals an enquiry's message to her own key for that reason (`front-office/docs/design/public-enquiry.md`). A form on the engine that takes free text should say what not to put in it.

## Limits on abuse

Anyone can post a form without signing in, so it is limited in the ways Table 2 lists. The limits follow Front Office's public enquiry form. There is no antiforgery token, because the post uses nobody's session or authority. A third-party challenge is not on by default, because Cloudflare Turnstile puts a third party in front of a practice's clients. A form asks for it with `turnstile true`, as described in the next section.

**Table 2** *Limits on a Form's Submissions*

| Limit | Value | What happens beyond it |
|---|---|---|
| Size of a post | 16 KB | Refused before it is read. |
| Submissions from one source | 5 an hour and 10 a day | The reader is told the form is full for now, with the `failed` words. |
| Submissions to one form | 100 a day | The same. |
| A hidden field only a program fills in | Must be empty | The sender is told it worked, and nothing is sent. A log line names the form and says the trap was filled, with nothing that was entered. |

*Note.* A source is the address Cloudflare gives in `CF-Connecting-IP`, as elsewhere in the engine. The counts are held in memory, count only submissions that were sent, keep no address beyond the day, and start again when the server restarts. Ten a day for a source keeps one address from using up a form's day, which PFO's review found five an hour alone allowed.

## Asking for Cloudflare Turnstile

A form that spam finds, such as a public contact form, can ask for Cloudflare Turnstile by adding `turnstile true` to its definition in `/etc/forms.xfer`. The intake forms leave it out, because their single-use invitation already guards them.

The page then draws Cloudflare's widget in the form (Cloudflare's own script is loaded from challenges.cloudflare.com, once on a page, and only on a page that holds such a form). The keys are the site's own, `Accounts__TurnstileSiteKey` and `Accounts__TurnstileSecret`, the same settings the sign-in and registration forms use (`Identity/Turnstile.cs`), so each site, and a staging copy, has its own. Cloudflare's widget has to list the site's hostname. The widget's action is `form-` and the form's name, so a token earned on one form cannot be spent on another, and a name over 27 characters is refused when the form asks for the check.

On a post, the server checks the honeypot first, then the fields and limits, then calls Cloudflare's siteverify with the secret and the token, and only then sends the submission. It fails closed (Table 2a). Only the form's name and the reason are logged, never anything a visitor entered.

**Table 2a** *What a Form With Turnstile Does With a Post*

| Case | What the visitor sees | What is sent |
|---|---|---|
| Token passes | The sent page | The submission |
| No token | The form again with what was entered and "please try again" (status 400) | Nothing |
| Token fails | The same | Nothing |
| Cloudflare unreachable, timing out or answering badly (10 second limit) | The same | Nothing |
| The site has no keys | The form's failed words (status 503) | Nothing |
| Trap field filled | The sent page | Nothing |

## Sending to PFO instead of by email

Padma's practice system, PFO, takes the intake forms instead of her mailbox (front-office `docs/design/site-forms-into-pfo.md`, decision D40, approved by Paul on 2026-12-07). A form with `pfo` in place of `to` posts each checked submission from this server to PFO's second listener, on a Docker network that only the site and PFO join, so the call never passes through Cloudflare or the tunnel. The contact form stays on email until Padma has a vault that can read sealed messages.

Each site and PFO pair has its own key and its own network, and staging posts only to the practice copy, which holds invented people. Staging's intake form looks like this, and production's differs only in its address, `http://pfo-production:8081/site/submissions`, and its key file.

```xfer
{
    name "intake"
    title "Client Intake"
    pfo { address "http://pfo-practice:8081/site/submissions" key "/run/secrets/pfo-forms.key" kind "intake" }
    terms "terms"
    button "Submit"
    sent "Thank you. Your form has been sent to me."
    failed "Please contact me by email at ..., by phone at ..., or via WhatsApp."
    fields [
        { name "name" label "Legal name, as on your identity card" required true max 100 }
        { name "terms" label "Terms and Conditions" type "checkbox" required true text "I have read and understood the terms and conditions above." }
        { name "email" label "Email" type "email" required true }
        { name "phone" label "Phone" type "tel" required true }
        { name "invite" type "hidden" required true length 22 }
    ]
}
```

The intake page gives its terms a version in its front matter, such as `terms-version: 2026-12-06`, and changes it whenever the terms change. A submission for a form with `terms` is not sent from a page without one, since PFO records which terms a client agreed to.

The request, as agreed with PFO on 2026-12-07, is a POST of JSON with the parts in Table 3. It is signed with HMAC-SHA256 (RFC 2104) over the text `pfo-site-submission-v1`, the method, the path, the timestamp and the raw body, each followed by a newline except the body. The timestamp is Unix seconds in `X-PFO-Timestamp`, the signature is 64 lower-case hex digits in `X-PFO-Signature`, and `Content-Length` is always sent. The key file holds 64 hex digits, as `openssl rand -hex 32` writes them, with one optional newline. It is mounted read-only, mode 600, into the site and PFO, and nothing else reads it. It is mounted on a path of its own, never under the site's `/app/etc` or `/app/wwwroot`, because the site's own file tools can read those. A file holding anything else sends nothing, and the reader sees the `failed` words.

**Table 3** *Parts of a Submission Posted to PFO*

| Part | Content |
|---|---|
| `id` | A new UUID for each submission, kept for its one retry. |
| `form` | The `pfo` setting's `kind`. |
| `sent_at` | When the engine received it, in UTC, such as `2026-12-07T04:20:00Z`. |
| `fields` | The form's text fields by name, as checked. Checkboxes and hidden fields are not among them. |
| `terms` | For a form with `terms`, whether the box was ticked and the page's `terms-version`. |
| `invite` | The hidden `invite` field's code, left out when there is none. |

*Note.* It holds nothing about the visitor: no address, browser details or cookies. A PFO form may have no hidden field but `invite` and no checkbox but its terms box, since PFO refuses a field it does not know.

The call is synchronous. The engine waits five seconds for each try and tries again once, at once and within the same request, only when PFO could not be reached or did not answer in time, with the same id and a fresh timestamp and signature. It never retries on a status, and it never queues, stores or emails a submission. Table 4 gives what the reader sees for each answer. A refused submission counts against no limit.

**Table 4** *What a Reader Sees for Each of PFO's Answers*

| PFO's answer | What the reader sees |
|---|---|
| 201 stored, or 200 already stored | The form's `sent` page. |
| 400 with `errors.invite` | "The link this page was opened from has been used or has expired", with the `failed` words. |
| 400 for fields | The form again, with what they typed and the refused fields marked. |
| 413, 429, 503, any other status, no answer, no connection | That the form could not be sent, with the `failed` words. |

*Note.* PFO's `invite` code is `unusable` whether a code is missing, used, expired or for the other form, so the page says nothing about which. The engine logs the form's kind and PFO's status, and never a body, a field, a code or what a 400 said.

### Wiring a site to PFO

Five things lie outside the engine's code, and a mistake in any of them fails quietly, so whoever wires a site to PFO checks each one (Table 5). The first two keep the key private and readable, the third keeps intake submissions from failing, and the last two keep an invitation code out of logs.

**Table 5** *Checks When Wiring a Site to PFO*

| Check | Why |
|---|---|
| The key file is mounted on a path of its own, such as `/run/secrets/pfo-forms.key`, never under the site's `/app/etc` or `/app/wwwroot`. | The site's own file tools can read those folders. |
| The site container and PFO run as the same uid, or share a group that may read the key file. | A key file with mode 600 is readable only by its owner, so otherwise one side cannot read it and every submission fails. |
| Each intake page has `terms-version` in its front matter before its form switches to `pfo`. | Without it the engine sends nothing and the reader sees the `failed` words. |
| The engine's log level for `Microsoft.AspNetCore` stays at Warning, which the default level in `appsettings.json` gives it, and no setting in the site's environment lowers it. | At Information, ASP.NET's request lines would log the intake page's address with its `?invite=` code. |
| Cloudflare's logs for the site do not keep the query string. | The intake page's address carries the code, and Cloudflare sees every page request before the engine does. |

## Where the code is

`Forms/SiteForms.cs` reads the file, checks a submission, writes the email's text, draws the form and sets a form page's headers. `Forms/PfoSender.cs` builds, signs and sends a submission to PFO. `Pages/SiteForms/Form.cshtml.cs` is the form's page and its post, and `Pages/page.cshtml.cs` gives a page's form its query values and headers. The shortcode is in `Pages/Services/SiteShortcodes.cs`, and `ResendMailer` gained a reply address of the caller's own. The tests are `SiteFormsTests`, `SiteFormPostTests` and `SiteFormPfoTests`.
