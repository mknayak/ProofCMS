using System.Text.Json.Nodes;
using ProofCMS.Core;
using ProofCMS.Publishing;
using ProofCMS.Schema;
using ProofCMS.Services;
using ProofCMS.Services.Authoring;
using ProofCMS.Services.Review;
using ProofCMS.Services.Submissions;
using ProofCMS.Services.Webhooks;
using ProofCMS.Tests.Support;
using Xunit;
using static ProofCMS.Tests.Support.TestCms;

namespace ProofCMS.Tests;

public class FormTests
{
    private const string ContactForm = """
        { "title": "Contact us", "intro": "We reply within a day.", "submit_label": "Send message", "success_message": "Thanks, we'll be in touch.",
          "fields": [
            { "name": "name", "label": "Your name", "type": "text", "required": true },
            { "name": "email", "label": "Email", "type": "email", "required": true },
            { "name": "topic", "label": "Topic", "type": "select", "options": ["Sales", "Support"] },
            { "name": "message", "label": "Message", "type": "textarea", "max_length": 2000 },
            { "name": "consent", "label": "I agree to be contacted", "type": "checkbox", "required": true },
            { "name": "source", "label": "Source", "type": "hidden", "value": "contact-page" } ] }
        """;

    private static async Task<string> PublishContactPageAsync(TestCms cms)
    {
        var page = (await new CreatePage(cms.Ctx).ExecuteAsync(cms.Admin, new CreatePageInput("demo", "/contact", "Contact", "Get in touch", "LandingPage",
            J($$"""{ "zones": { "main": [ { "id": "b1", "type": "Form", "inline": {{ContactForm}} } ] } }""")), WriteOptions.Default)).Data.Item.Id;
        await new SubmitForApproval(cms.Ctx).ExecuteAsync(cms.Admin, new SubmitInput(page), WriteOptions.Default);
        await new Approve(cms.Ctx).ExecuteAsync(cms.Approver, new ApproveInput(page, PublishNow: true), WriteOptions.Default);
        return page;
    }

    private static Dictionary<string, string> Answers(params (string K, string V)[] kv) => kv.ToDictionary(x => x.K, x => x.V);

    [Fact]
    public async Task Form_definitions_are_checked_when_saved()
    {
        var cms = await CreateAsync();
        var ex = await Assert.ThrowsAsync<CmsException>(() => new CreatePage(cms.Ctx).ExecuteAsync(cms.Admin, new CreatePageInput("demo", "/bad-form", "Bad", "Bad", "LandingPage",
            J("""
              { "zones": { "main": [ { "id": "b1", "type": "Form", "inline": { "fields": [
                { "name": "email", "label": "Email", "type": "email" },
                { "name": "email", "label": "Email again", "type": "email" },
                { "name": "plan", "label": "Plan", "type": "select" },
                { "name": "_hp", "label": "Trap", "type": "text" },
                { "name": "when", "label": "When", "type": "date", "max_length": 10 } ] } } ] } }
              """)), WriteOptions.Default));
        var problems = string.Join("\n", ex.Details ?? []);
        Assert.Contains("fields[1].name: 'email' is used by another field", problems);
        Assert.Contains("fields[2].options: a select field needs at least one option", problems);
        Assert.Contains("fields[3].name: '_hp' is reserved", problems);
        Assert.Contains("fields[4].max_length: only text-like fields", problems);
    }

    [Fact]
    public async Task Published_form_renders_as_an_accessible_html_form()
    {
        var cms = await CreateAsync();
        var page = await PublishContactPageAsync(cms);
        var html = cms.Target.Text(Keys.Html("demo", "/contact"));
        Assert.Contains($"action=\"/forms/demo/{page}/b1\"", html);
        Assert.Contains("data-success=\"Thanks, we&#39;ll be in touch.\"", html);
        Assert.Contains("<label for=\"f-b1-name\">Your name <span aria-hidden=\"true\">*</span></label><input type=\"text\" id=\"f-b1-name\" name=\"name\" maxlength=\"500\" required>", html);
        Assert.Contains("type=\"email\"", html);
        Assert.Contains("<select id=\"f-b1-topic\" name=\"topic\"><option value=\"\">Choose…</option><option>Sales</option><option>Support</option></select>", html);
        Assert.Contains("<textarea id=\"f-b1-message\" name=\"message\" rows=\"5\" maxlength=\"2000\"></textarea>", html);
        Assert.Contains("name=\"_hp\"", html);
        Assert.DoesNotContain("contact-page", html); // hidden values stay on the server
        Assert.Contains("data-lc-form", html);
        Assert.Contains("document.addEventListener('submit'", html);
        Assert.Contains("Send message</button>", html);
    }

