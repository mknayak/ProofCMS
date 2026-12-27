import assert from "node:assert/strict";
import { test } from "node:test";
import { answersCsv, childFolderPath, flattenFolders, folderArg, folderLabel, folderTree, parentOf, toBase64, typeRoot, within } from "./libraryHelpers";

test("form answers download as CSV with one column per question, and formulas stay text", () => {
  const csv = answersCsv([
    { id: "1", itemId: "i", createdAt: "2026-12-19T10:00:00Z", pageUrl: "/contact", answers: { email: "a@b.co", message: "Hi, there" } },
    { id: "2", itemId: "i", createdAt: "2026-12-19T11:00:00Z", answers: { email: "c@d.co", topic: "=HYPERLINK(1)" } },
  ]);
  assert.equal(csv, 'sent_at,page,email,message,topic\n2026-12-19T10:00:00Z,/contact,a@b.co,"Hi, there",\n2026-12-19T11:00:00Z,,c@d.co,,\'=HYPERLINK(1)\n');
});

test("files go up as base64", () => {
  assert.equal(toBase64(new TextEncoder().encode("hello")), "aGVsbG8=");
});

test("a folder tree counts what's inside each folder and keeps empty folders the server listed", () => {
  const tree = folderTree("/data/image", "Images",
    ["/data/image/logo", "/data/image/products/shoe", "/data/image/products/shoes/red", "/data/form/contact"],
    [{ path: "/data/image/products", name: "Product shots" }, { path: "/data/image/old" }]);
  assert.equal(tree.count, 3);
  assert.deepEqual(tree.children.map((c) => [c.name, c.count]), [["Old", 0], ["Product shots", 2]]);
  assert.deepEqual(tree.children[1].children.map((c) => [c.path, c.name, c.count]), [["/data/image/products/shoes", "Shoes", 1]]);
  assert.deepEqual(flattenFolders(tree).map((f) => `${f.depth}:${f.folder.name}`), ["0:Images", "1:Old", "1:Product shots", "2:Shoes"]);
});

test("folder paths, labels and the folder argument for a type", () => {
  assert.equal(parentOf("/data/image/products/shoe"), "/data/image/products");
  assert.ok(within("/data/image/products/shoe", "/data/image"));
  assert.ok(!within("/data/images/x", "/data/image"));
  assert.equal(folderLabel("/data/image/product-shots"), "Product shots");
  assert.equal(typeRoot("/data/image/products/shoe"), "/data/image");
  assert.equal(typeRoot("/web/contact"), null);
  assert.equal(childFolderPath("/data/image", "Product shots 2026!"), "/data/image/product-shots-2026");
  assert.equal(childFolderPath("/data/image", "!!"), null);
  assert.equal(folderArg("/data/image", "/data/image"), "/");
  assert.equal(folderArg("/data/image/products/shoes", "/data/image"), "products/shoes");
  assert.equal(folderArg("/data/form/x", "/data/image"), null);
});
