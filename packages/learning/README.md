# learning

Quizzes for a blog, on top of the [blog](../blog/) package (1.0.0 or later).

| Schema | Kind | What it is |
| --- | --- | --- |
| Quiz | page | A quiz with its own URL: a summary, the post it tests, its series, and up to 50 questions of two to six options each, with the right option (`correct_index`, from 0) and an explanation. Question, option and explanation text is kept exactly as written (`x-format: code`), so `List<string>` is fine, and the theme prints it escaped |

Prompt: "Write a quiz for a post" (authors).

## Checking answers

A quiz page doesn't carry its answers. Its form posts the reader's picks (`q1`, `q2`, … each the option's index from 0) to
`POST /quiz/{site}/{item}` on ProofCMS, the same host that takes form submissions (`Publish:FormsBaseUrl`, else the page's own
origin). ProofCMS marks them against the live version of the quiz and answers with the score, each question's right option and its
explanation. A draft doesn't change the marking until it is live, and nothing the reader sends is stored. The endpoint shares the
forms rate limit.

With JavaScript (`assets/quiz.js`), the marks show in place. Without it, the form posts and ProofCMS answers with a small page of
results.

## The quiz link on a post

A post links to its quiz through a `quiz` field on BlogPost, which the blog package owns. Add it as the site's own field
(`x-extends`), which the blog package keeps when it is upgraded:

```json
{ "x-extends": "BlogPost", "properties": {
  "quiz": { "type": "object", "x-ref": { "kind": "page", "schema": "Quiz" }, "x-ui": { "label": "Quiz" }, "description": "The quiz page for this post, if it has one" } } }
```

The theme draws the link when a post has one and leaves it out when it doesn't.

## Theme

The theme layer (`learning`) extends the blog package's theme layer: `layout.liquid` is the blog layout with `learning.css`, the
quiz link after a post's body, and quiz pages (loading `assets/quiz.js` only there). Keep it in step when the blog layout changes.
`snippets/quiz-link.liquid` and `snippets/quiz.liquid` are the link card and the quiz form. A site uses it once a developer
activates it with `manage_themes`; the blog theme must still be on the site.

## Content health

With learning installed, Content health (`content_health` and Studio's screen) adds **Live posts with no quiz**: live BlogPost
pages that no live quiz tests (its `post` field) and that name no quiz (the site's `quiz` field).
