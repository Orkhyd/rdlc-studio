let legacy: boolean | undefined;

/**
 * VS Code runs its webviews with Chromium's standardised CSS zoom turned off. There, the rectangle of anything under
 * `zoom` comes back divided by that zoom, while pointer events keep true coordinates. Measured once, not guessed.
 */
function legacyZoom(): boolean {
  if (legacy !== undefined) return legacy;
  try {
    const probe = document.createElement('div');
    probe.style.cssText = 'position:absolute;left:0;top:0;width:10px;height:1px;zoom:2;visibility:hidden;pointer-events:none';
    document.body.appendChild(probe);
    legacy = probe.getBoundingClientRect().width < 15;
    probe.remove();
  } catch {
    legacy = false;
  }
  return legacy;
}

/** Where an element is, in the coordinates of pointer events. `zoom` is the CSS zoom in effect on the element. */
export function screenRect(el: Element, zoom: number): DOMRect {
  const r = el.getBoundingClientRect();
  if (zoom === 1 || !legacyZoom()) return r;
  return new DOMRect(r.x * zoom, r.y * zoom, r.width * zoom, r.height * zoom);
}
