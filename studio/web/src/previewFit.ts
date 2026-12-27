// How Studio's canvas fits a page preview into the space it has. No React here, so it's tested on its own.

export type Device = "desktop" | "mobile";

/** The width a page is laid out at before it's scaled down: a laptop screen, or a phone. */
export const PAGE_WIDTH: Record<Device, number> = { desktop: 1280, mobile: 390 };

/** The stage's padding on each side, in CSS pixels (.stage in styles.css). */
const PAD = 14;

/**
 * The page width to show when the author hasn't picked one: a phone-sized page when the stage is too narrow to read a
 * laptop-sized page shrunk into it (below about half size), otherwise the laptop size. Before the stage is measured, go by the window.
 */
export function autoDevice(stageWidth: number, windowWidth: number, phoneMax: number): Device {
  if (stageWidth > 0) return stageWidth - 2 * PAD < PAGE_WIDTH.desktop * 0.45 ? "mobile" : "desktop";
  return windowWidth < phoneMax ? "mobile" : "desktop";
}

/**
 * How big to draw the preview. The page is laid out at its device width and scaled down (never up) to fit the stage's width,
 * and made tall enough to fill the stage's height too (at least 900 CSS pixels), so a short, wide stage isn't a thin strip.
 * frameWidth and frameHeight are the box it's drawn in; both are whole pixels, floored, so the frame never grows the stage it measures.
 */
export function fitPreview(stageWidth: number, stageHeight: number, device: Device) {
  const width = PAGE_WIDTH[device];
  const scale = stageWidth > 2 * PAD ? Math.min(1, Math.max(0.05, (stageWidth - 2 * PAD) / width)) : 0.5;
  const height = Math.max(900, Math.floor(Math.max(0, stageHeight - 2 * PAD - 2) / scale));
  return { width, height, scale, frameWidth: Math.floor(width * scale), frameHeight: Math.floor(height * scale) };
}
