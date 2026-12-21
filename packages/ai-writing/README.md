# ai-writing

Prompts for writing with AI, as data you can edit per site.

- **Writing panel** (`writing-*`): Studio's AI writing panel runs one of these on the whole post or on the block you pick, shows the
  result, and lets you keep it or undo it. Each gets `{text}` (the passage) and `{title}` (the page's title). Edit a prompt with
  `manage_prompt_templates action=upsert` and the same key to change how the panel writes on your site. When a site hasn't
  installed this package, the panel uses the same wording built into Studio.
- **Generators**: `generate-quiz` (a quiz from a post, checked against the post's own words), `plan-series` (a series outline
  and lesson briefs) and `image-brief` (what an image should show, and its alt text). They start a chat in any MCP client or in
  Studio, and nothing is created until you agree.

ProofCMS doesn't generate images itself. `image-brief` writes the brief and the alt text; upload the image with `upload_media`.
