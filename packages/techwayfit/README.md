# techwayfit

TechWayFit's developer lessons, on top of the [learning](../learning/) package (1.0.0 or later), which needs [blog](../blog/).
Quiz pages, the quiz prompt and answer checking come from learning.

Prompts: "Write a TechWayFit lesson" (authors) and "Add reading time and quiz links to blog posts" (developers).

Version 1.0.0 owned Quiz itself. A site with 1.0.0 installed can't move to 2.0.0 in place, because learning can't install while
techwayfit owns Quiz and techwayfit 2.0.0 needs learning. Install 2.0.0 on a site that doesn't have 1.0.0.

## Reading time and the quiz link

These two go on the blog package's BlogPost, which another package can't change: the blog package owns it, and a package is
refused if it ships a schema key another package has. So they are the site's own fields on top of BlogPost (`x-extends`), which
the blog package keeps when it is upgraded. Run the developer prompt once after installing, or save this as BlogPost:

```json
{ "x-extends": "BlogPost", "properties": {
  "reading_time": { "type": "integer", "minimum": 1, "maximum": 600, "description": "Minutes to read" },
  "quiz": { "type": "object", "x-ref": { "kind": "page", "schema": "Quiz" }, "x-ui": { "label": "Quiz" }, "description": "The quiz page for this post, if it has one" } } }
```

The theme draws both when a post has them and leaves them out when it doesn't, so it works before the fields exist.

## Theme

The theme layer (`techwayfit`) extends the learning package's theme layer (which extends the blog package's), so it changes only
what it adds:

- `layout.liquid`: the learning layout with `techwayfit.css` after `learning.css`. It is a copy of the learning layout, so keep
  the two in step.
- `snippets/post-meta.liquid`: the blog's post meta line with "N min read".

A site uses it once a developer activates it with `manage_themes`. The learning and blog themes must still be on the site,
because this one builds on them at their latest versions.

Content isn't part of the package: posts and quizzes are pages, brought in by the [TechWayFit importer](../../src/ProofCMS.Import/README.md) once the package is installed.