    [Fact]
    public async Task Forms_post_to_the_configured_forms_host()
    {
        var cms = await CreateAsync();
        cms.PublishOptions.FormsBaseUrl = "https://cms.example.com/";
        var page = await PublishContactPageAsync(cms);
        Assert.Contains($"action=\"https://cms.example.com/forms/demo/{page}/b1\"", cms.Target.Text(Keys.Html("demo", "/contact")));
    }

    [Fact]
    public async Task Valid_answers_are_stored_and_sent_to_webhooks()
    {
        var cms = await CreateAsync();
        var page = await PublishContactPageAsync(cms);
        var hook = await new ManageWebhooks(cms.Ctx).CreateAsync(cms.Admin, "demo", "https://hooks.example.com/forms", [WebhookEvents.FormSubmitted], WriteOptions.Default);

        var result = await new SubmitForm(cms.Ctx).ExecuteAsync(new SubmitFormInput("demo", page, "b1",
            Answers(("name", "  Ann  "), ("email", "ann@example.com"), ("topic", "Sales"), ("consent", "yes"), ("source", "forged"), ("extra", "dropped"), ("_hp", "")),
            "https://demo.test/contact?utm=x#top"));
        Assert.True(result.Ok, string.Join("; ", result.Problems));
        Assert.Equal("Thanks, we'll be in touch.", result.Message);

        var list = await new ListFormSubmissions(cms.Ctx).ExecuteAsync(cms.Approver, "demo", page, "b1");
        var sub = Assert.Single(list);
        Assert.Equal(result.SubmissionId, sub.Id);
        Assert.Equal("/contact", sub.PageUrl);
        Assert.Equal("Ann", sub.Answers["name"]!.ToString());
        Assert.True(sub.Answers["consent"]!.GetValue<bool>());
        Assert.Equal("contact-page", sub.Answers["source"]!.ToString()); // the fixed value wins over what was posted
        Assert.Null(sub.Answers["extra"]);
        Assert.Null(sub.Answers["message"]);

        var delivery = Assert.Single(await new ManageWebhooks(cms.Ctx).DeliveriesAsync(cms.Admin, hook.Data.Id), d => d.Event == WebhookEvents.FormSubmitted);
        Assert.NotNull(delivery);
    }

    [Fact]
    public async Task Bad_answers_spam_and_unpublished_forms_are_refused()
    {
        var cms = await CreateAsync();
        var page = await PublishContactPageAsync(cms);
        var submit = new SubmitForm(cms.Ctx);

        var bad = await submit.ExecuteAsync(new SubmitFormInput("demo", page, "b1", Answers(("email", "not-an-email"), ("topic", "Gold"))));
        Assert.False(bad.Ok);
        Assert.Contains("Your name: this field is required.", bad.Problems);
        Assert.Contains("Email: enter a valid email address.", bad.Problems);
        Assert.Contains("Topic: pick one of the listed options.", bad.Problems);
        Assert.Contains("I agree to be contacted: please tick this box.", bad.Problems);

        var spam = await submit.ExecuteAsync(new SubmitFormInput("demo", page, "b1",
            Answers(("name", "Bot"), ("email", "bot@example.com"), ("consent", "yes"), ("_hp", "http://spam.example"))));
        Assert.True(spam.Ok); // the bot is told it worked
        Assert.Null(spam.SubmissionId);

        Assert.True((await submit.ExecuteAsync(new SubmitFormInput("demo", page, "b9", Answers()))).NotFound);
        Assert.True((await submit.ExecuteAsync(new SubmitFormInput("demo", "itm_missing", null, Answers()))).NotFound);
        Assert.True((await submit.ExecuteAsync(new SubmitFormInput("other", page, "b1", Answers()))).NotFound);
        // A block that isn't a form doesn't take submissions.
        var home = (await cms.LivePageAsync("/"))["item_id"]!.ToString();
        Assert.True((await submit.ExecuteAsync(new SubmitFormInput("demo", home, "b1", Answers(("title", "x"))))).NotFound);

        Assert.Empty(await new ListFormSubmissions(cms.Ctx).ExecuteAsync(cms.Approver, "demo"));
    }

