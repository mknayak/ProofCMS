using ProofCMS.Core;
using ProofCMS.Services;
using ProofCMS.Services.Authoring;
using ProofCMS.Services.Library;
using ProofCMS.Services.Review;
using ProofCMS.Services.Submissions;
using ProofCMS.Tests.Support;
using Xunit;
using static ProofCMS.Tests.Support.TestCms;

namespace ProofCMS.Tests;

/// <summary>Studio's Media and Forms screens.</summary>
public class LibraryTests
{
    [Fact]
    public async Task Media_lists_where_each_image_is_used_and_whether_its_alt_text_is_written()
    {
        var cms = await CreateAsync();
        var view = await new MediaLibrary(cms.Ctx).ExecuteAsync(cms.Approver, "demo");
        var photo = view.Media.Single(m => m.Path == "/data/image/team-photo");
        Assert.False(photo.AltMissing);
        Assert.Equal("live", photo.State);
        Assert.Contains("Welcome to ProofCMS", photo.UsedOn);

        Assert.Equal(0, view.AltMissing);
        Assert.Contains("every image has alt text", view.Summary);
        // The Image schema requires alt text, so an image can't lose it in a draft.
        var author = await cms.NewAuthorAsync("writer@demo.local");
        await Assert.ThrowsAsync<CmsException>(() => new UpdateDraft(cms.Ctx).ExecuteAsync(author,
            new UpdateDraftInput("/data/image/team-photo", J("""{ "alt": "" }"""), Site: "demo"), WriteOptions.Default));
    }

    [Fact]
    public async Task Forms_count_answers_only_for_those_who_may_read_them()
    {
        var cms = await CreateAsync();
        var page = (await new CreatePage(cms.Ctx).ExecuteAsync(cms.Admin, new CreatePageInput("demo", "/contact", "Contact", "Get in touch", "LandingPage",
            J("""{ "zones": { "main": [ { "id": "b1", "type": "Form", "inline": { "title": "Contact us", "fields": [ { "name": "email", "label": "Email", "type": "email", "required": true } ] } } ] } }""")),
            WriteOptions.Default)).Data.Item.Id;
        await new SubmitForApproval(cms.Ctx).ExecuteAsync(cms.Admin, new SubmitInput(page), WriteOptions.Default);
        await new Approve(cms.Ctx).ExecuteAsync(cms.Approver, new ApproveInput(page, PublishNow: true), WriteOptions.Default);
        await new SubmitForm(cms.Ctx).ExecuteAsync(new SubmitFormInput("demo", page, "b1", new Dictionary<string, string> { ["email"] = "a@b.co" }));

        var approver = await new FormsOverview(cms.Ctx).ExecuteAsync(cms.Approver, "demo");
        var form = approver.Forms.Single(f => f.BlockId == "b1");
        Assert.Equal(("Contact us", 1, 1, true), (form.Title, form.ThisWeek, form.Total, form.Live));

        var author = await new FormsOverview(cms.Ctx).ExecuteAsync(await cms.NewAuthorAsync("writer@demo.local"), "demo");
        Assert.False(author.CanReadEntries);
        Assert.Null(author.Forms.Single(f => f.BlockId == "b1").ThisWeek);
        Assert.Contains("personal data", author.Summary);
    }
}
