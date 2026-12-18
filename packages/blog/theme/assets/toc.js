// Fills a post's "On this page" box from the headings in its rich text, once it has two or more.
(function () {
  var nav = document.querySelector("nav.blog-toc");
  var body = document.querySelector(".blog-body");
  if (!nav || !body) return;
  var headings = body.querySelectorAll(".lc-richtext h2, .lc-richtext h3");
  if (headings.length < 2) return;
  var list = document.createElement("ol");
  var used = {};
  headings.forEach(function (h) {
    var id = h.id;
    if (!id) {
      var base = (h.textContent || "").toLowerCase().trim().replace(/[^a-z0-9]+/g, "-").replace(/^-+|-+$/g, "") || "section";
      var n = 2;
      id = base;
      while (used[id] || document.getElementById(id)) id = base + "-" + n++;
      h.id = id;
    }
    used[id] = true;
    var li = document.createElement("li");
    if (h.tagName === "H3") li.className = "blog-toc-sub";
    var a = document.createElement("a");
    a.href = "#" + id;
    a.textContent = h.textContent;
    li.appendChild(a);
    list.appendChild(li);
  });
  var title = document.createElement("p");
  title.className = "blog-toc-title";
  title.textContent = "On this page";
  nav.appendChild(title);
  nav.appendChild(list);
  nav.hidden = false;
})();
