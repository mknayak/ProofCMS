/**
 * Quick changes offered in the ask bar for a clicked block. They're ordinary requests, worded the way an author would
 * say them, so each one goes to the chat like typed words. Picked from the block's type and the fields it has, at most four.
 */
export function quickChanges(type: string, data: Record<string, unknown> | null | undefined): string[] {
  const t = (type ?? "").toLowerCase();
  const d = data ?? {};
  const keys = Object.keys(d);
  const filled = (k: string) => typeof d[k] === "string" && (d[k] as string).trim().length > 0;
  const out: string[] = [];
  if (/hero|banner|header/.test(t) || keys.some((k) => /^(heading|headline|title)$/i.test(k) && filled(k))) out.push("Make the heading shorter and clearer");
  if (/rich|text|body|markdown|paragraph|article/.test(t) || keys.some((k) => /^(body|text|content|markdown)$/i.test(k) && filled(k)))
    out.push("Make this easier to read", "Fix spelling and grammar");
  if (keys.some((k) => /image|media|photo|picture/i.test(k))) out.push("Write alt text for the image");
  if (/cta|call.?to.?action|button|link/.test(t) || keys.some((k) => /^(link|links|href|url|cta|button)$/i.test(k))) out.push("Check the link goes to the right page");
  if (/testimonial|quote/.test(t)) out.push("Trim the quote to one or two sentences");
  if (out.length === 0 && keys.some(filled)) out.push("Make it shorter", "Fix spelling and grammar");
  return [...new Set(out)].slice(0, 4);
}
