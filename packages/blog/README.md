# blog

Posts, series and authors, and the blocks technical posts need. Needs the [starter](../starter/) package (1.1.0 or later),
because it reuses starter's Image, Link, RichText and PostList.

| Schema | Kind | What it is |
| --- | --- | --- |
| BlogPost | page | A post: summary, hero image, author, date, series and order, category, tags, and a body zone |
| BlogIndex | page | A blog's front page: an intro zone and a main zone for post lists |
| Series | content | A run of posts read in order, with an optional series page |
| Author | content | Name, bio, photo and links |
| CodeBlock, Table, Callout, Takeaways, Figure, Diagram | component | The body blocks |

The theme layer (`blog`, extending `default`) draws the post header (series, author, date, category, tags), the hero image,
an "On this page" box from the post's h2 and h3 headings (`assets/toc.js`), previous and next links within a series, and the
author box. It loads `assets/mermaid.js` only on pages with a Diagram block; that file loads Mermaid 11 from the jsDelivr CDN, so a
site that would rather host Mermaid itself can override it in its own theme. A site uses the theme once a developer activates it
with `manage_themes`.

Prompts: "Write a blog post", "Add a post to a series" and "Turn this HTML into blocks". The matching `blogging` author skill
ships with ProofCMS, because packages can't carry skills yet.
