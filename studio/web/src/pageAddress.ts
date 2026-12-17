/** The address part of the new-page form: a slug from the title, and the full address under a section. */

/** "Hello, World! Café" → "hello-world-cafe": lower case letters, digits and single hyphens, at most 80 characters. */
export const slugify = (s: string) =>
  s.toLowerCase().normalize("NFKD").replace(/[\u0300-\u036f]/g, "").replace(/[^a-z0-9]+/g, "-").replace(/^-+|-+$/g, "").slice(0, 80).replace(/-+$/, "");

/** The page's address under a parent: ("/", "about") → "/about", ("/products/", "new") → "/products/new". */
export const addressFor = (parent: string, slug: string) => `${parent.replace(/\/+$/, "")}/${slug}`;
