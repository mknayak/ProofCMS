export function selectSite(sites: ReadonlyArray<{ site: string }>, saved: string | null): string {
  return sites.find((site) => site.site === saved)?.site ?? sites[0]?.site ?? "";
}
