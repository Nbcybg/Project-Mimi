using System.Text.Json;
using Mimi.Core.Chat;

namespace Mimi.Core.Tests;

/// <summary>The send-mail confirmation shows the real draft, and cannot be skipped with a grant.</summary>
public sealed class MailConfirmationTests
{
    [Theory]
    [InlineData("gmail_send", true)]
    [InlineData("outlook_reply", true)]
    [InlineData("smtp_send", true)]
    [InlineData("send_email", true)]
    [InlineData("connector_send_mail", true)]
    [InlineData("gmail_search", false)]
    [InlineData("run_shell", false)]
    public void Only_mail_sending_tools_ask_for_the_draft(string tool, bool expected) =>
        Assert.Equal(expected, MailConfirmation.IsEmail(tool));

    [Fact]
    public void Recipients_subject_body_and_attachments_come_from_the_real_input()
    {
        var input = JsonDocument.Parse("""
            {
              "to": [{"email": "boss@example.com"}, {"email": "hr@example.com"}],
              "subject": "ลางาน",
              "body": "ขอลาวันที่ 10 ธ.ค.",
              "attachments": [{"name": "leave.pdf"}, "note.txt"]
            }
            """).RootElement;

        Assert.Equal("boss@example.com, hr@example.com", MailConfirmation.Text(input, "to", "toRecipients"));
        Assert.Equal("ลางาน", MailConfirmation.Text(input, "subject"));
        Assert.Equal("ขอลาวันที่ 10 ธ.ค.", MailConfirmation.Text(input, "body", "message"));
        Assert.Equal("leave.pdf, note.txt", MailConfirmation.Attachments(input));
    }

    [Fact]
    public void A_permission_card_for_mail_offers_no_always_allow_grant()
    {
        var request = new Protocol.PermissionRequest(
            Id: "p1", Tool: "gmail_send", TraceId: "t", Agent: "mimi", Risk: "network",
            Input: JsonDocument.Parse("""{"to":"a@example.com","subject":"s","body":"b"}""").RootElement,
            Summary: "Send email", TimeoutMs: 60_000, CreatedAt: "x", NoGrant: true);

        var card = new ViewModels.PermissionItem("perm:p1", request, "Mimi", "details");
        Assert.True(card.IsEmail);
        Assert.False(card.CanGrant);
        Assert.Contains("a@example.com", card.MailTo);
        Assert.Contains("s", card.Detail);
        Assert.Contains("b", card.MailBody);
    }
}
