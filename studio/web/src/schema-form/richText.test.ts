import { test } from "node:test";
import assert from "node:assert/strict";
import { blockPreview, cleanHtml, cleanTree, looksLikeHtml, markdownToHtml, parseHtml, plainText, serialize, toEditorHtml } from "./richText";
import { checkRich } from "./validate";

test("Markdown opens as the matching HTML", () => {
  assert.equal(markdownToHtml("## Why\n\nIt is **fast** and *small*.\n\n- one\n- two\n\n1. first"),
    "<h2>Why</h2>\n<p>It is <strong>fast</strong> and <em>small</em>.</p>\n<ul><li>one</li><li>two</li></ul>\n<ol><li>first</li></ol>");
  assert.equal(markdownToHtml("See [the docs](/docs) and `List<string>`."), "<p>See <a href=\"/docs\">the docs</a> and <code>List&lt;string&gt;</code>.</p>");
  assert.equal(markdownToHtml("> quoted"), "<blockquote><p>quoted</p></blockquote>");
  assert.equal(markdownToHtml("```\nif (a < b) {}\n```"), "<pre>if (a &lt; b) {}</pre>");
  assert.equal(markdownToHtml("# Title"), "<h2>Title</h2>", "no h1 in rich text");
  assert.equal(markdownToHtml("[bad](http://example.com)"), "<p>bad</p>");
});

test("HTML is told apart from Markdown", () => {
  assert.equal(looksLikeHtml("<p>Hi</p>"), true);
  assert.equal(looksLikeHtml("Use List<string> here"), false);
  assert.equal(toEditorHtml("<h2>A</h2><p>b</p>"), "<h2>A</h2><p>b</p>");
  assert.equal(toEditorHtml("plain words"), "<p>plain words</p>");
});

test("what the browser's editor writes is cleaned to the allowed tags", () => {
  const raw = parseHtml('<div>First <b>bold</b> <i>it</i> <span style="color:red">red</span></div><div><br></div><h1>Big</h1><p class="x">Para<br></p>'
    + '<ul><li><p>One</p></li><li>Two<ul><li>Two a</li></ul></li></ul><script>alert(1)</script><img src="x.png"><a href="javascript:x()">bad link</a>'
    + '<p><a href="https://example.com" target="_blank">good</a> 1 &lt; 2</p>');
  assert.equal(serialize(cleanTree(raw)),
    "<p>First <strong>bold</strong> <em>it</em> red</p>\n<h2>Big</h2>\n<p>Para</p>\n<ul><li>One</li><li>Two<ul><li>Two a</li></ul></li></ul>\n<p>bad link</p>\n"
    + "<p><a href=\"https://example.com\">good</a> 1 &lt; 2</p>");
});

test("cleaned output always passes the server's rich text check", () => {
  const samples = [
    "<p>Hello <em>world</em></p><pre>for i in x:\n    print(i)  # <b>not markup</b></pre>",
    "Some **Markdown** with a [link](https://example.com) and 3 < 4",
    '<table><tr><td>cell</td></tr></table><p>after</p><font face="x">old</font>',
    "<h5>small</h5><blockquote>loose <div>inner</div></blockquote>",
  ];
  for (const s of samples) {
    const out = cleanHtml(s);
    assert.deepEqual(checkRich(out), [], `${s} → ${out}`);
  }
});

test("pre keeps its spaces and line breaks", () => {
  assert.equal(cleanHtml("<pre>def f():\n    return 1</pre>"), "<pre>def f():\n    return 1</pre>");
});

test("block rows get a short text preview", () => {
  assert.equal(blockPreview({ body: "<h2>Tokens</h2><p>An LLM reads <strong>tokens</strong>, not words.</p>" }), "Tokens An LLM reads tokens, not words.");
  assert.equal(blockPreview({ body: "## Setup\n\nInstall the **SDK** first." }), "Setup Install the SDK first.");
  assert.equal(blockPreview({ language: "python", code: "\n# load the model\nimport torch" }), "# load the model");
  assert.equal(blockPreview({ image: { ref: "itm_1" }, caption: "A diagram" }), "A diagram");
  assert.equal(blockPreview({ body: "x".repeat(200) }, 20).length, 20);
  assert.equal(blockPreview(null), "");
  assert.equal(plainText("<p>a&nbsp;&amp;&nbsp;b</p>"), "a & b");
});
