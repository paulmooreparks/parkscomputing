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
| Form | `to` | One email address, required. |
| Form | `subject` | The email's subject. Without it the subject is the title and the site's name. |
| Form | `button` | The send button's words. Without it the button says "Send". |
| Form | `sent` | Markdown shown after a submission is sent. |
| Form | `failed` | Markdown shown when a submission could not be sent, such as other ways to get in touch. |
| Field | `name`, `label` | Both required. The label is what the reader and the email show. |
| Field | `type` | `text` (the default), `email`, `tel`, `textarea` or `checkbox`. |
| Field | `required` | `true` when the form cannot be sent without it. A required checkbox must be ticked. |
| Field | `max` | The most characters. The default is 200, and 4,000 for a textarea. |
| Field | `help` | A line of help under the field. |
| Field | `text` | A checkbox's own wording, required for a checkbox. The email quotes it when the box is ticked. |

## A page reached only by its address

A page that holds a form is sometimes one a practice sends to a client by link, such as an intake page, and should not be found by searching. A Markdown page with `unlisted: true` in its front matter is left out of `sitemap.xml` and `llms.txt`, is served with `X-Robots-Tag: noindex`, and on a brochure site has a `noindex` robots meta. An HTML page is unlisted when its own head has a robots meta that says `noindex`. The page is still served to anyone who has its address, so the setting hides nothing that must stay private.

## What a reader meets

The form is plain HTML that posts to `/forms/name`, so it works without scripts. A submission that is sent leads to `/forms/name/sent`, which shows the form's `sent` words and nothing of what was sent, so reloading that page sends nothing twice.

A submission with a mistake comes back as the page it was sent from, with everything else that page says and with what was entered, a message under each field that needs another look, and the first of those fields in focus. A form is often read together with the text above it, such as the terms a tick box agrees to, so it never comes back without that text. The form carries its page's slug in a hidden field for this, and the server uses it only when that page does hold the form. `/forms/name` is where forms post and is no page to visit: a GET answers 404.

When the email cannot be sent, the reader is told so, keeps what they wrote, and sees the form's `failed` words. Nothing is queued for a later try, because a queue would be a store of what readers wrote.

## What the server does with a submission

The server reads a submission, checks it, and hands it to Resend as one email to the form's address, with the reader's own email address as the reply address. It writes nothing a reader entered to disk, to the database or to a log. The log records that a form sent, refused or failed to send, and never a value. The form's pages are served with `Cache-Control: no-store`.

A reader is sent no acknowledgement by email. A form that mailed whatever address a stranger typed would let anyone use the site to send mail to third parties.

The email passes through Resend and then rests in the recipient's mailbox, so a form is unsuitable for anything that must stay sealed from a mail service. Padma's Front Office seals an enquiry's message to her own key for that reason (`front-office/docs/design/public-enquiry.md`). A form on the engine that takes free text should say what not to put in it.

## Limits on abuse

Anyone can post a form without signing in, so it is limited in the ways Table 2 lists. The limits follow Front Office's public enquiry form. There is no antiforgery token, because the post uses nobody's session or authority, and a page that holds a form is cached, so a token made for one request could not be in it. There is no third-party challenge such as Turnstile, which would put a third party in front of a practice's clients and needs Paul's word.

**Table 2** *Limits on a Form's Submissions*

| Limit | Value | What happens beyond it |
|---|---|---|
| Size of a post | 16 KB | Refused before it is read. |
| Submissions from one source | 5 an hour | The reader is told the form is full for now, with the `failed` words. |
| Submissions to one form | 100 a day | The same. |
| A hidden field only a program fills in | Must be empty | The sender is told it worked, and nothing is sent. |

*Note.* A source is the address Cloudflare gives in `CF-Connecting-IP`, as elsewhere in the engine. The counts are held in memory, count only submissions that were sent, keep no address beyond the hour, and start again when the server restarts.

## Where the code is

`Forms/SiteForms.cs` reads the file, checks a submission, writes the email's text and draws the form. `Pages/SiteForms/Form.cshtml.cs` is the form's page and its post. The shortcode is in `Pages/Services/SiteShortcodes.cs`, and `ResendMailer` gained a reply address of the caller's own. The tests are `SiteFormsTests` and `SiteFormPostTests`.
