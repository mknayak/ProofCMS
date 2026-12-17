import assert from "node:assert/strict";
import { test } from "node:test";
import { addressFor, slugify } from "./pageAddress";

test("slugify keeps letters and digits and joins words with one hyphen", () => {
  assert.equal(slugify("Hello, World!"), "hello-world");
  assert.equal(slugify("  Spring sale 2027  "), "spring-sale-2027");
  assert.equal(slugify("Café & crème"), "cafe-creme");
  assert.equal(slugify("---"), "");
});

test("slugify stops at 80 characters without a trailing hyphen", () => {
  const s = slugify("word ".repeat(40));
  assert.ok(s.length <= 80);
  assert.ok(!s.endsWith("-"));
});

test("addressFor puts the slug under its parent", () => {
  assert.equal(addressFor("/", "about"), "/about");
  assert.equal(addressFor("/products", "new"), "/products/new");
  assert.equal(addressFor("/products/", "new"), "/products/new");
});
