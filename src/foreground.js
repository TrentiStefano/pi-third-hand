export const gestures = ['click', 'double_click', 'right_click', 'drag', 'scroll', 'key', 'text'];
const pointerGestures = new Set(gestures.slice(0, 5));
const keyName =
  /^(?:(?:Ctrl|Alt|Shift)\+){0,3}(?:[A-Z0-9]|F(?:[1-9]|1[0-2])|Enter|Escape|Tab|Space|Backspace|Delete|Insert|Home|End|PageUp|PageDown|(?:Left|Right|Up|Down))$/i;

export function prepareForeground(args, capture) {
  const { gesture, x, y, toX, toY, amount, value } = args;
  if (!gestures.includes(gesture)) throw new Error('Choose a supported foreground gesture.');
  if (gesture === 'key') {
    if (
      typeof value !== 'string' ||
      !keyName.test(value) ||
      /^(?=.*\b(?:Alt|Ctrl)\+).*(?:\+Tab|\+Escape)$/i.test(value)
    ) {
      throw new Error('Provide one in-app shortcut, such as Ctrl+S or Shift+Tab.');
    }
    return { gesture, value };
  }
  if (gesture === 'text') {
    if (typeof value !== 'string' || !value.length || value.length > 1024 || /[\0\r\n\t]/.test(value)) {
      throw new Error('Provide up to 1024 characters of single-line text for one foreground action.');
    }
    return { gesture, value };
  }
  if (pointerGestures.has(gesture) && !capture)
    throw new Error('Capture the approved window before using screenshot coordinates.');
  const inside = (a, b) =>
    Number.isInteger(a) && Number.isInteger(b) && a >= 0 && b >= 0 && a < capture.width && b < capture.height;
  if (!inside(x, y) || (gesture === 'drag' && !inside(toX, toY)))
    throw new Error('Use coordinates inside the latest window capture.');
  if (gesture === 'scroll' && (!Number.isInteger(amount) || !amount || Math.abs(amount) > 5)) {
    throw new Error('Provide a scroll amount from -5 to -1 or 1 to 5.');
  }
  return { gesture, x, y, toX, toY, amount, capture };
}
