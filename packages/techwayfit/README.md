# techwayfit

TechWayFit's developer lessons, on top of the [blog](../blog/) package (1.0.0 or later), which needs [starter](../starter/).

| Schema | Kind | What it is |
| --- | --- | --- |
| Quiz | page | A quiz with its own URL: a summary, the post it tests, its series, and up to 50 questions of two to six options each, with the right option (`correct_index`, from 0) and an explanation. Question, option and explanation text is kept exactly as written (`x-format: code`), so `List<string>` is fine, and the theme prints it escaped |

Prompts: "Write a TechWayFit lesson" and "Write a quiz for a post" (authors), and "Add reading time and quiz links to blog
posts" (developers).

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

The theme layer (`techwayfit`) extends the blog package's theme layer, so it changes only what it adds:

- `layout.liquid`: the blog layout with `techwayfit.css`, the quiz link after a post's body, and quiz pages (loading
  `assets/quiz.js` only there). It is a copy of the blog layout with those additions, so keep the two in step when the blog
  layout changes.
- `snippets/post-meta.liquid`: the blog's post meta line with "N min read".
- `snippets/quiz-link.liquid` and `snippets/quiz.liquid`: the link card and the quiz form. Without JavaScript a quiz still
  reads as a list of questions; with it, "Check my answers" marks each answer, shows the explanations and the score.

A site uses it once a developer activates it with `manage_themes`. The blog theme must still be on the site, because this one
builds on it at its latest version.

Content isn't part of the package: posts and quizzes are pages, brought in by an importer once the package is installed.
