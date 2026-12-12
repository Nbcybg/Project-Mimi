using System.Net;
using System.Text.Json.Nodes;
using Mimi.Core.Hub;
using Mimi.Core.Net;
using Mimi.Core.ViewModels;

namespace Mimi.Core.Tests;

/// <summary>What the person wrote or chose and has not sent or saved is neither lost nor put somewhere else.</summary>
public class UnsentWorkTests
{
    private const string Welcome = """{"type":"welcome","agents":[{"name":"mimi","displayName":"Mimi"}],"defaultAgent":"mimi","busyChats":[],"pendingPermissions":[],"ui":{},"api":1,"minClientApi":1}""";

    private readonly QueueDispatcher ui = new();
    private FakeSocket? fake;

    /// <summary>Uploads answer only when the test lets them, in the order the test chooses.</summary>
    private sealed class Uploads : HttpMessageHandler
    {
        public List<TaskCompletionSource<bool>> Waiting { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancel)
        {
            // These tests are about what waits where, not the resumable upload: an old core says 404.
            if (request.RequestUri!.AbsolutePath == "/api/upload/begin") return new HttpResponseMessage(HttpStatusCode.NotFound) { Content = new StringContent("""{"error":"not found"}""") };
            var gate = new TaskCompletionSource<bool>();
            int number;
            lock (Waiting)
            {
                Waiting.Add(gate);
                number = Waiting.Count;
            }
            if (!await gate.Task) return new HttpResponseMessage(HttpStatusCode.InternalServerError) { Content = new StringContent("""{"error":"no"}""") };
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent($$"""{"id":"a{{number}}","kind":"file","name":"f{{number}}.pdf","mime":"application/pdf","size":3}""", System.Text.Encoding.UTF8, "application/json"),
            };
        }
    }

    private readonly Uploads uploads = new();

    private async Task<ChatViewModel> Open(long id = 1)
    {
        var session = new MimiSession(new HttpClient(uploads), ui, "1.0", () => fake = new FakeSocket());
        session.Begin("http://localhost:8787", "tok", "", false, 1);
        await Wait.Until(() => fake is not null);
        fake!.Push(Welcome);
        await Wait.Until(() =>
        {
            ui.Pump();
            return session.State is SocketState.Online;
        });
        var chat = new ChatViewModel(session);
        chat.Open(id);
        return chat;
    }

    private static Task<bool> Attach(ChatViewModel chat, AttachTarget? to = null) => chat.Attach(new MemoryStream([1, 2, 3]), "f.pdf", "application/pdf", to: to);

    private async Task Answer(int index, bool ok = true)
    {
        await Wait.Until(() =>
        {
            lock (uploads.Waiting) return uploads.Waiting.Count > index;
        });
        uploads.Waiting[index].SetResult(ok);
    }

    [Fact]
    public async Task What_is_being_written_waits_in_its_chat_through_leaving_and_other_chats()
    {
        var chat = await Open();
        chat.Draft = "half a sentence";
        var upload = Attach(chat);
        await Answer(0);
        Assert.True(await upload);

        chat.Close(); // back to the list
        Assert.Equal("", chat.Draft);
        Assert.Empty(chat.Staged);

        chat.Open(2);
        Assert.Equal("", chat.Draft);
        Assert.Empty(chat.Staged);
        Assert.False(chat.CanSend);
        chat.Draft = "for the second";

        chat.Open(1);
        Assert.Equal("half a sentence", chat.Draft);
        Assert.Equal(["a1"], chat.Staged.Select(file => file.Id));
        Assert.True(chat.CanSend);

        chat.Open(2);
        Assert.Equal("for the second", chat.Draft);
        Assert.Empty(chat.Staged);
    }

    [Fact]
    public async Task A_sent_message_does_not_come_back_as_a_draft()
    {
        var chat = await Open();
        chat.Draft = "sent";
        chat.Send();
        chat.Close();
        chat.Open(1);
        Assert.Equal("", chat.Draft);
    }

    [Fact]
    public async Task Signing_out_forgets_every_draft_and_an_upload_still_on_its_way()
    {
        var chat = await Open();
        chat.Draft = "account A";
        var upload = Attach(chat);
        chat.Close();
        chat.ForgetUnsent();
        await Answer(0);
        Assert.False(await upload);
        chat.Open(1); // the same number in another account
        Assert.Equal("", chat.Draft);
        Assert.Empty(chat.Staged);
    }

    [Fact]
    public async Task A_file_chosen_before_signing_out_is_not_uploaded_after()
    {
        var chat = await Open();
        var chosen = chat.Target;
        chat.ForgetUnsent();
        Assert.False(await Attach(chat, chosen));
        lock (uploads.Waiting) Assert.Empty(uploads.Waiting);
    }

    [Fact]
    public async Task An_upload_that_ends_after_switching_chat_waits_in_the_chat_it_was_chosen_in()
    {
        var chat = await Open();
        var upload = Attach(chat);
        chat.Open(2);
        await Answer(0);
        Assert.False(await upload); // not on screen: nothing may be sent for it
        Assert.Empty(chat.Staged);
        Assert.False(chat.CanSend);
        Assert.Contains("f.pdf", chat.Info);
        chat.Open(1);
        Assert.Equal(["a1"], chat.Staged.Select(file => file.Id));
    }

    [Fact]
    public async Task The_next_file_of_a_batch_follows_the_first_one_not_the_chat_on_screen()
    {
        var chat = await Open();
        var chosen = chat.Target;
        chat.Open(2);
        var upload = Attach(chat, chosen);
        await Answer(0);
        await upload;
        Assert.Empty(chat.Staged);
        chat.Open(1);
        Assert.Single(chat.Staged);
    }

    [Fact]
    public async Task One_upload_ending_does_not_let_a_message_go_while_another_is_on_its_way()
    {
        var chat = await Open();
        chat.Draft = "with both";
        var first = Attach(chat);
        var second = Attach(chat);
        await Answer(0);
        await first;
        Assert.False(chat.CanSend);
        await Answer(1);
        await second;
        Assert.True(chat.CanSend);
    }

    [Fact]
    public async Task A_failed_upload_says_it_did_not_arrive()
    {
        var chat = await Open();
        var upload = Attach(chat);
        await Answer(0, ok: false);
        Assert.False(await upload);
        Assert.Contains("f.pdf", chat.Error);
        Assert.False(chat.Uploading);
    }

    [Fact]
    public async Task Deleting_a_chat_keeps_nothing_for_it()
    {
        var chat = await Open();
        chat.Draft = "goes with the chat";
        chat.DeleteChat();
        chat.Close();
        chat.Open(1);
        Assert.Equal("", chat.Draft);
    }

    // ---------- forms (FormChanges): the workflow editor and the management dialogs ----------

    private static JsonObject Json(string text) => JsonNode.Parse(text)!.AsObject();

    [Theory]
    [InlineData("""{"a":"x"}""", """{"a":"x","b":""}""")] // an empty box wrote itself back
    [InlineData("""{"a":"x"}""", """{"a":"x","list":[],"config":{},"n":null}""")]
    [InlineData("""{"p":"one\ntwo"}""", """{"p":"one\rtwo"}""")] // a TextBox turns line ends into \r
    [InlineData("""{"p":"one\r\ntwo"}""", """{"p":"one\ntwo"}""")]
    [InlineData("""{"a":1,"b":{"c":true}}""", """{"b":{"c":true},"a":1}""")]
    public void What_says_nothing_new_is_no_change(string before, string after) =>
        Assert.False(FormChanges.Changed(FormChanges.Snapshot(Json(before)), Json(after)));

    [Theory]
    [InlineData("""{"a":"x"}""", """{"a":"y"}""")]
    [InlineData("""{"a":"x"}""", """{"a":""}""")]
    [InlineData("""{"a":"x"}""", """{"a":"x","added":"y"}""")]
    [InlineData("""{"on":true}""", """{"on":false}""")]
    [InlineData("""{}""", """{"on":false}""")]
    [InlineData("""{"list":["a"]}""", """{"list":["a",""]}""")]
    [InlineData("""{"list":["a","b"]}""", """{"list":["b","a"]}""")]
    [InlineData("""{"p":"one two"}""", """{"p":"one\ntwo"}""")]
    public void A_different_value_is_a_change(string before, string after) =>
        Assert.True(FormChanges.Changed(FormChanges.Snapshot(Json(before)), Json(after)));

    [Fact]
    public void What_the_screen_stores_at_once_is_never_unsaved()
    {
        var item = Json("""{"name":"mimi","avatar":"1"}""");
        var before = FormChanges.Snapshot(item, "avatar");
        item["avatar"] = "2";
        Assert.False(FormChanges.Changed(before, item, "avatar"));
        Assert.Equal("2", (string?)item["avatar"]); // looking does not change the item
    }

    [Fact]
    public void A_workflow_edited_and_put_back_has_nothing_to_lose()
    {
        var draft = new WorkflowDraft(WorkflowDraft.New("mimi", "mimi"), isNew: true, originalName: null);
        var kept = FormChanges.Snapshot(draft.Workflow, "webhook");
        Assert.False(FormChanges.Changed(kept, draft.Workflow, "webhook"));
        draft.Workflow["title"] = "named";
        Assert.True(FormChanges.Changed(kept, draft.Workflow, "webhook"));
        draft.Workflow["title"] = "";
        Assert.False(FormChanges.Changed(kept, draft.Workflow, "webhook"));
    }
}
