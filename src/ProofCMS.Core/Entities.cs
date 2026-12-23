namespace ProofCMS.Core;

// Everything in the tree is an item. Entities are plain mutable classes; repositories
// are responsible for persistence and must never hand out shared instances.

public sealed class Site
{
    public string Id { get; set; } = Ids.New("site");
    public string Key { get; set; } = "";
    public string Name { get; set; } = "";
    public string[] Domains { get; set; } = [];
    public string[] Locales { get; set; } = ["en"];
    public string DefaultLocale { get; set; } = "en";
    /// <summary>Site settings as JSON: policy (banned terms), layout (header/footer), SEO defaults.</summary>
    public string Settings { get; set; } = "{}";
    public DateTimeOffset CreatedAt { get; set; }
    public Site Clone() => (Site)MemberwiseClone();
}

public enum SchemaKind { Page, Content, Component, Media }
public enum SchemaStatus { Draft, Active, Deprecated }

/// <summary>Identity of a content type. Its definition lives in <see cref="SchemaVersion"/>.</summary>
public sealed class ContentSchema
{
    public string Id { get; set; } = Ids.New("sch");
    /// <summary>Null means a global schema shared across sites.</summary>
    public string? SiteId { get; set; }
    public string Key { get; set; } = "";
    public string Name { get; set; } = "";
    public SchemaKind Kind { get; set; }
    public SchemaStatus Status { get; set; } = SchemaStatus.Draft;
    public string? CurrentVersionId { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public ContentSchema Clone() => (ContentSchema)MemberwiseClone();
}

/// <summary>A JSON Schema document (fields, x-zones, x-search). Immutable once promoted.</summary>
public sealed class SchemaVersion
{
    public string Id { get; set; } = Ids.New("schv");
    public string SchemaId { get; set; } = "";
    public int VersionNo { get; set; }
    public string Json { get; set; } = "{}";
    public string? GitRef { get; set; }
    public string CreatedBy { get; set; } = "";
    public DateTimeOffset CreatedAt { get; set; }
    public string? PromotedBy { get; set; }
    public DateTimeOffset? PromotedAt { get; set; }
    public bool IsPromoted => PromotedAt is not null;
    public SchemaVersion Clone() => (SchemaVersion)MemberwiseClone();
}

public enum ItemKind { Folder, Page, Content, Media }

public sealed class Item
{
    public string Id { get; set; } = Ids.New("itm");
    public string SiteId { get; set; } = "";
    public ItemKind Kind { get; set; }
    public string? SchemaId { get; set; }
    public string? ParentId { get; set; }
    public string Slug { get; set; } = "";
    /// <summary>Materialised tree path, e.g. /web/products/cloud-x or /data/testimonial/acme.</summary>
    public string Path { get; set; } = "";
    public string Name { get; set; } = "";
    public string? LiveVersionId { get; set; }
    public string? LatestVersionId { get; set; }
    public string CreatedBy { get; set; } = "";
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset? ArchivedAt { get; set; }
    public Item Clone() => (Item)MemberwiseClone();
}

/// <summary>
/// Draft → InReview (AI agents score it) → Returned (failed a check; the author's next edit starts a new version),
/// or PendingApproval (needs an Approver: manual-approval list, or a scorer was unavailable), or Approved (auto-approved).
/// Without agent review, Draft → PendingApproval directly.
/// </summary>
public enum VersionState { Draft, PendingApproval, Approved, Published, Archived, InReview, Returned }

public sealed class ItemVersion
{
    public string Id { get; set; } = Ids.New("ver");
    public string ItemId { get; set; } = "";
    public string SiteId { get; set; } = "";
    public int VersionNo { get; set; }
    public string Locale { get; set; } = "en";
    public string? SchemaVersionId { get; set; }
    /// <summary>Field data as JSON, validated against the schema version. Pages hold "zones" here.</summary>
    public string Fields { get; set; } = "{}";
    /// <summary>Page metadata as JSON: url, title, description, seo.</summary>
    public string Meta { get; set; } = "{}";
    public VersionState State { get; set; } = VersionState.Draft;
    public string? BasedOnVersionId { get; set; }
    public string ContentHash { get; set; } = "";
    public string CreatedBy { get; set; } = "";
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
    public string? SubmittedBy { get; set; }
    public string? SubmitNote { get; set; }
    public DateTimeOffset? PublishAt { get; set; }
    public DateTimeOffset? UnpublishAt { get; set; }
    public string? ApprovedBy { get; set; }
    /// <summary>The author's brief as JSON (audience, purpose, key points, call to action, sources, dates). Intent is scored against it.</summary>
    public string Brief { get; set; } = "{}";
    /// <summary>Per-block content hashes ({ block id: hash }), computed at save. The change classifier recognises unchanged blocks by them.</summary>
    public string BlockHashes { get; set; } = "{}";
    public ItemVersion Clone() => (ItemVersion)MemberwiseClone();
}

public sealed class VersionEvent
{
    public string Id { get; set; } = Ids.New("evt");
    public string VersionId { get; set; } = "";
    public VersionState? FromState { get; set; }
    public VersionState ToState { get; set; }
    public string ActorUserId { get; set; } = "";
    public string? Agent { get; set; }
    public string? Comment { get; set; }
    public DateTimeOffset At { get; set; }
    /// <summary>How the actor signed in (passkey, totp, sso:…, api_key, system). Recorded for the proof record.</summary>
    public string? AuthMethod { get; set; }
    /// <summary>The actor's last passkey or authenticator check before this event, and which one it was.</summary>
    public DateTimeOffset? StepUpAt { get; set; }
    public string? StepUpMethod { get; set; }
}

public enum RefKind { Block, Link, Media }

public sealed record ItemReference(
    string FromVersionId,
    string FromItemId,
    string JsonPath,
    string ToItemId,
    string? PinnedVersionId,
    RefKind Kind);

public enum RouteKind { Canonical, Redirect }

public sealed class Route
{
    public string SiteId { get; set; } = "";
    public string Locale { get; set; } = "en";
    public string Path { get; set; } = "/";
    public string? ItemId { get; set; }
    public RouteKind Kind { get; set; }
    public string? RedirectTo { get; set; }
    public int StatusCode { get; set; } = 200;
    public Route Clone() => (Route)MemberwiseClone();
}

public sealed class Comment
{
    public string Id { get; set; } = Ids.New("cmt");
    public string VersionId { get; set; } = "";
    public string? FieldPath { get; set; }
    public string AuthorId { get; set; } = "";
    public string Body { get; set; } = "";
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset? ResolvedAt { get; set; }
    public Comment Clone() => (Comment)MemberwiseClone();
}

public enum SchemaRequestStatus { Open, Resolved, Declined }

public sealed class SchemaRequest
{
    public string Id { get; set; } = Ids.New("req");
    public string SiteId { get; set; } = "";
    public string RequestedBy { get; set; } = "";
    public string Summary { get; set; } = "";
    public string? Detail { get; set; }
    public SchemaRequestStatus Status { get; set; } = SchemaRequestStatus.Open;
    public string? Resolution { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public SchemaRequest Clone() => (SchemaRequest)MemberwiseClone();
}

public enum PublishJobStatus { Queued, Running, Succeeded, Failed }

public sealed class PublishJob
{
    public string Id { get; set; } = Ids.New("job");
    public string SiteId { get; set; } = "";
    public string RequestedBy { get; set; } = "";
    public string[] ItemIds { get; set; } = [];
    /// <summary>The versions this job made live (empty for rebuilds, unpublishes and republishes).</summary>
    public string[] VersionIds { get; set; } = [];
    public bool FullRebuild { get; set; }
    public PublishJobStatus Status { get; set; } = PublishJobStatus.Queued;
    public string? SnapshotId { get; set; }
    public string? Error { get; set; }
    public int PagesWritten { get; set; }
    public int ObjectsReused { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset? StartedAt { get; set; }
    public DateTimeOffset? FinishedAt { get; set; }
    public PublishJob Clone() => (PublishJob)MemberwiseClone();
}

public sealed class Snapshot
{
    public string Id { get; set; } = Ids.New("snap");
    public string SiteId { get; set; } = "";
    public string ManifestKey { get; set; } = "";
    public bool IsLive { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public Snapshot Clone() => (Snapshot)MemberwiseClone();
}

// ---------- Identity ----------

/// <summary>Auditor: read-only per site. Proof records, trust numbers and the audit log; no drafts, no changes.</summary>
public enum Role { Visitor, Author, Approver, Developer, Admin, Auditor }

public sealed class User
{
    public string Id { get; set; } = Ids.New("usr");
    public string Email { get; set; } = "";
    public string Name { get; set; } = "";
    public bool Active { get; set; } = true;
    public DateTimeOffset CreatedAt { get; set; }
    /// <summary>Set when the user first signs in or completes enrolment from an invite.</summary>
    public DateTimeOffset? EmailVerifiedAt { get; set; }
    /// <summary>Consecutive failed sign-in attempts; 5 locks sign-in for a short time.</summary>
    public int FailedAttempts { get; set; }
    public DateTimeOffset? LockedUntil { get; set; }
    public User Clone() => (User)MemberwiseClone();
}

/// <summary>A group grants roles. SiteId null = global group (roles apply to every site).</summary>
public sealed class Group
{
    public string Id { get; set; } = Ids.New("grp");
    public string? SiteId { get; set; }
    public string Name { get; set; } = "";
    public Role[] Roles { get; set; } = [];
    public string[] MemberIds { get; set; } = [];
    /// <summary>Members whose access through this group ends at a set time (user id → when), e.g. an outside auditor.</summary>
    public Dictionary<string, DateTimeOffset> MemberUntil { get; set; } = new();
    public Group Clone()
    {
        var c = (Group)MemberwiseClone();
        c.MemberUntil = new Dictionary<string, DateTimeOffset>(MemberUntil);
        return c;
    }
}

public enum ApiKeyKind { Personal, Service }

public sealed class ApiKey
{
    public string Id { get; set; } = Ids.New("key");
    public string UserId { get; set; } = "";
    /// <summary>Service keys are for CI, the Worker and the delivery API: one site, at most 90 days, no admin or step-up tools.</summary>
    public ApiKeyKind Kind { get; set; } = ApiKeyKind.Personal;
    public string Name { get; set; } = "";
    /// <summary>Public lookup part of the token (lcms_{prefix}_{secret}).</summary>
    public string Prefix { get; set; } = "";
    public string SecretHash { get; set; } = "";
    /// <summary>Optional: restrict the key to one site.</summary>
    public string? SiteId { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset? ExpiresAt { get; set; }
    public DateTimeOffset? RevokedAt { get; set; }
    public DateTimeOffset? LastUsedAt { get; set; }
    public ApiKey Clone() => (ApiKey)MemberwiseClone();
}

public sealed class AuditEntry
{
    public long Id { get; set; }
    public DateTimeOffset At { get; set; }
    public string UserId { get; set; } = "";
    public string? Agent { get; set; }
    public string Action { get; set; } = "";
    public string? SiteId { get; set; }
    public string? ItemId { get; set; }
    public string? VersionId { get; set; }
    public string Outcome { get; set; } = "ok";
    public string? Summary { get; set; }
    /// <summary>Resulting diff as JSON. Never the prompt or conversation.</summary>
    public string? Diff { get; set; }
    public bool Flagged { get; set; }
    /// <summary>How the caller signed in, when known.</summary>
    public string? AuthMethod { get; set; }
    /// <summary>The person's name, filled in by audit_log for reading; not stored.</summary>
    public string? UserName { get; set; }
}

public sealed record OutboxMessage(long Id, string Kind, string Payload, DateTimeOffset CreatedAt);

// ---------- Phase 2 ----------

/// <summary>A consumer of published JSON (web, app, email). Declares how it renders each component.</summary>
public sealed class Channel
{
    public string Id { get; set; } = Ids.New("chn");
    public string SiteId { get; set; } = "";
    /// <summary>web, app, email, ...</summary>
    public string Key { get; set; } = "";
    public string Name { get; set; } = "";
    /// <summary>
    /// Preview URL with placeholders {url}, {version}, {json_url}; null for the built-in web renderer.
    /// e.g. https://app-preview.example.com/render?src={json_url}
    /// </summary>
    public string? PreviewUrlPattern { get; set; }
    public bool BuiltIn { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public Channel Clone() => (Channel)MemberwiseClone();
}

/// <summary>How a channel renders one component: a renderer reference, or a fallback when it has none.</summary>
public sealed record ChannelComponent(string ChannelId, string ComponentKey, string? RendererRef, string Fallback);

/// <summary>Stored result of the draft checks, recorded on every submission and approval.</summary>
public sealed class CheckRun
{
    public string Id { get; set; } = Ids.New("chk");
    public string VersionId { get; set; } = "";
    public string Trigger { get; set; } = "submit";
    public int Errors { get; set; }
    public int Warnings { get; set; }
    /// <summary>Findings as JSON.</summary>
    public string Findings { get; set; } = "[]";
    public DateTimeOffset At { get; set; }
}

/// <summary>Site or built-in prompt template (configuration, managed by Admin). Only usage counts are kept, never text or users.</summary>
public sealed class PromptTemplate
{
    public string Id { get; set; } = Ids.New("prm");
    /// <summary>Null = built-in/global.</summary>
    public string? SiteId { get; set; }
    public string Key { get; set; } = "";
    public string Title { get; set; } = "";
    /// <summary>Prompt text with {placeholders}.</summary>
    public string Body { get; set; } = "";
    /// <summary>Roles that see it; empty = everyone.</summary>
    public Role[] Roles { get; set; } = [];
    /// <summary>Shown as a starter button in Studio.</summary>
    public bool Starter { get; set; }
    public int Sort { get; set; }
    public bool Active { get; set; } = true;
    public long UsageCount { get; set; }
    public PromptTemplate Clone() => (PromptTemplate)MemberwiseClone();
}

// ---------- Sign-in (passwordless: passkeys, email code + TOTP, SSO) and OAuth 2.1 ----------

public sealed class Passkey
{
    public string Id { get; set; } = Ids.New("pk");
    public string UserId { get; set; } = "";
    /// <summary>WebAuthn credential id, base64url.</summary>
    public string CredentialId { get; set; } = "";
    public byte[] PublicKeyCose { get; set; } = [];
    public long SignCount { get; set; }
    public Guid Aaguid { get; set; }
    public string Name { get; set; } = "Passkey";
    public bool BackupEligible { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset? LastUsedAt { get; set; }
    public Passkey Clone() => (Passkey)MemberwiseClone();
}

public sealed class TotpEnrollment
{
    public string UserId { get; set; } = "";
    /// <summary>Secret, encrypted with the host's data-protection key.</summary>
    public string SecretProtected { get; set; } = "";
    /// <summary>Last accepted 30-second step: blocks replays.</summary>
    public long? LastStep { get; set; }
    public DateTimeOffset? ConfirmedAt { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public TotpEnrollment Clone() => (TotpEnrollment)MemberwiseClone();
}

public sealed class RecoveryCode
{
    public string Id { get; set; } = Ids.New("rc");
    public string UserId { get; set; } = "";
    public string CodeHash { get; set; } = "";
    public DateTimeOffset? UsedAt { get; set; }
    public RecoveryCode Clone() => (RecoveryCode)MemberwiseClone();
}

public enum ChallengeKind { EmailCode, SecondFactor, WebAuthnRegister, WebAuthnLogin, Invite, Oidc }

/// <summary>A short-lived step in a sign-in ceremony. Secrets are stored hashed.</summary>
public sealed class LoginChallenge
{
    public string Id { get; set; } = Ids.New("lch");
    public ChallengeKind Kind { get; set; }
    public string? UserId { get; set; }
    public string? Email { get; set; }
    /// <summary>Hash of the code or token the user must present (email code, invite token).</summary>
    public string? SecretHash { get; set; }
    /// <summary>Ceremony data as JSON (WebAuthn challenge, OIDC state/nonce/verifier, return URL).</summary>
    public string Data { get; set; } = "{}";
    public int Attempts { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset ExpiresAt { get; set; }
    public DateTimeOffset? ConsumedAt { get; set; }
    public LoginChallenge Clone() => (LoginChallenge)MemberwiseClone();
}

/// <summary>A browser sign-in. OAuth tokens hang off a session, so revoking it revokes them.</summary>
public sealed class AuthSession
{
    public string Id { get; set; } = Ids.New("ses");
    public string UserId { get; set; } = "";
    public string SecretHash { get; set; } = "";
    /// <summary>passkey, totp, email+totp, email+recovery, sso:{provider}.</summary>
    public string Method { get; set; } = "";
    public DateTimeOffset CreatedAt { get; set; }
    /// <summary>24 hours after login: users sign in once a day.</summary>
    public DateTimeOffset ExpiresAt { get; set; }
    /// <summary>Last passkey or TOTP check; publish, rollback and admin tools need one within 15 minutes.</summary>
    public DateTimeOffset? StepUpAt { get; set; }
    /// <summary>Which check <see cref="StepUpAt"/> was: passkey, totp, or the sign-in method for a fresh sign-in.</summary>
    public string? StepUpMethod { get; set; }
    public DateTimeOffset? RevokedAt { get; set; }
    public string? UserAgent { get; set; }
    public AuthSession Clone() => (AuthSession)MemberwiseClone();
}

public sealed class OAuthClient
{
    public string Id { get; set; } = Ids.New("cli");
    public string Name { get; set; } = "";
    public string[] RedirectUris { get; set; } = [];
    /// <summary>Null for public clients (PKCE only); hash of the secret for confidential ones.</summary>
    public string? SecretHash { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset? LastUsedAt { get; set; }
    public OAuthClient Clone() => (OAuthClient)MemberwiseClone();
}

public sealed class OAuthCode
{
    public string CodeHash { get; set; } = "";
    public string ClientId { get; set; } = "";
    public string UserId { get; set; } = "";
    public string SessionId { get; set; } = "";
    public string RedirectUri { get; set; } = "";
    public string CodeChallenge { get; set; } = "";
    public string Scope { get; set; } = "";
    public string? Resource { get; set; }
    public DateTimeOffset ExpiresAt { get; set; }
    public DateTimeOffset? UsedAt { get; set; }
    public OAuthCode Clone() => (OAuthCode)MemberwiseClone();
}

public enum TokenKind { Access, Refresh }

/// <summary>Opaque OAuth tokens, stored hashed and checked on every request, so revocation is immediate.</summary>
public sealed class OAuthToken
{
    public string Id { get; set; } = Ids.New("tok");
    public TokenKind Kind { get; set; }
    public string TokenHash { get; set; } = "";
    public string ClientId { get; set; } = "";
    public string UserId { get; set; } = "";
    public string SessionId { get; set; } = "";
    public string Scope { get; set; } = "";
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset ExpiresAt { get; set; }
    public DateTimeOffset? RevokedAt { get; set; }
    /// <summary>Refresh rotation: the token that replaced this one. Reuse of a replaced token revokes the session.</summary>
    public string? ReplacedBy { get; set; }
    public OAuthToken Clone() => (OAuthToken)MemberwiseClone();
}

/// <summary>Links an SSO identity (issuer + subject) to a ProofCMS user.</summary>
public sealed record ExternalLogin(string Provider, string Subject, string UserId, string? Email, DateTimeOffset CreatedAt);

// ---------- Phase 3: webhooks ----------

public static class WebhookEvents
{
    public const string SitePublished = "site.published";
    public const string ItemPublished = "item.published";
    public const string ItemUnpublished = "item.unpublished";
    public const string VersionSubmitted = "version.submitted";
    public const string VersionApproved = "version.approved";
    public const string VersionRejected = "version.rejected";
    public const string VersionReturned = "version.returned";
    public const string VersionAutoApproved = "version.auto_approved";
    public const string SchemaPromoted = "schema.promoted";
    public const string FormSubmitted = "form.submitted";
    /// <summary>A proof record was written: the exact signed text, its hash and signature, for copying into an archive.</summary>
    public const string ProofRecorded = "proof.recorded";
    public const string Ping = "ping";
    public static readonly IReadOnlyList<string> All =
        [SitePublished, ItemPublished, ItemUnpublished, VersionSubmitted, VersionApproved, VersionRejected, VersionReturned, VersionAutoApproved, SchemaPromoted, FormSubmitted,
         ProofRecorded];
}

/// <summary>
/// A visitor's answers to a published form. <see cref="ItemId"/> is the item holding the form: a shared Form item,
/// or the page whose inline block <see cref="BlockId"/> is the form. Answers hold only the form's declared fields.
/// </summary>
public sealed class FormSubmission
{
    public string Id { get; set; } = Ids.New("fsub");
    public string SiteId { get; set; } = "";
    public string ItemId { get; set; } = "";
    public string? BlockId { get; set; }
    /// <summary>Version of the form item the answers were checked against.</summary>
    public string VersionId { get; set; } = "";
    /// <summary>Path of the page it was sent from, when the browser said (Referer).</summary>
    public string? PageUrl { get; set; }
    /// <summary>JSON object of field name → answer.</summary>
    public string Answers { get; set; } = "{}";
    public DateTimeOffset CreatedAt { get; set; }
    public FormSubmission Clone() => (FormSubmission)MemberwiseClone();
}

public enum PackageStatus { Installed, Uninstalled }

/// <summary>
/// A content package installed on a site: a versioned bundle of schemas, a theme layer and prompt templates. One row per site and
/// package; an upgrade updates it in place (the audit log keeps the history). The schemas, prompts and theme it lists belong to it.
/// </summary>
public sealed class SitePackage
{
    public string Id { get; set; } = Ids.New("pkg");
    public string SiteId { get; set; } = "";
    public string Name { get; set; } = "";
    public string Version { get; set; } = "";
    public PackageStatus Status { get; set; } = PackageStatus.Installed;
    /// <summary>built-in (shipped with ProofCMS) or uploaded.</summary>
    public string Source { get; set; } = "built-in";
    /// <summary>The package's files as JSON (path → content), kept so an upgrade can compare and uninstall knows what it added.</summary>
    public string Files { get; set; } = "{}";
    public string[] Schemas { get; set; } = [];
    public string[] Prompts { get; set; } = [];
    public string? Theme { get; set; }
    public string InstalledBy { get; set; } = "";
    public DateTimeOffset InstalledAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
    public SitePackage Clone() => (SitePackage)MemberwiseClone();
}

/// <summary>
/// One uploaded version of a site's own theme. Versions are immutable: an upload with changes adds a new row.
/// A site renders with a theme version only after it is activated (site settings <c>theme.name</c> and <c>theme.version</c>).
/// </summary>
public sealed class SiteTheme
{
    public string Id { get; set; } = Ids.New("thm");
    public string SiteId { get; set; } = "";
    public string Name { get; set; } = "";
    /// <summary>1, 2, 3... per site and name.</summary>
    public int Version { get; set; }
    public string? Description { get; set; }
    /// <summary>The built-in theme this one falls back to, or null.</summary>
    public string? Extends { get; set; }
    /// <summary>Short content hash of all files; asset URLs carry it, so a new version never serves an old cached file.</summary>
    public string Hash { get; set; } = "";
    /// <summary>JSON object of path → content. Text files as written; fonts and images as base64.</summary>
    public string Files { get; set; } = "{}";
    public string CreatedBy { get; set; } = "";
    public DateTimeOffset CreatedAt { get; set; }
    public SiteTheme Clone() => (SiteTheme)MemberwiseClone();
}

/// <summary>An HTTPS endpoint told about events on one site. Payloads are signed with HMAC-SHA256 using its secret.</summary>
public sealed class Webhook
{
    public string Id { get; set; } = Ids.New("whk");
    public string SiteId { get; set; } = "";
    public string Url { get; set; } = "";
    public string[] Events { get; set; } = [];
    /// <summary>Signing secret, encrypted at rest (it must be recoverable to sign).</summary>
    public string SecretProtected { get; set; } = "";
    public bool Active { get; set; } = true;
    public string CreatedBy { get; set; } = "";
    public DateTimeOffset CreatedAt { get; set; }
    /// <summary>Consecutive deliveries that ended dead; the hook is paused after 5.</summary>
    public int FailureStreak { get; set; }
    public Webhook Clone() => (Webhook)MemberwiseClone();
}

public enum DeliveryStatus { Pending, Succeeded, Failed, Dead }

public sealed class WebhookDelivery
{
    public string Id { get; set; } = Ids.New("dlv");
    public string WebhookId { get; set; } = "";
    public string Event { get; set; } = "";
    public string Payload { get; set; } = "{}";
    public DeliveryStatus Status { get; set; } = DeliveryStatus.Pending;
    public int Attempts { get; set; }
    public DateTimeOffset NextAttemptAt { get; set; }
    public int? LastStatusCode { get; set; }
    public string? LastError { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset? DeliveredAt { get; set; }
    public WebhookDelivery Clone() => (WebhookDelivery)MemberwiseClone();
}

// ---------- Proof records ----------

/// <summary>
/// One link in a site's proof chain: a frozen record of a version going live (published, rolled_back), or a later event about one
/// (unpublished, spot_check). <see cref="Body"/> is the record as stored (format proofcms.proof/1): it names the previous record's
/// hash and the signing key, so <see cref="Hash"/> (SHA-256 of the body) and <see cref="Signature"/> (ES256 over the body) cover the chain.
/// The table refuses updates and deletes.
/// </summary>
public sealed class ProofRecord
{
    public string Id { get; set; } = Ids.New("prf");
    public string SiteId { get; set; } = "";
    /// <summary>1, 2, 3… per site, in chain order.</summary>
    public long Seq { get; set; }
    /// <summary>published, rolled_back, unpublished or spot_check.</summary>
    public string Kind { get; set; } = "";
    public string? ItemId { get; set; }
    public string? VersionId { get; set; }
    /// <summary>For an event: the record of the version it is about.</summary>
    public string? AboutRecordId { get; set; }
    /// <summary>auto (published on its own under a rule) or people, for records of a version going live.</summary>
    public string? Approval { get; set; }
    public string Title { get; set; } = "";
    public string Body { get; set; } = "{}";
    public string Hash { get; set; } = "";
    public string? PrevHash { get; set; }
    public string KeyId { get; set; } = "";
    public string Signature { get; set; } = "";
    /// <summary>Built later from stored history for a version that went live before proof records existed.</summary>
    public bool Rebuilt { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public ProofRecord Clone() => (ProofRecord)MemberwiseClone();
    /// <summary>The number people read and quote: PR-0001.</summary>
    public string Number => $"PR-{Seq:0000}";
}

/// <summary>A deployment's proof signing key (ECDSA P-256). The public key is published so anyone can check records offline.</summary>
public sealed class ProofKey
{
    /// <summary>Key id, e.g. 2026-12-19-k7f2.</summary>
    public string Id { get; set; } = "";
    /// <summary>SubjectPublicKeyInfo, base64.</summary>
    public string PublicKey { get; set; } = "";
    /// <summary>PKCS#8 private key, encrypted with the host's secret protector.</summary>
    public string PrivateKeyProtected { get; set; } = "";
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset? RetiredAt { get; set; }
    public ProofKey Clone() => (ProofKey)MemberwiseClone();
}

// ---------- Agent review ----------

/// <summary>The identity that auto-approves and returns drafts. Not a sign-in account; it appears in events and the audit log.</summary>
public static class ReviewActors
{
    public const string AiAgentUserId = "ai-agent";
    public const string AiAgentName = "AI Agent";
    public const string Agent = "proofcms-review";
}

public enum ReviewStatus { Running, Completed, Failed }

/// <summary>What the review decided for the version.</summary>
public enum ReviewOutcome { Pending, AutoApproved, AwaitingApproval, Returned, Superseded }

/// <summary>One agent review of one exact version (bound by <see cref="ReviewHash"/>: content plus brief).</summary>
public sealed class ReviewRun
{
    public string Id { get; set; } = Ids.New("rev");
    public string VersionId { get; set; } = "";
    public string ItemId { get; set; } = "";
    public string SiteId { get; set; } = "";
    public int VersionNo { get; set; }
    /// <summary>Hash of the version's content and brief when the review started. A pass applies to this hash only.</summary>
    public string ReviewHash { get; set; } = "";
    public ReviewStatus Status { get; set; } = ReviewStatus.Running;
    public ReviewOutcome Outcome { get; set; } = ReviewOutcome.Pending;
    /// <summary>Why it went to an Approver, or a one-line summary of why it was returned.</summary>
    public string? Reason { get; set; }
    /// <summary>Dimension results as JSON: [{ dimension, passed, score, threshold, skipped, error, checks: [...] }].</summary>
    public string Dimensions { get; set; } = "[]";
    public string? Model { get; set; }
    public DateTimeOffset StartedAt { get; set; }
    public DateTimeOffset? FinishedAt { get; set; }
    /// <summary>Picked at random from auto-approved drafts for a person to confirm.</summary>
    public bool SpotCheck { get; set; }
    /// <summary>agree or disagree, once a person has looked.</summary>
    public string? SpotCheckVerdict { get; set; }
    public string? SpotCheckBy { get; set; }
    public string? SpotCheckNote { get; set; }
    public DateTimeOffset? SpotCheckAt { get; set; }
    /// <summary>What was checked and why: change classes and signals, checks run and skipped, tokens, models (review_scope in the design).</summary>
    public string Scope { get; set; } = "{}";
    /// <summary>The config versions used: { "rules": 3, "brand": 2, "policy": 1 }.</summary>
    public string Standards { get; set; } = "{}";
    /// <summary>Tokens this review used (provider-reported), including Explain re-runs.</summary>
    public int Tokens { get; set; }
    public ReviewRun Clone() => (ReviewRun)MemberwiseClone();
}

/// <summary>What a review config version governs: the review rules, or the brand or policy standards.</summary>
public enum ReviewConfigKind { Rules, Brand, Policy }

/// <summary>Draft → (dry run) → approved by a different Admin → active → retired. Rejected drafts stay for the record.</summary>
public enum ReviewConfigStatus { Draft, Active, Retired, Rejected }

/// <summary>
/// One version of a site's review rules or standards. Changes go through a workflow like content:
/// proposed, dry-run against real pages, approved by someone else, then active and monitored.
/// </summary>
public sealed class ReviewConfig
{
    public string Id { get; set; } = Ids.New("rcf");
    public string SiteId { get; set; } = "";
    public ReviewConfigKind Kind { get; set; }
    public int Version { get; set; }
    public ReviewConfigStatus Status { get; set; } = ReviewConfigStatus.Draft;
    /// <summary>Rules: the review policy JSON. Standards: prepared rules, terms, names, domains, key facts, passages and sources.</summary>
    public string Body { get; set; } = "{}";
    public string? Note { get; set; }
    public string ProposedBy { get; set; } = "";
    public DateTimeOffset ProposedAt { get; set; }
    public string? ApprovedBy { get; set; }
    public DateTimeOffset? ApprovedAt { get; set; }
    public DateTimeOffset? ActivatedAt { get; set; }
    public DateTimeOffset? RetiredAt { get; set; }
    public string? DryRunId { get; set; }
    public string? RejectedReason { get; set; }
    public ReviewConfig Clone() => (ReviewConfig)MemberwiseClone();
}

/// <summary>A comparison of a draft config with the active one on a sample of pages.</summary>
public sealed class ReviewDryRun
{
    public string Id { get; set; } = Ids.New("dry");
    public string SiteId { get; set; } = "";
    public string ConfigId { get; set; } = "";
    public string CreatedBy { get; set; } = "";
    public DateTimeOffset CreatedAt { get; set; }
    /// <summary>JSON: { pages: [...], changed: n, tokens_active, tokens_draft }.</summary>
    public string Result { get; set; } = "{}";
    public ReviewDryRun Clone() => (ReviewDryRun)MemberwiseClone();
}

/// <summary>Raised when reviews drift: spot-check disagreement, a jump in returns after an activation, or reviews over budget.</summary>
public sealed class ReviewAlert
{
    public string Id { get; set; } = Ids.New("ral");
    public string SiteId { get; set; } = "";
    /// <summary>spot_check_disagreement, return_rate_jump, over_budget.</summary>
    public string Kind { get; set; } = "";
    public double Measure { get; set; }
    public double Threshold { get; set; }
    public string Detail { get; set; } = "";
    /// <summary>JSON array of review run ids behind the alert.</summary>
    public string RunIds { get; set; } = "[]";
    public string? ConfigId { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public string? DismissedBy { get; set; }
    public DateTimeOffset? DismissedAt { get; set; }
    public ReviewAlert Clone() => (ReviewAlert)MemberwiseClone();
}

// ---------- Change sets: one change made in many places, reviewed and published as one ----------

public enum ChangeSetStatus { Pending, Published, SentBack, Withdrawn }

public enum AiJobStatus { Planned, Approved, Running, Ready, Published, Submitted, RolledBack, Failed, Cancelled }

/// <summary>
/// An AI Job: one instruction run over many items (fill in missing search descriptions, for example). It is planned (which items, what
/// field), approved by a person, run by the Worker into new drafts, then published together (Lite) or sent for approval as one change
/// set (Proof). <see cref="Changes"/> holds each item's before and after, so the result can be read and rolled back as one.
/// </summary>
public sealed class AiJob
{
    public string Id { get; set; } = Ids.New("job");
    public string SiteId { get; set; } = "";
    public string Title { get; set; } = "";
    public string Instruction { get; set; } = "";
    /// <summary>What each item gets: "description" (the page's search description) or "field:{key}" (a top-level text field).</summary>
    public string Target { get; set; } = "description";
    /// <summary>Which items, as JSON: { schema, path, only_empty }.</summary>
    public string Filter { get; set; } = "{}";
    public AiJobStatus Status { get; set; } = AiJobStatus.Planned;
    public string[] ItemIds { get; set; } = [];
    /// <summary>Each item's result, as JSON: [{ item_id, path, name, version_id, before, after, error }].</summary>
    public string Changes { get; set; } = "[]";
    public string CreatedBy { get; set; } = "";
    public string? Agent { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public string? ApprovedBy { get; set; }
    public DateTimeOffset? ApprovedAt { get; set; }
    public DateTimeOffset? StartedAt { get; set; }
    public DateTimeOffset? FinishedAt { get; set; }
    public string? ChangeSetId { get; set; }
    public string? PublishJobId { get; set; }
    public long Tokens { get; set; }
    public string? Error { get; set; }
    public AiJob Clone() => (AiJob)MemberwiseClone();
}

/// <summary>
/// One import of an import package (docs/import-package): what it was called, where it came from, and its report, which names every
/// item it created. Submit and undo work from the report, so they need only the batch id.
/// </summary>
public sealed class ImportBatch
{
    public string Id { get; set; } = Ids.New("imp");
    public string SiteId { get; set; } = "";
    /// <summary>The manifest's name.</summary>
    public string Name { get; set; } = "";
    public string? Source { get; set; }
    /// <summary>imported, submitted or undone: the last step run on it.</summary>
    public string Status { get; set; } = "imported";
    /// <summary>The import's report as JSON (ImportReport).</summary>
    public string Report { get; set; } = "{}";
    public string CreatedBy { get; set; } = "";
    public string? Agent { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
    public ImportBatch Clone() => (ImportBatch)MemberwiseClone();
}

/// <summary>
/// "Change something everywhere": the same text change in many items, sent for approval together. Its versions can only be approved,
/// sent back or withdrawn as a set, and publish in one job when the last approval is in.
/// </summary>
public sealed class ContentChangeSet
{
    public string Id { get; set; } = Ids.New("cs");
    public string SiteId { get; set; } = "";
    public string Title { get; set; } = "";
    public string Find { get; set; } = "";
    public string Replace { get; set; } = "";
    public string? Note { get; set; }
    public ChangeSetStatus Status { get; set; } = ChangeSetStatus.Pending;
    public string[] ItemIds { get; set; } = [];
    public string[] VersionIds { get; set; } = [];
    /// <summary>Each place changed, as JSON: [{ item_id, path, name, where, before, after }]. What the approver reads.</summary>
    public string Changes { get; set; } = "[]";
    /// <summary>Places the author left out on purpose, as JSON: [{ item_id, path, name, why }].</summary>
    public string LeftOut { get; set; } = "[]";
    public string CreatedBy { get; set; } = "";
    public string? Agent { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public string? DecidedBy { get; set; }
    public DateTimeOffset? DecidedAt { get; set; }
    public string? DecisionNote { get; set; }
    public string? PublishJobId { get; set; }
    public ContentChangeSet Clone() => (ContentChangeSet)MemberwiseClone();
}
