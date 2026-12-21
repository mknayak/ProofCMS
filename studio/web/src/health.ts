/** Content health as Studio shows it: which checks need attention first, and the AI Job a missing-description fix plans. */

export type HealthItem = { itemId: string; path: string; name: string; detail?: string | null };
export type HealthFix = { kind: "ai_job" | "media" | "open" | "review" | string; label: string; target?: string | null; path?: string | null };
export type HealthCheck = { key: string; label: string; why: string; count: number; outOf?: number | null; items: HealthItem[]; fix?: HealthFix | null };
export type Health = { site: string; edition: string; livePages: number; searchReadyPercent: number; checks: HealthCheck[]; summary: string };

/** Checks with something to do first, biggest count first; the rest after, in the server's order. */
export function ordered(checks: HealthCheck[]): HealthCheck[] {
  const open = checks.filter((c) => c.count > 0).sort((a, b) => b.count - a.count);
  return [...open, ...checks.filter((c) => c.count === 0)];
}

/** The instruction a "Fix with an AI Job" plan starts with; the person can read the plan before approving it. */
export function jobInstruction(target: string): string {
  return target === "description"
    ? "Write a search description that says what the reader gets from this page, in plain words, with no hype."
    : `Write the ${target.replace(/^field:/, "")} for this page from its content, in plain words.`;
}

export function tone(c: HealthCheck): "ok" | "warn" {
  return c.count === 0 ? "ok" : "warn";
}
