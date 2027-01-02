// Shared MAPI → MIME builder for Outlook .msg (via MsgReader, MIT) and Outlook .pst/.ost (via PstFile).
// Carried over: sender, To / Cc / Bcc, subject, sent date, Message-ID, internet reply headers when present, the text
// and HTML bodies (for MSG, MsgReader takes the HTML out of RTF-only messages), attachments, pictures shown in the
// body (Content-ID) and attached Outlook items, which become attached .eml messages. Attachments that only link to a
// file elsewhere are not followed.

using MimeKit;
using MsgReader.Outlook;

namespace Filee.Engines.Email;

internal enum OutlookRecipientKind
{
    To = 1,
    Cc = 2,
    Bcc = 3,
}

internal readonly record struct OutlookAddress(string? DisplayName, string? Email);

internal readonly record struct OutlookRecipient(string? DisplayName, string? Email, OutlookRecipientKind Kind);

internal abstract record OutlookAttachmentItem;

internal sealed record OutlookFileAttachment(string? FileName, byte[] Data, string? MimeType, string? ContentId)
    : OutlookAttachmentItem;

internal sealed record OutlookMessageAttachment(OutlookMail Message)
    : OutlookAttachmentItem;

/// <summary>Format-neutral MAPI mail item shared by the MSG and PST readers before building a MIME message.</summary>
internal sealed class OutlookMail
{
    public OutlookAddress? Sender { get; init; }
    public List<OutlookRecipient> Recipients { get; } = [];
    public string? Subject { get; init; }
    public DateTimeOffset? SentOn { get; init; }
    public string? MessageId { get; init; }
    public string? InReplyTo { get; init; }
    public List<string> References { get; } = [];
    public List<OutlookAddress> ReplyTo { get; } = [];
    public string? BodyText { get; init; }
    public string? BodyHtml { get; init; }
    public List<OutlookAttachmentItem> Attachments { get; } = [];
}

internal static class OutlookMessage
{
    public static MimeMessage Load(string path)
    {
        Storage.Message message;
        try
        {
            message = new Storage.Message(path, FileAccess.Read);
        }
        catch (Exception ex) when (ex is not (OperationCanceledException or OutOfMemoryException))
        {
            throw new InvalidDataException($"Not an Outlook message: {ex.Message}", ex);
        }
        using (message)
            return ToMime(message);
    }

    internal static MimeMessage ToMime(Storage.Message message) => ToMime(FromMsg(message));

