---
title: Add reading time and quiz links to blog posts
roles: developer
sort: 20
---
Add TechWayFit's two fields to this site's blog posts: reading_time and quiz.

The blog package owns the BlogPost schema, so add them as the site's own fields on top of it. Call save_schema_draft with key BlogPost, kind page, and this schema:

{ "x-extends": "BlogPost", "properties": {
  "reading_time": { "type": "integer", "minimum": 1, "maximum": 600, "description": "Minutes to read" },
  "quiz": { "type": "object", "x-ref": { "kind": "page", "schema": "Quiz" }, "x-ui": { "label": "Quiz" }, "description": "The quiz page for this post, if it has one" } } }

Show me the plan it reports first. If the site already has its own fields on BlogPost, keep them in the same schema, and if one of them is called reading_time or quiz, stop and ask me. Promote it only after I agree.

Then tell me whether the site uses the techwayfit theme. If it doesn't, offer to preview a post with it using manage_themes before anyone activates it.
