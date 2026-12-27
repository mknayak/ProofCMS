# Content packages

Each folder here is a first-party content package. ProofCMS embeds them at build time, and `manage_packages` installs them on a
site by name. A package is data only (JSON, Liquid and Markdown), never code.

These are general starting points that any site can use. A package made for one site (its own look, prompts or fields) doesn't
belong here: it lives with that site, and a developer installs it by sending its files to `manage_packages`. A site that
installed such a package when it was still built in keeps it, and moves to the site's own copy by upgrading with that copy's
files at a higher version.

| Package | Version | What it adds |
| --- | --- | --- |
| [starter](starter/) | 1.1.0 | Image, Link, Hero, RichText, Carousel, Source, Testimonial, Form, PostList and LandingPage. The demo site installs it at bootstrap. |
| [blog](blog/) | 1.0.0 | BlogPost, BlogIndex, Series, Author and the body blocks CodeBlock, Table, Callout, Takeaways, Figure and Diagram, with a theme layer and three prompts. Needs starter. |
| [learning](learning/) | 1.0.0 | Quiz pages, a prompt to write a quiz for a post, and a theme layer on the blog theme that links each post to its quiz. ProofCMS checks a reader's answers (`POST /quiz/{site}/{item}`), so the page never carries them. Needs blog. |

## Format

```
my-package/
  package.json            name, version, description, requires { features, packages }, schemas [keys in install order], theme { extends }
  schemas/{Key}.json      { "name", "kind": "page" | "content" | "component" | "media", "schema": { ...JSON Schema... } }
  prompts/{key}.md        optional front matter (title, roles, starter, sort), then the prompt text
  theme/...               a theme layer, stored as the site theme named after the package; it may extend a required package's layer
  README.md               notes for people
```

A minor or patch version may only add; a major version may change or remove schemas. A site can add its own fields to a
package's schema (`x-extends` naming the schema's own key), and an upgrade keeps them. The developer `packages` skill
(`src/ProofCMS.MCP/Skills/developer/packages/SKILL.md`) has the full rules.

Changing a schema here changes what new installs get. Sites that already have the package keep their version until a developer
upgrades it, so raise the version in `package.json` with every change.