    internal static MimeMessage ToMime(OutlookMail mail)
    {
        var mime = new MimeMessage();
        if (mail.Sender is { } sender && Mailbox(sender.DisplayName, sender.Email) is { } from)
            mime.From.Add(from);
        foreach (var recipient in mail.Recipients)
        {
            if (Mailbox(recipient.DisplayName, recipient.Email) is not { } mailbox)
                continue;
            var list = recipient.Kind switch
            {
                OutlookRecipientKind.Cc => mime.Cc,
                OutlookRecipientKind.Bcc => mime.Bcc,
                _ => mime.To,
            };
            list.Add(mailbox);
        }
        foreach (var reply in mail.ReplyTo)
        {
            if (Mailbox(reply.DisplayName, reply.Email) is { } mailbox)
                mime.ReplyTo.Add(mailbox);
        }
        mime.Subject = mail.Subject ?? "";
        if (mail.SentOn is { } sent)
            mime.Date = sent;
        if (mail.MessageId is { Length: > 0 } id)
            mime.MessageId = id.Trim('<', '>');
        if (mail.InReplyTo is { Length: > 0 } inReplyTo)
            mime.InReplyTo = inReplyTo.Trim('<', '>');
        foreach (var reference in mail.References)
        {
            var cleaned = reference.Trim('<', '>');
            if (cleaned.Length > 0)
                mime.References.Add(cleaned);
        }

        var body = new BodyBuilder
        {
            TextBody = string.IsNullOrEmpty(mail.BodyText) ? null : mail.BodyText,
            HtmlBody = string.IsNullOrEmpty(mail.BodyHtml) ? null : mail.BodyHtml,
        };
        foreach (var item in mail.Attachments)
        {
            switch (item)
            {
                case OutlookFileAttachment attachment:
                    {
                        var name = string.IsNullOrWhiteSpace(attachment.FileName) ? "attachment" : attachment.FileName;
                        var type = ContentType.TryParse(attachment.MimeType ?? "", out var parsed) ? parsed : ContentType.Parse(MimeTypes.GetMimeType(name));
                        // A picture the HTML body shows ("cid:") goes with the body, not into the attachments.
                        if (attachment.ContentId is { Length: > 0 } contentId
                            && body.HtmlBody?.Contains("cid:" + contentId.Trim('<', '>'), StringComparison.OrdinalIgnoreCase) == true)
                        {
                            var resource = body.LinkedResources.Add(name, attachment.Data, type);
                            resource.ContentId = contentId.Trim('<', '>');
                        }
                        else
                        {
                            body.Attachments.Add(name, attachment.Data, type);
                        }
                        break;
                    }
                case OutlookMessageAttachment { Message: var attached }:
                    {
                        var inner = ToMime(attached);
                        var fileName = string.IsNullOrWhiteSpace(inner.Subject) ? "message" : inner.Subject;
                        body.Attachments.Add(new MessagePart
                        {
                            Message = inner,
                            ContentDisposition = new ContentDisposition(ContentDisposition.Attachment) { FileName = fileName },
                        });
                        break;
                    }
            }
        }
        mime.Body = body.ToMessageBody();
        return mime;
    }

    private static OutlookMail FromMsg(Storage.Message message)
    {
        var mail = new OutlookMail
        {
            Sender = message.Sender is null ? null : new OutlookAddress(message.Sender.DisplayName, message.Sender.Email),
            Subject = message.Subject,
            SentOn = message.SentOn,
            MessageId = message.Headers?.MessageId,
            BodyText = message.BodyText,
            BodyHtml = message.BodyHtml,
        };
        foreach (var recipient in message.Recipients)
        {
            var kind = recipient.Type switch
            {
                RecipientType.Cc => OutlookRecipientKind.Cc,
                RecipientType.Bcc => OutlookRecipientKind.Bcc,
                _ => OutlookRecipientKind.To,
            };
            mail.Recipients.Add(new OutlookRecipient(recipient.DisplayName, recipient.Email, kind));
        }
        foreach (var item in message.Attachments)
        {
            switch (item)
            {
                case Storage.Attachment { IsExternalReference: false, Data: { Length: >= 0 } data } attachment:
                    mail.Attachments.Add(new OutlookFileAttachment(attachment.FileName, data, attachment.MimeType, attachment.ContentId));
                    break;
                case Storage.Message attached:
                    mail.Attachments.Add(new OutlookMessageAttachment(FromMsg(attached)));
                    break;
            }
        }
        return mail;
    }

    /// <summary>A sender or recipient; Exchange-only or malformed addresses keep their display name instead.</summary>
    private static MailboxAddress? Mailbox(string? name, string? address)
    {
        name = name?.Trim();
        address = address?.Trim();
        if (string.IsNullOrEmpty(name) && string.IsNullOrEmpty(address))
            return null;
        if (string.Equals(name, address, StringComparison.OrdinalIgnoreCase))
            name = null;
        if (!string.IsNullOrEmpty(address)
            && address.Contains('@')
            && MailboxAddress.TryParse(address, out var parsed)
            && !string.IsNullOrEmpty(parsed.Address))
        {
            return new MailboxAddress(name ?? parsed.Name ?? "", parsed.Address);
        }
        if (!string.IsNullOrEmpty(name))
            return new MailboxAddress(name, "");
        return new MailboxAddress(address!, "");
    }
}