    [Fact]
    public async Task Shared_form_items_take_submissions_by_item_id()
    {
        var cms = await CreateAsync();
        var form = (await new CreateItem(cms.Ctx).ExecuteAsync(cms.Admin, new CreateItemInput("demo", "Form", "Newsletter",
            J("""{ "title": "Newsletter", "fields": [ { "name": "email", "label": "Email", "type": "email", "required": true } ] }""")), WriteOptions.Default)).Data.Item.Id;
        var page = (await new CreatePage(cms.Ctx).ExecuteAsync(cms.Admin, new CreatePageInput("demo", "/news", "News", "News", "LandingPage", J("{}")), WriteOptions.Default)).Data.Item.Id;
        await new AddBlock(cms.Ctx).ExecuteAsync(cms.Admin, new AddBlockInput(page, "main", "Form", Ref: form), WriteOptions.Default);

        // Not live yet: no submissions.
        Assert.True((await new SubmitForm(cms.Ctx).ExecuteAsync(new SubmitFormInput("demo", form, null, Answers(("email", "a@b.co"))))).NotFound);

        foreach (var id in new[] { form, page }) await new SubmitForApproval(cms.Ctx).ExecuteAsync(cms.Admin, new SubmitInput(id), WriteOptions.Default);
        await new Approve(cms.Ctx).ExecuteAsync(cms.Approver, new ApproveInput(form, PublishNow: true), WriteOptions.Default);
        await new Approve(cms.Ctx).ExecuteAsync(cms.Approver, new ApproveInput(page, PublishNow: true), WriteOptions.Default);
        Assert.Contains($"action=\"/forms/demo/{form}\"", cms.Target.Text(Keys.Html("demo", "/news")));

        var ok = await new SubmitForm(cms.Ctx).ExecuteAsync(new SubmitFormInput("demo", form, null, Answers(("email", "a@b.co"))));
        Assert.True(ok.Ok);
        Assert.Single(await new ListFormSubmissions(cms.Ctx).ExecuteAsync(cms.Admin, "demo", form));
    }

    [Fact]
    public async Task Only_approvers_and_admins_read_and_delete_submissions()
    {
        var cms = await CreateAsync();
        var page = await PublishContactPageAsync(cms);
        var r = await new SubmitForm(cms.Ctx).ExecuteAsync(new SubmitFormInput("demo", page, "b1", Answers(("name", "Ann"), ("email", "ann@example.com"), ("consent", "on"))));
        var author = await cms.NewAuthorAsync("writer@demo.local");
        await Assert.ThrowsAsync<CmsException>(() => new ListFormSubmissions(cms.Ctx).ExecuteAsync(author, "demo"));
        await Assert.ThrowsAsync<CmsException>(() => new DeleteFormSubmissions(cms.Ctx).ExecuteAsync(author, "demo", [r.SubmissionId!], WriteOptions.Default));

        var deleted = await new DeleteFormSubmissions(cms.Ctx).ExecuteAsync(cms.Admin, "demo", [r.SubmissionId!, "fsub_nope"], WriteOptions.Default);
        Assert.Equal(1, deleted.Data);
        Assert.Empty(await new ListFormSubmissions(cms.Ctx).ExecuteAsync(cms.Approver, "demo"));
    }

    [Fact]
    public void Answers_are_typed_and_limited()
    {
        var fields = Forms.Fields(J("""
            { "fields": [ { "name": "n", "label": "N", "type": "number" }, { "name": "d", "label": "D", "type": "date" },
                          { "name": "u", "label": "U", "type": "url" }, { "name": "t", "label": "T", "type": "text", "max_length": 3 },
                          { "name": "r", "label": "R", "type": "radio", "options": ["a", "b"] } ] }
            """));
        var (ok, _) = Forms.Accept(fields, Answers(("n", "4.5"), ("d", "2026-12-14"), ("u", "https://x.test"), ("t", "abc"), ("r", "b")));
        Assert.Equal(4.5, ok!["n"]!.GetValue<double>());
        var (none, problems) = Forms.Accept(fields, Answers(("n", "four"), ("d", "14/12/2026"), ("u", "javascript:alert(1)"), ("t", "abcd"), ("r", "c")));
        Assert.Null(none);
        Assert.Equal(5, problems.Count);
        Assert.Contains("T: at most 3 characters.", problems);
    }

    [Fact]
    public void Starter_form_schema_lints_clean_and_is_a_form()
    {
        var doc = SchemaDocument.Parse(Forms.StarterSchema);
        Assert.True(Forms.IsForm(doc));
        Assert.Contains("fields", doc.PropertyNames);
    }
}
